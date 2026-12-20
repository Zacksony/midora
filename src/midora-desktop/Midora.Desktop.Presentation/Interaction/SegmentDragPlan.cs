using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Interaction;

internal readonly record struct SegmentDragResult(
    long Delta, long AnchorLength, bool IsValid, bool AtNextSegment = false);

/// <summary>
/// The selected IDs are the strip's immutable compressed selection, not the
/// editor's notes. Freeze only edit limits. Geometry continues to be queried
/// over the visible interval, even when every Segment on the track is selected.
/// </summary>
internal sealed class SegmentDragPlan
{
    internal readonly SegmentEditContext Context;
    internal readonly SegmentEditWindow Anchor;
    internal readonly SegmentEditGrid Grid;
    internal readonly TimelineItemEditKind Kind;
    internal readonly bool Copy;
    internal readonly TimelineRenderSnapshot? Source;
    internal readonly TimelineSelectionSnapshot? Selection;
    internal bool IsLocal => Source is null;
    private readonly long _minimumStart;
    private readonly long _maximumTrim;
    private readonly long _available;
    private long? _lastMove;
    private bool _canMove;

    internal SegmentDragPlan(SegmentEditContext context, SegmentEditGrid grid)
    {
        Context = context;
        Anchor = context.Owner;
        Grid = grid;
        Kind = TimelineItemEditKind.ResizeEnd;
    }

    private SegmentDragPlan(SegmentEditContext context, SegmentEditGrid grid, TimelineRenderSnapshot source,
        TimelineSelectionSnapshot selection, SegmentEditWindow anchor, TimelineItemEditKind kind, bool copy)
    {
        Context = context;
        Grid = grid;
        Source = source;
        Selection = selection;
        Anchor = anchor;
        Kind = kind;
        Copy = copy;
        _minimumStart = long.MaxValue;
        _available = long.MaxValue;
        foreach (var id in selection.Ids)
        {
            if (kind == TimelineItemEditKind.Move)
            {
                if (!source.TryGetItem(id, out var item) || item.Kind != TimelineItemKind.Segment) return;
                _minimumStart = Math.Min(_minimumStart, item.StartTick);
                _available = Math.Min(_available, long.MaxValue - item.EndTick);
                continue;
            }
            if (!source.TryGetSegmentWindow(id, out var window)) return;
            _minimumStart = Math.Min(_minimumStart, window.Start);
            _maximumTrim = Math.Max(_maximumTrim, window.Length - grid.Step);
            long space = kind == TimelineItemEditKind.ResizeStart
                ? window.Start - source.PreviousStripEnd(window.Start)
                : Math.Min(window.NextStart - window.End, long.MaxValue - window.LocalEnd);
            _available = Math.Min(_available, space);
        }
        _complete = true;
    }

    private readonly bool _complete;
    internal static SegmentDragPlan? ForStrip(SegmentEditContext context, SegmentEditGrid grid,
        TimelineRenderSnapshot source, TimelineSelectionSnapshot selection, MidoraId id,
        TimelineItemEditKind kind, bool copy)
    {
        if (!selection.Contains(id) || !source.TryGetSegmentWindow(id, out var anchor)
            || !source.TryGetSegmentWindow(context.Owner.SegmentId, out var owner) || owner != context.Owner
            || copy && kind != TimelineItemEditKind.Move) return null;
        var plan = new SegmentDragPlan(context, grid, source, selection, anchor, kind, copy);
        return plan._complete ? plan : null;
    }

    internal SegmentDragResult Resolve(long rawDelta)
    {
        if (Kind == TimelineItemEditKind.ResizeEnd && (IsLocal || Selection!.Count == 1))
        {
            var adjusted = Anchor.AdjustEnd(rawDelta, Grid);
            return new(adjusted.Delta, adjusted.Length, true, adjusted.AtNextSegment);
        }

        long delta = Grid.SnapDelta(Kind == TimelineItemEditKind.ResizeEnd ? Anchor.End : Anchor.Start, rawDelta);
        long trim = Math.Max(0, Anchor.Length - Grid.Step);
        switch (Kind)
        {
            case TimelineItemEditKind.ResizeStart:
                delta = Math.Clamp(delta, -_minimumStart, _maximumTrim);
                return new(delta, Anchor.Length - Math.Min(delta, trim), delta >= -_available);
            case TimelineItemEditKind.ResizeEnd:
                delta = Math.Max(delta, -_maximumTrim);
                return new(delta, TimelineTickMath.Clamp((Int128)Anchor.Length + Math.Max(delta, -trim)), delta <= _available);
            default:
                delta = Math.Max(delta, -_minimumStart);
                return new(delta, Anchor.Length, delta <= _available && CanMove(delta));
        }
    }

    private bool CanMove(long delta)
    {
        if (delta == _lastMove) return _canMove;
        _lastMove = delta;
        return _canMove = Source!.CanTranslateStrip(Selection!, delta, Copy);
    }
}
