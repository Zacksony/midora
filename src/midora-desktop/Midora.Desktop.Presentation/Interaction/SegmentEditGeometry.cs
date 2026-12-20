using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Interaction;

/// <summary>Operation grid captured on pointer down. Targets are in project time, even on the local ruler.</summary>
internal readonly record struct SegmentEditGrid(long Step, bool UseBars, ProjectTimeSignatureMap? Map)
{
    internal long SnapDelta(long origin, long rawDelta)
    {
        try
        {
            return TimelineGridQuantization.SnapDelta(rawDelta, TimelineTickMath.Clamp((Int128)origin + rawDelta),
                Step, UseBars, Map);
        }
        catch (OverflowException)
        {
            // The next multiple can fall beyond the last representable tick.
            // The caller applies its own project and local limits before adding it.
            return rawDelta < 0 ? long.MinValue : long.MaxValue;
        }
    }
}

internal readonly record struct SegmentEndAdjustment(
    long Length, long ProjectEnd, long LocalEnd, long Delta, bool AtNextSegment);

/// <summary>A revision-bound window, never a reference to mutable notes or a guessed UI neighbour.</summary>
internal readonly record struct SegmentEditWindow(
    MidoraId SegmentId, long Start, long Offset, long Length, long NextStart)
{
    internal long End => checked(Start + Length);
    internal long LocalEnd => checked(Offset + Length);

    internal SegmentEndAdjustment AdjustEnd(long rawDelta, SegmentEditGrid grid)
    {
        long minimum = TimelineToolPolicy.ResolveResizeMinimumLength(Length, grid.Step);
        if (Start < 0 || Offset < 0 || NextStart < Start + (Int128)Length || Offset > long.MaxValue - Length)
            throw new ArgumentOutOfRangeException(nameof(Length));
        long maximum = Math.Min(NextStart - Start, long.MaxValue - Offset);

        // A raw pointer reaching the neighbour wins even when quantization
        // would round back to zero. Never add a potentially overflowing delta.
        long delta = NextStart != long.MaxValue && rawDelta >= NextStart - End
            ? maximum - Length
            : Math.Clamp(grid.SnapDelta(End, rawDelta), minimum - Length, maximum - Length);

        long length = Length + delta;
        return new(length, Start + length, Offset + length, delta,
            NextStart != long.MaxValue && Start + length == NextStart && rawDelta > 0);
    }

    internal static long AvailableLength(long start, long requestedLength, long nextStart) =>
        start < 0 || nextStart <= start || requestedLength <= 0 ? 0 : Math.Min(requestedLength, nextStart - start);
}
