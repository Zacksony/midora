using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application;

public static partial class ProjectDomainEditCommands
{
    internal static IProjectEditCommand PasteMusicArrangement(MidoraProject project, MusicArrangement data,
        MusicEndpoint target, bool local, long tick, MidoraId[]? roots,
        Func<MusicParameterQuestion, MidoraId?>? choose, Func<MusicArrangementQuestion, bool>? confirm,
        BulkEditPreparationContext scope, MusicProjection? timing = null)
    {
        var plan = new ArrangementPastePlan(data, target.Owner, local);
        if (data.Whole) plan.ReviewTracks(project, scope.Token);
        else plan.ReviewSegments(project, tick, choose, scope, timing);
        var question = new MusicArrangementQuestion(plan.Losses, plan.Missing.Count, plan.Regrouping);
        if (timing != null)
        {
            if (question.MissingReferences != 0) timing.Risks.MissingReferences = question.MissingReferences;
            timing.Losses = question.Losses;
        }
        if (question.Regrouping != null || timing == null && (question.Losses.HasLoss || question.MissingReferences > 0))
        {
            if (confirm == null) throw new InvalidOperationException("Review the Arrangement paste summary before continuing.");
            if (!confirm(question)) throw new OperationCanceledException("Arrangement paste cancelled.", scope.Token);
        }
        scope.Token.ThrowIfCancellationRequested();
        return Command(data.Whole ? "Paste Tracks" : "Paste Segments", owner => plan.Prepare(owner, roots));
    }

    private sealed class ArrangementPastePlan(MusicArrangement data, MidoraId target, bool local)
    {
        internal readonly HashSet<MusicReference> Missing = [];
        internal SegmentConversionLossSummary Losses { get; private set; }
        private SegmentConversionPlacement[] _rows = [];
        private readonly Dictionary<(MidoraId Source, MidoraId Destination), MidoraId> _answers = [];
        private readonly Dictionary<MusicReference, MidoraId> _reserved = [];
        private MidoraId? _shared;
        private int _insertion;
        internal string? Regrouping { get; private set; }
        private MusicTrackCopy[]? _grouped;

        private sealed class Requirement(LogicalParameterClipboardSnapshot source, EventInstrument target, CancellationToken token)
        {
            private readonly MusicParameters.Contract _contract = MusicParameters.Describe(source, token);
            private double? _low, _high;

            internal void Include(LogicalParameterLaneClipboardSnapshot lane)
            {
                foreach (var point in lane.Points)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_contract.Accepts(point.Value))
                        throw new InvalidOperationException("A source point is not representable by its parameter.");
                    if (_low == null || _low > point.Value) _low = point.Value;
                    if (_high == null || _high < point.Value) _high = point.Value;
                }
            }

