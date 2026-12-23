using System.Windows;
using System.Windows.Media;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Desktop.Presentation.Interaction;

namespace Midora.Desktop.Presentation.Tests;

public sealed partial class TimelineRenderingTests
{
    private static TrackHeaderRows DropRows()
    {
        ArrangementLaneDescriptor Lane(int i, int parent, int group, bool midi = false, bool block = false) =>
            new(i, midi ? ArrangementLaneKind.PureMidiTrack : ArrangementLaneKind.LogicalTrack,
                new(i), new(parent), 0, true, false, true)
            {
                SharedGroupId = new(group), IsSharedGroup = block, IsSharedGroupStart = i is 2 or 6,
                IsSharedGroupEnd = i is 4 or 7, SharedGroupMemberCount = block ? (midi ? 2 : 3) : 1
            };
        ArrangementLaneDescriptor[] lanes = [
            new(0, ArrangementLaneKind.Conductor, null, null, 0, true, false, false),
            Lane(1, 101, 201), Lane(2, 101, 202, block: true), Lane(3, 101, 202, block: true),
            Lane(4, 101, 202, block: true), Lane(5, 102, 205),
            Lane(6, 301, 301, true, true), Lane(7, 301, 301, true, true),
            Lane(8, 302, 302, true), Lane(9, 303, 303, true), Lane(10, 302, 302, true)
        ];
        return new(Enumerable.Repeat("Track", lanes.Length).ToArray(),
            Enumerable.Repeat("Instrument", lanes.Length).ToArray(), [], [], lanes);
    }


    [Fact]
    public void MultiTrackDropUsesTheOriginalSetForBothHosts()
    {
        RunOnSta(() =>
        {
            var rows = DropRows();
            var layout = new TrackHeaderLayout();
            layout.Update(rows, 56);
            var painter = new TrackHeaderPainter(new SegmentTrackHeaders());
            var view = new TrackHeaderView(rows, layout, 164, 26, 0, 11, 56, TimelineSurfaceMode.Arrangement);
            var members = new HashSet<Midora.Domain.MidoraId> { new(2), new(4) };
            var drag = new TrackHeaderDrag(rows, 2, false, new(65, view.RowTop(2)), painter, _ => false, members);
            drag.Move(view, new(60, view.RowTop(3) + 45), 640, false);
            var internalGap = drag.Complete(rows)!;
            Assert.Same(members, internalGap.SelectionAtPress);
            Assert.False(internalGap.ExteriorGap);
            Assert.False(internalGap.JoinsTargetGroup);
            Assert.True(internalGap.InsertsAfterTarget);
            drag.Move(view, new(60, view.RowTop(5) - 1), 640, false);
            Assert.True(drag.Complete(rows) is { ExteriorGap: true, DetachesFromSourceGroup: false });
            var mixed = new HashSet<Midora.Domain.MidoraId> { new(1), new(6) };
            var invalid = new TrackHeaderDrag(rows, 6, false, new(65, view.RowTop(6)), painter, _ => false, mixed);
            invalid.Move(view, new(60, view.RowTop(3) + 24), 640, false);
            Assert.True(invalid.Current is { Join: true, Rebind: true });
            Assert.True(invalid.Complete(rows) is { JoinsTargetGroup: true });
            foreach (int width in new[] { 132, 164, 216, 320 })
            {
                Assert.False(TrackHeaderPainter.TryGetArrangementLaneCommand(rows, width, width - 50, 0, out _));
                Assert.True(TrackHeaderPainter.TryGetArrangementLaneCommand(rows, width, width - 50, 2, out var gear));
                Assert.Equal(TimelineLaneHeaderCommand.Properties, gear);
                Assert.True(TrackHeaderPainter.TryGetArrangementLaneCommand(rows, width, width - 37, 2, out var mute));
                Assert.Equal(TimelineLaneHeaderCommand.ToggleMute, mute);
                Assert.True(painter.TryGetArrangementSecondaryChipBounds(view with { Width = width }, 2, out _, out var chip));
                Assert.True(chip.Right < width - 60);
            }
        });
    }

