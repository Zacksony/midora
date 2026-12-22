using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Controls;

public sealed partial class TimelineSurface
{
    // Pointer, viewport and operation grid form one gesture. Preview never updates a binding.
    private sealed class RulerDrag(Point point, TimelineViewport view, double header, bool editCursor,
        TimeRangeEdit? edit)
    {
        internal readonly Point Origin = point;
        internal readonly long Anchor = view.XToTick(point.X - header);
        internal readonly bool EditCursor = editCursor;
        internal readonly TimeRangeEdit? Edit = edit;
        internal bool Moved { get; private set; }
        internal TickRange? Preview { get; private set; }

        internal void Move(Point current)
        {
            if (Edit is not { } range)
            {
                Moved |= PassedGestureThreshold(Origin, current);
                return;
            }

            double dx = current.X - Origin.X;
            Moved |= Math.Abs(dx) >= 3;
            if (!Moved) return;
            // Returning to the press point after a drag is neither a new one-tick
            // range nor a seek. Restore the old preview without publishing it.
            if (range.Part == TimeRangePart.Create && Math.Abs(dx) < 3)
            {
                Preview = null;
                return;
            }
            // A compressed handle may be several pixels away from its real endpoint.
            // Never derive the target time directly from the grip position.
            Preview = range.Part == TimeRangePart.Create
                ? range.Create(Anchor, view.XToTick(current.X - header))
                : range.Adjust(TimelineTickMath.RoundSignedDistance(dx / view.PixelsPerTick));
        }
    }

    private RulerDrag? _rulerDrag;
    internal bool IsEditingTimeRange => _rulerDrag?.Edit is not null;

    private bool SupportsTimeRange => IsTimeRangeSelectionEnabled
        && SurfaceMode is TimelineSurfaceMode.Arrangement or TimelineSurfaceMode.PianoRoll or TimelineSurfaceMode.Conductor;

    private TickRange? CommittedRange =>
        TimeRangeStartTick is long start && TimeRangeEndTick is long end && start >= 0 && end > start
            ? new(start, end) : null;

    private TimeRangePart HitTimeRange(Point point, TimelineViewport view)
    {
        if (!SupportsTimeRange || CommittedRange is not { } range) return TimeRangePart.Create;
        return TimeRangeBand.Project(range, view, GetLaneHeaderWidth(), GetRulerHeight())?.Hit(point)
            ?? TimeRangePart.Create;
    }

    private static Cursor RulerCursor(TimeRangePart part) => part switch
    {
        TimeRangePart.Start or TimeRangePart.End => Cursors.SizeWE,
        TimeRangePart.Body => Cursors.SizeAll,
        _ => Cursors.Arrow
    };

    private void BeginRulerDrag(Point point, TimelineViewport view, double header, ModifierKeys modifiers)
    {
        bool editCursor = (modifiers & ModifierKeys.Control) != 0;
        if (!editCursor && !SupportsTimeRange && SurfaceMode != TimelineSurfaceMode.SegmentStrip)
        {
            RulerClicked?.Invoke(this, new(SnapAbsolute(view.XToTick(point.X - header))));
            return;
        }
        TimeRangeEdit? edit = !editCursor && SupportsTimeRange
            ? new(HitTimeRange(point, view), CommittedRange.GetValueOrDefault(), CaptureSegmentGrid(), ProjectTickOffset)
            : null;
        _rulerDrag = new(point, view, header, editCursor, edit);
        if (IsLoaded && !CaptureMouse()) _rulerDrag = null;
    }

    private void FinishRulerDrag(RulerDrag drag, Point release)
    {
        // MouseUp can carry a newer coordinate than the last MouseMove.
        drag.Move(release);
        CancelRulerDrag();
        if (!drag.Moved)
        {
            if (drag.Edit is null or { Part: TimeRangePart.Create })
                RulerClicked?.Invoke(this, new(SnapAbsolute(drag.Anchor), isEditCursor: drag.EditCursor));
            return;
        }
        if (drag.Preview is { } next && next != CommittedRange)
            TimeRangeSelected?.Invoke(this, new(next.StartTick, next.EndTick));
    }

    internal void CancelRulerDrag()
    {
        if (_rulerDrag is null) return;
        _rulerDrag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    private static void OnTimeRangeChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
        => ((TimelineSurface)owner).CancelRulerDrag();

    private void DrawTimeRangeSelection(DrawingContext context, TimelineViewport viewport,
        Brush info, double header, double ruler)
    {
        if (!SupportsTimeRange || (_rulerDrag?.Preview ?? CommittedRange) is not { } range
            || TimeRangeBand.Project(range, viewport, header, ruler) is not { } band) return;
        context.PushOpacity(0.35);
        context.DrawRectangle(info, null, band.Body);
        context.Pop();
        context.DrawRectangle(info, null, new(band.Body.Left, band.Body.Bottom - 1, band.Body.Width, 1));
        if (!band.Start.IsEmpty) context.DrawRectangle(info, null, band.Start);
        if (!band.End.IsEmpty) context.DrawRectangle(info, null, band.End);
    }
}
