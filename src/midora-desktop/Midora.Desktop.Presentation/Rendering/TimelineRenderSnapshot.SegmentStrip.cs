using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Rendering;

public sealed partial class TimelineRenderSnapshot
{
    // The strip is a view on one physical Arrangement row, not a second
    // Arrangement. Keep the index, preview sources and their cache identities.
    internal TimelineRenderSnapshot? ProjectSegmentStrip(MidoraId trackId, MidoraId owner)
    {
        if (!ItemsById.TryGetValue(owner, out var item) || item.Kind != TimelineItemKind.Segment
            || (uint)item.Lane >= (uint)ArrangementLanes.Count
            || ArrangementLanes[item.Lane].ObjectId != trackId
            || !_segmentIntervalsByLane.TryGetValue(item.Lane, out var intervals))
            return null;

        return new TimelineRenderSnapshot(this, trackId, new StripSource(this, item.Lane, intervals));
    }

    private TimelineRenderSnapshot(TimelineRenderSnapshot parent, MidoraId trackId, StripSource source)
        : this(parent.SemanticRevision, $"segment-strip:{trackId.Value}", [], itemSource: source)
    {
        SegmentPreviews = parent.SegmentPreviews;
    }

    internal bool TryGetSegmentWindow(MidoraId id, out SegmentEditWindow window)
    {
        window = default;
        if (!TryGetItem(id, out var item) || item.Kind != TimelineItemKind.Segment) return false;
        GetSegmentPlacementInfo(item.Lane, item.StartTick, out bool occupied, out long next);
        long offset = SegmentPreviews.TryGetValue(id, out var preview) ? preview.ContentOffsetTick : 0;
        if (!occupied || item.Length <= 0 || item.EndTick > next || offset < 0
            || offset > long.MaxValue - item.Length) return false;
        window = new(id, item.StartTick, offset, item.Length, next);
        return true;
    }

    internal bool IsSegmentStrip => _itemSource is StripSource;

    // Edit-cursor cuts use a strict interior, not the navigation seam rule.
    // No note data, viewport or visible-item query is involved.
    internal bool TryGetStripInterior(long tick, out MidoraId segment)
    {
        segment = default;
        if (_itemSource is not StripSource source) return false;
        int index = source.FirstIntersecting(tick);
        if (index == source.Intervals.Length || source.Intervals[index].StartTick >= tick) return false;
        segment = source.Intervals[index].Id;
        return true;
    }

    internal bool ProjectsArrangement(TimelineRenderSnapshot? arrangement) =>
        _itemSource is StripSource source && ReferenceEquals(source.Parent, arrangement);

    // Source windows are non-overlapping and translate by the same delta.
    // For a dense selection sweep the existing sorted array with two cursors;
    // for a handful of items in a long track query the index instead.
    internal bool CanTranslateStrip(TimelineSelectionSnapshot selection, long delta, bool copy)
    {
        if (_itemSource is not StripSource source) return false;
        var intervals = source.Intervals;
        if (selection.Count == intervals.Length && !copy) return true;
        if (delta == 0) return !copy;
        if (selection.Count == 1 || selection.Count < intervals.Length / 16)
        {
            foreach (var id in selection.Ids)
            {
                if (!source.TryGetById(id, out var item)) return false;
                long start = item.StartTick + delta, end = item.EndTick + delta;
                for (int i = source.FirstIntersecting(start); i < intervals.Length && intervals[i].StartTick < end; i++)
                    if (copy || !selection.Contains(intervals[i].Id)) return false;
            }
            return true;
        }

        int other = 0;
        foreach (ref readonly var original in intervals.AsSpan())
        {
            if (!selection.Contains(original.Id)) continue;
            long start = original.StartTick + delta, end = original.EndTick + delta;
            while (other < intervals.Length)
            {
                ref readonly var target = ref intervals[other];
                if (target.StartTick >= end) break;
                if (target.EndTick > start && (copy || !selection.Contains(target.Id))) return false;
                other++;
            }
            if (other == intervals.Length) return true;
        }
        return true;
    }

    internal long PreviousStripEnd(long start)
    {
        if (_itemSource is not StripSource source) return 0;
        int index = source.FirstIntersecting(start);
        return index == 0 ? 0 : source.Intervals[index - 1].EndTick;
    }

    private bool TryGetSegmentIntervals(int lane, out SegmentPlacementInterval[] intervals)
    {
        if (lane == 0 && _itemSource is StripSource source)
        {
            intervals = source.Intervals;
            return true;
        }
        return _segmentIntervalsByLane.TryGetValue(lane, out intervals!);
    }

    private sealed class StripSource(TimelineRenderSnapshot parent, int lane,
        SegmentPlacementInterval[] intervals) : ITimelineRenderItemSource
    {
        public TimelineRenderSnapshot Parent => parent;
        public SegmentPlacementInterval[] Intervals => intervals;
        public long Count => intervals.Length;
        public long MaximumEndTick => intervals[^1].EndTick;
        public ulong ContentFingerprint => TimelineContentFingerprint.Combine(parent.ContentFingerprint, (ulong)lane);

        public void AccumulateOverviewDensity(long extent, Span<int> destination, CancellationToken cancellationToken)
        {
            // One start per Segment, including empty ones. Never expand its preview.
            for (int i = 0; i < intervals.Length; i++)
            {
                if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                CountOverviewStart(intervals[i].StartTick, extent, destination);
            }
        }

        public void QueryInto(long startTick, long endTick, int firstLane, int lastLaneExclusive,
            List<TimelineRenderItem> destination)
        {
            if (firstLane > 0 || lastLaneExclusive <= 0 || endTick <= startTick) return;
            for (int i = FirstIntersecting(startTick); i < intervals.Length && intervals[i].StartTick < endTick; i++)
                destination.Add(Project(parent.ItemsById[intervals[i].Id]));
        }

        public void VisitInto(long startTick, long endTick, int firstLane, int lastLaneExclusive,
            Action<TimelineRenderItem> visitor)
        {
            if (firstLane > 0 || lastLaneExclusive <= 0 || endTick <= startTick) return;
            for (int i = FirstIntersecting(startTick); i < intervals.Length && intervals[i].StartTick < endTick; i++)
                visitor(Project(parent.ItemsById[intervals[i].Id]));
        }

        // Same-track segment intervals never overlap. A seam belongs to the right segment.
        public int FirstIntersecting(long tick)
        {
            int low = 0, high = intervals.Length;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (intervals[middle].EndTick <= tick) low = middle + 1;
                else high = middle;
            }
            return low;
        }

        public bool TryGetById(MidoraId id, out TimelineRenderItem item)
        {
            if (parent.ItemsById.TryGetValue(id, out var original)
                && original.Lane == lane && original.Kind == TimelineItemKind.Segment)
            {
                item = Project(original);
                return true;
            }
            item = default;
            return false;
        }

        public IEnumerable<TimelineRenderItem> EnumerateAll()
        {
            foreach (var interval in intervals)
                yield return Project(parent.ItemsById[interval.Id]);
        }

        private static TimelineRenderItem Project(TimelineRenderItem item) => item with
        {
            Lane = 0,
            State = item.State & ~(TimelineItemState.Selected | TimelineItemState.Primary)
        };
    }
}
