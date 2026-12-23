using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Controls;

// The line or outline and the command on release use exactly the same resolved target.
// The two hosts differ only in how to scroll and how to obtain the current header view.
internal readonly record struct TrackHeaderDrop(int Lane, bool After, bool Join = false,
    bool Chip = false, bool Rebind = false, bool Exterior = false, bool Detach = false);

internal sealed class TrackHeaderDrag(TrackHeaderRows rows, int source, bool wholeGroup,
    Point origin, TrackHeaderPainter painter, Func<int, bool> scroll, IReadOnlySet<MidoraId>? selected = null)
{
    // Resolve group membership once, before auto-scroll can change a lane's screen position.
    private readonly Batch? _batch = Batch.Capture(rows, source, wholeGroup, selected);
    internal sealed record Batch(MidoraId? InternalGroup, bool Mixed, bool DifferentDefinitions)
    {
        internal static Batch? Capture(TrackHeaderRows rows, int source, bool whole, IReadOnlySet<MidoraId>? ids)
        {
            if (whole || ids is not { Count: > 1 } || (uint)source >= (uint)rows.ArrangementLanes.Count) return null;
            var first = rows.ArrangementLanes[source];
            if (first.ObjectId is not { } id || !ids.Contains(id)) return null;
            bool same = first.IsSharedGroup, mixed = false, different = false;
            foreach (var member in rows.ArrangementLanes)
            {
                if (member.ObjectId is not { } other || !ids.Contains(other)) continue;
                same &= first.SharedGroupId == member.SharedGroupId;
                mixed |= first.Kind != member.Kind;
                different |= first.ParentId != member.ParentId;
            }
            return new(same ? first.SharedGroupId : null, mixed, different);
        }
    }
    private DispatcherTimer? _timer;
    private int _direction;
    internal bool Activated { get; private set; }
    internal TrackHeaderDrop? Current { get; private set; }
    private readonly Point _origin = origin;
    internal Point Pointer { get; private set; } = origin;

    internal void Move(TrackHeaderView view, Point point, double height, bool captured)
    {
        Pointer = point;
        Activated |= (point - _origin).LengthSquared >= 100;
        if (!Activated) return;
        Current = Resolve(view, source, wholeGroup, point, painter, Current, _batch);
        double band = Math.Clamp((height - view.Top) * .12, 0, 16);
        _direction = point.Y < view.Top + band ? -1 : point.Y >= height - band ? 1 : 0;
        if (!captured || _direction == 0 || height <= view.Top)
        {
            Stop();
            return;
        }
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
        _timer.Tick += OnScroll;
        _timer.Start();
    }

    private void OnScroll(object? sender, EventArgs e)
    {
        if (!scroll(_direction)) Stop();
    }

    internal void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer.Tick -= OnScroll;
        _timer = null;
    }

    internal TimelineLaneHeaderReorderEventArgs? Complete(TrackHeaderRows? latest)
    {
        Stop();
        if (!Activated || !ReferenceEquals(latest, rows) || Current is not { } target) return null;
        return new(source, target.Lane, target.Join, wholeGroup, target.After, target.Detach)
            { Rows = rows, SelectionAtPress = selected, ExteriorGap = target.Exterior };
    }

    internal static TrackHeaderDrop? Resolve(TrackHeaderView view, int sourceLane, bool whole,
        Point point, TrackHeaderPainter painter, TrackHeaderDrop? previous, Batch? batch = null)
    {
        var lanes = view.Rows.ArrangementLanes;
        if ((uint)sourceLane >= (uint)lanes.Count || !lanes[sourceLane].CanContainSegments ||
            (uint)view.First >= (uint)lanes.Count || view.Count < 1) return null;
        var from = lanes[sourceLane];
        int lane = view.Layout.FindLane(view.First, view.End, point.Y - view.Top);
        if ((uint)lane >= (uint)lanes.Count) return null;
        var to = lanes[lane];
        if (to.Kind == ArrangementLaneKind.Conductor) return new(lane, true);
        if (!to.CanContainSegments || to.ObjectId is null) return null;
        bool after = batch == null ? lane > sourceLane : point.Y >= (view.RowTop(lane) + view.RowTop(lane + 1)) / 2;
        bool sameGroup = batch != null ? batch.InternalGroup.HasValue && batch.InternalGroup == to.SharedGroupId
            : from.SharedGroupId.HasValue && from.SharedGroupId == to.SharedGroupId;
        bool eligible = !whole && (batch != null || from.Kind == to.Kind) && point.X >= 0 && point.X < view.Width;
        bool rebind = batch is { Mixed: true } || from.Kind != to.Kind ||
            from.Kind == ArrangementLaneKind.LogicalTrack && (from.ParentId != to.ParentId || batch is { DifferentDefinitions: true });
        if (to.IsSharedGroup)
        {
            var (first, end) = view.Layout.GroupAt(lane);
            if (end <= first || end > lanes.Count || whole && sameGroup) return null;
            double top = view.RowTop(first);
            double bottom = view.RowTop(end);
            if (eligible)
            {
                bool retained = previous is { Join: true, Chip: false } old
                    && old.Lane >= first && old.Lane < end;
                var zone = TimelineToolPolicy.ResolveArrangementSharedGroupDropZone(
                    point.Y, top, bottom, !sameGroup, retained);
                if (zone != ArrangementSharedGroupDropZone.Body)
                {
                    bool below = zone == ArrangementSharedGroupDropZone.After;
                    return new(below ? end - 1 : first, below, Exterior: true, Detach: sameGroup && batch == null);
                }
                if (!sameGroup) return new(lane, true, Join: true, Rebind: rebind);
            }
            if (!sameGroup)
            {
                // A block, or an incompatible row, may only land outside this block.
                bool below = point.Y >= (top + bottom) / 2;
                return new(below ? end - 1 : first, below, Exterior: true);
            }
        }
        else if (eligible && !sameGroup && to.SharedGroupId.HasValue &&
                 painter.TryGetArrangementSecondaryChipBounds(view, lane, out _, out var chip) && chip.Contains(point))
        {
            return new(lane, true, Join: true, Chip: true, Rebind: rebind);
        }
        return lane == sourceLane && batch == null ? null : new(lane, after);
    }

    private Pen? _line, _thick, _outline, _warning;

    internal void Draw(DrawingContext dc, TrackHeaderView view)
    {
        if (!Activated || !ReferenceEquals(rows, view.Rows) || view.Width <= 1) return;
        var lanes = rows.ArrangementLanes;
        Brush strip = painter.Brush("Brush.Text.Tertiary", Color.FromRgb(103, 113, 128));
        if (!wholeGroup)
        {
            for (int i = view.First; i < Math.Min(view.End, lanes.Count); i++)
            {
                if (!lanes[i].IsSharedGroup || _batch == null && lanes[i].Kind != lanes[source].Kind) continue;
                if (lanes[i].IsSharedGroupStart) DrawStrip(view.RowTop(i));
                if (lanes[i].IsSharedGroupEnd) DrawStrip(view.RowTop(i + 1) - 3);
            }
        }
        if (Current is not { } target) return;
        var info = painter.Brush("Brush.Info", Color.FromRgb(98, 166, 246));
        if (target.Join)
        {
            Pen outline = target.Rebind
                ? _warning ??= PenFor(painter.Brush("Brush.Warning", Color.FromRgb(232, 179, 75)), 1, true)
                : _outline ??= PenFor(info, 1, true);
            if (target.Chip)
            {
                if (painter.TryGetArrangementSecondaryChipBounds(view, target.Lane, out _, out var bounds))
                    dc.DrawRoundedRectangle(null, outline, bounds, 2, 2);
                return;
            }
            var (first, end) = view.Layout.GroupAt(target.Lane);
            double top = view.RowTop(first);
            dc.DrawRectangle(null, outline, new Rect(.5, top + .5, view.Width - 1,
                Math.Max(1, view.RowTop(end) - top - 1)));
            return;
        }

        double boundary = view.RowTop(target.Lane + (target.After ? 1 : 0));
        if (target.Detach)
            dc.DrawRectangle(painter.Brush("Brush.Info.Subtle", Color.FromRgb(20, 46, 70)), null,
                new Rect(13, boundary - (target.After ? 5 : 0), Math.Max(0, view.Width - 13), 5));
        double y = boundary + (target.Exterior && target.After ? -.5 : .5);
        dc.DrawLine(target.Detach ? _thick ??= PenFor(info, 3) : _line ??= PenFor(info, 1),
            new Point(0, y), new Point(view.Width, y));

        void DrawStrip(double top) => dc.DrawRectangle(strip, null,
            new Rect(13, top, Math.Max(0, view.Width - 13), 3));
    }

    private static Pen PenFor(Brush brush, double width, bool dashed = false)
    {
        var pen = new Pen(brush, width) { DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid };
        pen.Freeze();
        return pen;
    }
}
