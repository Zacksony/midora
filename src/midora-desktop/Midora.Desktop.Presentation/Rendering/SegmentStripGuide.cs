using Midora.Domain;

namespace Midora.Desktop.Presentation.Rendering;

// All four coordinates are absolute. An empty projection at a boundary
// means that the lower editor is wholly in the corresponding cropped area.
public readonly record struct SegmentStripGuide(
    long Start, long End, long VisibleStart, long VisibleEnd)
{
    internal static SegmentStripGuide Project(long start, long offset, long length, long localStart, long span)
    {
        long end = checked(start + length);
        long Map(Int128 tick) => (long)Int128.Clamp(start + tick - offset, start, end);
        return new(start, end, Map(localStart), Map((Int128)localStart + span));
    }

    internal long MapEditorTick(long? tick, long offset) => tick.HasValue
        ? (long)Int128.Clamp((Int128)Start + tick.Value - offset, Start, End)
        : Start;

    private long SegmentCenter => Start + (End - Start) / 2;
    private long VisibleCenter => VisibleStart + (VisibleEnd - VisibleStart) / 2;

    internal long LocateStart(long span)
    {
        long center = End - Start <= span ? SegmentCenter : VisibleCenter;
        return Math.Clamp(center - span / 2, 0, long.MaxValue - span);
    }

    // Use the segment, not the lower viewport's current projection. A strip
    // looking at the next segment must still land inside this one.
    internal long LocatePianoTick(long stripStart, long stripEnd, long offset)
    {
        long left = Math.Max(Start, stripStart);
        long right = Math.Min(End, stripEnd);
        long target = left < right ? left + (right - left) / 2
            : stripEnd <= Start ? Start : End - 1;
        return checked(offset + (target - Start));
    }

    internal long InitialSpan(ProjectTimeSignatureMap map)
    {
        long span = EightBarsAround(map, SegmentCenter);
        if (span >= End - Start) return span;
        // Locate centers the piano intersection instead on a long segment.
        return EightBarsAround(map, VisibleCenter);
    }

    // Cover eight whole project bars without changing Locate's center. The
    // window may include partial bars at the edges. Never ask the map for a
    // boundary beyond the last representable tick.
    internal static long EightBarsAround(ProjectTimeSignatureMap map, long center)
    {
        const ulong count = 8;
        var bar = map.GetBarBounds(center);
        ulong pivot = bar.Bar + (center - bar.StartTick > bar.EndTick - center ? 1UL : 0UL);
        ulong lastBoundary = map.GetBarBounds(long.MaxValue).Bar;
        ulong first = Math.Clamp(pivot > count / 2 ? pivot - count / 2 : 1UL, 1UL, lastBoundary - count);
        long start = map.GetTick(new(first, 1, 0));
        long end = map.GetTick(new(first + count, 1, 0));
        // Clamping to either end of the tick domain can cover that side
        // sooner, but must not reduce the span required on the other side.
        long left = Math.Min(2 * (center - start), long.MaxValue - start);
        long right = Math.Min(2 * (end - center), end);
        return Math.Max(16, Math.Max(left, right));
    }
}
