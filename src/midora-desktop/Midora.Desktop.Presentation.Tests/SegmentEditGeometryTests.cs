using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

public sealed class SegmentEditGeometryTests
{
    [Fact]
    public void MultiDragValidatesTheWholeGroupAndDoesNotBorrowSingleEdgeClamping()
    {
        TimelineRenderItem Item(int id, long start, long end) =>
            new(new(id), TimelineItemKind.Segment, start, end, 1, 0, 0, default);
        var parent = new TimelineRenderSnapshot(1, "arrangement",
            [Item(1, 100, 139), Item(2, 200, 296), Item(3, 306, 400), Item(4, 800, 900)],
            arrangementLanes: [default, new(1, ArrangementLaneKind.LogicalTrack, new(5), null, 0, true, false, true)]);
        var source = parent.ProjectSegmentStrip(new(5), new(1))!;
        Assert.True(source.TryGetSegmentWindow(new(1), out var a));
        SegmentEditContext context = new(1, new(5), false, a);
        TimelineSelectionSnapshot selection = new(1, [new(1), new(2)], new(2));
        SegmentDragPlan Plan(TimelineItemEditKind kind, bool copy = false, int step = 1) =>
            SegmentDragPlan.ForStrip(context, new(step, false, null), source, selection, new(1), kind, copy)!;

        var move = Plan(TimelineItemEditKind.Move);
        var copy = Plan(TimelineItemEditKind.Move, true);
        Assert.True(move.Resolve(10).IsValid);
        Assert.False(copy.Resolve(10).IsValid);
        Assert.False(move.Resolve(11).IsValid);
        Assert.True(copy.Resolve(400).IsValid);
        Assert.Equal(-100, move.Resolve(-1000).Delta);
        Assert.True(move.Resolve(-1000).IsValid);
        Assert.False(Plan(TimelineItemEditKind.ResizeEnd).Resolve(11).IsValid);
        Assert.True(Plan(TimelineItemEditKind.ResizeEnd).Resolve(10).IsValid);
        Assert.False(Plan(TimelineItemEditKind.ResizeStart).Resolve(-62).IsValid);
        Assert.True(Plan(TimelineItemEditKind.ResizeStart).Resolve(-61).IsValid);
        Assert.Equal(new SegmentDragResult(48, 39, true),
            Plan(TimelineItemEditKind.ResizeStart, step: 48).Resolve(192));
        Assert.Equal(new SegmentDragResult(-48, 39, true),
            Plan(TimelineItemEditKind.ResizeEnd, step: 48).Resolve(-192));
        Assert.Null(SegmentDragPlan.ForStrip(context, new(1, false, null), source,
            new(2, [new(1), new(5)], new(1)), new(1), TimelineItemEditKind.Move, false));
    }

    [Theory]
    [InlineData(9, 10, 96, 0, false)]
    [InlineData(10, 10, 96, 10, true)]
    [InlineData(15, 10, 96, 10, true)]
    [InlineData(48, 60, 96, 60, true)]
    [InlineData(47, 60, 96, 0, false)]
    [InlineData(7, 10, 1, 7, false)]
    [InlineData(100, 0, 1, 0, true)]
    [InlineData(-48, 10, 96, 0, false)]
    [InlineData(-49, 10, 96, -96, false)]
    [InlineData(-800, 10, 96, -384, false)]
    [InlineData(-800, 10, 1, -479, false)]
    public void CroppedEndResolvesBothCoordinates(long raw, long gap, long step, long delta, bool atNext)
    {
        SegmentEditWindow a = new(new(1), 960, 120, 480, 1440 + gap);
        var grid = new SegmentEditGrid(step, false, null);
        var edit = a.AdjustEnd(raw, grid);
        Assert.Equal(new SegmentEndAdjustment(480 + delta, 1440 + delta, 600 + delta, delta, atNext), edit);
        Assert.Equal(0, a.AdjustEnd(0, grid).Delta);
    }

    [Fact]
    public void BarSnapUsesProjectTimeEvenWhenDraggingLocalEnd()
    {
        ProjectTimeSignatureMap map = new(96, [new ProjectTimeSignaturePoint(new(1), 0, 4, 4),
            new ProjectTimeSignaturePoint(new(2), 768, 2, 4)]);
        SegmentEditWindow a = new(new(1), 768, 0, 96, long.MaxValue);
        Assert.Equal(192, a.AdjustEnd(100, new(384, true, map)).Delta);
    }