            internal MidoraId Resolve(MidoraProject project, MusicParameterBindings bindings) =>
                bindings.Choose(project, target, source.SourceId.Value, source.Type, source.Name, _low, _high,
                    _contract.EnumDigest, token);
        }

        internal void ReviewSegments(MidoraProject project, long tick, Func<MusicParameterQuestion, MidoraId?>? choose,
            BulkEditPreparationContext scope, MusicProjection? timing)
        {
            _rows = ProjectObjectClipboard.ResolveConversionPlacements(project, data.Segments.ToArray(), target, tick);
            ValidateSegmentConversionPlacements(project, _rows, []);
            Losses = ProjectObjectClipboard.ConversionLosses(_rows, scope, scope.Token,
                timing == null ? null : timing.ConversionSample);
            if (local) return;
            var contracts = data.Parameters.ToDictionary(p => (p.Definition, p.Parameter), p => p.Contract);
            var requests = new Dictionary<(MidoraId, MidoraId), Requirement>();
            List<(MidoraId, MidoraId)> promptOrder = [];
            var definitions = data.Tracks.ToDictionary(t => t.Offset, t => t.Definition);
            foreach (var group in _rows.GroupBy(r => r.Target))
            {
                if (group.Key.Kind != ArrangementTrackKind.LogicalTrack) continue;
                var track = FindTrack(project, group.Key.TrackId);
                var dest = FindEventInstrument(project, project.ResolveEventInstrumentDefinitionId(track)!.Value);
                foreach (var row in group)
                {
                    if (row.Source.Logical is not { } s) continue;
                    foreach (var lane in s.ParameterLanes)
                    {
                        scope.Token.ThrowIfCancellationRequested();
                        var source = contracts[(definitions[s.TrackOffset]!.Value, lane.ParameterId)];
                        if (source == null)
                        {
                            Missing.Add(new(MusicDependency.Parameter, lane.ParameterId));
                            continue;
                        }
                        var key = (lane.ParameterId, dest.Id);
                        if (!requests.TryGetValue(key, out var request))
                        {
                            requests.Add(key, request = new(source, dest, scope.Token));
                            promptOrder.Add(key);
                        }
                        request.Include(lane);
                    }
                }
            }
            var bindings = new MusicParameterBindings(false, choose);
            foreach (var key in promptOrder)
                _answers.Add(key, requests[key].Resolve(project, bindings));
        }

        internal void ReviewTracks(MidoraProject project, CancellationToken token)
        {
            _insertion = project.ArrangementTracks.Count;
            if (target != default)
            {
                int index = project.ArrangementTracks.FindIndex(r => r.TrackId == target);
                if (index < 0) throw new InvalidOperationException("The target track is no longer available.");
                var row = project.ArrangementTracks[index];
                bool borrow = local && data.Tracks.Length == 1;
                if (borrow && data.Tracks[0].Direct != (row.Kind == ArrangementTrackKind.PureMidiTrack))
                    throw new InvalidOperationException("Select a track of the same type to share its binding.");
                _insertion = index + 1;
                if (row.Kind == ArrangementTrackKind.LogicalTrack)
                {
                    var usage = FindTrack(project, target).EventInstrumentUsageId;
                    if (borrow) _shared = usage;
                    if (usage.HasValue)
                        _insertion = 1 + project.ArrangementTracks.FindLastIndex(t => t.Kind == row.Kind
                            && FindTrack(project, t.TrackId).EventInstrumentUsageId == usage);
                }
                else
                {
                    var root = FindMidiChannelRoot(project, FindPureMidiTrack(project, target).MidiChannelRootId);
                    if (borrow) _shared = root.Id;
                    if (root.RoutingMode == MidiChannelRootRoutingMode.Auto)
                        _insertion = 1 + project.ArrangementTracks.FindLastIndex(t => t.Kind == row.Kind
                            && FindPureMidiTrack(project, t.TrackId).MidiChannelRootId == root.Id);
                }
            }
            if (!local)
            {
                foreach (var entry in data.Instruments) Missing.UnionWith(entry.Instrument.Missing());
                foreach (var lane in data.Parameters) Missing.Add(new(MusicDependency.Parameter, lane.Parameter));
            }

            // The one legal discontiguous source is Fixed. On a foreign paste
            // those tracks become Auto and require an explicit stable regroup.
            HashSet<MidoraId> seen = [];
            bool regroup = false;
            MidoraId? previous = _shared;
            if (_shared.HasValue) seen.Add(_shared.Value);
            var fixedIds = data.Roots.Where(r => r.Route.RoutingMode == MidiChannelRootRoutingMode.Fixed)
                .Select(r => r.Id).ToHashSet();
            foreach (var track in data.Tracks)
            {
                token.ThrowIfCancellationRequested();
                var id = track.UsageOrRoot.HasValue ? _shared ?? track.UsageOrRoot : null;
                if (id.HasValue && id != previous && !seen.Add(id.Value))
                {
                    if (!fixedIds.Contains(id.Value))
                        throw new InvalidOperationException("The source has a non-contiguous shared group.");
                    regroup |= !local;
                }
                previous = id;
            }
            if (regroup)
            {
                _grouped = data.Tracks.GroupBy(t => t.UsageOrRoot ?? t.Id).SelectMany(g => g).ToArray();
                static string Labels(IEnumerable<MusicTrackCopy> tracks) =>
                    string.Join(" → ", tracks.Select(t => $"#{t.Offset + 1} {t.Name}"));
                Regrouping = "Fixed channels become Auto in this project. Keep shared members together?\n"
                    + $"Original: {Labels(data.Tracks)}\nProposed: {Labels(_grouped)}";
            }
        }

        internal IPreparedProjectEdit Prepare(MidoraProject project, MidoraId[]? roots)
        {
            var scope = BulkEditPreparationContext.Current!;
            IDisposable? budget = BoundedProjectDirectoryBudget.Reserve(project, scope);
            MidoraProject? draft = null;
            try
            {
                // Borrow untouched owners. Only the destination Segment lists
                // are copied; the existing Segments are never edited or sorted in place.
                draft = BorrowTrackDirectories(project);
                ProjectChangeSet changes = new();
                PreparedTimelineSelection? selection = null;
                if (data.Whole) InstallTracks(draft, changes, roots!, scope);
                else selection = InstallSegments(draft, changes, scope);
                scope.Token.ThrowIfCancellationRequested();
                var result = DetachedProjectRootPreparedEdit.Create(project, draft, true, changes, [], budget,
                    selection: selection);
                draft = null;
                budget = null;
                return result;
            }
            finally { draft?.Dispose(); budget?.Dispose(); }
        }

        private MidoraId MissingParameter(MidoraProject draft, MidoraId id)
        {
            MusicReference key = new(MusicDependency.Parameter, id);
            if (!Missing.Contains(key)) throw new InvalidDataException("Unexpected missing parameter.");
            if (!_reserved.TryGetValue(key, out var value))
                _reserved.Add(key, value = draft.AllocateStableId());
            return value;
        }

        private PreparedTimelineSelection InstallSegments(MidoraProject draft, ProjectChangeSet changes,
            BulkEditPreparationContext scope)
        {
            ValidateSegmentConversionPlacements(draft, _rows, []);
            var missing = data.Parameters.Where(p => p.Contract == null).Select(p => (p.Definition, p.Parameter)).ToHashSet();
            var definitions = data.Tracks.ToDictionary(t => t.Offset, t => t.Definition);
            List<MidoraId> result = new(_rows.Length);
            foreach (var group in _rows.GroupBy(p => p.Target))
            {
                scope.Token.ThrowIfCancellationRequested();
                var id = group.Key.TrackId;
                if (group.Key.Kind == ArrangementTrackKind.LogicalTrack)
                {
                    var old = FindTrack(draft, id);
                    var dest = draft.ResolveEventInstrumentDefinitionId(old)!.Value;
                    var track = new LogicalTrack(draft, id)
                    {
                        Name = old.Name, ColorOverride = old.ColorOverride, LastBoundEventInstrumentName = old.LastBoundEventInstrumentName,
                        EventInstrumentUsageId = old.EventInstrumentUsageId, Segments = [.. old.Segments]
                    };
                    draft.Tracks[draft.Tracks.IndexOf(old)] = track;
                    changes.TrackIds.Add(id);
                    foreach (var placement in group)
                    {
                        scope.Token.ThrowIfCancellationRequested();
                        var row = placement;
                        if (!local && row.Source.Logical is { } logical)
                        {
                            var definition = definitions[logical.TrackOffset]!.Value;
                            var lanes = logical.ParameterLanes.Select(l => l with
                            {
                                ParameterId = missing.Contains((definition, l.ParameterId))
                                    ? MissingParameter(draft, l.ParameterId) : _answers[(l.ParameterId, dest)]
                            }).ToArray();
                            row = row with { Source = row.Source with { Logical = logical with { ParameterLanes = lanes } } };
                        }
                        var created = (Segment)BuildConversionTarget(draft, row, null);
                        track.Segments.Add(created);
                        result.Add(created.Id);
                    }
                    track.Segments.Sort(static (a, b) => a.ProjectStartTick.CompareTo(b.ProjectStartTick));
                }
                else
                {
                    var old = FindPureMidiTrack(draft, id);
                    var track = new PureMidiTrack(draft, id)
                        { Name = old.Name, Color = old.Color, MidiChannelRootId = old.MidiChannelRootId };
                    track.Segments.AddRange(old.Segments);
                    draft.PureMidiTracks[draft.PureMidiTracks.IndexOf(old)] = track;
                    changes.PureMidiTrackIds.Add(id);
                    foreach (var row in group)
                    {
                        scope.Token.ThrowIfCancellationRequested();
                        var created = (MidiSegment)BuildConversionTarget(draft, row, null);
                        track.Segments.Add(created);
                        result.Add(created.Id);
                    }
                    track.Segments.Sort(static (a, b) => a.ProjectStartTick.CompareTo(b.ProjectStartTick));
                }
            }
            return new([], CompactMidoraIdList.Freeze(result));
        }

        private void InstallTracks(MidoraProject draft, ProjectChangeSet changes, MidoraId[] selected,
            BulkEditPreparationContext scope)
        {
            Dictionary<MidoraId, EventInstrument> definitions = [];
            Dictionary<MidoraId, Dictionary<MidoraId, MidoraId>> maps = [];
            Dictionary<MidoraId, MidoraId> usages = [], roots = [];
            if (!local)
            {
                foreach (var entry in data.Instruments)
                {
                    scope.Token.ThrowIfCancellationRequested();
                    var host = CreateMusicDefinition(draft, entry.Instrument.Definition!, null);
                    var map = new Dictionary<MidoraId, MidoraId>();
                    InstallMusicStructure(draft, host, entry.Instrument, new(Kind.EventInstrument, default),
                        new(false, entry.Instrument.Missing()), map, _reserved);
                    definitions.Add(entry.Id, host);
                    maps.Add(entry.Id, map);
                    changes.EventInstrumentIds.Add(host.Id);
                }
            }
            foreach (var entry in data.Roots)
            {
                scope.Token.ThrowIfCancellationRequested();
                var route = entry.Route;
                MidiChannelRoot? root = null;
                if (_shared is { } shared) root = FindMidiChannelRoot(draft, shared);
                else if (local && route.RoutingMode == MidiChannelRootRoutingMode.Fixed)
                {
                    root = draft.MidiChannelRoots.SingleOrDefault(r => r.RoutingMode == MidiChannelRootRoutingMode.Fixed
                        && r.FixedZeroBasedPort == route.FixedZeroBasedPort && r.FixedZeroBasedChannel == route.FixedZeroBasedChannel);
                    if (root != null && root.ChannelMode != route.ChannelMode)
                        throw new InvalidOperationException("The copied Fixed route conflicts with the existing Channel Mode.");
                }
                if (root == null)
                {
                    root = new(draft)
                    {
                        Name = route.Name, ChannelMode = route.ChannelMode,
                        RoutingMode = local ? route.RoutingMode : MidiChannelRootRoutingMode.Auto,
                        FixedZeroBasedPort = local ? route.FixedZeroBasedPort : (byte)0,
                        FixedZeroBasedChannel = local ? route.FixedZeroBasedChannel : (byte)0
                    };
                    draft.MidiChannelRoots.Add(root);
                }
                changes.MidiChannelRootIds.Add(root.Id);
                roots.Add(entry.Id, root.Id);
            }

            List<ArrangementTrackReference> inserted = [];
            foreach (var row in _grouped ?? data.Tracks)
            {
                scope.Token.ThrowIfCancellationRequested();
                if (row.Direct)
                {
                    var track = new PureMidiTrack(draft)
                        { Name = row.Name, Color = row.Color, MidiChannelRootId = roots[row.UsageOrRoot!.Value] };
                    foreach (var s in row.Segments)
                    {
                        scope.Token.ThrowIfCancellationRequested();
                        track.Segments.Add(CreateMidiSegmentFromClipboard(draft, s.Direct!, s.StartOffset));
                    }
                    draft.PureMidiTracks.Add(track);
                    changes.PureMidiTrackIds.Add(track.Id);
                    inserted.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
                }
                else
                {
                    var track = new LogicalTrack(draft)
                        { Name = row.Name, ColorOverride = row.Color, LastBoundEventInstrumentName = row.LastBound };
                    if (row.Definition is { } source)
                    {
                        var usageId = row.UsageOrRoot!.Value;
                        var host = local ? FindEventInstrument(draft, _shared is { } id
                            ? draft.EventInstrumentUsages.Single(u => u.Id == id).EventInstrumentId : source) : definitions[source];
                        if (!usages.TryGetValue(usageId, out var binding))
                        {
                            if (_shared is { } existing) binding = existing;
                            else
                            {
                                var usage = new EventInstrumentUsage(draft) { EventInstrumentId = host.Id };
                                draft.EventInstrumentUsages.Add(usage);
                                binding = usage.Id;
                            }
                            usages.Add(usageId, binding);
                            changes.EventInstrumentUsageIds.Add(binding);
                        }
                        track.EventInstrumentUsageId = binding;
                        track.LastBoundEventInstrumentName = host.Name;
                        foreach (var s in row.Segments)
                        {
                            scope.Token.ThrowIfCancellationRequested();
                            var value = s.Logical!;
                            if (!local)
                            {
                                var map = maps[source];
                                value = value with { ParameterLanes = value.ParameterLanes.Select(p => p with
                                {
                                    ParameterId = map.TryGetValue(p.ParameterId, out var mapped)
                                        ? mapped : MissingParameter(draft, p.ParameterId)
                                }).ToArray() };
                            }
                            track.Segments.Add(CreateSegmentFromClipboard(draft, value, s.StartOffset));
                        }
                    }
                    draft.Tracks.Add(track);
                    changes.TrackIds.Add(track.Id);
                    inserted.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
                }
                selected[inserted.Count - 1] = inserted[^1].TrackId;
            }
            draft.ArrangementTracks.InsertRange(_insertion, inserted);
        }
    }
}
