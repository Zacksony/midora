using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

public sealed partial class TimelineA3GestureTests
{
    [Theory]
    [InlineData(TimelineToolMode.Select)]
    [InlineData(TimelineToolMode.Draw)]
    [InlineData(TimelineToolMode.Erase)]
    public void LocalEndUsesOffsetEvenWithoutAnUpperRowAndCancelsStaleDrags(TimelineToolMode tool) => Sta(() =>
    {
        var surface = Surface(TimelineSurfaceMode.PianoRoll, tool);
        var owner = new SegmentEditWindow(new(1), 900, 20, 200, 1110);
        surface.SegmentEditing = new(1, new(77), true, owner);
        surface.RangeStartTick = 20;
        surface.RangeEndTick = 220;
        surface.OperationStepTicks = 96;
        var view = new TimelineViewport(0, 400, 0, 128, 400, 256, 8);
        var cap = surface.SegmentHandleBounds(view);
        var origin = new Point(surface.LaneHeaderWidth + 220, cap.Top + 4);
        Assert.True(cap.Contains(origin));
        Assert.False(surface.IsLoaded);
        var next = origin + new Vector(15, 1);
        List<SegmentDragEventArgs> edits = [];
        surface.SegmentDragCompleted += (_, args) => edits.Add(args);
        try
        {
            Assert.False(surface.StartLocalSegmentEnd(origin + new Vector(9, 0), view));
            Assert.True(surface.StartLocalSegmentEnd(origin, view));
            surface.FinishSegmentDrag(origin, view);
            foreach (var cancel in new Action[]
            {
                () => Invoke(surface, "ClearCapturedInteraction"),
                () => surface.CanEdit = false,
                () => surface.Snapshot = new(9, "replaced", []),
                () => surface.SegmentEditing = new(2, new(77), true, owner),
                () => surface.SelectionSnapshot = new(2, [], null),
                () => surface.ToolMode = tool == TimelineToolMode.Erase ? TimelineToolMode.Draw : TimelineToolMode.Erase
            })
            {
                var original = surface.SegmentEditing;
                Assert.True(surface.StartLocalSegmentEnd(origin, view));
                surface.UpdateLocalSegmentEnd(next, view);
                Assert.Equal(1110, original.PreviewEnd);
                Assert.Equal(cap.Left + 10, surface.SegmentHandleBounds(view).Left);
                Render(surface);
                cancel();
                Assert.Null(original.PreviewEnd);
                surface.FinishSegmentDrag(next, view);
                surface.CanEdit = true;
                Assert.Null(Field(surface, "_editGestureSource"));
            }
            Assert.True(surface.StartLocalSegmentEnd(origin, view));
            surface.UpdateLocalSegmentEnd(next, view);
            surface.FinishSegmentDrag(origin, view);
            Assert.Empty(edits);
            Assert.True(surface.StartLocalSegmentEnd(origin, view));
            surface.FinishSegmentDrag(next, view);
            var edit = Assert.Single(edits);
            Assert.True(edit.Plan.IsLocal);
            Assert.Equal(10, edit.Plan.Resolve(edit.RawDelta).Delta);
            Assert.Null(surface.SegmentEditing.PreviewEnd);
            surface.CanEdit = false;
            Assert.False(surface.StartLocalSegmentEnd(origin, view));
            surface.SegmentEditing = null;
            Assert.True(surface.SegmentHandleBounds(view).IsEmpty);
        }
        finally { Unload(surface); }
    });

    private static (TimelineSurface Surface, TimelineViewport View, TimelineRenderItem First, TimelineRenderItem Second)
        DetachedStrip()
    {
        var row = new ArrangementLaneDescriptor(0, ArrangementLaneKind.PureMidiTrack, new(61), null, 0, true, false, true);
        TimelineRenderItem Item(int n, long start, long end) =>
            new(new(n), TimelineItemKind.Segment, start, end, 0, 0, 0, default);
        var a = Item(1, 20, 100);
        var b = Item(2, 110, 140);
        var source = new TimelineRenderSnapshot(1, "arr", [a, b, Item(3, 140, 160)], arrangementLanes: [row])
            .ProjectSegmentStrip(new(61), a.Id)!;
        var surface = Surface(TimelineSurfaceMode.SegmentStrip, TimelineToolMode.Draw);
        surface.LaneHeaderWidthOverride = 0;
        surface.TickSpan = 452;
        surface.Snapshot = source;
        surface.OperationStepTicks = 1;
        Assert.True(source.TryGetSegmentWindow(a.Id, out var owner));
        surface.SegmentEditing = new(1, new(61), true, owner);
        surface.SelectionSnapshot = new(1, [a.Id, b.Id], a.Id, [a, b]);
        Render(surface);
        Assert.False(surface.IsLoaded);
        return (surface, new(0, 452, 0, 1, 452, surface.LaneHeight, surface.LaneHeight), a, b);
    }

