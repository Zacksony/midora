using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private sealed partial class PureMidiPagedCanonicalSource
    {
        private static bool IsNoteOff(MidiMessage message) =>
            message.MessageType == MidiMessageType.NoteOff
            || message.MessageType == MidiMessageType.NoteOn && message.Byte2 == 0;

        private void AppendRootRangeState(
            PureMidiRootPlan rootPlan, byte port, byte channel, long startTick,
            bool includeStateAtStart, IReadOnlySet<MidoraId>? demandedMonitoringSourceIds,
            ICollection<CanonicalMidiEvent> output, CancellationToken cancellationToken,
            ICollection<CompilerDiagnostic>? diagnostics = null, RootChannelState? prepared = null)
        {
            // A compiled range's own restore is canonical content, not an optional
            // query decoration (SMF and sequential page readers need it as well).
            if ((!includeStateAtStart && startTick != _compiledStartTick) || startTick <= 0) return;
            var intervals = rootPlan.Intervals;
            int lo = 0, hi = intervals.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (intervals[mid].EndTick <= startTick) lo = mid + 1;
                else hi = mid;
            }
            if (lo == intervals.Length || intervals[lo].StartTick >= startTick) return;
            var interval = intervals[lo];
            List<CanonicalMidiEvent> initial = [];
            AppendNaturalStart(rootPlan, interval, port, channel, initial);
            var state = prepared ?? _analysis[(rootPlan.Root.Id, interval.GroupId)]
                .Read(interval, startTick, demandedMonitoringSourceIds, cancellationToken);
            if (diagnostics is not null) state.ReportUnknown(rootPlan.Root.Id, diagnostics, cancellationToken);
            MidoraId carrier = startTick == _compiledStartTick
                ? rootPlan.RestoreTrackId : RestoreCarrier(rootPlan, startTick);
            long restoreOrder = long.MinValue;
            foreach (var previous in state.Restore(rootPlan.Root.Id, port, channel, initial, cancellationToken))
            {
                output.Add(previous with
                {
                    Tick = startTick, Role = CanonicalEventRole.RangeRestore, StableOrder = restoreOrder++,
                    Source = previous.Source with { Origin = SourceOrigin.RangeRestore, ExportTrackId = carrier },
                    ExportTrackId = carrier, SmfTrackOrder = int.MinValue + 1, SmfEventOrder = restoreOrder
                });
            }
        }

        // The selected siblings are frozen in Arrangement order. Each track's
        // intersecting segments are sorted and disjoint; a segment ending at
        // the cut is history, not a carrier (even if it wrote every value).
        private static MidoraId RestoreCarrier(PureMidiRootPlan root, long tick)
        {
            foreach (var track in root.Tracks)
            {
                var segments = track.Segments;
                int first = 0, last = segments.Length;
                while (first < last)
                {
                    int mid = first + ((last - first) >> 1);
                    if (segments[mid].ProjectStartTick <= tick) first = mid + 1;
                    else last = mid;
                }
                if (first > 0 && tick - segments[first - 1].ProjectStartTick < segments[first - 1].LengthTicks)
                    return track.Track.Id;
            }
            throw new InvalidOperationException("An active MIDI Root has no participating segment at the range start.");
        }

        private void AppendNaturalStart(PureMidiRootPlan root, PureMidiRootInterval interval,
            byte port, byte channel, ICollection<CanonicalMidiEvent> output)
        {
            SourceReference source = RootLifecycleSource(root.Root.Id, interval.StartOwnerTrackId,
                interval.StartOwnerSegmentId, interval.StartTick, interval.StartOwnerTrackId);
            int trackOrder = interval.StartOwnerOrder;
            // Order is local to this tick. Leave room for the entire reset
            // group below the logical cleanup band, even near Int64.MaxValue.
            long order = long.MinValue / 4 + Math.Min(interval.StartTick, long.MaxValue / 4);
            output.Add(new(interval.StartTick, port, channel, MidiMessage.ControlChange(channel, 121, 0),
                CanonicalEventRole.Reset, order++, ControlTargetKey(121), order, source,
                interval.StartOwnerTrackId, trackOrder, order - 1));
            AppendDefaults(output, interval.StartTick, port, channel,
                _analysis[(root.Root.Id, interval.GroupId)].ResetTargets, source,
                interval.StartOwnerTrackId, trackOrder, ref order, CanonicalEventRole.Reset);
        }

        private void AppendDefaults(ICollection<CanonicalMidiEvent> output, long tick, byte port, byte channel,
            IEnumerable<long> targets, SourceReference source, MidoraId trackId, int trackOrder,
            ref long order, CanonicalEventRole role)
        {
            List<CanonicalMidiEvent> values = [];
            AppendPureRootDefaults(values, tick, port, channel, targets, _resetDefaults,
                source, trackId, trackOrder, ref order, role);
            foreach (CanonicalMidiEvent value in values) output.Add(value with { SmfEventOrder = value.StableOrder });
        }

        private void AppendLifecycleRange(PureMidiRootPlan root, byte port, byte channel,
            long startTick, long endTick,
            ICollection<CanonicalMidiEvent> output, CancellationToken cancellationToken,
            bool emitTerminalNotes = true, MidoraId requiredExportTrackId = default,
            bool includeCompiledEnd = true, Action<int>? onIntervalStarted = null)
        {
            // Connected intervals are sorted and disjoint. Equality belongs
            // here: a reset at startTick must not disappear at a slice seam.
            var intervals = root.Intervals;
            int first = 0, last = intervals.Length;
            while (first < last)
            {
                int mid = first + ((last - first) >> 1);
                if (intervals[mid].EndTick < startTick) first = mid + 1;
                else last = mid;
            }
            for (int i = first; i < intervals.Length && intervals[i].StartTick < endTick; i++)
            {
                var interval = intervals[i];
                cancellationToken.ThrowIfCancellationRequested();
                if (interval.StartTick >= startTick
                    && (requiredExportTrackId == default || interval.StartOwnerTrackId == requiredExportTrackId))
                    AppendNaturalStart(root, interval, port, channel, output);
                onIntervalStarted?.Invoke(i);
                bool terminal = includeCompiledEnd && endTick == _compiledEndTick && interval.EndTick >= endTick;
                if (!terminal && interval.EndTick >= endTick) continue;
                long tick = terminal ? endTick : interval.EndTick;
                MidoraId ownerId = interval.EndOwnerTrackId;
                MidoraId segmentId = interval.EndOwnerSegmentId;
                int ownerOrder = interval.EndOwnerOrder;
                if (requiredExportTrackId != default && ownerId != requiredExportTrackId) continue;
                if (terminal && emitTerminalNotes && _terminalNotes.TryGetValue(root.Root.Id, out var remaining))
                    AppendRemainingNoteOffs(root.Root, EnumerateAnalysisSegments(root).Where(value =>
                        value.Segment.ProjectStartTick < tick && value.Segment.ProjectStartTick + value.Segment.LengthTicks > interval.StartTick),
                        remaining.Counts, tick, port, channel, output, cancellationToken, rawOnly: false,
                        boundaryExportTrackId: ownerId, earliestCandidateTick: remaining.EarliestCandidateTick);
                SourceReference source = RootLifecycleSource(root.Root.Id, ownerId, segmentId, tick, ownerId);
                // Notes are already closed. All Sound Off belongs to the Root
                // boundary even for empty segments or after an explicit CC120.
                long order = long.MaxValue / 2;
                output.Add(new(tick, port, channel, MidiMessage.ControlChange(channel, AllSoundOffController, 0),
                    CanonicalEventRole.RootBoundaryCleanup, order++, ControlTargetKey(AllSoundOffController),
                    order, source, ownerId, ownerOrder, order - 1));
                AppendDefaults(output, tick, port, channel, _analysis[(root.Root.Id, interval.GroupId)].ResetTargets,
                    source, ownerId, ownerOrder, ref order, CanonicalEventRole.RootBoundaryCleanup);
            }
        }

        private void BuildTerminalNoteCounts(PureMidiEndpointPrefixCache prefixCache, CancellationToken ct)
        {
            foreach (PureMidiRootPlan root in _plan.Roots)
            {
                if (!_unitByRoot.ContainsKey(root.Root.Id)) continue;
                PureMidiRootInterval? interval = root.Intervals.SingleOrDefault(value =>
                    value.StartTick < _compiledEndTick && value.EndTick >= _compiledEndTick);
                if (interval is null) continue;
                long[] counts = new long[128];
                // Every owned Note has a closing endpoint by the natural Root end.
                if (interval.EndTick == _compiledEndTick)
                {
                    _terminalNotes.Add(root.Root.Id, new(counts, interval.StartTick));
                    continue;
                }
                var segments = EnumerateAnalysisSegments(root).Where(value => value.Segment.ProjectStartTick < _compiledEndTick
                    && value.Segment.ProjectStartTick + value.Segment.LengthTicks > interval.StartTick).ToArray();
                bool hasRawPrefix = segments.Any(value => _channelAnalysis[value.Segment.Id].HasRawNotes
                    && _channelAnalysis[value.Segment.Id].FirstRawNoteTick <= ContentBoundary(value.Segment, _compiledEndTick));
                long earliest = interval.StartTick;
                if (hasRawPrefix && !TryCountIndependentRawPrefix(root.Root, segments, interval.StartTick,
                    _compiledEndTick, counts, ct))
                {
                    // Raw endpoints may underflow FIFO. Count the actual ordered stream,
                    // with bounded external sorting, never a queue of source objects.
                    PureMidiRootPlan prefixRoot = root with { Tracks = root.Tracks.Select(track =>
                        track with { Segments = track.Track.Segments.Where(IsRepresentableMidiSegment).ToArray() }).ToArray() };
                    string key = CreateAudioFragmentFingerprint(prefixRoot, interval);
                    counts = prefixCache.GetCounts(key, interval.StartTick, _compiledEndTick, ReadPrefix, ct);
                    IEnumerable<CanonicalMidiRenderEventPage> ReadPrefix(long from)
                    {
                        using BoundedCanonicalMidiRenderEventSorter sorter = new();
                        ActionSink notes = new(value => { if (value.Message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff) sorter.Add(value); });
                        foreach (var (track, segment) in segments)
                            AppendSegmentRange(root.Root, track, segment, 0, 0, from,
                                _compiledEndTick, notes, ct);
                        foreach (CanonicalMidiRenderEventPage page in sorter.ReadPages(ct)) yield return page;
                    }
                }
                else
                {
                    // With paired notes alone the last N onsets of each key
                    // cannot predate the earliest of its N crossing notes.
                    // They need not be those notes (FIFO). An unpaired onset
                    // can be older, so keep the full prefix for raw streams.
                    if (!hasRawPrefix) earliest = _compiledEndTick;
                    foreach (var (_, segment) in segments)
                    foreach (var note in ActivePairedNotes(segment, _compiledEndTick, inclusive: false, ct))
                    {
                        counts[note.Key]++;
                        if (!hasRawPrefix) earliest = Math.Min(earliest, ProjectTick(segment, note.StartTick));
                    }
                }
                _terminalNotes.Add(root.Root.Id, new(counts, earliest));
            }
        }

        private bool TryCountIndependentRawPrefix(MidiChannelRoot root,
            (PureMidiTrackPlan TrackPlan, MidiSegment Segment)[] segments,
            long start, long end, long[] counts, CancellationToken ct)
        {
            using BoundedCanonicalMidiRenderEventSorter sorter = new();
            ActionSink raw = new(value =>
            {
                if (value.Message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff) sorter.Add(value);
            });
            foreach (var (track, segment) in segments)
                AppendSegmentRange(root, track, segment, 0, 0, start, end, raw, ct, includePairedNotes: false);
            foreach (CanonicalMidiEventPage page in sorter.ReadCanonicalPages(ct))
                foreach (CanonicalMidiEvent value in page.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    byte key = value.Message.Byte1;
                    if (value.Message.MessageType == MidiMessageType.NoteOn && value.Message.Byte2 != 0) counts[key]++;
                    else if (counts[key] != 0) counts[key]--;
                    else if (HasPairedNoteBefore(value, segments, end, ct)) return false;
                }
            // Paired endpoints have a nonnegative prefix balance. Raw balance
            // can be counted independently iff every raw-only underflow also
            // occurs while that paired balance is zero. Otherwise use the exact
            // bounded merged-prefix index; never approximate the FIFO count.
            return true;
        }

        private static bool HasPairedNoteBefore(CanonicalMidiEvent raw,
            (PureMidiTrackPlan TrackPlan, MidiSegment Segment)[] segments, long consumerEnd, CancellationToken ct)
        {
            foreach (var (track, segment) in segments)
            {
                foreach (DirectMidiNoteValue note in ActivePairedNotes(segment, raw.Tick, inclusive: true, ct))
                {
                    if (note.Key != raw.Message.Byte1) continue;
                    long noteEnd = Math.Min(segment.ProjectStartTick + segment.LengthTicks,
                        SaturatingAdd(ProjectTick(segment, note.StartTick), note.LengthTicks));
                    if (noteEnd > raw.Tick || CompareEndpoint(note, track, on: false) > 0) return true;
                }
                if (raw.Tick >= consumerEnd || raw.Tick < segment.ProjectStartTick
                    || raw.Tick >= segment.ProjectStartTick + segment.LengthTicks) continue;
                long tick = ContentBoundary(segment, raw.Tick);
                foreach (DirectMidiNoteValue note in segment.Notes.QueryStartValues(tick, tick + 1))
                {
                    ct.ThrowIfCancellationRequested();
                    if (note.Key == raw.Message.Byte1 && CompareEndpoint(note, track, on: true) < 0) return true;
                }
            }
            return false;

            int CompareEndpoint(DirectMidiNoteValue note, PureMidiTrackPlan track, bool on)
            {
                MidiMessage message = on ? MidiMessage.NoteOn(0, (byte)note.Key, (byte)note.NoteOnVelocity)
                    : MidiMessage.NoteOff(0, (byte)note.Key, (byte)note.NoteOffVelocity);
                long stable = EncodeDirectMidiStableOrder(message, note.Id);
                CanonicalMidiEvent endpoint = new(raw.Tick, 0, 0, message, CanonicalEventRole.DirectMidi,
                    stable, long.MinValue, stable, default, track.Track.Id, track.TrackOrder, on ? note.NoteOnOrder : note.NoteOffOrder);
                return CanonicalComparer.Instance.Compare(endpoint, raw);
            }
        }

        private static long CountStarts(MidiSegment segment, long start, long end, CancellationToken ct)
        {
            long left = ContentBoundary(segment, start);
            long right = ContentBoundary(segment, end);
            return right <= left ? 0 : segment.Notes.CreateQuerySnapshot().CountStarts(left, right, ct);
        }

        private static long ContentBoundary(MidiSegment segment, long tick) => tick <= segment.ProjectStartTick
            ? segment.ContentOffsetTick : tick >= segment.ProjectStartTick + segment.LengthTicks
                ? segment.ContentOffsetTick + segment.LengthTicks
                : segment.ContentOffsetTick + (tick - segment.ProjectStartTick);

        private static IEnumerable<DirectMidiNoteValue> ActivePairedNotes(MidiSegment segment, long tick,
            bool inclusive, CancellationToken ct)
        {
            long end = segment.ProjectStartTick + segment.LengthTicks;
            if (tick <= segment.ProjectStartTick || tick > end || !inclusive && tick == end) yield break;
            long local = segment.ContentOffsetTick + (tick - segment.ProjectStartTick);
            foreach (DirectMidiNoteValue value in segment.Notes.QueryActiveValues(local))
            {
                ct.ThrowIfCancellationRequested();
                if (value.StartTick >= segment.ContentOffsetTick && value.StartTick < local) yield return value;
            }
            if (inclusive)
                foreach (DirectMidiNoteValue value in local < long.MaxValue
                    ? segment.Notes.QueryEndValues(local, local + 1)
                    : segment.Notes.QueryActiveValues(local - 1).Concat(segment.Notes.QueryStartValues(local - 1, local)))
                {
                    ct.ThrowIfCancellationRequested();
                    if (value.StartTick >= segment.ContentOffsetTick && value.StartTick < local
                        && SaturatingAdd(value.StartTick, value.LengthTicks) == local) yield return value;
                }
        }

        private void AppendRemainingNoteOffs(MidiChannelRoot root,
            IEnumerable<(PureMidiTrackPlan TrackPlan, MidiSegment Segment)> input,
            long[] counts, long end, byte port, byte channel, ICollection<CanonicalMidiEvent> output,
            CancellationToken ct, bool rawOnly, MidoraId boundaryExportTrackId = default,
            long earliestCandidateTick = 0)
        {
            if (!counts.Any(value => value != 0)) return;
            var segments = input.ToArray(); // Track/Segment descriptors only, never notes.
            long[] remaining = (long[])counts.Clone();
            long[] prefix = new long[128];
            for (int key = 1; key < 128; key++) prefix[key] = prefix[key - 1] + counts[key - 1];
            long right = end;
            long width = 1024;
            long minimum = Math.Max(earliestCandidateTick, segments.Min(value => value.Segment.ProjectStartTick));
            while (right > minimum && remaining.Any(value => value != 0))
            {
                ct.ThrowIfCancellationRequested();
                long left = Math.Max(minimum, right - width);
                using BoundedCanonicalMidiRenderEventSorter sorter = new(131_072, 64, descending: true);
                foreach (var (track, segment) in segments)
                    foreach (CanonicalMidiEvent value in QueryNoteOns(root, track, segment, left, right, rawOnly, ct))
                        if (remaining[value.Message.Byte1] != 0) sorter.Add(value);
                foreach (CanonicalMidiEventPage page in sorter.ReadCanonicalPages(ct))
                    foreach (CanonicalMidiEvent value in page.Items)
                    {
                        byte key = value.Message.Byte1;
                        if (remaining[key] == 0) continue;
                        long rank = --remaining[key];
                        long order = (rawOnly ? long.MaxValue / 8 : long.MaxValue / 2) + prefix[key] + rank;
                        // FIFO source identity and SMF ownership are different:
                        // the surviving On can belong to a Track whose own EOT
                        // already passed. SRS 23.7.5 assigns final Root output to
                        // a Track participating at this boundary, without losing
                        // the original Note's identity/monitoring source.
                        MidoraId exportTrackId = boundaryExportTrackId != default ? boundaryExportTrackId : value.ExportTrackId;
                        SourceReference source = value.Source with { Tick = end, Origin = SourceOrigin.CompilerBoundaryCleanup,
                            ExportTrackId = exportTrackId };
                        output.Add(new(end, port, channel, MidiMessage.NoteOff(channel, key, 0),
                            rawOnly ? CanonicalEventRole.DirectMidi : CanonicalEventRole.NoteOff,
                            order, long.MinValue, rawOnly ? order : long.MinValue, source,
                            exportTrackId, rawOnly ? value.SmfTrackOrder : int.MaxValue, order));
                    }
                right = left;
                width = width <= long.MaxValue / 2 ? width * 2 : long.MaxValue;
            }
            if (remaining.Any(value => value != 0)) throw new InvalidOperationException("Pure MIDI FIFO boundary source accounting is inconsistent.");
        }

        private static IEnumerable<CanonicalMidiEvent> QueryNoteOns(MidiChannelRoot root, PureMidiTrackPlan track,
            MidiSegment segment, long start, long end, bool rawOnly, CancellationToken ct)
        {
            long left = ContentBoundary(segment, start);
            long right = ContentBoundary(segment, end);
            if (right <= left) yield break;
            if (!rawOnly) foreach (DirectMidiNoteValue note in segment.Notes.QueryStartValues(left, right))
            {
                ct.ThrowIfCancellationRequested();
                long tick = ProjectTick(segment, note.StartTick);
                long order = EncodeDirectMidiStableOrder(MidiMessage.NoteOn(0, (byte)note.Key, (byte)note.NoteOnVelocity), note.Id);
                yield return new(tick, 0, 0, MidiMessage.NoteOn(0, (byte)note.Key, (byte)note.NoteOnVelocity),
                    CanonicalEventRole.DirectMidi, order, long.MinValue, order,
                    DirectSource(root.Id, track.Track.Id, segment.Id, note.Id, tick, SourceOrigin.DirectMidiNote),
                    track.Track.Id, track.TrackOrder, note.NoteOnOrder);
            }
            foreach (DirectMidiChannelEventValue value in segment.ChannelEvents.QueryOrderedValues(left, right))
            {
                ct.ThrowIfCancellationRequested();
                if (value.Kind != DirectMidiChannelEventKind.NoteOn || value.Data2 == 0) continue;
                long tick = ProjectTick(segment, value.Tick);
                long order = EncodeDirectMidiStableOrder(ToMidiMessage(value, 0), value.Id);
                yield return new(tick, 0, 0, ToMidiMessage(value, 0), CanonicalEventRole.DirectMidi,
                    order, long.MinValue, order, DirectSource(root.Id, track.Track.Id, segment.Id,
                        value.Id, tick, SourceOrigin.DirectMidiChannelEvent), track.Track.Id, track.TrackOrder, value.Order);
            }
        }

        private (long Events, long NoteOns, CanonicalMidiPresetReference[] Presets) CountEvents(
            CancellationToken ct, ICollection<CompilerDiagnostic> diagnostics, ChannelHistoryStatistics stats)
        {
            long events = 0, noteOns = 0;
            HashSet<CanonicalMidiPresetReference> presets = [];
            foreach (PureMidiRootPlan root in _plan.Roots)
            {
                if (!_unitByRoot.TryGetValue(root.Root.Id, out int unit)) continue;
                var inputs = _plan.IsDeferred ? new PresetInterval?[root.Intervals.Length] : null;
                foreach (var (track, segment, index) in EnumerateIntervalMembers(root))
                {
                    long starts = CountStarts(segment, _compiledStartTick, _compiledEndTick, ct);
                    if (inputs is not null && starts > 0)
                        ((inputs[index] ??= new()).Paired ??= []).Add(new(segment, track.Track.Id, track.TrackOrder));
                    // All three counts use the same clamped ContentBoundary.
                    // The difference of the two prefixes is exactly starts.
                    long ends = starts - ActivePairedNotes(segment, _compiledEndTick, false, ct).LongCount()
                        + ActivePairedNotes(segment, _compiledStartTick, true, ct).LongCount();
                    events = checked(events + starts + ends);
                    noteOns = checked(noteOns + starts);
                    long end = segment.ProjectStartTick + segment.LengthTicks;
                    if (end >= _compiledStartTick && end <= _compiledEndTick)
                        events = checked(events + _channelAnalysis[segment.Id].RawBoundaryNoteKeys.Sum());
                }
                RootChannelState? prepared = null;
                for (int i = 0; i < root.Intervals.Length; i++)
                {
                    var interval = root.Intervals[i];
                    var analysis = _analysis[(root.Root.Id, interval.GroupId)];
                    if (analysis.Members.Length == 0) continue;
                    var (count, on) = analysis.Index.CountTo(analysis.Members,
                        interval.StartTick, _compiledEndTick, ct, stats);
                    if (interval.StartTick < _compiledStartTick)
                    {
                        prepared = analysis.Index.Read(analysis.Members, interval.StartTick,
                            _compiledStartTick, ct, out var prefix, stats);
                        count -= prefix.Records;
                        on -= prefix.NoteOns;
                    }
                    if (inputs is not null && on > 0) (inputs[i] ??= new()).HasRaw = true;
                    events = checked(events + count);
                    noteOns = checked(noteOns + on);
                }
                // Use the actual compiled activation / restored prefix and
                // terminal defaults. A non-deferred plan uses the resident scan.
                MidiPresetLatch latch = default;
                ActionSink counter = new(e => { events++; latch.Observe(e.Message); });
                AppendRootRangeState(root, (byte)(unit >> 4), (byte)(unit & 15), _compiledStartTick, true, null, counter, ct,
                    diagnostics, prepared);
                AppendLifecycleRange(root, (byte)(unit >> 4), (byte)(unit & 15), _compiledStartTick,
                    _compiledEndTick, counter, ct, emitTerminalNotes: false,
                    onIntervalStarted: inputs is null ? null : i =>
                    {
                        if (inputs[i] is { } input)
                            CollectPresets(unit, root.Root.Id, root.Intervals[i], input, ref latch, presets, stats, ct);
                    });
                if (_terminalNotes.TryGetValue(root.Root.Id, out var remaining)) events = checked(events + remaining.Counts.Sum());
            }
            return (events, noteOns, presets.OrderBy(p => p.ZeroBasedPort).ThenBy(p => p.ZeroBasedChannel)
                .ThenBy(p => p.Bank).ThenBy(p => p.Program).ToArray());
        }

        private class ActionSink(Action<CanonicalMidiEvent> add) : ICollection<CanonicalMidiEvent>
        {
            public int Count => throw new NotSupportedException();
            public bool IsReadOnly => false;
            public void Add(CanonicalMidiEvent item) => add(item);
            public void Clear() => throw new NotSupportedException();
            public bool Contains(CanonicalMidiEvent item) => throw new NotSupportedException();
            public void CopyTo(CanonicalMidiEvent[] array, int index) => throw new NotSupportedException();
            public bool Remove(CanonicalMidiEvent item) => throw new NotSupportedException();
            public IEnumerator<CanonicalMidiEvent> GetEnumerator() => throw new NotSupportedException();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private sealed class FilteringSink(ICollection<CanonicalMidiEvent> output, Func<CanonicalMidiEvent, bool> predicate)
            : ActionSink(value => { if (predicate(value)) output.Add(value); });
    }
}
