using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Controls;

// Fractional key rows in [0, 128]. Row zero is key 127.
public readonly record struct PianoKeyWindow(double FirstLane, double EndLane);

public sealed partial class TimelineSurface
{
    public static readonly DependencyProperty StripGuideProperty = DependencyProperty.Register(
        nameof(StripGuide), typeof(SegmentStripGuide?), typeof(TimelineSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SegmentStripGuide? StripGuide
    {
        get => (SegmentStripGuide?)GetValue(StripGuideProperty);
        set => SetValue(StripGuideProperty, value);
    }

    private static readonly DependencyPropertyKey VisibleKeysPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(VisibleKeys), typeof(PianoKeyWindow), typeof(TimelineSurface),
        new FrameworkPropertyMetadata(default(PianoKeyWindow)));

    public static readonly DependencyProperty VisibleKeysProperty = VisibleKeysPropertyKey.DependencyProperty;
    public PianoKeyWindow VisibleKeys => (PianoKeyWindow)GetValue(VisibleKeysProperty);

    public static readonly DependencyProperty StripKeysProperty = DependencyProperty.Register(
        nameof(StripKeys), typeof(PianoKeyWindow), typeof(TimelineSurface),
        new FrameworkPropertyMetadata(default(PianoKeyWindow), FrameworkPropertyMetadataOptions.AffectsRender));

    public PianoKeyWindow StripKeys
    {
        get => (PianoKeyWindow)GetValue(StripKeysProperty);
        set => SetValue(StripKeysProperty, value);
    }

    private void UpdateVisibleKeys()
    {
        if (SurfaceMode != TimelineSurfaceMode.PianoRoll)
        {
            if (VisibleKeys != default) ClearValue(VisibleKeysPropertyKey);
            return;
        }

        // Use the actual piano surface after row-height DPI rounding and
        // FirstLane coercion, including any partially visible bottom key.
        double rows = (TimelineBodyBottom - GetRulerHeight()) / LaneHeight;
        PianoKeyWindow keys = rows > 0 && ActualWidth > GetLaneHeaderWidth()
            ? new(FirstLane, Math.Min(128, FirstLane + rows))
            : default;
        if (keys != VisibleKeys) SetValue(VisibleKeysPropertyKey, keys);
    }

    private bool RendersSegments => SurfaceMode is TimelineSurfaceMode.Arrangement or TimelineSurfaceMode.SegmentStrip;
    private (TimelineItemEventArgs Item, Point Origin)? _stripDoubleClick;
    private bool _stripDrag;
    internal MidoraId? StripContextItemId { get; private set; }
    internal long? StripContextTick { get; private set; }
    internal long? StripContextSnappedTick { get; private set; }
    internal long? StripContextCursor { get; private set; }

    private void ClearStripContext()
    {
        StripContextItemId = null;
        StripContextTick = StripContextSnappedTick = StripContextCursor = null;
    }

    private void ResetStripInteraction()
    {
        _stripDoubleClick = null;
        _stripDrag = false;
        _marqueeSource = _contextSource = _actionPressSource = null;
        ClearStripContext();
        _visibleSegmentPreviewFallbackFrames.Clear();
        _segmentPreviewDetailTiles.Clear();
        _segmentPreviewDetailedBounds.Clear();
        ClearCapturedInteraction();
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    // Leave room for a body even at low zoom. At sub-grip widths the whole
    // item is a body; zoom in or use the selection tools to drag an end.
    private double GripWidth(double width) => SurfaceMode != TimelineSurfaceMode.SegmentStrip
        ? TimelineToolPolicy.DirectEditEdgeTolerancePixels
        : width < 6 ? 0 : Math.Min(TimelineToolPolicy.DirectEditEdgeTolerancePixels, width / 3);

    private bool OnStripGrip(TimelineRenderItem item, TimelineViewport viewport, double x)
    {
        double left = viewport.TickToX(item.StartTick), right = viewport.TickToX(item.EndTick);
        double width = GripWidth(right - left);
        return width > 0 && (Math.Abs(x - left) <= width || Math.Abs(x - right) <= width);
    }

    internal TimelineItemEventArgs? ResolveStripClick(Point point, TimelineViewport viewport,
        int clickCount, ModifierKeys modifiers)
    {
        if (SurfaceMode != TimelineSurfaceMode.SegmentStrip || Snapshot is not { } snapshot
            || ToolMode is not (TimelineToolMode.Draw or TimelineToolMode.Select)
            || point.Y < GetRulerHeight() || point.Y >= TimelineBodyBottom
            || point.X < GetLaneHeaderWidth() || point.X >= ActualWidth) return null;
        long tick = viewport.XToContainingTick(point.X - GetLaneHeaderWidth());
        var item = QueryRightClickContextTarget(snapshot, tick, 0, null, default);
        if (item is not { } hit || (clickCount == 2 && CanEdit && SegmentEditing is not null
            && ToolMode == TimelineToolMode.Draw && OnStripGrip(hit, viewport, point.X - GetLaneHeaderWidth())))
            return null;
        return new(hit, tick, 0, modifiers, clickCount == 2);
    }

    private void InvokeStripBody(Point point, TimelineViewport viewport, int clickCount, ModifierKeys modifiers)
    {
        if (ToolMode == TimelineToolMode.Erase) return;
        var item = ResolveStripClick(point, viewport, clickCount, modifiers);
        if (item is null)
        {
            if (clickCount == 1)
                BackgroundInvoked?.Invoke(this, new(viewport.XToContainingTick(point.X - GetLaneHeaderWidth()),
                    0, 0, modifiers, false));
            return;
        }
        if (item.IsDoubleClick)
        {
            if (CaptureMouse()) _stripDoubleClick = (item, point);
            return;
        }
        ItemInvoked?.Invoke(this, item);
    }

    private void DrawSegmentStripGuide(DrawingContext context, TimelineViewport viewport, double header, double ruler)
    {
        if (SurfaceMode != TimelineSurfaceMode.SegmentStrip || StripGuide is not { } guide
            || guide.Start >= viewport.EndTick || guide.End <= viewport.StartTick
            || viewport.Width < 1 || viewport.Height < 1) return;

        var keys = StripKeys;
        if (!(keys.FirstLane >= 0 && keys.FirstLane < keys.EndLane && keys.EndLane <= 128)) return;
        double top = ruler + viewport.Height * (keys.FirstLane / 128);
        double bottom = ruler + viewport.Height * (keys.EndLane / 128);
        if (guide.VisibleEnd > guide.VisibleStart)
        {
            if (guide.VisibleStart >= viewport.EndTick || guide.VisibleEnd <= viewport.StartTick) return;
            // Match the segment body's bounds. Leave offscreen sides outside
            // the clip rather than inventing a vertical edge at the screen.
            double x = header + Math.Max(-1, viewport.TickToX(guide.VisibleStart));
            double end = header + Math.Min(viewport.Width + 1, viewport.TickToX(guide.VisibleEnd));
            Rect bounds = new(Math.Min(x, header + viewport.Width - 1),
                Math.Min(top, ruler + viewport.Height - 1), Math.Max(1, end - x), Math.Max(1, bottom - top));
            if (bounds.Width < 2 || bounds.Height < 2)
                context.DrawRectangle(_penInfoBrush, null, bounds);
            else
                context.DrawRectangle(null, _infoPen, InsetRectangle(bounds, .5));
            return;
        }

        // Only hidden content is visible below. Point from inside the active segment
        // toward the corresponding edge instead of drawing into the neighbouring segment.
        bool before = guide.VisibleStart == guide.Start;
        long boundary = before ? guide.Start : guide.End;
        if (boundary < viewport.StartTick || boundary > viewport.EndTick) return;
        double left = header + Math.Max(0, viewport.TickToX(guide.Start));
        double right = header + Math.Min(viewport.Width, viewport.TickToX(guide.End));
        double x0 = before ? left : right;
        double dx = Math.Min(6, right - left) * (before ? 1 : -1);
        double radius = Math.Min(5, viewport.Height * .5);
        double y = Math.Clamp((top + bottom) * .5, ruler + radius, ruler + viewport.Height - radius);
        context.DrawLine(_infoPen, new(x0, y), new(x0 + dx, y - radius));
        context.DrawLine(_infoPen, new(x0, y), new(x0 + dx, y + radius));
    }
}
