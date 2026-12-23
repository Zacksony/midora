using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop.Presentation.Rendering;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Controls;

public sealed class TrackOnionIndicators(IReadOnlyList<MidoraId> manual, IReadOnlySet<MidoraId> shown, bool enabled, string mode)
{
    public static readonly TrackOnionIndicators Empty = new([], new HashSet<MidoraId>(), false, "Manual");
    private readonly HashSet<MidoraId> _manual = [.. manual];
    public bool IsChecked(MidoraId id) => _manual.Contains(id);
    public bool IsShown(MidoraId id) => shown.Contains(id);
    public string ModeLabel { get; } = enabled ? mode : "Off";
    public string Status => "Onion: " + ModeLabel;
}

public enum TrackHeaderAction { Clear, Select, Toggle, Navigate, ToggleSource, OpenChip, Mute, Solo, Group, Properties }
public sealed class TrackHeaderRequest(TrackHeaderRows rows, int lane, TrackHeaderAction action) : EventArgs
{
    public TrackHeaderRows Rows { get; } = rows;
    public int Lane { get; } = lane;
    public TrackHeaderAction Action { get; } = action;
    public Point? MenuPosition { get; init; }
    public ModifierKeys Modifiers { get; init; }
}

// Shares header rendering and drop resolution with Arrangement, not the content timeline.
public sealed class SegmentTrackHeaders : FrameworkElement
{
    public const double Header = 32;
    private const double SourcesWidth = 30;
    public static readonly DependencyProperty SourceOnBrushProperty = DependencyProperty.Register(nameof(SourceOnBrush),
        typeof(Brush), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty SourceOffBrushProperty = DependencyProperty.Register(nameof(SourceOffBrush),
        typeof(Brush), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render));
    public Brush? SourceOnBrush { get => (Brush?)GetValue(SourceOnBrushProperty); set => SetValue(SourceOnBrushProperty, value); }
    public Brush? SourceOffBrush { get => (Brush?)GetValue(SourceOffBrushProperty); set => SetValue(SourceOffBrushProperty, value); }
    public static readonly DependencyProperty RowHeightProperty = DependencyProperty.Register(nameof(RowHeight),
        typeof(double), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(56d, Render,
            static (d, _) =>
            {
                var pane = (SegmentTrackHeaders)d;
                pane.ResetInput();
                pane.UpdateMetrics(false);
            }), value => (double)value is >= 28 and <= 112);
    public double RowHeight { get => (double)GetValue(RowHeightProperty); set => SetValue(RowHeightProperty, value); }
    public void AdjustVerticalZoom(bool zoomIn) =>
        SetCurrentValue(RowHeightProperty, TrackHeaderLayout.Zoom(RowHeight, zoomIn));
    private readonly TrackHeaderLayout _layout = new();
    private readonly TrackHeaderPainter _painter;
    private const FrameworkPropertyMetadataOptions Render = FrameworkPropertyMetadataOptions.AffectsRender;
    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows),
        typeof(TrackHeaderRows), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render, UpdateLayoutState));
    public static readonly DependencyProperty OwnerTrackProperty = DependencyProperty.Register(nameof(OwnerTrack),
        typeof(MidoraId?), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render, UpdateLayoutState));
    public static readonly DependencyProperty SelectedTrackProperty = DependencyProperty.Register(nameof(SelectedTrack),
        typeof(MidoraId?), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty SelectedTrackIdsProperty = TimelineSurface.SelectedTrackIdsProperty
        .AddOwner(typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render));
    public IReadOnlySet<MidoraId>? SelectedTrackIds
    {
        get => (IReadOnlySet<MidoraId>?)GetValue(SelectedTrackIdsProperty);
        set => SetValue(SelectedTrackIdsProperty, value);
    }
    public static readonly DependencyProperty ConductorSelectedProperty = DependencyProperty.Register(nameof(ConductorSelected),
        typeof(bool), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(false, Render));
    public static readonly DependencyProperty SourcesProperty = DependencyProperty.Register(nameof(Sources),
        typeof(TrackOnionIndicators), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(TrackOnionIndicators.Empty, Render));
    public static readonly DependencyProperty ScrollPositionProperty = DependencyProperty.Register(nameof(ScrollPosition),
        typeof(double), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(0d, Render, OnScroll));
    private static readonly DependencyPropertyKey MaximumKey = DependencyProperty.RegisterReadOnly(nameof(Maximum),
        typeof(double), typeof(SegmentTrackHeaders), new PropertyMetadata(0d));
    private static readonly DependencyPropertyKey PageKey = DependencyProperty.RegisterReadOnly(nameof(Page),
        typeof(double), typeof(SegmentTrackHeaders), new PropertyMetadata(1d));
    public static readonly DependencyProperty MaximumProperty = MaximumKey.DependencyProperty;
    public static readonly DependencyProperty PageProperty = PageKey.DependencyProperty;

    public TrackHeaderRows? Rows { get => (TrackHeaderRows?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public MidoraId? OwnerTrack { get => (MidoraId?)GetValue(OwnerTrackProperty); set => SetValue(OwnerTrackProperty, value); }
    public MidoraId? SelectedTrack { get => (MidoraId?)GetValue(SelectedTrackProperty); set => SetValue(SelectedTrackProperty, value); }
    public bool ConductorSelected { get => (bool)GetValue(ConductorSelectedProperty); set => SetValue(ConductorSelectedProperty, value); }
    public TrackOnionIndicators Sources { get => (TrackOnionIndicators)GetValue(SourcesProperty); set => SetValue(SourcesProperty, value); }
    public double ScrollPosition { get => (double)GetValue(ScrollPositionProperty); set => SetValue(ScrollPositionProperty, value); }
    public double Maximum => (double)GetValue(MaximumProperty);
    public double Page => (double)GetValue(PageProperty);
    public event EventHandler<TrackHeaderRequest>? Requested;
    public event EventHandler<TimelineLaneHeaderReorderEventArgs>? ReorderCompleted;
    public static readonly DependencyProperty CanEditProperty = DependencyProperty.Register(nameof(CanEdit),
        typeof(bool), typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(true, Render,
            static (owner, args) => { if (args.NewValue is false) ((SegmentTrackHeaders)owner).ResetInput(); }));
    public bool CanEdit { get => (bool)GetValue(CanEditProperty); set => SetValue(CanEditProperty, value); }
    public IReadOnlyList<TimelineLaneState>? Monitoring { get => (IReadOnlyList<TimelineLaneState>?)GetValue(MonitoringProperty); set => SetValue(MonitoringProperty, value); }
    public static readonly DependencyProperty MonitoringProperty = TimelineSurface.MonitoringProperty
        .AddOwner(typeof(SegmentTrackHeaders), new FrameworkPropertyMetadata(null, Render));

    internal enum Part { None, Empty, Body, Source, Chip, Monitoring, Brace }
    internal readonly record struct Hit(Part Part, int Lane, TimelineLaneHeaderCommand Command = default);
    private Hit _hover, _pressed, _previousClick;
    private Point _origin;
    private int _chipLane = -1;
    private Rect _chipBounds;
    private double _chipDpi;
    private bool _double, _right;
    private ModifierKeys _modifiers;
    private TrackHeaderDrag? _drag;
    private MidoraId? _menuGroup;
    private int _wheel;
    private bool _reveal = true;

    public SegmentTrackHeaders()
    {
        _painter = new(this);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Loaded += (_, _) => UpdateMetrics(reveal: true);
        Unloaded += (_, _) => ResetInput();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) UpdateMetrics(reveal: true);
            else ResetInput();
        };
    }

    private static void UpdateLayoutState(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (SegmentTrackHeaders)d;
        view.ResetInput();
        view.UpdateMetrics(e.Property == OwnerTrackProperty || e.OldValue is null);
    }

    private static void OnScroll(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var pane = (SegmentTrackHeaders)d;
        pane._chipLane = -1;
        if (pane._drag is { Activated: true } drag) pane.MovePointer(drag.Pointer);
        else pane.ResetInput();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _chipLane = -1;
        UpdateMetrics(false);
    }

    internal void UpdateMetrics(bool reveal)
    {
        _reveal |= reveal;
        _layout.Update(Rows, RowHeight);
        double height = Math.Max(0, ActualHeight - Header);
        if (height == 0 || Rows is not { } rows) return;
        SetValue(PageKey, (double)_layout.CountVisible(0, height, false));
        // At the bottom, keep a real blank target for New / Paste even when
        // the pane height is an exact multiple of the row height.
        SetValue(MaximumKey, (double)_layout.MaximumFirstLane(Math.Max(RowHeight, height - 20)));
        double position = Math.Min(Maximum, ScrollPosition);
        if (_reveal && OwnerTrack is { } id)
        {
            for (int i = 0; i < rows.ArrangementLanes.Count; i++)
                if (rows.ArrangementLanes[i].ObjectId == id)
                {
                    if (i < position || i >= position + Page)
                        position = Math.Clamp(i - Math.Floor(Page / 2), 0, Maximum);
                    break;
                }
            _reveal = false;
        }
        SetCurrentValue(ScrollPositionProperty, position);
    }

    private TrackHeaderView View(TrackHeaderRows rows)
    {
        int first = (int)Math.Clamp(Math.Round(ScrollPosition), 0, Maximum);
        return new(rows, _layout, Math.Max(0, ActualWidth - SourcesWidth), Header, first,
            _layout.CountVisible(first, ActualHeight - Header, true), RowHeight, TimelineSurfaceMode.Arrangement);
    }

    private static Rect SourceButton(TrackHeaderView view, int lane) =>
        new(view.Width + (SourcesWidth - 24) / 2, view.RowTop(lane) + (view.RowHeight(lane) - 22) / 2, 24, 22);

    internal Hit HitAt(Point p)
    {
        if (Rows is not { } rows || p.Y < Header || p.Y >= ActualHeight || p.X < 0 || p.X >= ActualWidth)
            return default;
        var v = View(rows);
        if (rows.ArrangementLanes.Count == 0 || v.First >= rows.ArrangementLanes.Count
            || p.Y - Header >= _layout.Offsets[^1] - _layout.Offsets[v.First]) return new(Part.Empty, -1);
        int lane = _layout.FindLane(v.First, v.End, p.Y - Header);
        var row = rows.ArrangementLanes[lane];
        if (p.X >= v.Width)
            return row.ObjectId is { } id && id != OwnerTrack &&
                row.Kind is ArrangementLaneKind.LogicalTrack or ArrangementLaneKind.PureMidiTrack &&
                SourceButton(v, lane).Contains(p) ? new(Part.Source, lane) : default;
        if (row.IsSharedGroup && p.X < 13) return new(Part.Brace, lane);
        if (TrackHeaderPainter.TryGetArrangementLaneCommand(rows, v.Width, p.X, lane, out var command)) return new(Part.Monitoring, lane, command);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_chipLane != lane || dpi != _chipDpi)
        {
            _painter.TryGetArrangementSecondaryChipBounds(v, lane, out _, out _chipBounds);
            _chipLane = lane;
            _chipDpi = dpi;
        }
        if (_chipBounds.Contains(p)) return new(Part.Chip, lane);
        return new(Part.Body, lane);
    }

    public void CancelTrackHeaderGesture() => ResetInput();

    public void HighlightContextGroup(MidoraId? group)
    {
        _menuGroup = group;
        InvalidateVisual();
    }

    private void ResetInput()
    {
        _drag?.Stop();
        _drag = null;
        _chipLane = -1;
        _hover = _pressed = _previousClick = default;
        Cursor = Cursors.Arrow;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    internal void BeginPress(Point point, int clickCount, bool right = false, ModifierKeys modifiers = ModifierKeys.None)
    {
        _drag?.Stop();
        _drag = null;
        _origin = point;
        _pressed = HitAt(point);
        _right = right;
        _modifiers = modifiers;
        _double = clickCount == 2 && _pressed.Part == Part.Body && _previousClick == _pressed;
        _previousClick = default;
        if (!right && CanEdit && _pressed.Part is Part.Body or Part.Brace &&
            Rows is { } rows && rows.ArrangementLanes[_pressed.Lane].CanContainSegments)
            _drag = new(rows, _pressed.Lane, _pressed.Part == Part.Brace, point, _painter, ScrollDrag, SelectedTrackIds);
        InvalidateVisual();
    }

    private bool ScrollDrag(int direction)
    {
        if (!CanEdit || !IsMouseCaptured || !IsVisible || _drag is null) return false;
        double next = Math.Clamp(Math.Round(ScrollPosition) + direction, 0, Maximum);
        if (next == ScrollPosition) return false;
        SetCurrentValue(ScrollPositionProperty, next);
        return _drag != null;
    }

    internal void MovePointer(Point point)
    {
        if (_drag is { } drag && Rows is { } rows)
        {
            drag.Move(View(rows), point, ActualHeight, IsMouseCaptured);
            if (drag.Activated)
            {
                _hover = default;
                Cursor = Cursors.SizeNS;
                InvalidateVisual();
                return;
            }
        }
        if (_pressed != default && BeyondClick(point)) _pressed = default;
        Hit hit = HitAt(point);
        if (_hover == hit) return;
        _hover = hit;
        Cursor = hit.Part is Part.Source or Part.Chip ? Cursors.Hand : Cursors.Arrow;
        InvalidateVisual();
    }

    private bool BeyondClick(Point point) =>
        Math.Abs(point.X - _origin.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(point.Y - _origin.Y) >= SystemParameters.MinimumVerticalDragDistance;

    internal void EndPress(Point point, bool right)
    {
        Hit pressed = _pressed;
        var drag = _drag;
        _drag = null;
        _pressed = default;
        if (drag is not null && Rows is { } latest)
            drag.Move(View(latest), point, ActualHeight, false);
        var drop = drag?.Complete(Rows);
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
        if (drag?.Activated == true)
        {
            Cursor = Cursors.Arrow;
            if (CanEdit && !right && drop != null) ReorderCompleted?.Invoke(this, drop);
            return;
        }
        if (pressed == default || pressed != HitAt(point) || Rows is not { } rows || BeyondClick(point)) return;

        TrackHeaderAction? action = pressed.Part switch
        {
            Part.Empty => TrackHeaderAction.Clear,
            Part.Brace => TrackHeaderAction.Group,
            Part.Chip when right && rows.ArrangementLanes[pressed.Lane] is
                { IsSharedGroup: false, SharedGroupId: not null } => TrackHeaderAction.Group,
            Part.Source when !right => TrackHeaderAction.ToggleSource,
            Part.Chip when !right => TrackHeaderAction.OpenChip,
            Part.Monitoring when !right && pressed.Command == TimelineLaneHeaderCommand.Properties => TrackHeaderAction.Properties,
            Part.Monitoring when !right && pressed.Command == TimelineLaneHeaderCommand.ToggleMute => TrackHeaderAction.Mute,
            Part.Monitoring when !right && pressed.Command == TimelineLaneHeaderCommand.ToggleSolo => TrackHeaderAction.Solo,
            Part.Body or Part.Chip or Part.Monitoring when right => TrackHeaderAction.Select,
            Part.Body when _double => TrackHeaderAction.Navigate,
            Part.Body => TrackHeaderAction.Toggle,
            _ => null
        };
        if (action == TrackHeaderAction.Toggle) _previousClick = pressed;
        if (action.HasValue) Requested?.Invoke(this, new(rows, pressed.Lane, action.Value)
            { MenuPosition = right ? point : null, Modifiers = _modifiers });
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (IsMouseCaptured) { ResetInput(); return; }
        Focus();
        BeginPress(e.GetPosition(this), e.ClickCount, e.ChangedButton == MouseButton.Right, Keyboard.Modifiers);
        if (_pressed != default && !CaptureMouse()) ResetInput();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        MovePointer(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (_right == (e.ChangedButton == MouseButton.Right)) EndPress(e.GetPosition(this), _right);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_pressed != default || _drag != null))
        {
            ResetInput();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_pressed != default || _drag != null) ResetInput();
        base.OnLostMouseCapture(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = default;
        InvalidateVisual();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        HandleWheel(e.Delta, Keyboard.Modifiers);
        e.Handled = true;
    }

    internal void HandleWheel(int delta, ModifierKeys keys)
    {
        if (delta == 0) return;
        if ((keys & ModifierKeys.Control) != 0) AdjustVerticalZoom(delta > 0);
        else Scroll(delta);
    }

    internal void Scroll(int delta)
    {
        _wheel += delta;
        int steps = Math.DivRem(_wheel, Mouse.MouseWheelDeltaForOneLine, out _wheel);
        if (steps != 0) SetCurrentValue(ScrollPositionProperty, Math.Clamp(Math.Round(ScrollPosition) - steps, 0, Maximum));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var background = _painter.Brush("Brush.Surface.1", Color.FromRgb(14, 17, 21));
        dc.DrawRectangle(background, null, new Rect(RenderSize));
        if (Rows is not { } rows || ActualWidth <= SourcesWidth || ActualHeight <= Header) return;
        var view = View(rows);
        var text = _painter.Brush("Brush.Text.Primary", Color.FromRgb(241, 243, 245));
        var border = _painter.Brush("Brush.Border", Color.FromRgb(42, 48, 58));
        var info = _painter.Brush("Brush.Info", Color.FromRgb(98, 166, 246));
        var success = _painter.Brush("Brush.Success", Color.FromRgb(88, 196, 135));
        var red = _painter.Brush("Brush.Red", Color.FromRgb(229, 72, 77));
        var indicators = Sources ?? TrackOnionIndicators.Empty;
        dc.PushClip(new RectangleGeometry(new Rect(0, Header, view.Width, ActualHeight - Header)));
        _painter.Draw(dc, view, new(SelectedTrack, ConductorSelected,
            _hover.Part == Part.Body ? _hover.Lane : null, _pressed.Part == Part.Body ? _pressed.Lane : null,
            _hover.Part == Part.Chip ? _hover.Lane : null,
            _hover.Part == Part.Brace ? rows.ArrangementLanes[_hover.Lane].SharedGroupId : null,
            _pressed.Part == Part.Brace ? rows.ArrangementLanes[_pressed.Lane].SharedGroupId : null, _menuGroup, SelectedTrackIds),
            text, border, red, success, _painter.Brush("Brush.Red.Subtle", Color.FromRgb(44, 17, 20)),
            _painter.Brush("Brush.Success.Subtle", Color.FromRgb(16, 37, 27)), Monitoring);
        _drag?.Draw(dc, view);
        dc.Pop();
        dc.DrawRectangle(border, null, new Rect(0, Header - 1, ActualWidth, 1));
        for (int lane = view.First; lane < Math.Min(view.End, rows.ArrangementLanes.Count); lane++)
        {
            var row = rows.ArrangementLanes[lane];
            double y = view.RowTop(lane) + view.RowHeight(lane) / 2;
            if (row.ObjectId is not { } id || row.Kind is not (ArrangementLaneKind.LogicalTrack or ArrangementLaneKind.PureMidiTrack)) continue;
            double x = view.Width + SourcesWidth / 2;
            if (id == OwnerTrack)
            {
                DrawEye(dc, "Fluent.EyeCircle16Filled", info, x, y, 20);
                continue;
            }
            var source = new Hit(Part.Source, lane);
            // VisualBrush reuses the actual Toggle.TrackState template. Neither
            // the command nor the brush retains a row or a track-selection model.
            bool on = indicators.IsChecked(id);
            bool hover = _hover == source;
            bool pressed = _pressed == source && hover && !_right;
            var bounds = SourceButton(view, lane);
            if ((on ? SourceOnBrush : SourceOffBrush) is { } face)
            {
                if (pressed) bounds.Offset(0, 1);
                dc.DrawRectangle(face, null, bounds);
            }
            else
                DrawEye(dc, on ? "Fluent.Eye16Regular" : "Fluent.EyeOff16Regular", on ? red : text, x, y, 16);
            if (hover)
                dc.DrawRoundedRectangle(null, _painter.SourceHoverPen, bounds, 3, 3);
            if (indicators.IsShown(id))
                dc.DrawEllipse(success, null, new Point(x + 10, y - 9), 2.5, 2.5);
        }
    }

    private void DrawEye(DrawingContext dc, string key, Brush color, double x, double y, double size)
    {
        if (TryFindResource(key) is not Geometry icon) return;
        dc.PushTransform(new MatrixTransform(size / 16, 0, 0, size / 16, x - size / 2, y - size / 2));
        dc.DrawGeometry(color, null, icon);
        dc.Pop();
    }
}