    [Fact]
    public void BothLocalAndProjectLimitsBoundExtremeDragsWithoutWrap()
    {
        foreach (long offset in new[] { 1L, long.MaxValue - 26 })
        {
            SegmentEditWindow a = new(new(1), long.MaxValue - 33, offset, 20, long.MaxValue);
            var grid = new SegmentEditGrid(96, false, null);
            var result = a.AdjustEnd(long.MaxValue, grid);
            Assert.Equal(offset == 1 ? 33 : 26, result.Length);
            Assert.Equal(long.MaxValue, Math.Max(result.LocalEnd, result.ProjectEnd));
            Assert.False(result.AtNextSegment);
            Assert.Equal(0, a.AdjustEnd(long.MinValue, grid).Delta);
            Assert.Equal(1, a.AdjustEnd(long.MinValue, new(1, false, null)).Length);
        }
    }

    [Fact]
    public void EmptyNeighbourCountsAndCloserSharedTrackDoesNot()
    {
        ArrangementLaneDescriptor Row(int n) => new(n, ArrangementLaneKind.PureMidiTrack,
            new(n + 20), null, 0, true, false, true) { SharedGroupId = new(80) };
        TimelineRenderItem Item(int id, int lane, long tick) =>
            new(new(id), TimelineItemKind.Segment, tick, tick + 768, lane, 0, 0, default);
        var source = new TimelineRenderSnapshot(1, "arrangement",
            [Item(3, 2, 1537), Item(2, 1, 1546), Item(1, 1, 768)],
            segmentPreviews: new Dictionary<MidoraId, TimelineSegmentPreview>
            {
                [new(1)] = new(new(1), []) { ContentOffsetTick = 96 }
            }, arrangementLanes: [default, Row(1), Row(2)]);
        var strip = source.ProjectSegmentStrip(new(21), new(1))!;
        Assert.True(source.TryGetSegmentWindow(new(1), out var lower));
        Assert.True(strip.TryGetSegmentWindow(new(1), out var upper));
        Assert.Equal(lower, upper);
        Assert.Equal(new SegmentEndAdjustment(778, 1546, 874, 10, true),
            upper.AdjustEnd(12, new(96, false, null)));
        Assert.False(strip.TryGetSegmentWindow(new(3), out _));
        Assert.True(strip.TryGetSegmentWindow(new(2), out var last));
        Assert.Equal(long.MaxValue, last.NextStart);
    }

    [Theory]
    [InlineData(3072, 384, 3264, 192)]
    [InlineData(3840, 384, 7680, 384)]
    [InlineData(3264, 384, 3264, 0)]
    [InlineData(long.MaxValue - 10, 384, long.MaxValue, 10)]
    public void CreationFitsOnlyPositiveSpace(long start, long requested, long next, long expected) =>
        Assert.Equal(expected, SegmentEditWindow.AvailableLength(start, requested, next));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(36)]
    [InlineData(96)]
    public void TranslatedStripMatchesPairwiseIntersectionOracle(int size)
    {
        var random = new Random(191);
        var track = new ArrangementLaneDescriptor(0, ArrangementLaneKind.LogicalTrack,
            new(500), null, 0, true, false, false);
        long tick = 10;
        TimelineRenderItem[] items = Enumerable.Range(1, 96).Select(i =>
        {
            long start = tick + random.Next(16);
            tick = start + random.Next(1, 32);
            return new TimelineRenderItem(new(97 - i), TimelineItemKind.Segment, start, tick, 0, 0, 0, default);
        }).ToArray();
        var strip = new TimelineRenderSnapshot(5, "arrangement", items.Reverse().ToArray(), arrangementLanes: [track])
            .ProjectSegmentStrip(new(500), items[0].Id)!;
        Assert.True(strip.TryGetSegmentWindow(items[0].Id, out var owner));
        var moving = items.OrderBy(_ => random.Next()).Take(size).ToArray();
        var anchor = moving[0].Id;
        var selected = new TimelineSelectionSnapshot(3, moving.Select(i => i.Id), anchor);
        foreach (bool copy in new[] { false, true })
        {
            var plan = SegmentDragPlan.ForStrip(new(1, new(500), false, owner), new(1, false, null),
                strip, selected, anchor, TimelineItemEditKind.Move, copy)!;
            var fixedItems = items.Where(i => copy || !selected.Contains(i.Id)).ToArray();
            for (int n = -256; n <= 512; n++)
            {
                long raw = n <= 256 ? n : (n - 256) * 11;
                long delta = Math.Max(raw, -moving.Min(i => i.StartTick));
                bool overlaps = moving.Any(a => fixedItems.Any(b =>
                    a.StartTick + delta < b.EndTick && a.EndTick + delta > b.StartTick));
                var result = plan.Resolve(raw);
                Assert.Equal(delta, result.Delta);
                Assert.Equal(!overlaps, result.IsValid);
            }
            Assert.False(plan.Resolve(long.MaxValue).IsValid);
        }
    }
}
