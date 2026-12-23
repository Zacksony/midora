using Midora.Domain;

namespace Midora.Application;

internal enum TrackCopyPlacement { Together, Nearby, Share }

public static partial class ProjectDomainEditCommands
{
    // The source objects in a borrowed catalog are read-only. The detached
    // publication exchanges directory roots and transfers only new page leases.
    private static MidoraProject BorrowTrackDirectories(MidoraProject project) =>
        new(project.TicksPerQuarterNote, project.NextStableId)
        {
            Tracks = [.. project.Tracks], PureMidiTracks = [.. project.PureMidiTracks],
            EventInstrumentUsages = [.. project.EventInstrumentUsages], EventInstruments = [.. project.EventInstruments],
            MidiChannelRoots = [.. project.MidiChannelRoots], ArrangementTracks = [.. project.ArrangementTracks],
            DamagedLogicalTracks = [.. project.DamagedLogicalTracks],
            DamagedPureMidiTracks = [.. project.DamagedPureMidiTracks],
            DamagedMidiChannelRoots = [.. project.DamagedMidiChannelRoots],
            DamagedEventInstruments = [.. project.DamagedEventInstruments],
            DamagedEventInstrumentUsages = [.. project.DamagedEventInstrumentUsages]
        };

    internal static ProjectPresentationCloneCommand DuplicateTracks(TrackBatch batch, TrackCopyPlacement placement)
    {
        TrackRow[] selected = batch.Selected.ToArray();
        if (selected.Length < 2 || !Enum.IsDefined(placement))
            throw new ArgumentException("Select multiple tracks.");
        if (placement == TrackCopyPlacement.Share && selected.Any(row => !row.Logical || !row.Group.HasValue))
            throw new InvalidOperationException("Shared duplicates require bound logical tracks.");
        var map = new Dictionary<MidoraId, MidoraId>();
        return new(Command("Duplicate Tracks", p => Prepare(p)), PresentationCloneKind.TrackBatch, default,
            batchMap: map);

        IPreparedProjectEdit Prepare(MidoraProject project)
        {
            using var scope = BulkEditPreparationContext.Enter(BulkEditPreparationContext.Current?.Token ?? default,
                project: project);
            IDisposable? budget = BoundedProjectDirectoryBudget.Reserve(project, scope);
            MidoraProject? draft = null;
            try
            {
                if (!batch.All.SequenceEqual(TrackRow.Read(project)) || map.Count != 0)
                    throw new InvalidOperationException("The duplication source changed.");
                draft = BorrowTrackDirectories(project);
                var logical = project.Tracks.ToDictionary(t => t.Id);
                var direct = project.PureMidiTracks.ToDictionary(t => t.Id);
                var changes = new ProjectChangeSet();
                var fresh = new Dictionary<MidoraId, MidoraId>();
                var copies = new Dictionary<MidoraId, ArrangementTrackReference>();
                var progress = new LogicalStructureProgress(scope, selected.Where(r => r.Logical)
                    .SelectMany(t => logical[t.Id].Segments).Sum(LogicalSegmentRecordCount));
                foreach (var row in selected)
                {
                    scope.Token.ThrowIfCancellationRequested();
                    string name = ProjectTextRules.NormalizeShortText($"{row.Name} Copy", true, "name");
                    MidoraId? group = row.Group;
                    if (group is { } current && row.Route is not { Fixed: true } && placement != TrackCopyPlacement.Share)
                    {
                        if (!fresh.TryGetValue(current, out var id))
                        {
                            if (row.Logical)
                            {
                                var usage = new EventInstrumentUsage(draft) { EventInstrumentId = row.Definition!.Value };
                                id = usage.Id;
                                draft.EventInstrumentUsages.Add(usage);
                            }
                            else
                            {
                                var route = row.Route!.Value;
                                var root = new MidiChannelRoot(draft)
                                {
                                    Name = row.RootName!, RoutingMode = MidiChannelRootRoutingMode.Auto,
                                    FixedZeroBasedPort = (byte)(route.Port - 1),
                                    FixedZeroBasedChannel = (byte)(route.Channel - 1), ChannelMode = route.Mode
                                };
                                id = root.Id;
                                draft.MidiChannelRoots.Add(root);
                            }
                            fresh.Add(current, id);
                        }
                        group = id;
                    }
                    MidoraId copyId;
                    if (row.Logical)
                    {
                        var copy = new LogicalTrack(draft)
                        {
                            Name = name, ColorOverride = row.Color, EventInstrumentUsageId = group,
                            LastBoundEventInstrumentName = row.BoundName
                        };
                        foreach (var segment in logical[row.Id].Segments)
                        {
                            scope.Token.ThrowIfCancellationRequested();
                            copy.Segments.Add(CloneBoundedLogicalSegment(draft, segment, draft.AllocateStableId, scope, progress));
                        }
                        draft.Tracks.Add(copy);
                        copyId = copy.Id;
                        changes.TrackIds.Add(copyId);
                        if (group.HasValue) changes.EventInstrumentUsageIds.Add(group.Value);
                    }
                    else
                    {
                        var copy = ClonePureMidiTrack(draft, direct[row.Id], group!.Value);
                        copy.Name = name;
                        draft.PureMidiTracks.Add(copy);
                        copyId = copy.Id;
                        changes.PureMidiTrackIds.Add(copyId);
                        changes.MidiChannelRootIds.Add(group.Value);
                    }
                    map.Add(row.Id, copyId);
                    copies.Add(row.Id, new(row.Reference.Kind, copyId));
                }
                progress.Complete();
                var last = selected[^1].Block;
                var after = selected.ToLookup(row => placement == TrackCopyPlacement.Together ? last :
                    placement == TrackCopyPlacement.Share ? row.Id : row.Block);
                draft.ArrangementTracks.Clear();
                for (int i = 0; i < batch.All.Count; ++i)
                {
                    var row = batch.All[i];
                    draft.ArrangementTracks.Add(row.Reference);
                    if (placement != TrackCopyPlacement.Share && i + 1 < batch.All.Count && batch.All[i + 1].Block == row.Block)
                        continue;
                    foreach (var source in after[placement == TrackCopyPlacement.Share ? row.Id : row.Block])
                        draft.ArrangementTracks.Add(copies[source.Id]);
                }
                scope.Token.ThrowIfCancellationRequested();
                var edit = DetachedProjectRootPreparedEdit.Create(project, draft, true, changes, [], budget);
                draft = null;
                budget = null;
                return edit;
            }
            finally { draft?.Dispose(); budget?.Dispose(); }
        }
    }
}
