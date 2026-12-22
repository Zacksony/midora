using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;

namespace Midora.Desktop.Presentation.Controls;

public sealed class SegmentDragEventArgs : EventArgs
{
    internal SegmentDragEventArgs(SegmentDragPlan plan, long rawDelta) => (Plan, RawDelta) = (plan, rawDelta);
    internal SegmentDragPlan Plan { get; }
    internal long RawDelta { get; }
}

public sealed partial class TimelineSurface
{
    public static readonly DependencyProperty SegmentEditingProperty = DependencyProperty.Register(
        nameof(SegmentEditing), typeof(SegmentEditContext), typeof(TimelineSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            static (owner, _) => ((TimelineSurface)owner).CancelObsoleteSegmentEdit()));
    public static readonly DependencyProperty SegmentPreviewEndProperty = DependencyProperty.Register(
        nameof(SegmentPreviewEnd), typeof(long?), typeof(TimelineSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SegmentEditContext? SegmentEditing
    {
        get => (SegmentEditContext?)GetValue(SegmentEditingProperty);
        set => SetValue(SegmentEditingProperty, value);
    }
    public long? SegmentPreviewEnd
    {
        get => (long?)GetValue(SegmentPreviewEndProperty);
        set => SetValue(SegmentPreviewEndProperty, value);
    }

    public event EventHandler<SegmentDragEventArgs>? SegmentDragCompleted;
    private SegmentDragPlan? _segmentDrag;
    private SegmentDragResult _segmentResult;
    private SegmentEditContext? _stripPlacementContext;
    private SegmentEditGrid _stripPlacementGrid;
    private long _stripPlacementLimit;
    private bool DraggingLocalEnd => _segmentDrag is { IsLocal: true };
    private SegmentEditGrid CaptureSegmentGrid() => new(Math.Max(1, OperationStepTicks), OperationUsesBars, TimeSignatureMap);
    // The two dependency properties can be rebound in either order on a Tab change.
    // Read the end from the same context as the crop; the binding schedules the redraw.
    private long? PianoEnd => SegmentEditing is { PreviewEnd: long end } context
        ? checked(context.Owner.Offset + (end - context.Owner.Start)) : RangeEndTick;

    internal Rect SegmentHandleBounds(TimelineViewport viewport)
    {
        if (SurfaceMode != TimelineSurfaceMode.PianoRoll || SegmentEditing is null || PianoEnd is not long tick
            || MinimumTemplateLength.HasValue || tick < viewport.StartTick || tick > viewport.EndTick)
            return Rect.Empty;
        double header = GetLaneHeaderWidth();
        if (ActualWidth - header < 10) return Rect.Empty;
        double x = header + viewport.TickToX(tick);
        // Leave a full-width seek channel above and the Time Range band below.
        return new(Math.Clamp(x - 5, header, ActualWidth - 10), GetRulerHeight() - TimeRangeBand.Height - 10, 10, 8);
    }

    internal bool StartLocalSegmentEnd(Point point, TimelineViewport viewport)
    {
        if (!CanEdit || SegmentEditing is not { } state || !SegmentHandleBounds(viewport).Contains(point)) return false;
        FreezeEditGesture();
        _segmentDrag = new(state, CaptureSegmentGrid());
        _dragOrigin = point;
        _dragOriginTick = _dragCurrentTick = WorldEditTick(viewport, point.X - GetLaneHeaderWidth());
        _dragActivated = false;
        Cursor = Cursors.SizeWE;
        return true;
    }

    private void CaptureItemDrag(TimelineRenderItem anchor)
    {
        if (SurfaceMode != TimelineSurfaceMode.SegmentStrip)
        {
            CaptureMouse();
            return;
        }
        if (StartStripEdit(anchor, _dragKind, _dragCopyRequested) && IsLoaded && !CaptureMouse()) ClearItemDrag();
    }

    internal bool StartStripEdit(TimelineRenderItem anchor, TimelineItemEditKind kind, bool copy)
    {
        if (CanEdit && SegmentEditing is { } context && Snapshot is { } source && SelectionSnapshot is { } selection)
            _segmentDrag = SegmentDragPlan.ForStrip(context, CaptureSegmentGrid(), source, selection, anchor.Id, kind, copy);
        if (_segmentDrag is not null) return true;
        ClearItemDrag();
        return false;
    }

    private void CancelObsoleteSegmentEdit()
    {
        if (_segmentDrag is null && _stripPlacementContext is null) return;
        if (CanEdit && EditGestureIsCurrent()
            && ReferenceEquals(_segmentDrag?.Context ?? _stripPlacementContext, SegmentEditing)) return;
        ClearCapturedInteraction();
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void ClearSegmentDrag()
    {
        if (_segmentDrag is { } plan)
        {
            _segmentDrag = null;
            plan.Context.PreviewEnd = null;
            _segmentResult = default;
            InvalidateVisual();
        }
        _stripPlacementContext = null;
    }

    private long SegmentRawDelta => _dragCurrentTick - _dragOriginTick;

    private void UpdateSegmentDrag()
    {
        if (_segmentDrag is not { } plan) return;
        _segmentResult = plan.Resolve(SegmentRawDelta);
        if (plan.Kind == TimelineItemEditKind.ResizeEnd && plan.Selection is not { Count: > 1 }
            && plan.Anchor.SegmentId == plan.Context.Owner.SegmentId && _segmentResult.IsValid)
            plan.Context.PreviewEnd = plan.Anchor.Start + _segmentResult.AnchorLength;
        Cursor = !_segmentResult.IsValid ? Cursors.No
            : plan.Kind == TimelineItemEditKind.Move ? Cursors.SizeAll : Cursors.SizeWE;
        InvalidateVisual();
    }

    internal void UpdateLocalSegmentEnd(Point point, TimelineViewport viewport)
    {
        if (!DraggingLocalEnd) return;
        _dragActivated |= Math.Abs(point.X - _dragOrigin.X) >= 3;
        if (!_dragActivated) return;
        _hoverPoint = point;
        _dragCurrentTick = WorldEditTick(viewport, point.X - GetLaneHeaderWidth());
        UpdateSegmentDrag();
    }

    internal void FinishSegmentDrag(Point point, TimelineViewport viewport)
    {
        if (_segmentDrag is not { } plan) return;
        if (!CanEdit || !EditGestureIsCurrent() || !ReferenceEquals(plan.Context, SegmentEditing))
        {
            CancelObsoleteSegmentEdit();
            return;
        }
        if (plan.IsLocal) UpdateLocalSegmentEnd(point, viewport);
        else UpdateCapturedItemDrag(point, viewport);
        if (!_dragActivated && !plan.IsLocal)
        {
            // The normal pointer-up path handles Ctrl+click and plain collapse.
            return;
        }
        long raw = SegmentRawDelta;
        bool apply = _dragActivated && _segmentResult.IsValid && _segmentResult.Delta != 0;
        ClearItemDrag();
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (apply) SegmentDragCompleted?.Invoke(this, new(plan, raw));
    }

    private void DrawSegmentEnd(DrawingContext context, TimelineViewport viewport, double header, double ruler)
    {
        if (SegmentEditing is not { } state) return;
        if (SurfaceMode == TimelineSurfaceMode.SegmentStrip)
        {
            if (state.PreviewEnd is not long absolute || _segmentDrag is not null) return;
            double left = header + Math.Clamp(viewport.TickToX(state.Owner.Start), -2, viewport.Width + 2);
            double right = header + Math.Clamp(viewport.TickToX(absolute), -2, viewport.Width + 2);
            if (right > left)
                context.DrawRectangle(null, _dragPreviewPen, new(left, ruler + 2,
                    right - left, Math.Max(2, viewport.Height - 4)));
            return;
        }

        if (SurfaceMode != TimelineSurfaceMode.PianoRoll) return;
        Rect bounds = SegmentHandleBounds(viewport);
        if (!bounds.IsEmpty && PianoEnd is long tick)
        {
            double x = header + viewport.TickToX(tick);
            context.DrawLine(_infoPen, new(x, ruler), new(x, ruler + viewport.Height));
            DrawMarkerCap(context, TemplateTimelineMarker.TemplateEnd, bounds, x,
                _penInfoBrush!, VisualTreeHelper.GetDpi(this));
        }
        if (DraggingLocalEnd && _dragActivated) DrawSegmentDelta(context);
    }

    private void DrawSegmentDelta(DrawingContext context)
    {
        var value = _segmentResult;
        string status = !value.IsValid ? " · Invalid" : value.AtNextSegment ? " · Next Segment" : "";
        string action = _segmentDrag is { Copy: true } ? "Copy · " : "";
        string text = string.Create(CultureInfo.InvariantCulture,
            $"{action}{value.Delta:+0;-0;0} Ticks · Length {value.AnchorLength}{status}");
        DrawDeltaLabel(context, text);
    }

    internal bool StartStripPlacement(long start, Point point)
    {
        if (!CanEdit || SegmentEditing is null || Snapshot is null || start == long.MaxValue) return false;
        Snapshot.GetSegmentPlacementInfo(0, start, out bool occupied, out long next);
        long length = SegmentEditWindow.AvailableLength(start, DefaultCreationLengthTicks, next);
        if (occupied || length == 0) return false;
        FreezeEditGesture();
        _stripPlacementGrid = CaptureSegmentGrid();
        _stripPlacementContext = SegmentEditing;
        _stripPlacementLimit = next;
        _segmentPlacementStartTick = start;
        _segmentPlacementCurrentTick = start + length;
        _segmentPlacementLane = 0;
        _segmentPlacementOrigin = point;
        _segmentPlacementActivated = false;
        InvalidateVisual();
        return true;
    }

    internal void UpdateStripPlacement(Point point, TimelineViewport viewport)
    {
        if (_segmentPlacementStartTick is not long start || _stripPlacementContext is null) return;
        _segmentPlacementActivated |= Math.Abs(point.X - _segmentPlacementOrigin.X) >= 3;
        if (!_segmentPlacementActivated) return;
        long rawEnd = WorldEditTick(viewport, point.X - GetLaneHeaderWidth());
        long length = rawEnd >= _stripPlacementLimit ? _stripPlacementLimit - start
            : Math.Max(1, _stripPlacementGrid.SnapDelta(start, Math.Max(1, rawEnd - start)));
        _segmentPlacementCurrentTick = start + SegmentEditWindow.AvailableLength(start, length, _stripPlacementLimit);
        InvalidateVisual();
    }

    internal void FinishStripPlacement(Point point, TimelineViewport viewport)
    {
        if (_segmentPlacementStartTick is not long start || _stripPlacementContext is not { } state) return;
        UpdateStripPlacement(point, viewport);
        long end = _segmentPlacementCurrentTick;
        bool apply = CanEdit && EditGestureIsCurrent() && ReferenceEquals(state, SegmentEditing) && end > start;
        _segmentPlacementStartTick = null;
        _stripPlacementContext = null;
        _editGestureSource = null;
        _editGestureSelectionRevision = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
        if (apply)
            SegmentPlacementCompleted?.Invoke(this, new(start, end, 0));
    }
}