    [Fact]
    public void TrackHeaderDropIsTheSameSemanticTargetForOutlineLineAndRelease()
    {
        RunOnSta(() =>
        {
            var rows = DropRows();
            var layout = new TrackHeaderLayout();
            layout.Update(rows, 56);
            var painter = new TrackHeaderPainter(new SegmentTrackHeaders());
            var view = new TrackHeaderView(rows, layout, 196, 26, 0, 11, 56, TimelineSurfaceMode.Arrangement);
            double top = view.RowTop(2), bottom = view.RowTop(5);
            TrackHeaderDrop? Drop(int lane, double y, bool whole = false, double x = 65, TrackHeaderDrop? old = null) =>
                TrackHeaderDrag.Resolve(view, lane, whole, new(x, y), painter, old);
            var before = new TrackHeaderDrop(2, false, Exterior: true);
            var after = new TrackHeaderDrop(4, true, Exterior: true);
            Assert.Equal(before, Drop(1, top + 11));
            Assert.Equal(after, Drop(1, bottom - 11));
            var join = new TrackHeaderDrop(2, true, Join: true);
            Assert.Equal(join, Drop(1, top + 12));
            Assert.Equal(join, Drop(1, top + 4, old: join));
            Assert.Equal(before, Drop(1, top + 3, old: join));
            Assert.Equal(before with { Detach = true }, Drop(3, top + 7));
            Assert.Equal(after with { Detach = true }, Drop(3, bottom - 7));
            Assert.Equal(new TrackHeaderDrop(2, false), Drop(3, top + 8));
            Assert.Equal(new TrackHeaderDrop(4, true), Drop(3, bottom - 8));
            Assert.Null(Drop(3, top + 87, whole: true));
            Assert.Equal(before, Drop(5, top + 45, whole: true));
            Assert.Equal(before, Drop(8, top + 45));
            Assert.Equal(after, Drop(8, bottom - 35));
            Assert.Equal(new TrackHeaderDrop(0, true), Drop(5, 30));
            Assert.Null(Drop(0, top));
            Point Chip(int lane)
            {
                Assert.True(painter.TryGetArrangementSecondaryChipBounds(view, lane, out _, out Rect rect));
                return new(rect.X + 2, rect.Y + 2);
            }
            var fixedChip = Chip(8);
            Assert.Equal(new TrackHeaderDrop(8, false), Drop(9, fixedChip.Y, x: 140));
            Assert.Equal(new TrackHeaderDrop(8, true, Join: true, Chip: true), Drop(9, fixedChip.Y, x: fixedChip.X));
            Assert.Equal(new TrackHeaderDrop(8, false), Drop(10, fixedChip.Y, x: fixedChip.X));
            var chip = Chip(5);
            Assert.Equal(new TrackHeaderDrop(5, true, true, true, true), Drop(1, chip.Y, x: chip.X));
            var origin = new Point(50, bottom + 20);
            var drag = new TrackHeaderDrag(rows, 5, false, origin, painter, _ => false);
            drag.Move(view, origin + new Vector(9, 0), 640, false);
            Assert.False(drag.Activated);
            drag.Move(view, origin + new Vector(6, 8), 640, false);
            Assert.True(drag.Activated);
            drag.Move(view, new(60, top + 18), 640, false);
            Assert.Equal(join with { Rebind = true }, drag.Current);
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open()) drag.Draw(dc, view);
            var outline = Assert.IsType<GeometryDrawing>(drawing.Children.Last());
            Assert.Same(DashStyles.Dash, outline.Pen.DashStyle);
            Assert.Equal(top, outline.Bounds.Top, 2);
            Assert.Equal(bottom, outline.Bounds.Bottom, 2);
            Assert.Null(drag.Complete(DropRows()));
            Assert.True(drag.Complete(rows) is { JoinsTargetGroup: true, TargetLane: 2 });
        });
    }

    [Fact]
    public void SegmentTracksDragScrollCancellationLocksAndExclusiveHits()
    {
        RunOnSta(() =>
        {
            var pane = new SegmentTrackHeaders { Rows = DropRows() };
            pane.Measure(new Size(215, 260));
            pane.Arrange(new Rect(0, 0, 215, 260));
            pane.UpdateLayout();
            List<TimelineLaneHeaderReorderEventArgs> drops = [];
            List<TrackHeaderRequest> clicks = [];
            pane.ReorderCompleted += (_, e) => drops.Add(e);
            pane.Requested += (_, e) => clicks.Add(e);
            Point source = new(74, 100), target = new(74, 160);
            pane.BeginPress(source, 1);
            pane.MovePointer(target);
            pane.Scroll(-120);
            pane.EndPress(target, false);
            var drop = Assert.Single(drops);
            Assert.Same(pane.Rows, drop.Rows);
            Assert.True(drop is { SourceLane: 1, TargetLane: 3, JoinsTargetGroup: true, MovesWholeGroup: false });
            drops.Clear();
            pane.Scroll(120);
            foreach (Action cancel in new Action[] { pane.CancelTrackHeaderGesture, () => pane.Rows = DropRows(),
                () => pane.CanEdit = false })
            {
                pane.BeginPress(source, 1);
                pane.MovePointer(target);
                cancel();
                pane.EndPress(target, false);
            }
            pane.BeginPress(source, 1);
            pane.MovePointer(target);
            pane.EndPress(target, false);
            pane.CanEdit = true;
            foreach (Point hit in new Point[] { new(200, 100), new(177, 100), new(52, 124) })
            {
                pane.BeginPress(hit, 1);
                pane.MovePointer(target);
                pane.EndPress(target, false);
            }
            Assert.Empty(drops);
            Assert.Empty(clicks);
            var brace = new Point(5, 160);
            pane.BeginPress(brace, 1, true);
            pane.EndPress(brace, true);
            Assert.Equal(TrackHeaderAction.Group, Assert.Single(clicks).Action);
            Assert.Equal(brace, clicks[0].MenuPosition);
            pane.BeginPress(brace, 1);
            pane.MovePointer(source);
            pane.EndPress(source, false);
            Assert.True(Assert.Single(drops) is { SourceLane: 2, TargetLane: 1, MovesWholeGroup: true, JoinsTargetGroup: false });
            Assert.Single(clicks);
        });
    }
}
