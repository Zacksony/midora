using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    internal const string PureMidiAudioFragmentFingerprintAbi =
        "MIDORA_PURE_MIDI_AUDIO_FRAGMENT_V8_ADOPTED_BANK";

    private sealed record PureMidiPlan(
        PureMidiRootPlan[] Roots,
        CanonicalOpaqueMidiEvent[] OpaqueEvents,
        bool IsDeferred)
    {
        public static PureMidiPlan Empty { get; } = new([], [], false);
    }

    private sealed record PureMidiRootPlan(
        MidiChannelRoot Root,
        PureMidiTrackPlan[] Tracks,
        PureMidiRootInterval[] Intervals,
        bool ParticipatesInRequest,
        MidoraId RestoreTrackId)
    {
        public bool HasParticipatingSegments => Intervals.Length != 0;
    }

    private sealed record PureMidiTrackPlan(
        PureMidiTrack Track,
        int RootOrder,
        int TrackOrder,
        int ArrangementOrder,
        MidiSegment[] Segments,
        long ExportEndTick);

    private sealed record PureMidiRootInterval(
        long StartTick,
        long EndTick,
        MidoraId StartOwnerTrackId,
        MidoraId StartOwnerSegmentId,
        int StartOwnerOrder,
        MidoraId EndOwnerTrackId,
        MidoraId EndOwnerSegmentId,
        int EndOwnerOrder)
    {
        public MidoraId GroupId => StartOwnerSegmentId;
    }


    private readonly record struct PureMidiChannelModeSystemExclusiveEvent(
        MidoraId RootId,
        MidoraId TrackId,
        MidoraId SegmentId,
        MidoraId ObjectId,
        long Tick,
        MidiChannelModeSystemExclusive Value,
        CanonicalEventRole Role,
        long StableOrder,
        int SmfTrackOrder,
        long SmfEventOrder);

    private static PureMidiPlan BuildPureMidiPlan(
        MidoraProject project,
        CompilationRequest request,
        long startTick,
        long endTick,
        CancellationToken cancellationToken,
        out PureMidiChannelModeSystemExclusiveEvent[] modes)
    {
        if (project.MidiChannelRoots.Count == 0)
        {
            modes = [];
            return PureMidiPlan.Empty;
        }

        PureMidiTrack[] globalTracks = project.PureMidiTracksInArrangementOrder().ToArray();
        // A single participating paged segment makes the whole Pure projection
        // lazy. Freeze its selected siblings (including earlier sources) too:
        // a later edit must not change a published result or its hard boundary.
        bool deferred = globalTracks.Any(track =>
            (request.IncludedTrackIds is null || request.IncludedTrackIds.Contains(track.Id))
            && track.Segments.Any(segment => segment.UsesPagedContent && IsRepresentableMidiSegment(segment)
                && IntersectsRange(segment.ProjectStartTick, segment.ProjectStartTick + segment.LengthTicks,
                    startTick, endTick)));
        MidoraProject? owner = deferred
            ? new(project.TicksPerQuarterNote, project.NextStableId, project.Metadata.CreatedAtUtc)
            : null;
        // TrackOrder orders Pure MIDI events. The SMF member position, however,
        // is the global mixed Arrangement index, including unselected tracks.
        Dictionary<MidoraId, int> globalTrackOrder = globalTracks
            .Select((track, index) => (track.Id, index))
            .ToDictionary(value => value.Id, value => value.index);
        Dictionary<MidoraId, int> arrangementOrder = project.ArrangementTracks
            .Select((track, index) => (track, index))
            .Where(v => v.track.Kind == ArrangementTrackKind.PureMidiTrack)
            .ToDictionary(v => v.track.TrackId, v => v.index);
        var tracksByRoot = globalTracks.ToLookup(t => t.MidiChannelRootId);
        List<PureMidiRootPlan> roots = [];
        List<CanonicalOpaqueMidiEvent> opaque = [];
        int rootOrder = 0;
        request.Progress?.Report(CompilationPhase.MidiRoots, 0, project.MidiChannelRoots.Count);
        foreach (MidiChannelRoot root in project.MidiChannelRootsInOrder())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rootTracks = tracksByRoot[root.Id];
            bool participatesInRequest = request.IncludedTrackIds is null
                || rootTracks.Any(value => request.IncludedTrackIds.Contains(value.Id));
            List<PureMidiTrackPlan> tracks = [];
            foreach (PureMidiTrack selected in rootTracks)
            {
                if (request.IncludedTrackIds is not null
                    && !request.IncludedTrackIds.Contains(selected.Id))
                {
                    continue;
                }
                PureMidiTrack track = owner is null ? selected
                    : ProjectCompilationSnapshot.ClonePureMidiTrack(owner, selected, cancellationToken);
                int childOrder = globalTrackOrder[track.Id];

                MidiSegment[] segments = track.Segments
                    .Where(segment => IsRepresentableMidiSegment(segment)
                        && IntersectsRange(segment.ProjectStartTick, segment.ProjectStartTick + segment.LengthTicks,
                            startTick, endTick))
                    .OrderBy(segment => segment.ProjectStartTick)
                    .ThenBy(segment => segment.Id)
                    .ToArray();
                // Never extend a file track for an entirely future segment.
                long trackEnd = segments
                    .Select(segment => segment.ProjectStartTick + segment.LengthTicks)
                    .DefaultIfEmpty(0)
                    .Max();
                long exportEnd = Math.Max(0, Math.Min(trackEnd, endTick) - startTick);
                PureMidiTrackPlan trackPlan = new(
                    track,
                    rootOrder,
                    childOrder,
                    arrangementOrder[track.Id],
                    segments,
                    exportEnd);
                tracks.Add(trackPlan);
            }

            PureMidiTrackPlan[] rangeTracks = tracks.ToArray();
            PureMidiRootInterval[] intervals = rangeTracks.Any(t => t.Segments.Length != 0)
                ? BuildRootIntervals(rangeTracks, startTick, endTick, cancellationToken)
                : [];
            // Segments here are already clipped by participation and sorted.
            // Save the first selected track actually present at the inclusive
            // cut once; ended siblings contribute state, but cannot carry it.
            MidoraId carrier = default;
            if (intervals.Length > 0 && intervals[0].StartTick < startTick)
                foreach (var track in rangeTracks)
                    if (track.Segments.Length > 0 && track.Segments[0].ProjectStartTick <= startTick)
                    {
                        carrier = track.Track.Id;
                        break;
                    }
            roots.Add(new(owner is null ? root : ProjectCompilationSnapshot.CloneMidiChannelRoot(owner, root),
                rangeTracks, intervals, participatesInRequest, carrier));
            rootOrder++;
            request.Progress?.Report(CompilationPhase.MidiRoots, rootOrder, project.MidiChannelRoots.Count);
        }

        request.Progress?.Report(CompilationPhase.MidiMetadata);

        // Small in-memory Projects freeze opaque events here. Paged Projects keep
        // them in the immutable source pack and project them by SMF Track on demand.
        foreach (PureMidiRootPlan rootPlan in deferred
            ? Enumerable.Empty<PureMidiRootPlan>()
            : roots)
        {
            foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks)
            {
                foreach (MidiSegment segment in trackPlan.Segments)
                {
                    long contentEnd = checked(segment.ContentOffsetTick + segment.LengthTicks);
                    foreach (OpaqueMidiEventValue value in segment.OpaqueEvents.EnumerateValues(cancellationToken)
                        .Where(value => value.Tick >= segment.ContentOffsetTick
                            && value.Tick < contentEnd)
                        .OrderBy(value => value.Tick)
                        .ThenBy(value => value.Order)
                        .ThenBy(value => value.Id))
                    {
                        long absoluteTick = ProjectTick(segment, value.Tick);
                        if (absoluteTick < startTick || absoluteTick >= endTick)
                        {
                            continue;
                        }
                        SourceReference source = new(
                            TrackId: trackPlan.Track.Id,
                            SegmentId: segment.Id,
                            SourceEventId: value.Id,
                            Tick: absoluteTick,
                            Origin: SourceOrigin.OpaqueMidiEvent,
                            MidiChannelRootId: rootPlan.Root.Id,
                            PureMidiTrackId: trackPlan.Track.Id,
                            MidiSegmentId: segment.Id,
                            DirectMidiObjectId: value.Id,
                            ExportTrackId: trackPlan.Track.Id);
                        opaque.Add(new(
                            trackPlan.Track.Id,
                            absoluteTick,
                            value.Kind,
                            value.MetaType,
                            value.Payload.ToArray(),
                            value.Order,
                            source,
                            trackPlan.TrackOrder));
                    }
                }
            }
        }

        modes = BuildChannelModeSystemExclusiveEvents(roots, startTick, endTick, cancellationToken);
        return new(
            roots.ToArray(),
            opaque.OrderBy(value => value.Tick)
                .ThenBy(value => value.ExportTrackId)
                .ThenBy(value => value.StableOrder)
                .ToArray(),
            deferred);
    }

    private static PureMidiChannelModeSystemExclusiveEvent[]
        BuildChannelModeSystemExclusiveEvents(
            IReadOnlyList<PureMidiRootPlan> roots,
            long startTick,
            long endTick,
            CancellationToken cancellationToken)
    {
        List<PureMidiChannelModeSystemExclusiveEvent> result = [];
        foreach (PureMidiRootPlan rootPlan in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!rootPlan.HasParticipatingSegments) continue;
            // Preserve contiguous Root slices for an optional export preflight.
            // Only the final prior mode in the same active interval is restored.
            var active = startTick == 0 ? null : rootPlan.Intervals
                .FirstOrDefault(i => i.StartTick < startTick && startTick < i.EndTick);
            long earliest = active?.StartTick ?? startTick;
            PureMidiChannelModeSystemExclusiveEvent? previous = null;
            foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks)
            {
                foreach (MidiSegment segment in trackPlan.Track.Segments
                    .Where(IsRepresentableMidiSegment))
                {
                    long start = Math.Max(segment.ProjectStartTick, earliest);
                    long end = Math.Min(segment.ProjectStartTick + segment.LengthTicks, endTick);
                    if (start >= end) continue;
                    long contentStart = segment.ContentOffsetTick + (start - segment.ProjectStartTick);
                    long contentEnd = segment.ContentOffsetTick + (end - segment.ProjectStartTick);
                    foreach (OpaqueMidiEventValue opaque in segment.OpaqueEvents.QueryValues(
                        contentStart,
                        contentEnd))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (opaque.Kind != OpaqueMidiEventKind.SystemExclusive
                            || !MidiChannelModeSystemExclusive.TryParseF0Payload(
                                opaque.Payload.Span,
                                out MidiChannelModeSystemExclusive parsed))
                        {
                            continue;
                        }
                        long tick = ProjectTick(segment, opaque.Tick);
                        PureMidiChannelModeSystemExclusiveEvent item = new(
                            rootPlan.Root.Id,
                            trackPlan.Track.Id,
                            segment.Id,
                            opaque.Id,
                            tick,
                            parsed,
                            CanonicalEventRole.DirectMidi,
                            opaque.Order,
                            trackPlan.TrackOrder,
                            opaque.Order);
                        if (tick >= startTick) result.Add(item);
                        else if (previous is not { } prior || CompareChannelModeSystemExclusive(item, prior) > 0)
                            previous = item;
                    }
                }
            }

            if (previous is { } restored)
            {
                result.Add(restored with
                {
                    Tick = startTick,
                    Role = CanonicalEventRole.RangeRestore
                });
            }
        }
        return result.ToArray();
    }

    private static int CompareChannelModeSystemExclusive(
        PureMidiChannelModeSystemExclusiveEvent left,
        PureMidiChannelModeSystemExclusiveEvent right)
    {
        int value = left.Tick.CompareTo(right.Tick);
        if (value != 0) return value;
        value = CanonicalMidiOrdering.CompareRoles(left.Role, right.Role);
        if (value != 0) return value;
        value = left.SmfTrackOrder.CompareTo(right.SmfTrackOrder);
        if (value != 0) return value;
        value = left.SmfEventOrder.CompareTo(right.SmfEventOrder);
        if (value != 0) return value;
        return left.ObjectId.CompareTo(right.ObjectId);
    }

    // Both individual axes are validated, not their sum. Translate the
    // bounded offset before adding the origin, including near Int64.MaxValue.
    private static long ProjectTick(MidiSegment segment, long contentTick) =>
        checked(segment.ProjectStartTick + (contentTick - segment.ContentOffsetTick));

    private static bool IsRepresentableMidiSegment(MidiSegment segment) =>
        segment.ProjectStartTick >= 0
        && segment.LengthTicks > 0
        && segment.ProjectStartTick <= long.MaxValue - segment.LengthTicks
        && segment.ContentOffsetTick >= 0
        && segment.ContentOffsetTick <= long.MaxValue - segment.LengthTicks;

    private static CanonicalMidiChannelModeSystemExclusiveEvent[]
        MaterializePureMidiChannelModeSystemExclusiveEvents(
            PureMidiChannelModeSystemExclusiveEvent[] modes,
            IReadOnlyDictionary<MidoraId, int> unitByRoot)
    {
        // The scratch array belongs to this compilation only. Never pin it in
        // a paged source or publish Root grouping instead of canonical order.
        Array.Sort(modes, CompareChannelModeSystemExclusive);
        CanonicalMidiChannelModeSystemExclusiveEvent[] result = new
            CanonicalMidiChannelModeSystemExclusiveEvent[modes.Length];
        for (int index = 0; index < result.Length; index++)
        {
            PureMidiChannelModeSystemExclusiveEvent value = modes[index];
            int unit = unitByRoot[value.RootId];
            byte port = checked((byte)(unit >> 4));
            byte channel = checked((byte)(unit & 15));
            SourceReference source = new(
                TrackId: value.TrackId,
                SegmentId: value.SegmentId,
                SourceEventId: value.ObjectId,
                Tick: value.Tick,
                Origin: value.Role == CanonicalEventRole.RangeRestore
                    ? SourceOrigin.RangeRestore
                    : SourceOrigin.OpaqueMidiEvent,
                MidiChannelRootId: value.RootId,
                PureMidiTrackId: value.TrackId,
                MidiSegmentId: value.SegmentId,
                DirectMidiObjectId: value.ObjectId,
                ExportTrackId: value.TrackId);
            result[index] = new(
                value.Tick,
                port,
                channel,
                value.Value,
                value.Role,
                value.StableOrder,
                source,
                value.TrackId,
                value.SmfTrackOrder,
                value.SmfEventOrder);
        }
        return result;
    }

    private static PureMidiRootInterval[] BuildRootIntervals(
        IReadOnlyList<PureMidiTrackPlan> tracks,
        long rangeStart,
        long rangeEnd,
        CancellationToken cancellationToken)
    {
        List<(long Start, long End, int TrackOrder, MidoraId TrackId, MidoraId SegmentId)> ranges = [];
        foreach (PureMidiTrackPlan track in tracks)
        {
            // Merge all segments of the selected tracks, including history.
            foreach (MidiSegment segment in track.Track.Segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsRepresentableMidiSegment(segment)) continue;
                ranges.Add((
                    segment.ProjectStartTick,
                    checked(segment.ProjectStartTick + segment.LengthTicks),
                    track.TrackOrder,
                    track.Track.Id,
                    segment.Id));
            }
        }
        if (ranges.Count == 0)
        {
            return [];
        }

        ranges.Sort(static (left, right) =>
        {
            int value = left.Start.CompareTo(right.Start);
            if (value != 0) return value;
            value = left.TrackOrder.CompareTo(right.TrackOrder);
            return value != 0 ? value : left.SegmentId.CompareTo(right.SegmentId);
        });
        List<PureMidiRootInterval> result = [];
        int index = 0;
        while (index < ranges.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Ranges are already ordered by (start, track order, segment id).
            // Keep the true extent for history and a separate frozen owner
            // for cleanup, chosen just before the (possibly clipped) end.
            var first = ranges[index++];
            if (first.Start >= rangeEnd) break;
            var last = first;
            long end = first.End;
            while (index < ranges.Count && ranges[index].Start <= end)
            {
                var current = ranges[index++];
                end = Math.Max(end, current.End);
                if (current.Start >= rangeEnd) continue;
                long candidateEnd = Math.Min(current.End, rangeEnd);
                long lastEnd = Math.Min(last.End, rangeEnd);
                if (candidateEnd > lastEnd || candidateEnd == lastEnd &&
                    (current.TrackOrder < last.TrackOrder ||
                     current.TrackOrder == last.TrackOrder && current.SegmentId.CompareTo(last.SegmentId) < 0))
                    last = current;
            }
            if (!IntersectsRange(first.Start, end, rangeStart, rangeEnd)) continue;
            result.Add(new(first.Start, end,
                first.TrackId, first.SegmentId, first.TrackOrder,
                last.TrackId, last.SegmentId, last.TrackOrder));
        }
        return result.ToArray();
    }


    private static CanonicalSmfTrackDescriptor[] FreezeSmfTrackDescriptors(
        PureMidiPlan plan,
        IReadOnlyDictionary<MidoraId, int> unitByRoot)
    {
        var result = new CanonicalSmfTrackDescriptor[plan.Roots.Sum(r => r.Tracks.Length)];
        int index = 0;
        foreach (var group in plan.Roots)
        {
            if (group.Tracks.Length == 0) continue;
            var root = group.Root;
            bool routed = unitByRoot.TryGetValue(root.Id, out int unit);
            if (routed != (root.RoutingMode == MidiChannelRootRoutingMode.Fixed || group.HasParticipatingSegments))
                throw new InvalidOperationException("Inconsistent MIDI Channel Root allocation in the SMF projection.");
            CanonicalSmfUnit? address = routed
                ? new(checked((byte)(unit >> 4)), checked((byte)(unit & 15))) : null;
            foreach (var track in group.Tracks)
            {
                result[index++] = new(track.Track.Id, CanonicalSmfTrackKind.PureMidiTrack, track.Track.Name,
                    address, track.ExportEndTick, root.Id, track.Track.Id, root.ChannelMode, root.Name,
                    track.RootOrder, track.ArrangementOrder, root.RoutingMode);
            }
        }
        return result;
    }


    private static MidiMessage ToMidiMessage(DirectMidiChannelEvent value, byte channel) =>
        value.Kind switch
        {
            DirectMidiChannelEventKind.NoteOff => MidiMessage.NoteOff(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.NoteOn => MidiMessage.NoteOn(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.PolyphonicKeyPressure => MidiMessage.PolyphonicKeyPressure(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.ControlChange => MidiMessage.ControlChange(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.ProgramChange => MidiMessage.ProgramChange(
                channel, checked((byte)value.Data1)),
            DirectMidiChannelEventKind.ChannelPressure => MidiMessage.ChannelPressure(
                channel, checked((byte)value.Data1)),
            DirectMidiChannelEventKind.PitchBend => MidiMessage.PitchWheelChange(
                channel, checked((ushort)((value.Data2 << 7) | value.Data1))),
            _ => throw new InvalidDataException($"Unsupported direct MIDI event kind {value.Kind}.")
        };

    private static MidiMessage ToMidiMessage(DirectMidiChannelEventValue value, byte channel) =>
        value.Kind switch
        {
            DirectMidiChannelEventKind.NoteOff => MidiMessage.NoteOff(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.NoteOn => MidiMessage.NoteOn(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.PolyphonicKeyPressure => MidiMessage.PolyphonicKeyPressure(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.ControlChange => MidiMessage.ControlChange(
                channel, checked((byte)value.Data1), checked((byte)value.Data2)),
            DirectMidiChannelEventKind.ProgramChange => MidiMessage.ProgramChange(
                channel, checked((byte)value.Data1)),
            DirectMidiChannelEventKind.ChannelPressure => MidiMessage.ChannelPressure(
                channel, checked((byte)value.Data1)),
            DirectMidiChannelEventKind.PitchBend => MidiMessage.PitchWheelChange(
                channel, checked((ushort)((value.Data2 << 7) | value.Data1))),
            _ => throw new InvalidDataException($"Unsupported direct MIDI event kind {value.Kind}.")
        };

    private static long EncodeDirectMidiStableOrder(MidiMessage message, MidoraId stableId)
    {
        if (stableId == default)
        {
            throw new ArgumentOutOfRangeException(nameof(stableId));
        }

        // SmfEventOrder already carries the complete, non-negative Int64 explicit
        // order. StableOrder therefore only has to preserve the endpoint class and
        // the stable-object tie break. Mapping NoteOff endpoints to the negative
        // half and all other events to the positive half is injective for every
        // valid MidoraId and cannot overflow, unlike `(explicitOrder << 1)`.
        return CanonicalMidiOrdering.DirectEndpointOrder(message) == 0
            ? checked(long.MinValue + stableId.Value)
            : stableId.Value;
    }

    private static SourceReference DirectSource(
        MidoraId rootId,
        MidoraId trackId,
        MidoraId segmentId,
        MidoraId objectId,
        long tick,
        SourceOrigin origin) => new(
            TrackId: trackId,
            SegmentId: segmentId,
            SourceEventId: objectId,
            Tick: tick,
            Origin: origin,
            MidiChannelRootId: rootId,
            PureMidiTrackId: trackId,
            MidiSegmentId: segmentId,
            DirectMidiObjectId: objectId,
            ExportTrackId: trackId);

    private static SourceReference RootLifecycleSource(
        MidoraId rootId,
        MidoraId trackId,
        MidoraId segmentId,
        long tick,
        MidoraId exportTrackId) => new(
            TrackId: trackId,
            SegmentId: segmentId,
            Tick: tick,
            Origin: SourceOrigin.MidiChannelRootLifecycle,
            MidiChannelRootId: rootId,
            PureMidiTrackId: trackId,
            MidiSegmentId: segmentId,
            ExportTrackId: exportTrackId);

    private static void AppendPureRootDefaults(
        List<CanonicalMidiEvent> output,
        long tick,
        byte port,
        byte channel,
        IEnumerable<long> targets,
        MidiInitialState defaults,
        SourceReference source,
        MidoraId exportTrackId,
        int smfTrackOrder,
        ref long order,
        CanonicalEventRole role = CanonicalEventRole.Reset)
    {
        foreach (long target in targets.Order())
        {
            int before = output.Count;
            AppendCanonicalReset(output, tick, port, channel, target, defaults, ref order);
            for (int index = before; index < output.Count; index++)
            {
                CanonicalMidiEvent generated = output[index];
                output[index] = generated with
                {
                    Role = role,
                    Source = source,
                    ExportTrackId = exportTrackId,
                    SmfTrackOrder = smfTrackOrder,
                    SmfEventOrder = role == CanonicalEventRole.RootBoundaryCleanup
                        ? long.MaxValue
                        : long.MinValue
                };
            }
        }
    }
}
