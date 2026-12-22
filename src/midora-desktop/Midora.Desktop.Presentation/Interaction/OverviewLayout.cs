using System.Windows;
using Midora.Desktop.Presentation.Rendering;

namespace Midora.Desktop.Presentation.Interaction;

internal enum OverviewPart { None, Track, Body, Left, Right }

internal readonly record struct OverviewWindow(long Start, long Span);

// Freeze the music scale separately from the (possibly enlarged) thumb.
// No absolute tick is ever reconstructed from a rounded thumb coordinate.
internal readonly record struct OverviewLayout
{
    internal OverviewLayout(OverviewWindow window, long contentEnd, double width, double height)
    {
        Original = window;
        Width = Math.Max(1, width);
        Extent = Math.Max(1, Math.Max(contentEnd, TimelineTickMath.Clamp((Int128)window.Start + window.Span)));
        long span = Math.Clamp(window.Span, 1, Extent);
        double thumbWidth = Math.Clamp(Width * span / Extent, Math.Min(18, Width), Width);
        long travel = Extent - span;
        double left = travel == 0 ? 0
            : Math.Clamp(window.Start, 0, travel) / (double)travel * (Width - thumbWidth);
        Thumb = new Rect(left, 2, thumbWidth, Math.Max(1, height - 4));
    }

    internal OverviewWindow Original { get; }
    internal double Width { get; }
    internal long Extent { get; }
    internal Rect Thumb { get; }
    private long End => Original.Start + Original.Span;
    private bool CanPan => Width > Thumb.Width && Extent > Original.Span;
    private double Grip => Math.Min(6, (Thumb.Width - 8) / 2);
    private bool CanResize => Grip >= 3 && Original.Span is >= TimelineTickMath.MinimumSpan and <= TimelineTickMath.MaximumSpan
        && Original.Start >= 0 && Original.Start <= Extent - Original.Span;
    internal bool LeftEnabled => CanResize && (Original.Span > TimelineTickMath.MinimumSpan || Original.Start > 0);
    internal bool RightEnabled => CanResize && (Original.Span > TimelineTickMath.MinimumSpan || End < Extent);

    internal OverviewPart Hit(Point point)
    {
        if (!Thumb.Contains(point)) return CanPan ? OverviewPart.Track : OverviewPart.None;
        if (LeftEnabled && point.X < Thumb.Left + Grip) return OverviewPart.Left;
        if (RightEnabled && point.X > Thumb.Right - Grip) return OverviewPart.Right;
        return CanPan ? OverviewPart.Body : OverviewPart.None;
    }

    internal OverviewWindow Drag(OverviewPart part, double downX, double pointerX)
    {
        if (!double.IsFinite(pointerX) || !double.IsFinite(downX)) return Original;
        double dx = pointerX - downX;
        if (part is OverviewPart.Body or OverviewPart.Track)
        {
            if (!CanPan) return Original;
            long maximumStart = Extent - Original.Span;
            double travel = Width - Thumb.Width;
            if (part == OverviewPart.Track)
                return new(TimelineTickMath.ProjectFraction(0, maximumStart, (pointerX - Thumb.Width / 2) / travel), Original.Span);
            if (dx == 0) return Original;
            long start = dx <= -Thumb.Left ? 0 : dx >= travel - Thumb.Left ? maximumStart
                : (long)Int128.Clamp((Int128)Original.Start + TimelineTickMath.RoundSignedDistance(dx / travel * maximumStart), 0, maximumStart);
            return new(start, Original.Span);
        }
        if (dx == 0 || !CanResize) return Original;
        long delta = TimelineTickMath.RoundSignedDistance(Math.Clamp(dx / Width, -1, 1) * Extent);
        long span;
        if (part == OverviewPart.Left && LeftEnabled)
        {
            span = (long)Int128.Clamp((Int128)Original.Span - delta, TimelineTickMath.MinimumSpan,
                Math.Min(TimelineTickMath.MaximumSpan, End));
            return new(End - span, span);
        }
        if (part == OverviewPart.Right && RightEnabled)
        {
            span = (long)Int128.Clamp((Int128)Original.Span + delta, TimelineTickMath.MinimumSpan,
                Math.Min(TimelineTickMath.MaximumSpan, Extent - Original.Start));
            return new(Original.Start, span);
        }
        return Original;
    }
}
