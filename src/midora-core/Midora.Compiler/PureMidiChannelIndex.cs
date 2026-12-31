using Midora.Common;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private sealed partial class PureMidiPagedCanonicalSource
    {
        private readonly record struct ChannelMember(MidiSegment Segment, MidoraId TrackId, int Order);
        // A cut through a Tick group retains only the NoteOff endpoints at
        // the right edge. Keep this difference even across page/checkpoint splits.
        private readonly record struct Totals(long Records, long NoteOns, long LastTick, long LastExcluded, long LastOns)
        {
            public Totals Count(ChannelRow row)
            {
                var v = row.Value;
                bool on = v.Kind == DirectMidiChannelEventKind.NoteOn && v.Data2 > 0;
                bool off = v.Kind == DirectMidiChannelEventKind.NoteOff
                    || v.Kind == DirectMidiChannelEventKind.NoteOn && v.Data2 == 0;
                return new(Records + 1, NoteOns + (on ? 1 : 0), row.Tick,
                    (LastTick == row.Tick ? LastExcluded : 0) + (off ? 0 : 1),
                    (LastTick == row.Tick ? LastOns : 0) + (on ? 1 : 0));
            }
        }

        private sealed record ChannelCheckpoint(Totals Prefix, RootChannelState.Snapshot State, bool Rebased = false)
        {
            public long ThroughTick => Prefix.LastTick;
            public long Bytes => 512L + 192L * State.Held.Count
                + (State.Parameters is { } p ? 736 + p.TreeBytes(Rebased) : 0);
        }

        private sealed partial class ChannelIndex(ChannelCheckpoint[] checkpoints, Totals totals,
            RootChannelState.Snapshot? seed = null, PresetPoint[]? presetPoints = null)
        {
            internal const int Stride = 16_384;
            public static readonly ChannelIndex Empty = new([], default);
            public readonly ChannelCheckpoint[] Checkpoints = checkpoints;
            public readonly RootChannelState.Snapshot? Seed = seed;
            private readonly Totals _total = totals;
            public bool HasRawOnset => _total.NoteOns != 0;

            public long EstimatedBytes { get; } = 160 + (seed is null ? 0 : 1280)
                + PresetBytes(presetPoints) + checkpoints.Sum(c => c.Bytes);

            private int Before(long tick)
            {
                int low = 0, high = Checkpoints.Length;
                while (low < high)
                {
                    int mid = low + ((high - low) >> 1);
                    if (Checkpoints[mid].ThroughTick < tick) low = mid + 1;
                    else high = mid;
                }
                return low;
            }

            public RootChannelState Read(ChannelMember[] members, long start, long tick, CancellationToken token,
                out Totals prefix, ChannelHistoryStatistics? stats = null)
            {
                // At a split Tick the last checkpoint for that Tick ALWAYS
                // consumes its last record. Never revisit a partially read Tick.
                int index = Before(tick);
                var previous = index == 0 ? null : Checkpoints[index - 1];
                RootChannelState state = new(previous?.State ?? Seed);
                prefix = ReadSuffix(members, start, tick, previous, state, token, stats);
                return state;
            }

            private Totals ReadSuffix(ChannelMember[] members, long start, long tick, ChannelCheckpoint? previous,
                RootChannelState? state, CancellationToken token, ChannelHistoryStatistics? stats)
            {
                long from = previous is null ? start : previous.ThroughTick + 1;
                Totals prefix = previous?.Prefix ?? default;
                if (from >= tick || _total.Records == prefix.Records) return prefix;
                int visited = 0;
                foreach (var row in Merge(members, from, tick, token))
                {
                    if (++visited > Stride) throw new InvalidDataException("MIDI channel state index has a missing checkpoint.");
                    state?.Apply(row);
                    prefix = prefix.Count(row);
                }
                if (stats is not null)
                {
                    stats.SuffixRecords += visited;
                    stats.MaxSuffix = Math.Max(stats.MaxSuffix, visited);
                }
                return prefix;
            }

            public (long Records, long NoteOns) CountTo(ChannelMember[] members, long start, long end,
                CancellationToken token, ChannelHistoryStatistics stats)
            {
                if (_total.Records == 0 || end > _total.LastTick) return (_total.Records, _total.NoteOns);
                // Include only NoteOff endpoints on a terminal tick, even if
                // there are millions of unrelated records at this same tick.
                Totals after = _total;
                if (end < _total.LastTick)
                {
                    int index = Before(end + 1);
                    after = ReadSuffix(members, start, end + 1, index == 0 ? null : Checkpoints[index - 1],
                        null, token, stats);
                }
                return after.LastTick == end
                    ? (after.Records - after.LastExcluded, after.NoteOns - after.LastOns)
                    : (after.Records, after.NoteOns);
            }

            public static ChannelIndex Build(ChannelMember[] members, long start, long end, CancellationToken token,
                ChannelHistoryStatistics? stats = null, ChannelSummary[]? summaries = null,
                ChannelIndex? previous = null, long first = 0, long last = 0, RootChannelState.Snapshot? seed = null)
            {
                List<ChannelCheckpoint> result = [];
                int resume = previous?.Before(first) ?? 0;
                if (resume > 0)
                {
                    result.AddRange(previous!.Checkpoints.AsSpan(0, resume));
                    if (stats is not null) stats.ReusedCheckpoints += resume;
                }
                var checkpoint = resume == 0 ? null : result[^1];
                seed ??= previous?.Seed;
                RootChannelState state = new(checkpoint?.State ?? seed);
                Totals counts = checkpoint?.Prefix ?? default;
                long lastCut = counts.Records;
                // In-place repairs are admitted only for non-bank CC data
                // changes. All preset points and their ordering remain intact.
                List<PresetPoint>? points = null;
                // Monitoring-only subsets have no need for a second preset index.
                bool collect = previous is null && stats is not null;
                long from = checkpoint is null ? start : checkpoint.ThroughTick + 1;
                foreach (var row in Merge(members, from, end, token, summaries))
                {
                    if (counts.LastTick != row.Tick && CompleteTick())
                        return new(result.ToArray(), previous!._total, seed, previous._presetPoints);
                    if (collect && IsPresetPoint(row.Value))
                    {
                        if ((points ??= []).Count == PresetLimit)
                        {
                            collect = false;
                            points = null;
                        }
                        else points.Add(new(row));
                    }
                    state.Apply(row);
                    counts = counts.Count(row);
                    if (stats is not null) stats.BuiltRecords++;
                    if (counts.Records - lastCut == Stride) Cut();
                }
                CompleteTick();
                return new(result.ToArray(), counts, seed, previous is not null
                    ? previous._presetPoints : collect ? points?.ToArray() ?? [] : null);

                bool CompleteTick()
                {
                    if (result.Count == 0 || result[^1].ThroughTick != counts.LastTick) return false;
                    if (counts.Records > lastCut) Cut();
                    if (previous is null || counts.LastTick < last || result.Count >= previous.Checkpoints.Length)
                        return false;
                    var old = previous.Checkpoints[result.Count - 1];
                    if (old.Prefix != counts || !Equivalent(old.State, result[^1].State)) return false;
                    // Only same-order, same-cardinality data edits reach here.
                    // The caller has proven the complete suffix is unchanged.
                    if (stats is not null)
                    {
                        stats.Convergences++;
                        stats.ReusedCheckpoints += previous.Checkpoints.Length - result.Count;
                    }
                    // Equal state is not necessarily the same physical tree.
                    // Rejoin at the old node and charge its full tree once.
                    result[^1] = old with { Rebased = true };
                    result.AddRange(previous.Checkpoints.AsSpan(result.Count));
                    return true;
                }

                void Cut()
                {
                    if (stats is not null) stats.MaxStride = Math.Max(stats.MaxStride, checked((int)(counts.Records - lastCut)));
                    result.Add(new(counts, state.Freeze()));
                    lastCut = counts.Records;
                }

                static bool Equivalent(RootChannelState.Snapshot a, RootChannelState.Snapshot b)
                {
                    if (a.Reset != b.Reset || a.AtProgram != b.AtProgram || a.Held.Count != b.Held.Count
                        || !a.Held.SequenceEqual(b.Held)) return false;
                    if (a.Parameters is not { } left || b.Parameters is not { } right) return a.Parameters == b.Parameters;
                    return left.Registered == right.Registered && left.Unregistered == right.Unregistered
                        && left.IsNrpn == right.IsNrpn && left.Unaddressed == right.Unaddressed
                        && left.Parameters.Count == right.Parameters.Count && left.Parameters.SequenceEqual(right.Parameters);
                }
            }

            public void Collect(RetainedStorageCollector collector)
            {
                if (!collector.Add(this, 96)) return;
                collector.Add(Seed, 1280);
                if (_presetPoints is not null) collector.Array(_presetPoints);
                collector.Array(Checkpoints);
                foreach (var cp in Checkpoints) collector.Add(cp, cp.Bytes);
            }

            // One outstanding endpoint per participating track, not per event
            // (or per historic Segment). Same-track Segments do not overlap.
            private static IEnumerable<ChannelRow> Merge(ChannelMember[] members,
                long start, long end, CancellationToken token, ChannelSummary[]? summaries = null)
            {
                int index = 0;
                PriorityQueue<IEnumerator<ChannelRow>, ChannelRow> heap = new();
                try
                {
                    while (index < members.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int first = index++;
                        while (index < members.Length && members[index].Order == members[first].Order) index++;
                        int low = first, high = index;
                        while (low < high)
                        {
                            int mid = low + ((high - low) >> 1);
                            var segment = members[mid].Segment;
                            if (segment.ProjectStartTick + segment.LengthTicks <= start) low = mid + 1;
                            else high = mid;
                        }
                        if (low < index && members[low].Segment.ProjectStartTick < end)
                            Advance(ReadTrack(low, index).GetEnumerator());
                    }
                    while (heap.TryPeek(out var reader, out var row))
                    {
                        token.ThrowIfCancellationRequested();
                        yield return row;
                        if (reader.MoveNext()) heap.DequeueEnqueue(reader, reader.Current);
                        else heap.Dequeue().Dispose();
                    }
                }
                finally
                {
                    while (heap.Count > 0) heap.Dequeue().Dispose();
                }

                void Advance(IEnumerator<ChannelRow> reader)
                {
                    bool consumed = false;
                    try
                    {
                        if (!reader.MoveNext()) return;
                        heap.Enqueue(reader, reader.Current);
                        consumed = true;
                    }
                    finally { if (!consumed) reader.Dispose(); }
                }

                IEnumerable<ChannelRow> ReadTrack(int from, int to)
                {
                    for (int i = from; i < to; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var (segment, track, order) = members[i];
                        if (segment.ProjectStartTick >= end) yield break;
                        foreach (var e in segment.ChannelEvents.QueryOrderedValues(
                            ContentBoundary(segment, start), ContentBoundary(segment, end)))
                        {
                            summaries?[i].Add(e, ToMidiMessage(e, 0));
                            yield return new(ProjectTick(segment, e.Tick), track, order, segment.Id, e);
                        }
                    }
                }
            }
        }

        private sealed class RootIntervalAnalysis(long[] usedTargets, long[] resetTargets,
            ChannelMember[] members, ChannelIndex index)
        {
            public readonly long[] UsedTargets = usedTargets;
            public readonly long[] ResetTargets = resetTargets;
            public readonly ChannelMember[] Members = members;
            public readonly ChannelIndex Index = index;

            // The legacy monitoring projection can request a strict subset
            // of tracks. Never let an omitted selector direct an included write.
            private sealed record Projection(ChannelMember[] Members, ChannelIndex Index);
            private Projection? _filtered;

            public RootChannelState Read(PureMidiRootInterval interval, long tick,
                IReadOnlySet<MidoraId>? demanded, CancellationToken token)
            {
                if (demanded is null || Members.All(m => demanded.Contains(m.TrackId)))
                    return Index.Read(Members, interval.StartTick, tick, token, out _);
                var subset = Members.Where(m => demanded.Contains(m.TrackId)).ToArray();
                var projection = Volatile.Read(ref _filtered);
                if (projection is null || !projection.Members.AsSpan().SequenceEqual(subset))
                {
                    projection = new(subset, ChannelIndex.Build(subset, interval.StartTick, interval.EndTick, token,
                        seed: Index.Seed));
                    Volatile.Write(ref _filtered, projection);
                }
                return projection.Index.Read(projection.Members, interval.StartTick, tick, token, out _);
            }

            public void Collect(RetainedStorageCollector collector)
            {
                if (!collector.Add(this, 56)) return;
                collector.Array(UsedTargets);
                collector.Array(ResetTargets);
                collector.Array(Members);
                Index.Collect(collector);
                if (Volatile.Read(ref _filtered) is { } extra)
                {
                    collector.Add(extra, 32);
                    collector.Array(extra.Members);
                    extra.Index.Collect(collector);
                }
            }
        }
    }
}
