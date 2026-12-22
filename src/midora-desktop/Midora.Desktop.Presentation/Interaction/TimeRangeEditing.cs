using System.Windows;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Interaction;

internal enum TimeRangePart { Create, Start, Body, End }

/// <summary>The same band is used for drawing and hit testing. Extend the grips, not the ticks.</summary>
internal readonly record struct TimeRangeBand(Rect Start, Rect Body, Rect End)
{
    internal const double Height = 7;
    private const double Grip = 7;

    internal static TimeRangeBand? Project(TickRange range, TimelineViewport view, double header, double ruler)
    {
        if (!range.IsValid || range.Length == 0 || !range.Intersects(new(view.StartTick, view.EndTick))
            || view.Width < 1 || ruler <= Height) return null;

        bool hasStart = range.StartTick >= view.StartTick;
        bool hasEnd = range.EndTick <= view.EndTick;
        double left = hasStart ? view.TickToX(range.StartTick) : 0;
        double right = hasEnd ? view.TickToX(range.EndTick) : view.Width;
        // Preserve a middle drag target even for one tick at the edge of the screen.
        // An endpoint outside the viewport never gets a substitute grip.
        double grip = Math.Min(Grip, view.Width / 4);
        double start = hasStart ? Math.Max(0, left - grip / 2) : 0;
        double end = hasEnd ? Math.Min(view.Width, right + grip / 2) : view.Width;
        double minimum = (hasStart && hasEnd ? 3 : 2) * grip;
        if (end - start < minimum && (hasStart || hasEnd))
        {
            start = Math.Clamp((left + right - minimum) / 2, 0, view.Width - minimum);
            end = start + minimum;
        }
        double bodyStart = hasStart ? start + grip : start;
        double bodyEnd = hasEnd ? end - grip : end;
        double top = ruler - Height - 1;
        return new(hasStart ? new(header + start, top, grip, Height) : Rect.Empty,
            new(header + bodyStart, top, bodyEnd - bodyStart, Height),
            hasEnd ? new(header + bodyEnd, top, grip, Height) : Rect.Empty);
    }

    internal TimeRangePart Hit(Point point) =>
        Start.Contains(point) ? TimeRangePart.Start :
        End.Contains(point) ? TimeRangePart.End :
        Body.Contains(point) ? TimeRangePart.Body : TimeRangePart.Create;
}

/// <summary>Pure local-axis preview. No loop, transport, selection or project side effects.</summary>
internal readonly record struct TimeRangeEdit(
    TimeRangePart Part, TickRange Original, SegmentEditGrid Grid, long ProjectOffset)
{
    internal TickRange Create(long anchor, long current)
    {
        long rawStart = Math.Min(anchor, current);
        long rawEnd = Math.Max(anchor, current);
        // Only Bar depends on project time. Ordinary subdivisions retain the local grid.
        long offset = Grid.UseBars && Grid.Map is not null ? ProjectOffset : 0;
        long snapped = TimelineGridQuantization.SnapAbsolute(
            TimelineTickMath.Clamp((Int128)rawStart + offset), Grid.Step, Grid.UseBars, Grid.Map, 0);
        long start = TimelineTickMath.Clamp((Int128)snapped - offset);
        long length = Grid.SnapDelta((Int128)rawStart + offset, Math.Max(1, rawEnd - rawStart));
        return new(start, checked(start + Math.Max(1, length)));
    }

    internal TickRange Adjust(long rawDelta)
    {
        long start = Original.StartTick;
        long end = Original.EndTick;
        long origin = Part == TimeRangePart.End ? end : start;
        long delta = Grid.SnapDelta((Int128)origin + ProjectOffset, rawDelta);
        if (Part == TimeRangePart.Start)
            return new(start + Math.Clamp(delta, -start, end - start - 1), end);
        if (Part == TimeRangePart.End)
            return new(start, end + Math.Clamp(delta, start - end + 1, long.MaxValue - end));
        delta = Math.Clamp(delta, -start, long.MaxValue - end);
        return new(start + delta, end + delta);
    }
}
