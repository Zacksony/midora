using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;

namespace Midora.Desktop.Presentation.Controls;

/// <summary>
/// A rendered, allocation-bounded timeline overview and horizontal navigator.
/// It deliberately exposes one WPF control rather than one element per musical object.
/// </summary>
public sealed class TimelineOverviewSurface : Control
{
    internal const double BarHeight = 22;

    public static readonly DependencyProperty AxisProperty = DependencyProperty.Register(
        nameof(Axis), typeof(OverviewAxis), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(null, static (d, _) => ((TimelineOverviewSurface)d).ResetNavigation()));

    public OverviewAxis? Axis
    {
        get => (OverviewAxis?)GetValue(AxisProperty);
        set => SetValue(AxisProperty, value);
    }

    public static readonly DependencyProperty SnapshotProperty = DependencyProperty.Register(
        nameof(Snapshot), typeof(TimelineRenderSnapshot), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnOverviewChanged));
    public static readonly DependencyProperty StartTickProperty = DependencyProperty.Register(
        nameof(StartTick), typeof(long), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TickSpanProperty = DependencyProperty.Register(
        nameof(TickSpan), typeof(long), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(3072L, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ExtentEndTickProperty = DependencyProperty.Register(
        nameof(ExtentEndTick), typeof(long), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(3072L, FrameworkPropertyMetadataOptions.AffectsRender, OnOverviewChanged));
    public static readonly DependencyProperty PlaybackCursorTickProperty = DependencyProperty.Register(
        nameof(PlaybackCursorTick), typeof(long?), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EditCursorTickProperty = DependencyProperty.Register(
        nameof(EditCursorTick), typeof(long?), typeof(TimelineOverviewSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private byte[] _noteStartColumns = [];
    private byte[] _eventColumns = [];
    private int[] _density = [];
    private ulong _cachedContentFingerprint;
    private bool _hasCachedOverview;
    private bool _cachedHasDedicatedOverview;
    private long _cachedExtent;
    private int _cachedWidth;
    private int _maximumDensity;
    private readonly object _overviewBuildSync = new();
    private OverviewBuildRequest? _requestedOverviewBuild;
    private Task? _overviewBuildTask;
    private CancellationTokenSource? _activeBuild;
    private bool _startQueued;
    private bool _suspended;
    private long _overviewBuildRevision;
    private OverviewLayout _frozen;
    private OverviewPart _drag;
    private double _downX;
    private OverviewAxis? _activeAxis;
    private (OverviewWindow Window, long Extent)? _lastNavigation;
    internal bool IsNavigating => _drag != OverviewPart.None;
    public event EventHandler? NavigationChanged;
    private Brush? _cachedBorderBrush;
    private Brush? _cachedInfoBrush;
    private Brush? _cachedRedBrush;
    private Pen? _borderPen;
    private Pen? _infoPen;
    private Pen? _playbackCursorPen;
    private Pen? _editCursorPen;

    public TimelineOverviewSurface()
    {
        Height = BarHeight;
        MinHeight = BarHeight;
        Focusable = true;
        Cursor = Cursors.Arrow;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        DataContextChanged += (_, _) => ResetNavigation();
        IsEnabledChanged += (_, _) => { if (!IsEnabled) CancelNavigation(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelNavigation(); };
        Unloaded += (_, _) =>
        {
            _suspended = true;
            ResetNavigation();
            CancelPendingBuild();
        };
        Loaded += (_, _) =>
        {
            _suspended = false;
            InvalidateVisual();
        };
    }

    private static void OnOverviewChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
    {
        var overview = (TimelineOverviewSurface)owner;
        if (args.Property == SnapshotProperty) overview.ResetNavigation();
        else overview._lastNavigation = null;
        if (args.OldValue is TimelineRenderSnapshot oldSnapshot
            && args.NewValue is TimelineRenderSnapshot newSnapshot
            && oldSnapshot.ContentFingerprint == newSnapshot.ContentFingerprint) return;
        // A strip can be rebound to another track. Don't display the previous
        // track's starts (or positions at the old extent) while rebuilding.
        if (overview.Snapshot is { IsSegmentStrip: true }) overview._hasCachedOverview = false;
        overview.CancelPendingBuild();
    }

    private void CancelPendingBuild()
    {
        lock (_overviewBuildSync)
        {
            if (_requestedOverviewBuild is null) return;
            _requestedOverviewBuild = null;
            _ = _activeBuild?.CancelAsync();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new RenderedSurfaceAutomationPeer(this, "TimelineOverviewSurface");

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        _ = UIElementAutomationPeer.CreatePeerForElement(this);
    }

    public TimelineRenderSnapshot? Snapshot
    {
        get => (TimelineRenderSnapshot?)GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
    }

    public long StartTick
    {
        get => (long)GetValue(StartTickProperty);
        set => SetValue(StartTickProperty, Math.Max(0, value));
    }

    public long TickSpan
    {
        get => (long)GetValue(TickSpanProperty);
        set => SetValue(TickSpanProperty, Math.Max(16, value));
    }

    public long ExtentEndTick
    {
        get => (long)GetValue(ExtentEndTickProperty);
        set => SetValue(ExtentEndTickProperty, Math.Max(1, value));
    }

    public long? PlaybackCursorTick
    {
        get => (long?)GetValue(PlaybackCursorTickProperty);
        set => SetValue(PlaybackCursorTickProperty, value);
    }

    public long? EditCursorTick
    {
        get => (long?)GetValue(EditCursorTickProperty);
        set => SetValue(EditCursorTickProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        Brush surface = ResourceBrush("Brush.Surface.1", Color.FromRgb(14, 17, 21));
        Brush border = ResourceBrush("Brush.Border", Color.FromRgb(42, 48, 58));
        Brush info = ResourceBrush("Brush.Info", Color.FromRgb(98, 166, 246));
        Brush red = ResourceBrush("Brush.Red", Color.FromRgb(229, 72, 77));
        Brush eventRed = ResourceBrush("Brush.Overview.Event", Color.FromRgb(74, 47, 52));
        EnsurePens(border, info, red);
        drawingContext.DrawRectangle(surface, _borderPen, new Rect(0, 0, ActualWidth, ActualHeight));
        if (ActualWidth <= 2 || ActualHeight <= 2 || _suspended)
        {
            CancelPendingBuild();
            return;
        }

        OverviewLayout layout = CurrentLayout();
        long extent = layout.Extent;
        RequestOverviewBuild(ContentExtent());
        double cachedContentWidth = _cachedExtent <= 0
            ? 0
            : Math.Max(0, ActualWidth) * Math.Min(1, _cachedExtent / (double)extent);
        if (_hasCachedOverview && Snapshot is not null && _cachedHasDedicatedOverview)
        {
            double lineHeight = Math.Max(1, ActualHeight - 4);
            for (int x = 0; x < _cachedWidth; x++)
            {
                if (_noteStartColumns[x] != 0)
                    DrawOverviewColumn(drawingContext, border, x, cachedContentWidth, lineHeight);
            }
            for (int x = 0; x < _cachedWidth; x++)
            {
                if (_eventColumns[x] != 0)
                    DrawOverviewColumn(drawingContext, eventRed, x, cachedContentWidth, lineHeight);
            }
        }
        else if (_hasCachedOverview && Snapshot is not null && _maximumDensity > 0)
        {
            double plotHeight = Math.Max(1, ActualHeight - 6);
            for (int x = 0; x < _cachedWidth; x++)
            {
                int count = _density[x];
                if (count == 0) continue;
                double height = Math.Max(
                    1,
                    plotHeight * Math.Log2(count + 1) / Math.Log2(_maximumDensity + 1));
                double projectedX = ProjectOverviewColumn(x, cachedContentWidth);
                drawingContext.DrawRectangle(
                    border,
                    null,
                    new Rect(projectedX, ActualHeight - 3 - height, 1, height));
            }
        }

        Rect thumb = layout.Thumb;
        drawingContext.PushOpacity(IsMouseOver ? 0.28 : 0.20);
        drawingContext.DrawRoundedRectangle(info, null, thumb, 2, 2);
        drawingContext.Pop();
        drawingContext.DrawRoundedRectangle(null, _infoPen, thumb, 2, 2);
        if (layout.LeftEnabled)
            drawingContext.DrawLine(_infoPen, new(thumb.Left + 3, thumb.Top + 5), new(thumb.Left + 3, thumb.Bottom - 5));
        if (layout.RightEnabled)
            drawingContext.DrawLine(_infoPen, new(thumb.Right - 3, thumb.Top + 5), new(thumb.Right - 3, thumb.Bottom - 5));
        DrawCursor(drawingContext, PlaybackCursorTick, extent, _playbackCursorPen);
        DrawCursor(drawingContext, EditCursorTick, extent, _editCursorPen);
    }

    private void ResetNavigation()
    {
        _lastNavigation = null;
        CancelNavigation();
    }

    private OverviewLayout CurrentLayout()
    {
        var window = new OverviewWindow(StartTick, TickSpan);
        // When initially zoomed out beyond the content, keep the empty space
        // after release. Otherwise the new thumb snaps back to full width.
        long extent = IsNavigating ? _frozen.Extent
            : _lastNavigation is { } last && last.Window == window ? last.Extent : ContentExtent();
        return new(window, extent, ActualWidth, ActualHeight);
    }

    private void SetPointer(OverviewPart part) =>
        Cursor = part is OverviewPart.Left or OverviewPart.Right ? Cursors.SizeWE : Cursors.Arrow;

    internal bool BeginNavigation(Point point)
    {
        if (IsNavigating || _suspended || !IsEnabled || ActualWidth <= 2 || ActualHeight <= 2) return false;
        _frozen = CurrentLayout();
        var part = _frozen.Hit(point);
        if (part == OverviewPart.None) return false;
        _activeAxis = Axis;
        _activeAxis?.Begin(CancelNavigation);
        _drag = part;
        _downX = point.X;
        SetPointer(part);
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        if (part == OverviewPart.Track) UpdateNavigation(point.X);
        return true;
    }

    internal void UpdateNavigation(double x)
    {
        if (!IsNavigating) return;
        var next = _frozen.Drag(_drag, _downX, x);
        if (_activeAxis is { } axis) axis.Preview(next);
        else SetLocalWindow(next);
    }

    private void SetLocalWindow(OverviewWindow next)
    {
        SetCurrentValue(TickSpanProperty, next.Span);
        SetCurrentValue(StartTickProperty, next.Start);
    }

    internal void CancelNavigation() => FinishNavigation(false);

    internal void FinishNavigation(bool commit)
    {
        if (!IsNavigating) return;
        var axis = _activeAxis;
        _activeAxis = null;
        _drag = OverviewPart.None;
        try
        {
            if (axis is not null) axis.End(commit);
            else if (!commit) SetLocalWindow(_frozen.Original);
            if (commit && _frozen.Extent > ContentExtent())
                _lastNavigation = (axis?.Committed ?? new(StartTick, TickSpan), _frozen.Extent);
        }
        finally
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            SetPointer(OverviewPart.None);
            InvalidateVisual();
            NavigationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (!BeginNavigation(e.GetPosition(this))) return;
        if (!CaptureMouse()) CancelNavigation();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point point = e.GetPosition(this);
        if (!IsNavigating)
        {
            SetPointer(CurrentLayout().Hit(point));
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed) UpdateNavigation(point.X);
        else CancelNavigation();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsNavigating) return;
        UpdateNavigation(e.GetPosition(this).X);
        FinishNavigation(true);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        CancelNavigation();
        base.OnLostMouseCapture(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape || !IsNavigating) return;
        CancelNavigation();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        if (IsNavigating || e.Delta == 0) return;
        long delta = Math.Max(1, TickSpan / 8);
        var next = new OverviewWindow(Math.Clamp(TimelineTickMath.Pan(StartTick, e.Delta > 0 ? -delta : delta),
            0, long.MaxValue - TickSpan), TickSpan);
        if (Axis is { } axis) axis.Set(next);
        else SetLocalWindow(next);
    }

    private long ContentExtent() => Math.Max(1, ExtentEndTick);

    private void RequestOverviewBuild(long extent)
    {
        int width = Math.Max(0, (int)Math.Ceiling(ActualWidth));
        TimelineRenderSnapshot? snapshot = Snapshot;
        ulong fingerprint = snapshot?.ContentFingerprint ?? 0;
        if (_hasCachedOverview
            && fingerprint == _cachedContentFingerprint
            && extent == _cachedExtent
            && width == _cachedWidth)
        {
            CancelPendingBuild();
            return;
        }
        if (snapshot is null)
        {
            CancelPendingBuild();
            return;
        }
        lock (_overviewBuildSync)
        {
            if (_requestedOverviewBuild is { } requested
                && requested.Fingerprint == fingerprint
                && requested.Extent == extent
                && requested.Width == width)
            {
                return;
            }
            long revision = checked(++_overviewBuildRevision);
            _ = _activeBuild?.CancelAsync();
            _requestedOverviewBuild = new(snapshot, fingerprint, extent, width, revision);
            if (_overviewBuildTask is not null || _startQueued) return;
            _startQueued = true;
        }
        // Render gets the first chance to enqueue visible tiles, even when
        // the overview is arranged before the piano or velocity surface.
        _ = Dispatcher.InvokeAsync(() =>
        {
            lock (_overviewBuildSync)
            {
                _startQueued = false;
                if (_requestedOverviewBuild is not null && _overviewBuildTask is null)
                    _overviewBuildTask = Task.Run(ProcessOverviewBuildQueue);
            }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task ProcessOverviewBuildQueue()
    {
        while (true)
        {
            OverviewBuildRequest request;
            using var active = new CancellationTokenSource();
            lock (_overviewBuildSync)
            {
                if (_requestedOverviewBuild is not { } pending)
                {
                    _overviewBuildTask = null;
                    return;
                }
                request = pending;
                _activeBuild = active;
            }
            try
            {
                await TimelineRasterCache.Shared.WaitForVisibleWorkAsync(active.Token).ConfigureAwait(false);
                OverviewBuildResult? result = BuildOverview(request, active.Token);
                if (result is not null && !Dispatcher.HasShutdownStarted)
                {
                    await Dispatcher.InvokeAsync(() => PublishOverview(result),
                        System.Windows.Threading.DispatcherPriority.Background, active.Token).Task.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted) { }
            lock (_overviewBuildSync)
            {
                _activeBuild = null;
                if (_requestedOverviewBuild?.Revision == request.Revision)
                    _requestedOverviewBuild = null;
                if (_requestedOverviewBuild is null)
                {
                    _overviewBuildTask = null;
                    return;
                }
            }
        }
    }

    private static OverviewBuildResult? BuildOverview(OverviewBuildRequest request, CancellationToken token)
    {
        try
        {
            byte[] notes = new byte[request.Width];
            byte[] events = new byte[request.Width];
            int[] density = new int[request.Width];
            int maximumDensity = 0;
            if (request.Snapshot is not null && request.Width != 0)
            {
                if (request.Snapshot.HasDedicatedOverview)
                {
                    request.Snapshot.AccumulateOverviewChannels(
                        request.Extent,
                        notes,
                        events,
                        token);
                }
                else
                {
                    request.Snapshot.AccumulateOverviewDensity(request.Extent, density, token);
                    for (int x = 0; x < density.Length; x++)
                        maximumDensity = Math.Max(maximumDensity, density[x]);
                }
            }
            token.ThrowIfCancellationRequested();
            return new(
                request,
                notes,
                events,
                density,
                maximumDensity,
                request.Snapshot?.HasDedicatedOverview == true);
        }
        catch (Exception)
        {
            // Overview rendering is cache-only presentation work. Keep the last
            // complete frame; semantic editing and hit testing remain independent.
            return null;
        }
    }

    private void PublishOverview(OverviewBuildResult result)
    {
        if (_suspended || Snapshot?.ContentFingerprint != result.Request.Fingerprint
            || result.Request.Extent != ContentExtent()
            || result.Request.Width != (int)Math.Ceiling(ActualWidth)) return;
        lock (_overviewBuildSync)
        {
            if (_requestedOverviewBuild?.Revision != result.Request.Revision) return;
        }
        _noteStartColumns = result.NoteStartColumns;
        _eventColumns = result.EventColumns;
        _density = result.Density;
        _maximumDensity = result.MaximumDensity;
        _cachedHasDedicatedOverview = result.HasDedicatedOverview;
        _hasCachedOverview = true;
        _cachedContentFingerprint = result.Request.Fingerprint;
        _cachedExtent = result.Request.Extent;
        _cachedWidth = result.Request.Width;
        InvalidateVisual();
    }

    private void DrawOverviewColumn(
        DrawingContext context,
        Brush brush,
        int sourceColumn,
        double projectedWidth,
        double lineHeight) => context.DrawRectangle(
            brush,
            null,
            new Rect(ProjectOverviewColumn(sourceColumn, projectedWidth), 2, 1, lineHeight));

    private double ProjectOverviewColumn(int sourceColumn, double projectedWidth) =>
        _cachedWidth <= 0 || projectedWidth <= 0
            ? 0
            : Math.Clamp(
                Math.Floor(sourceColumn * projectedWidth / _cachedWidth),
                0,
                Math.Max(0, ActualWidth - 1));

    private sealed record OverviewBuildRequest(
        TimelineRenderSnapshot? Snapshot,
        ulong Fingerprint,
        long Extent,
        int Width,
        long Revision);

    private sealed record OverviewBuildResult(
        OverviewBuildRequest Request,
        byte[] NoteStartColumns,
        byte[] EventColumns,
        int[] Density,
        int MaximumDensity,
        bool HasDedicatedOverview);

    private void DrawCursor(DrawingContext context, long? tick, long extent, Pen? pen)
    {
        if (tick is not long value || value < 0 || value > extent || pen is null) return;
        double contentWidth = Math.Max(0, ActualWidth - 2);
        if (contentWidth <= 0) return;
        double rawX = 1 + value / (double)extent * contentWidth;
        double x = Math.Clamp(Math.Floor(rawX) + 0.5, 1.5, Math.Max(1.5, ActualWidth - 1.5));
        context.DrawLine(pen, new Point(x, 1), new Point(x, Math.Max(1, ActualHeight - 1)));
    }

    private void EnsurePens(Brush border, Brush info, Brush red)
    {
        if (ReferenceEquals(border, _cachedBorderBrush)
            && ReferenceEquals(info, _cachedInfoBrush)
            && ReferenceEquals(red, _cachedRedBrush)) return;
        _cachedBorderBrush = border;
        _cachedInfoBrush = info;
        _cachedRedBrush = red;
        _borderPen = new Pen(border, 1);
        _infoPen = new Pen(info, 1);
        _playbackCursorPen = new Pen(red, 1);
        _editCursorPen = new Pen(info, 1)
        {
            DashStyle = DashStyles.Dash
        };
        if (_borderPen.CanFreeze) _borderPen.Freeze();
        if (_infoPen.CanFreeze) _infoPen.Freeze();
        if (_playbackCursorPen.CanFreeze) _playbackCursorPen.Freeze();
        if (_editCursorPen.CanFreeze) _editCursorPen.Freeze();
    }

    private static Brush ResourceBrush(string key, Color fallback)
    {
        Brush value = Application.Current?.TryFindResource(key) as Brush
            ?? new SolidColorBrush(fallback);
        if (value.CanFreeze && !value.IsFrozen)
        {
            value = value.Clone();
            value.Freeze();
        }
        return value;
    }
}
