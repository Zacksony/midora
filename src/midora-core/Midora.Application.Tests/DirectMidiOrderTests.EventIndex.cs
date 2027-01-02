using Midora.Domain;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    // A single reversed pair AFTER the first page invalidates just one of
    // the three proofs. Compare with both an independent oracle and the
    // ordinary merge forced by a pre-existing (identity) overlay.
    [Theory]
    [InlineData(4095, "none")]
    [InlineData(4096, "none")]
    [InlineData(4099, "id")]
    [InlineData(4099, "old-order")]
    [InlineData(4099, "new-order")]
    [InlineData(4099, "new-tick")]
    [InlineData(4099, "delete")]
    [InlineData(4099, "ties")]
    public void ChannelPatchVerifiesEveryOrderedIndexIndependently(int count, string reversal)
    {
        using var song = new Song();
        using var scope = BulkEditPreparationContext.Enter(project: song.Project, resources:
            new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        var points = Enumerable.Range(0, count)
            .Select(_ => new DirectMidiChannelEvent(song.Project) { Kind = Kind.ControlChange, Data1 = 11, Data2 = 60 })
            .ToArray();
        if (reversal == "id") (points[^1], points[^2]) = (points[^2], points[^1]);
        for (int i = 0; i < count; i++)
        {
            points[i].Tick = 500;
            points[i].Order = reversal == "old-order" && i == count - 1 ? 1 : i + 1;
            song.Segment.ChannelEvents.Add(points[i]);
        }
        var original = BoundedDirectMidiEventSource.Capture(song.Segment.ChannelEvents);
        var patch = new BoundedDirectEventDelta[count];
        for (int i = 0; i < count; i++)
        {
            var item = original.GetChannelEvent(i);
            bool tail = i == count - 1;
            var current = item with
            {
                Data1 = i % 3 == 0 ? 10 : 11, Data2 = i & 127,
                Tick = reversal == "new-tick" && tail ? 399 : 400,
                Order = reversal == "ties" || reversal == "new-order" && tail ? 1 : i + 1
            };
            patch[i] = new(i, reversal == "delete" || i % 11 == 0 && i < count - 2, item, current);
        }

        using var transaction = scope.Resources.BeginResourceLease();
        var seed = Apply(original, [new(1, false, patch[1].Original, patch[1].Original)]);
        var candidate = Apply(original, patch);
        var merged = Apply(seed, patch);
        var survivors = patch.Where(x => !x.Deleted).Select(x => x.Value).ToArray();
        var ordered = survivors.OrderBy(v => v.Tick).ThenBy(v => v.Order).ThenBy(v => v.Id).ToArray();
        Assert.Equal(merged.ContentFingerprint, candidate.ContentFingerprint);
        Assert.Equal(merged.GetTargetCounts(default).OrderBy(k => k.Key.Number),
            candidate.GetTargetCounts(default).OrderBy(k => k.Key.Number));
        Assert.Equal(ordered, candidate.QueryChannelEvents(0, 1000));
        Assert.Equal(ordered, merged.QueryChannelEvents(0, 1000));
        foreach (long tick in new long[] { 399, 400, 500 })
        {
            Assert.Equal(ordered.Where(v => v.Tick == tick), candidate.QueryChannelEvents(tick, tick + 1));
            Assert.Equal(merged.GetChannelEventRangeFingerprint(tick, tick + 1),
                candidate.GetChannelEventRangeFingerprint(tick, tick + 1));
        }
        Assert.Equal(survivors.Length, candidate.ChannelEventCount);
        for (int visible = 0; visible < survivors.Length; visible++)
        {
            Assert.Equal(survivors[visible], candidate.GetChannelEvent(visible));
            Assert.Equal(visible, candidate.FindChannelEventIndex(survivors[visible].Id));
        }
        foreach (var removed in patch.Where(x => x.Deleted))
            Assert.Equal(-1, candidate.FindChannelEventIndex(removed.Value.Id));

        BoundedDirectMidiEventSource Apply(BoundedDirectMidiEventSource root, BoundedDirectEventDelta[] changes)
        {
            using var store = new BoundedEditRecordStore<BoundedDirectEventDelta>(scope.Resources);
            foreach (var item in changes) store.Add(item, default);
            store.Seal();
            using var source = new BoundedImmutableValueSource<BoundedDirectEventDelta>(store);
            return root.Apply(source, scope.Resources, default);
        }
    }
}
