using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application;

public static partial class ProjectObjectClipboard
{
    internal static FrozenObjects FreezeArrangement(ProjectDocumentSession document, long revision,
        MusicEndpoint source, IReadOnlySet<MidoraId> ids, BulkEditPreparationContext context)
    {
        using var capture = ClipboardCaptureScope.Enter();
        var project = document.Project;
        bool whole = MusicArrangement.Header(source.Family);
        var type = source.Family switch
        {
            Kind.Segments => MusicType.Segments,
            Kind.MidiSegments => MusicType.MidiSegments,
            Kind.ArrangementSegments => MusicType.ArrangementSegments,
            Kind.LogicalTrack => MusicType.LogicalTrack,
            Kind.PureMidiTrack => MusicType.PureMidiTrack,
            Kind.MixedTracks => MusicType.MixedTracks,
            _ => throw new NotSupportedException()
        };
        ClipboardCaptureScope.ReserveMetadata(ids.Count, 2048);
        ClipboardCaptureScope.ReserveMetadata(project.ArrangementTracks.Count, 192);
        var logical = project.Tracks.ToDictionary(t => t.Id);
        var direct = project.PureMidiTracks.ToDictionary(t => t.Id);
        var primary = source.Owner == default && ids.Count == 1 ? ids.Single() : source.Owner;
        if (!ids.Contains(primary)) throw new InvalidOperationException("Select a primary Arrangement object.");
        List<(int Index, ArrangementTrackReference Track)> selected = [];
        int found = 0, primaryIndex = -1;
        long anchor = whole ? 0 : long.MaxValue;
        for (int index = 0; index < project.ArrangementTracks.Count; ++index)
        {
            context.Token.ThrowIfCancellationRequested();
            var row = project.ArrangementTracks[index];
            int before = found;
            if (whole) Include(row.TrackId, 0);
            else if (row.Kind == ArrangementTrackKind.LogicalTrack)
            {
                foreach (var segment in logical[row.TrackId].Segments) Include(segment.Id, segment.ProjectStartTick);
            }
            else
            {
                foreach (var segment in direct[row.TrackId].Segments) Include(segment.Id, segment.ProjectStartTick);
            }
            if (before != found) selected.Add((index, row));
            void Include(MidoraId id, long start)
            {
                context.Token.ThrowIfCancellationRequested();
                if (!ids.Contains(id)) return;
                if (id == primary) primaryIndex = index;
                anchor = Math.Min(anchor, start);
                ++found;
            }
        }
        if (found != ids.Count || primaryIndex < 0)
            throw new InvalidOperationException("The Arrangement selection is incomplete.");
        if (source.StripTrack != default && (whole || selected.Count != 1 || selected[0].Track.TrackId != source.StripTrack))
            throw new InvalidOperationException(MusicArrangement.StripOnly);

        List<MusicTrackCopy> tracks = [];
        // Directory order is first use in the Arrangement, never hash iteration
        // or the order in which the caller happened to select the objects.
        List<MusicInstrumentCopy> instruments = [];
        List<MusicRootCopy> roots = [];
        List<MusicLaneCopy> parameters = [];
        HashSet<MidoraId> instrumentIds = [], rootIds = [];
        HashSet<(MidoraId, MidoraId)> parameterIds = [];
        foreach (var (index, row) in selected)
        {
            int offset = whole ? tracks.Count : index - primaryIndex;
            if (row.Kind == ArrangementTrackKind.PureMidiTrack)
            {
                var track = direct[row.TrackId];
                if (whole)
                {
                    ClipboardCaptureScope.ReserveMetadata(track.Segments.Count, 2048);
                    var id = track.MidiChannelRootId;
                    if (rootIds.Add(id))
                        roots.Add(new(id, SnapshotMidiRoute(project.MidiChannelRoots.Single(r => r.Id == id))));
                }
                var segments = track.Segments.Where(s => whole || ids.Contains(s.Id)).OrderBy(s => s.ProjectStartTick)
                    .Select(s => new ArrangementSegmentClipboardSnapshot(s.Id, null,
                        SnapshotMidiSegment(s, offset, checked(s.ProjectStartTick - anchor), shared: true))).ToArray();
                tracks.Add(whole ? new(track.Id, offset, true, segments, track.Name, track.Color,
                    UsageOrRoot: track.MidiChannelRootId) : new(track.Id, offset, true, segments));
                continue;
            }

            var owner = logical[row.TrackId];
            var usage = project.FindEventInstrumentUsage(owner);
            var instrument = usage is null ? null : project.EventInstruments.Single(i => i.Id == usage.EventInstrumentId);
            if (owner.EventInstrumentUsageId != usage?.Id || instrument == null && owner.Segments.Count != 0)
                throw new InvalidOperationException("A Logical Track with content requires a valid instrument binding.");
            if (whole)
            {
                ClipboardCaptureScope.ReserveMetadata(owner.Segments.Count, 2048);
                if (instrument != null && instrumentIds.Add(instrument.Id))
                    instruments.Add(new(instrument.Id, SnapshotMusicStructure(instrument,
                        MusicType.EventInstrument, instrument.Id, source, ids, project, out _, out _, out _)));
            }
            var values = owner.Segments.Where(s => whole || ids.Contains(s.Id)).OrderBy(s => s.ProjectStartTick)
                .Select(s => new ArrangementSegmentClipboardSnapshot(s.Id,
                    SnapshotSegment(s, offset, checked(s.ProjectStartTick - anchor), shared: true), null)).ToArray();
            foreach (var lane in values.SelectMany(v => v.Logical!.ParameterLanes))
            {
                context.Token.ThrowIfCancellationRequested();
                var key = (instrument!.Id, lane.ParameterId);
                if (!parameterIds.Add(key)) continue;
                var p = instrument.LogicalParameters.SingleOrDefault(p => p.Id == lane.ParameterId);
                if (whole && p != null) continue; // already owned by the full instrument
                ClipboardCaptureScope.ReserveMetadata(1);
                parameters.Add(new(instrument.Id, lane.ParameterId, p == null ? null : SnapshotLogicalParameter(p)));
            }
            tracks.Add(whole ? new(owner.Id, offset, false, values, owner.Name, owner.ColorOverride,
                owner.LastBoundEventInstrumentName, usage?.Id, instrument?.Id)
                : new(owner.Id, offset, false, values, Definition: instrument?.Id));
        }
        if (parameters.Count != 0)
            type = type switch
            {
                MusicType.Segments => MusicType.SegmentsWithLanes,
                MusicType.ArrangementSegments => MusicType.ArrangementSegmentsWithLanes,
                _ => type
            };
        var bundle = new MusicArrangement(type, primary, anchor, [.. tracks], [.. instruments],
            [.. roots], [.. parameters]);
        return MusicStructureCodec.EncodeArrangement(bundle, document.MusicSessionId, revision, project.TicksPerQuarterNote, context);
    }
}
