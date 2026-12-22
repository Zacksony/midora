using Midora.Domain;

namespace Midora.Desktop.Presentation.Rendering;

public enum TimelineGridLineKind
{
    Bar,
    Beat
}

public readonly record struct TimelineGridLine(long Tick, TimelineGridLineKind Kind);

public static class TimelineGridPresentation
{
    /// <summary>Labels use a global bar ordinal phase, never the viewport's left edge.</summary>
    public static void BuildBarRulerLines(long startTick, long endTick,
        ProjectTimeSignatureMap map, List<TimelineGridLine> destination,
        long minimumTickSpacing, long projectTickOffset = 0, Func<ulong, long>? labelSpacing = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumTickSpacing, 1);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        Int128 first = Int128.Max(0, (Int128)startTick + projectTickOffset);
        Int128 end = Int128.Min((Int128)long.MaxValue + 1, (Int128)endTick + projectTickOffset);
        if (endTick <= startTick || end <= first) return;
        // Search by global display slots, never by enumerating signature changes.
        // A candidate's phase belongs to its own meter, even when the slot starts
        // in the previous meter. Resolve collisions against preceding *candidates*
        // (not preceding drawn labels), so panning/cropping cannot change phase.
        Int128 slot = minimumTickSpacing;
        Int128 bucket = Int128.Max(0, (first / slot - 2) * slot);
        Int128 occupiedUntil = 0;
        while (bucket < end)
        {
            Int128 next = Int128.Min((Int128)long.MaxValue + 1, bucket + slot);
            var left = map.GetBarBounds((long)bucket);
            if (left.StartTick < bucket && left.EndTick >= next)
            {
                // One very long bar can span many slots.
                // The last slot is clipped at Int64.MaxValue + 1. The
                // containing bar can end inside its unclipped extent.
                bucket = Int128.Max(next, left.EndTick / slot * slot);
                continue;
            }
            if (left.StartTick < bucket) left = map.GetBarBounds((long)left.EndTick);
            var right = map.GetBarBounds((long)(next - 1));
            if (TryCandidate(left, left.Bar, right.Bar, out var chosen)
                || (right.Bar != left.Bar && TryCandidate(right, left.Bar, right.Bar, out chosen)))
            {
                long tick = chosen.StartTick;
                Int128 local = (Int128)tick - projectTickOffset;
                if (tick >= occupiedUntil && local >= startTick && local < endTick)
                    destination.Add(new((long)local, TimelineGridLineKind.Bar));
                // The longest UInt64 label at the ruler font fits in two slots.
                occupiedUntil = Int128.Max(occupiedUntil, tick + RequiredSpacing(chosen.Bar));
            }
            bucket = next;
        }

        Int128 RequiredSpacing(ulong bar) => labelSpacing is null ? slot
            : Int128.Clamp(labelSpacing(bar), slot, slot * 2);

        bool TryCandidate(ProjectBarBounds meter, ulong low, ulong high, out ProjectBarBounds candidate)
        {
            ulong stride = Stride(meter);
            ulong ordinal = ((low - 1 + (stride - 1)) / stride) * stride + 1;
            candidate = default;
            if (ordinal > high) return false;
            candidate = ordinal == meter.Bar ? meter : map.GetBarBounds(map.GetTick(new(ordinal, 1, 0)));
            return (ordinal - 1) % Stride(candidate) == 0;
        }

        ulong Stride(ProjectBarBounds bar)
        {
            long length = (long)bar.Numerator * bar.TicksPerBeat;
            ulong wanted = (ulong)(1 + (RequiredSpacing(bar.Bar) - 1) / length);
            return System.Numerics.BitOperations.RoundUpToPowerOf2(wanted);
        }
    }

    public static void BuildArrangementBarGridLines(
        long startTick,
        long endTick,
        ProjectTimeSignatureMap timeSignatureMap,
        List<TimelineGridLine> destination,
        long minimumTickSpacing = 1)
        => BuildBarGridLines(
            startTick,
            endTick,
            timeSignatureMap,
            destination,
            minimumTickSpacing,
            projectTickOffset: 0);

    public static void BuildBarGridLines(
        long startTick,
        long endTick,
        ProjectTimeSignatureMap timeSignatureMap,
        List<TimelineGridLine> destination,
        long minimumTickSpacing = 1,
        long projectTickOffset = 0,
        bool includeBeats = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        ArgumentNullException.ThrowIfNull(timeSignatureMap);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumTickSpacing, 1);
        destination.Clear();
        if (endTick <= startTick)
        {
            return;
        }

        Int128 projectStart = Int128.Max(0, (Int128)startTick + projectTickOffset);
        Int128 projectEnd = Int128.Min((Int128)long.MaxValue + 1, (Int128)endTick + projectTickOffset);
        if (projectEnd <= projectStart)
        {
            return;
        }

        ProjectBarBounds bar = timeSignatureMap.GetBarBounds((long)projectStart);
        Int128 nextEligibleTick = startTick;
        while (bar.StartTick < projectEnd)
        {
            Int128 localBarTick = (Int128)bar.StartTick - projectTickOffset;
            if (localBarTick >= nextEligibleTick && localBarTick < endTick)
            {
                destination.Add(new((long)localBarTick, TimelineGridLineKind.Bar));
                nextEligibleTick = localBarTick + minimumTickSpacing;
            }

            for (int beat = 1; includeBeats && beat < bar.Numerator; beat++)
            {
                Int128 projectBeatTick = (Int128)bar.StartTick + (long)beat * bar.TicksPerBeat;
                if (projectBeatTick >= bar.EndTick || projectBeatTick >= projectEnd)
                {
                    break;
                }
                Int128 localBeatTick = projectBeatTick - projectTickOffset;
                if (localBeatTick >= nextEligibleTick)
                {
                    destination.Add(new((long)localBeatTick, TimelineGridLineKind.Beat));
                    nextEligibleTick = localBeatTick + minimumTickSpacing;
                }
            }

            if (bar.EndTick <= bar.StartTick || bar.EndTick >= projectEnd)
            {
                break;
            }
            Int128 nextBarTick = bar.EndTick;
            Int128 nextEligibleProjectTick = nextEligibleTick + projectTickOffset;
            if (nextEligibleProjectTick >= projectEnd) break;
            if (nextBarTick < nextEligibleProjectTick)
            {
                ProjectBarBounds containing = timeSignatureMap.GetBarBounds(
                    (long)nextEligibleProjectTick);
                nextBarTick = containing.StartTick >= nextEligibleProjectTick
                    ? containing.StartTick
                    : containing.EndTick;
            }
            if (nextBarTick >= projectEnd)
            {
                break;
            }
            bar = timeSignatureMap.GetBarBounds((long)nextBarTick);
        }
    }

    public static void BuildFixedGridLines(long startTick, long endTick,
        long step, List<TimelineGridLine> destination, long minimumTickSpacing = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumTickSpacing, 1);
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        // Skip indistinguishable lines without visiting every hidden grid tick.
        Int128 stride = (Int128)step * (1 + (minimumTickSpacing - 1) / step);
        if (!ProjectTimelineGrid.TryGetGridTickAtOrAfter(startTick, step, false, null, out long first)) return;
        for (Int128 tick = first; tick < endTick; tick += stride)
            destination.Add(new((long)tick, TimelineGridLineKind.Beat));
    }
}
