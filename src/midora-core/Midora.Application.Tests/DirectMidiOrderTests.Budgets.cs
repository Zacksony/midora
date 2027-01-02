using Midora.Domain;
using static Midora.Application.DirectMidiPlacement;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellingResidentOutputStopsWithinOneBlockEvenWithEqualOrders(bool inverted)
    {
        using var cancel = new CancellationTokenSource();
        using var scope = BulkEditPreparationContext.Enter(cancel.Token);
        int writes = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var planner = new Planner(scope, _ =>
            {
                writes++;
                cancel.Cancel();
            }, _ => Assert.Fail("No fallback necessary."));
            // A single group fits the resident planner exactly. Include a
            // source-order inversion and a retained run with the same order.
            for (int i = 1; i <= 4095; ++i)
            {
                if (inverted)
                    planner.Add(new(768, 0, new(i), 750, i, Part.Event, Rank.Control, Placement.Arrive));
                else
                    planner.Add(new(768, 0, new(i), 768, i, Part.On, Rank.On, Placement.Stay));
            }
            planner.Add(new(768, 0, new(4096), 750, 4096, Part.Event, Rank.Program, Placement.Arrive));
            planner.Flush();
        });
        Assert.InRange(writes, 1, 256);
        Assert.Equal(0, scope.Resources.PeakSpillBytes);
        Assert.Equal((0L, 0L, 0L), (scope.Resources.WorkingBytes, scope.Resources.ResidentBytes, scope.Resources.SpillBytes));
    }

    private sealed class DescendingEvents(int count) : IPureMidiSegmentContentSource
    {
        public int NoteCount => 0;
        public int ChannelEventCount => count;
        public int OpaqueEventCount => 0;
        public string ContentFingerprint => "descending-channel-events";
        public int Reads { get; private set; }
        public DirectMidiNoteValue GetNote(int index) => throw new NotSupportedException();
        public OpaqueMidiEventValue GetOpaqueEvent(int index) => throw new NotSupportedException();
        public DirectMidiChannelEventValue GetChannelEvent(int index) =>
            new(new MidoraId(1000 + index), 768, DirectMidiChannelEventKind.ControlChange, 62, 3, count - index);
        public int FindNoteIndex(MidoraId id) => -1;
        public int FindChannelEventIndex(MidoraId id) => id.Value >= 1000 && id.Value < count + 1000
            ? (int)id.Value - 1000 : -1;
        public int FindOpaqueEventIndex(MidoraId id) => -1;
        public IEnumerable<DirectMidiNoteValue> QueryNotes(long startTick, long endTick,
            int minimumKey = 0, int maximumKey = 127) => [];
        public IEnumerable<OpaqueMidiEventValue> QueryOpaqueEvents(long startTick, long endTick) => [];
        public IEnumerable<DirectMidiChannelEventValue> QueryChannelEvents(long startTick, long endTick)
        {
            if (startTick > 768 || endTick <= 768) yield break;
            for (int i = 0; i < count; i++)
            {
                Reads++;
                yield return GetChannelEvent(i);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnindexedEventQueriesUseTheTransactionBudget(bool nested)
    {
        using var f = new Song();
        const int count = 65_537;
        var source = new DescendingEvents(count);
        var events = f.Segment.ChannelEvents;
        events.AdoptContentSource(source, 1);
        if (nested)
        {
            var inner = BoundedDirectMidiEventSource.Capture(events);
            events = new MidiSegment(f.Project).ChannelEvents;
            events.AdoptContentSource(inner, 2);
        }
        var query = events.CreateQuerySnapshot();
        using (var small = BulkEditPreparationContext.Enter(resources: new BoundedEditResources(
            new PagedEditResourceBudget(maximumResidentBytes: 0, maximumSpillBytes: 1))))
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                BoundedDirectMidiEventSource.OrderedForEdit(query, 768, 769, small).First());
            Assert.Contains("temporary-storage", ex.Message);
            Assert.Equal((0L, 0L, 0L), (small.Resources.WorkingBytes, small.Resources.ResidentBytes, small.Resources.SpillBytes));
        }
        using var scope = BulkEditPreparationContext.Enter(resources:
            new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        int before = source.Reads;
        int seen = 0;
        foreach (var value in BoundedDirectMidiEventSource.OrderedForEdit(query, 768, 769, scope))
        {
            if (++seen != value.Order || value.Id.Value != 1000 + count - seen)
                Assert.Fail("The channel source was not merged in Tick/Order/ID order.");
        }
        Assert.Equal(count, seen);
        Assert.Equal(count, source.Reads - before);
        Assert.True(scope.Resources.PeakSpillBytes > 0);
        Assert.Equal((0L, 0L, 0L), (scope.Resources.WorkingBytes, scope.Resources.ResidentBytes, scope.Resources.SpillBytes));
    }
}
