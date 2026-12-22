using System.Windows;
using System.Windows.Media;

namespace Midora.Desktop.Presentation.Controls;

/// <summary>
/// Lightweight playback cursor layer.  Keeping the high-frequency cursor out of
/// TimelineSurface prevents every timer tick from rebuilding notes, events, grids,
/// and tile composition.
/// </summary>
public sealed class TimelinePlaybackCursorOverlay : FrameworkElement
{
    private Brush? _cachedCursorBrush;
    private Pen? _cachedCursorPen;
    private Pen? _editPen;

    public static readonly DependencyProperty EditCursorTickProperty = DependencyProperty.Register(
        nameof(EditCursorTick), typeof(long?), typeof(TimelinePlaybackCursorOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public long? EditCursorTick
    {
        get => (long?)GetValue(EditCursorTickProperty);
        set => SetValue(EditCursorTickProperty, value);
    }

    public static readonly DependencyProperty StartTickProperty = DependencyProperty.Register(
        nameof(StartTick),
        typeof(long),
        typeof(TimelinePlaybackCursorOverlay),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TickSpanProperty = DependencyProperty.Register(
        nameof(TickSpan),
        typeof(long),
        typeof(TimelinePlaybackCursorOverlay),
        new FrameworkPropertyMetadata(1L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlaybackCursorTickProperty = DependencyProperty.Register(
        nameof(PlaybackCursorTick),
        typeof(long?),
        typeof(TimelinePlaybackCursorOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SurfaceModeProperty = DependencyProperty.Register(
        nameof(SurfaceMode),
        typeof(TimelineSurfaceMode),
        typeof(TimelinePlaybackCursorOverlay),
        new FrameworkPropertyMetadata(
            TimelineSurfaceMode.General,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LaneHeaderWidthOverrideProperty = DependencyProperty.Register(
        nameof(LaneHeaderWidthOverride),
        typeof(double),
        typeof(TimelinePlaybackCursorOverlay),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender),
        value => double.IsNaN((double)value) || (double.IsFinite((double)value) && (double)value >= 0));

    public double LaneHeaderWidthOverride
    {
        get => (double)GetValue(LaneHeaderWidthOverrideProperty);
        set => SetValue(LaneHeaderWidthOverrideProperty, value);
    }

    public TimelinePlaybackCursorOverlay()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public long StartTick
    {
        get => (long)GetValue(StartTickProperty);
        set => SetValue(StartTickProperty, value);
    }

    public long TickSpan
    {
        get => (long)GetValue(TickSpanProperty);
        set => SetValue(TickSpanProperty, value);
    }

    public long? PlaybackCursorTick
    {
        get => (long?)GetValue(PlaybackCursorTickProperty);
        set => SetValue(PlaybackCursorTickProperty, value);
    }

    public TimelineSurfaceMode SurfaceMode
    {
        get => (TimelineSurfaceMode)GetValue(SurfaceModeProperty);
        set => SetValue(SurfaceModeProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (TickSpan <= 0 || StartTick < 0 || StartTick == long.MaxValue) return;
        long span = Math.Min(TickSpan, long.MaxValue - StartTick);
        double headerWidth = !double.IsNaN(LaneHeaderWidthOverride) ? LaneHeaderWidthOverride : SurfaceMode switch
        {
            TimelineSurfaceMode.Arrangement => TimelineSurface.ArrangementLaneHeaderWidth,
            TimelineSurfaceMode.PianoRoll => 52,
            TimelineSurfaceMode.EventLanes => 52,
            TimelineSurfaceMode.Conductor => 130,
            TimelineSurfaceMode.Velocity => 52,
            _ => 0
        };
        double rulerHeight = SurfaceMode switch { TimelineSurfaceMode.General => 0, TimelineSurfaceMode.Arrangement => 32, _ => 24 };
        double contentWidth = Math.Max(0, ActualWidth - headerWidth);
        if (contentWidth <= 0 || ActualHeight <= rulerHeight)
        {
            return;
        }
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Draw(PlaybackCursorTick, false);
        Draw(EditCursorTick, true);

        void Draw(long? position, bool edit)
        {
            if (position is not long tick || tick < StartTick || tick - StartTick >= span) return;
            double x = PixelCenter(headerWidth, contentWidth, (tick - StartTick) * (contentWidth / span), dpi);
            drawingContext.DrawLine(edit ? GetEditPen() : GetCursorPen(),
                new Point(x, rulerHeight), new Point(x, ActualHeight));
        }
    }

    internal static double PixelCenter(double header, double width, double distance, double dpi)
    {
        double first = Math.Round(header * dpi);
        double last = Math.Max(first, Math.Round((header + width) * dpi) - 1);
        return (Math.Clamp(Math.Round((header + distance) * dpi), first, last) + .5) / dpi;
    }

    private static readonly Brush FallbackInfo = FrozenInfo();
    private static Brush FrozenInfo()
    {
        SolidColorBrush brush = new(Color.FromRgb(98, 166, 246));
        brush.Freeze();
        return brush;
    }

    private Pen GetEditPen()
    {
        var info = TryFindResource("Brush.Info") as Brush ?? FallbackInfo;
        if (_editPen is null || !ReferenceEquals(_editPen.Brush, info))
        {
            _editPen = new Pen(info, 1) { DashStyle = DashStyles.Dash, DashCap = PenLineCap.Flat };
            if (_editPen.CanFreeze) _editPen.Freeze();
        }
        return _editPen;
    }

    private Pen GetCursorPen()
    {
        Brush brush = TryFindResource("Brush.Red") as Brush
            ?? Brushes.IndianRed;
        if (ReferenceEquals(_cachedCursorBrush, brush) && _cachedCursorPen is not null)
        {
            return _cachedCursorPen;
        }
        Pen pen = new(brush, 1);
        if (pen.CanFreeze)
        {
            pen.Freeze();
        }
        _cachedCursorBrush = brush;
        _cachedCursorPen = pen;
        return pen;
    }
}
