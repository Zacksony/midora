using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

public sealed class SegmentStripProjectionTests
{
    [Fact]
    public void SharesPreviewsButProjectsOnlyTheOwnerTrackAndNotArrangementSelection()
    {
        var preview = new TimelineSegmentPreview(new(1), []);
        var source = new TimelineRenderSnapshot(3, "arrangement",
            [Segment(2, 1, 100, 200), Segment(1, 1, 0, 100), Segment(3, 2, 0, 200)],
            segmentPreviews: new Dictionary<MidoraId, TimelineSegmentPreview> { [new(1)] = preview },
            arrangementLanes: [default, Track(1, 10), Track(2, 11)]);
        Assert.Null(source.ProjectSegmentStrip(new(11), new(1)));
        var strip = Assert.IsType<TimelineRenderSnapshot>(source.ProjectSegmentStrip(new(10), new(1)));
        Assert.Same(preview, strip.SegmentPreviews[new(1)]);
        Assert.Equal(2, strip.TotalItemCount);
        Assert.False(strip.TryGetItem(new(3), out _));
        Assert.True(strip.TryGetItem(new(1), out var item));
        Assert.Equal(0, item.Lane);
        Assert.Equal(TimelineItemState.None, item.State);
        List<TimelineRenderItem> visible = [];
        Assert.True(strip.TryQueryIntoCached(100, 101, 0, 1, visible));
        Assert.Equal(new MidoraId(2), Assert.Single(visible).Id);
        strip.GetSegmentPlacementInfo(0, 100, out bool occupied, out long next);
        Assert.True(occupied);
        Assert.Equal(long.MaxValue, next);
        var all = strip.MaterializeRangeSelection(0, long.MaxValue, 0, 1, 0, 1, false, new(0, [], null),
            WorkspaceSelectionRangeMode.Replace);
        Assert.Equal(2, all.Ids.Count);
        Assert.Null(all.RenderIndex);
        Assert.Equal(new MidoraId(1), all.Primary);
    }

    [Fact]
    public void OverviewCountsOnlyProjectedStartsIncludingEmptySegmentsAndSharedColumns()
    {
        var source = new TimelineRenderSnapshot(3, "arrangement",
            [Segment(2, 1, 11, 20), Segment(1, 1, 0, 11), Segment(3, 2, 24, 1000), Segment(4, 1, 90, 96)],
            arrangementLanes: [default, Track(1, 10), Track(2, 11)]);
        var strip = Assert.IsType<TimelineRenderSnapshot>(source.ProjectSegmentStrip(new(10), new(2)));
        Assert.Equal(96, strip.MaximumEndTick);
        Assert.False(strip.HasDedicatedOverview);
        int[] density = new int[5];
        strip.AccumulateOverviewDensity(100, density);
        Assert.Equal([2, 0, 0, 0, 1], density);
        Assert.Throws<OperationCanceledException>(() =>
            strip.AccumulateOverviewDensity(100, density, new CancellationToken(true)));
        Assert.Equal([2, 0, 0, 0, 1], density);

        Array.Clear(density);
        source.AccumulateOverviewDensity(1000, density);
        Assert.Equal([4, 0, 0, 0, 0], density);
    }

    [Fact]
    public void OverviewStartOnAnExactColumnDoesNotRoundBackOrOverflow()
    {
        const long boundary = long.MaxValue / 2;
        var source = new TimelineRenderSnapshot(1, "segments",
            [Segment(1, 1, 768, 1100), Segment(2, 1, boundary, boundary + 1),
                Segment(3, 1, long.MaxValue - 1, long.MaxValue)],
            arrangementLanes: [default, Track(1, 10)]);
        var strip = Assert.IsType<TimelineRenderSnapshot>(source.ProjectSegmentStrip(new(10), new(1)));
        foreach (var snapshot in new[] { strip, source })
        {
            int[] density = new int[10000];
            snapshot.AccumulateOverviewDensity(10000, density);
            Assert.Equal(1, density[768]);
            Assert.Equal(2, density[^1]);
            int[] large = new int[4];
            snapshot.AccumulateOverviewDensity(long.MaxValue, large);
            Assert.Equal([1, 1, 0, 1], large);
        }
    }

    private static ArrangementLaneDescriptor Track(int lane, int id) =>
        new(lane, ArrangementLaneKind.LogicalTrack, new(id), null, 0, true, false, true) { SharedGroupId = new(77) };

    private static TimelineRenderItem Segment(int id, int lane, long start, long end) =>
        new(new(id), TimelineItemKind.Segment, start, end, lane, 0, 0, TimelineItemState.Selected | TimelineItemState.Primary);
}
