using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private sealed partial class PureMidiPagedCanonicalSource
    {
        // Projection of the very same raw merge used by the history index.
        // No source pages, mutable objects, note lists or bank/program cross product.
        private readonly record struct PresetPoint(
            long Tick, long Order, long Id, int TrackOrder, MidiMessage Message)
        {
            public PresetPoint(ChannelRow row) : this(row.Tick, row.Value.Order,
                row.Value.Id.Value, row.TrackOrder, ToMidiMessage(row.Value, 0)) { }

            public NoteStartCut Cut(MidiSegment segment, int trackOrder)
            {
                long tick = ContentBoundary(segment, Tick);
                if (Tick < segment.ProjectStartTick || Tick >= segment.ProjectStartTick + segment.LengthTicks
                    || trackOrder > TrackOrder) return new(tick);
                return trackOrder < TrackOrder ? new(tick + 1) : new(tick, Order, Id);
            }
        }

        private sealed partial class ChannelIndex
        {
            // 64 KiB of records per interval, 8 MiB including array overhead per
            // result. The separate preparation cache also charges its shared cap.
            private const int PresetLimit = 2048;
            private const long MaximumPresetBytes = 8 * 1024 * 1024;
            private static long PresetBytes(PresetPoint[]? points) =>
                points is { Length: > 0 } ? 24L + 32L * points.Length : 0;

            public ChannelIndex ForPresetBudget(ChannelHistoryStatistics stats)
            {
                long bytes = PresetBytes(_presetPoints);
                if (stats.PresetIndexBytes > MaximumPresetBytes - bytes)
                    return new(Checkpoints, _total, Seed);
                stats.PresetIndexBytes += bytes;
                return this;
            }

            private readonly PresetPoint[]? _presetPoints = presetPoints;

            private static bool IsPresetPoint(DirectMidiChannelEventValue e) =>
                e.Kind == DirectMidiChannelEventKind.ControlChange && e.Data1 == 0
                || e.Kind == DirectMidiChannelEventKind.ProgramChange
                || e.Kind == DirectMidiChannelEventKind.NoteOn && e.Data2 > 0;

            public IEnumerable<PresetPoint> ReadPresetPoints(ChannelMember[] members,
                long start, long end, ChannelHistoryStatistics stats, CancellationToken ct)
            {
                if (_presetPoints is null)
                {
                    // No history scan: the existing prefix supplies adopted and pending state.
                    foreach (var row in Merge(members, start, end, ct))
                    {
                        stats.PresetFallbackRecords++;
                        if (IsPresetPoint(row.Value)) yield return new(row);
                    }
                    yield break;
                }
                int low = 0, high = _presetPoints.Length;
                while (low < high)
                {
                    int mid = low + ((high - low) >> 1);
                    if (_presetPoints[mid].Tick < start) low = mid + 1;
                    else high = mid;
                }
                for (; low < _presetPoints.Length && _presetPoints[low].Tick < end; low++)
                    yield return _presetPoints[low];
            }
        }

        private sealed class PresetInterval
        {
            public List<ChannelMember>? Paired;
            public bool HasRaw;
        }

        private void CollectPresets(int unit, MidoraId root, PureMidiRootInterval interval, PresetInterval input,
            ref MidiPresetLatch latch, HashSet<CanonicalMidiPresetReference> presets,
            ChannelHistoryStatistics stats, CancellationToken ct)
        {
            var analysis = _analysis[(root, interval.GroupId)];
            var start = Math.Max(interval.StartTick, _compiledStartTick);
            var end = Math.Min(interval.EndTick, _compiledEndTick);
            CanonicalMidiPresetReference Key(int value) =>
                new((byte)(unit >> 4), (byte)(unit & 15), (byte)(value >> 7), (byte)(value & 127));

            if (Array.BinarySearch(analysis.UsedTargets, ProgramTargetKey) < 0)
            {
                // No program in this interval: the initial/reset bank (if
                // present) is also the last one after terminal cleanup.
                if (input.Paired is not null || input.HasRaw) presets.Add(Key(latch.PresetKey));
                return;
            }
            PresetPoint? since = null;
            int first = 0;
            bool ordered = false;
            foreach (var point in analysis.Index.ReadPresetPoints(analysis.Members, start, end, stats, ct))
            {
                ct.ThrowIfCancellationRequested();
                int previous = latch.PresetKey;
                if (latch.Observe(point.Message)) presets.Add(Key(previous));
                if (previous == latch.PresetKey) continue;
                Capture(previous, point);
                since = point;
            }
            Capture(latch.PresetKey, null);

            void Capture(int preset, PresetPoint? until)
            {
                if (input.Paired is null || presets.Contains(Key(preset))) return;
                // Without an interior transition CountEvents already proved
                // there is an onset. Otherwise only ask for the first witness
                // strictly between the two PCs, including at a shared Tick.
                if (since is null && until is null) { presets.Add(Key(preset)); return; }
                var candidates = input.Paired;
                if (!ordered)
                {
                    // A track's intervals are already ordered. Merge tracks
                    // only on first use, never per program or per Note On.
                    if (candidates[0].Order != candidates[^1].Order)
                        candidates.Sort(static (a, b) => a.Segment.ProjectStartTick.CompareTo(b.Segment.ProjectStartTick));
                    ordered = true;
                }
                for (int i = first; i < candidates.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (segment, _, order) = candidates[i];
                    if (segment.ProjectStartTick > (until?.Tick ?? end)) break;
                    stats.PresetCandidateVisits++;
                    if (segment.ProjectStartTick + segment.LengthTicks <= (since?.Tick ?? start))
                    {
                        // Discard expired segments once. Every entry before i
                        // already started, so swapping one in cannot hide any
                        // later candidate behind a future start.
                        candidates[i] = candidates[first++];
                        continue;
                    }
                    var left = since?.Cut(segment, order) ?? new(ContentBoundary(segment, start));
                    var right = until?.Cut(segment, order) ?? new(ContentBoundary(segment, end));
                    stats.PresetEndpointQueries++;
                    if (!segment.Notes.CreateQuerySnapshot().HasStart(left, right, ct)) continue;
                    presets.Add(Key(preset));
                    return;
                }
            }
        }
    }
}