    [Fact]
    public void StripLeaveRemovesHoverAndCreationPreviewButKeepsOnlyPianoViewport() => Sta(() =>
    {
        var (surface, view, _, _) = DetachedStrip();
        try
        {
            surface.SelectionSnapshot = new(2, [], null);
            surface.CanEdit = true;
            surface.DefaultCreationLengthTicks = 40;
            byte[] Pixels()
            {
                surface.UpdateLayout();
                var bitmap = new RenderTargetBitmap(452, 280, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                byte[] pixels = new byte[452 * 280 * 4];
                bitmap.CopyPixels(pixels, 452 * 4, 0);
                return pixels;
            }
            // Check the composited pixels too: the ruler and later overlays
            // must not cover the outline at the four real segment edges.
            surface.StripGuide = new(20, 100, 20, 100);
            surface.StripKeys = new(0, 128);
            byte[] full = Pixels();
            var blue = ((SolidColorBrush)Field(surface, "_penInfoBrush")!).Color;
            static Color Pixel(byte[] bgra, int x, int y)
            {
                int offset = (y * 452 + x) * 4;
                return Color.FromArgb(bgra[offset + 3], bgra[offset + 2], bgra[offset + 1], bgra[offset]);
            }
            Assert.Equal(blue, Pixel(full, 50, 24));
            Assert.Equal(blue, Pixel(full, 50, 279));
            Assert.Equal(blue, Pixel(full, 20, 90));
            Assert.Equal(blue, Pixel(full, 99, 90));
            Assert.NotEqual(blue, Pixel(full, 50, 90));

            surface.StripGuide = new(20, 100, 30, 70);
            surface.StripKeys = new(32, 64);
            var baseline = Pixels();
            Assert.NotEqual(blue, Pixel(baseline, 50, 24));
            Assert.Equal(blue, Pixel(baseline, 50, 88));
            Assert.Equal(blue, Pixel(baseline, 50, 151));
            Assert.Equal(blue, Pixel(baseline, 30, 90));
            Assert.Equal(blue, Pixel(baseline, 69, 90));
            var group = new DrawingGroup();
            using (var context = group.Open())
                Invoke(surface, "DrawSegmentStripGuide", context, view, 0d, 24d);
            var outline = Assert.IsType<GeometryDrawing>(Assert.Single(group.Children));
            Assert.Null(outline.Brush);
            Assert.Same(Field(surface, "_infoPen"), outline.Pen);
            Assert.Equal(new Rect(30, 24 + view.Height / 4, 40, view.Height / 4),
                outline.Geometry.GetRenderBounds(outline.Pen));
            foreach (var outside in new[] { new Point(55, 280), new Point(452, 60), new Point(200, 301) })
            {
                Set(surface, "_hoverPoint", outside);
                surface.InvalidateVisual();
                Assert.True(baseline.AsSpan().SequenceEqual(Pixels()));
            }
            foreach (int x in new[] { 240, 55 })
            {
                Set(surface, "_hoverPoint", new Point(x, 49));
                surface.InvalidateVisual();
                Assert.False(baseline.AsSpan().SequenceEqual(Pixels()));
                if (x == 55)
                {
                    var hover = new DrawingGroup();
                    using (var context = hover.Open())
                        Invoke(surface, "DrawDirectManipulationHover", context, view, 0d, 24d);
                    var layer = Assert.IsType<DrawingGroup>(Assert.Single(hover.Children));
                    Assert.Null(Assert.IsType<GeometryDrawing>(Assert.Single(layer.Children)).Brush);
                }

                Invoke(surface, "OnMouseLeave", new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
                Assert.Null(Field(surface, "_hoverPoint"));
                // No explicit InvalidateVisual here: leaving must schedule the redraw.
                Assert.True(baseline.AsSpan().SequenceEqual(Pixels()));
            }
        }
        finally { Unload(surface); }
    });

    [Fact]
    public void StripViewportReachesAllFourEdgesAndTracksPartialKeys() => Sta(() =>
    {
        var (surface, view, _, _) = DetachedStrip();
        try
        {
            DrawingGroup Draw(PianoKeyWindow keys, SegmentStripGuide guide)
            {
                surface.StripGuide = guide;
                surface.StripKeys = keys;
                var drawing = new DrawingGroup();
                using var context = drawing.Open();
                Invoke(surface, "DrawSegmentStripGuide", context, view, 0d, 24d);
                return drawing;
            }

            SegmentStripGuide full = new(20, 100, 20, 100);
            Assert.Empty(Draw(default, full).Children);
            Assert.Equal(new Rect(20, 24, 80, view.Height), Draw(new(0, 128), full).Bounds);
            Assert.Equal(new Rect(20, 24, 80, view.Height / 128), Draw(new(0, 1), full).Bounds);
            Assert.Equal(new Rect(20, 24 + view.Height * 127 / 128, 80, view.Height / 128),
                Draw(new(127, 128), full).Bounds);
            Assert.Equal(new Rect(60, 24 + view.Height / 4, 40, view.Height * 16.5 / 128),
                Draw(new(32, 48.5), new(20, 100, 60, 100)).Bounds);
            Assert.Equal(new Rect(99, 24 + view.Height / 2, 1, view.Height / 2),
                Draw(new(64, 128), new(20, 100, 99, 100)).Bounds);
            Assert.Empty(Draw(new(0, 128), new(20, 600, 480, 500)).Children);
            Assert.Equal(2, Draw(new(0, 128), new(20, 100, 20, 20)).Children.Count);
            Assert.Equal(2, Draw(new(0, 128), new(20, 100, 100, 100)).Children.Count);
        }
        finally { Unload(surface); }
    });

    [Fact]
    public void SelectClickPositionsCursorInsteadOfSelectingSegmentsButDrawGripDoesNotNavigate() => Sta(() =>
    {
        var (s, view, _, _) = DetachedStrip();
        try
        {
            Assert.Null(s.ResolveStripClick(new(99, 49), view, 2, ModifierKeys.None));
            Assert.True(s.ResolveStripClick(new(55, 49), view, 2, ModifierKeys.None)?.IsDoubleClick);
            s.ToolMode = TimelineToolMode.Select;
            List<TimelineItemEventArgs> hits = [];
            List<TimelinePointEventArgs> clicks = [];
            s.ItemInvoked += (_, args) => hits.Add(args);
            s.BackgroundInvoked += (_, args) => clicks.Add(args);
            void Click(double x, ModifierKeys keys)
            {
                Point p = new(x, 49);
                Invoke(s, "FreezeMarqueeAnchor", p, view, MouseButton.Left, keys);
                Invoke(s, "CompleteMarquee", p, p);
            }
            Click(99.9, ModifierKeys.Control);
            Click(110, ModifierKeys.Shift);
            Click(140, ModifierKeys.None);
            Click(100, ModifierKeys.None);
            Assert.Empty(hits);
            Assert.Equal([100L, 110, 140, 100], clicks.Select(c => c.Tick));
            Assert.Equal(ModifierKeys.Control, clicks[0].Modifiers);
            Assert.Equal(ModifierKeys.Shift, clicks[1].Modifiers);
            Assert.True(s.ResolveStripClick(new(140, 49), view, 2, ModifierKeys.None)?.IsDoubleClick);

            var press = new Point(60, 49);
            Invoke(s, "FreezeMarqueeAnchor", press, view, MouseButton.Left, ModifierKeys.None);
            Set(s, "_marqueeOrigin", press);
            s.ToolMode = TimelineToolMode.Erase;
            Assert.Null(Field(s, "_marqueeOrigin"));
            Invoke(s, "HandleTimelineMouseUp", MouseArgs(MouseButton.Left));
            Assert.Empty(hits);
            Assert.Equal(4, clicks.Count);
        }
        finally { Unload(s); }
    });

    [Fact]
    public void NarrowGapAndSeamDoNotBorrowAnAdjacentGripOrCreateInsideAnotherSegment() => Sta(() =>
    {
        var (s, view, a, b) = DetachedStrip();
        try
        {
            foreach ((int x, long? id) in new (int, long?)[] { (19,null), (20,1), (99,1), (100,null),
                (109,null), (110,2), (139,2), (140,3), (160,null) })
            {
                Assert.True((bool)Invoke(s, "PopulateTimelineHitItems", new Point(x, 49), view, true)!);
                var hit = Assert.IsType<List<TimelineRenderItem>>(Field(s, "_hitItems"));
                if (id is null) Assert.Empty(hit);
                else Assert.Equal(id, Assert.Single(hit).Id.Value);
            }
            var at = new Point(100, 49);
            s.DefaultCreationLengthTicks = 384;
            List<TimelineSegmentPlacementEventArgs> results = [];
            s.SegmentPlacementCompleted += (_, args) => results.Add(args);
            Assert.False(s.StartStripPlacement(a.StartTick, at));
            Assert.False(s.StartStripPlacement(b.StartTick, at));
            Assert.True(s.StartStripPlacement(100, at));
            s.FinishStripPlacement(at, view);
            Assert.Equal(10, Assert.Single(results).LengthTicks);
            Assert.True(s.StartStripPlacement(100, at));
            s.UpdateStripPlacement(new(300, 40), view);
            Assert.Equal(110L, Field(s, "_segmentPlacementCurrentTick"));
            s.CanEdit = false;
            s.FinishStripPlacement(new(300, 40), view);
            Assert.Single(results);
            Assert.Null(Field(s, "_stripPlacementContext"));
        }
        finally { Unload(s); }
    });

    [Theory]
    [InlineData(99, ModifierKeys.None, TimelineItemEditKind.ResizeEnd, false, -7)]
    [InlineData(99, ModifierKeys.Control, TimelineItemEditKind.ResizeEnd, false, -7)]
    [InlineData(20, ModifierKeys.None, TimelineItemEditKind.ResizeStart, false, 5)]
    [InlineData(55, ModifierKeys.Control, TimelineItemEditKind.Move, true, 200)]
    [InlineData(20, ModifierKeys.Alt, TimelineItemEditKind.Move, false, 200)]
    [InlineData(20, ModifierKeys.Alt | ModifierKeys.Control, TimelineItemEditKind.Move, true, 200)]
    public void DrawDragUsesOneHorizontalGestureAndDoesNotCollapseTheGroup(
        int x, ModifierKeys modifier, TimelineItemEditKind kind, bool copy, int delta) => Sta(() =>
    {
        var (s, view, a, _) = DetachedStrip();
        try
        {
            List<SegmentDragEventArgs> edits = [];
            s.ItemInvoked += (_, args) => Assert.True(args.PreserveSelectionForPotentialCopyDrag);
            s.SegmentDragCompleted += (_, args) => edits.Add(args);
            Set(s, "_replayingConductorPosition", new Point(x, 49));
            Set(s, "_replayingConductorModifiers", modifier);
            Invoke(s, "HandleTimelineMouseDown", MouseArgs(MouseButton.Left));
            var plan = Assert.IsType<SegmentDragPlan>(Field(s, "_segmentDrag"));
            Assert.Equal(kind, plan.Kind);
            Assert.Equal(copy, plan.Copy);
            Assert.Equal(a.Id, plan.Anchor.SegmentId);
            Assert.Equal(2, plan.Selection!.Count);
            var end = new Point(x + delta, -39);
            Invoke(s, "UpdateCapturedItemDrag", end, view);
            Render(s);
            Set(s, "_replayingConductorPosition", end);
            Invoke(s, "HandleTimelineMouseUp", MouseArgs(MouseButton.Left));
            var result = Assert.Single(edits);
            Assert.Equal(delta, result.RawDelta);
            Assert.Null(Field(s, "_segmentDrag"));
        }
        finally { Unload(s); }
    });

    [Theory]
    [InlineData("Move", TimelineItemEditKind.Move, 200)]
    [InlineData("ResizeStart", TimelineItemEditKind.ResizeStart, 6)]
    [InlineData("ResizeEnd", TimelineItemEditKind.ResizeEnd, -6)]
    public void ManualToolsProduceTheSameGroupAndDelta(string cell, TimelineItemEditKind kind, int delta) => Sta(() =>
    {
        var (s, view, _, _) = DetachedStrip();
        try
        {
            var state = (SelectionToolState)Field(s, "_selectionTools")!;
            state.Activate(s.SelectionToolToken, s.HasSelectionToolTarget);
            Assert.True(state.Toggle(s.SelectionToolToken));
            Render(s);
            var rect = (Rect)Field(s, "_selectionTool" + cell + "Bounds")!;
            Assert.False(rect.IsEmpty);
            var start = new Point(rect.X + 12, rect.Y + 12);
            Set(s, "_replayingConductorModifiers", ModifierKeys.Control);
            Assert.True((bool)Invoke(s, "TryBeginSelectionFloatingToolGesture", start, view)!);
            var plan = Assert.IsType<SegmentDragPlan>(Field(s, "_segmentDrag"));
            Assert.Equal(kind, plan.Kind);
            Assert.Equal(kind == TimelineItemEditKind.Move, plan.Copy);
            Assert.Equal(2, plan.Selection!.Count);
            var end = start + new Vector(delta, 10);
            Invoke(s, "UpdateCapturedItemDrag", end, view);
            Render(s);
            Assert.Equal(plan.Resolve(delta), Field(s, "_segmentResult"));
            Invoke(s, "ClearCapturedInteraction");
            Assert.Null(Field(s, "_segmentDrag"));
        }
        finally { Unload(s); }
    });
}
