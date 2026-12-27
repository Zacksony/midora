using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

[Collection("Process-wide memory measurements")]
public sealed class CanonicalReadBufferTests
{
    [Fact]
    public void LeasesAreExclusiveAndDropReferencesAndOversizedStorage()
    {
        var borrowed = CanonicalReadBuffer<Token>.Rent();
        borrowed.Add(new Token());
        var nested = CanonicalReadBuffer<Token>.Rent();
        Assert.NotSame(borrowed, nested);
        CanonicalReadBuffer<Token>.Return(borrowed);
        var next = CanonicalReadBuffer<Token>.Rent();
        Assert.Same(borrowed, next);
        Assert.Empty(next);
        next.EnsureCapacity(8_193);
        CanonicalReadBuffer<Token>.Return(next);
        var small = CanonicalReadBuffer<Token>.Rent();
        Assert.NotSame(next, small);
        Assert.True(small.Capacity < 8_193);
        CanonicalReadBuffer<Token>.Return(small);
        CanonicalReadBuffer<Token>.Return(nested);
        var stats = CanonicalReadBuffer<Token>.Snapshot;
        Assert.True(stats.Leases >= 4);
        Assert.True(stats.PeakCapacity > 8_192);
        Assert.InRange(stats.PeakRetained, 1, 8_192);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8_191)]
    [InlineData(8_192)]
    [InlineData(8_193)]
    [InlineData(16_383)]
    [InlineData(16_384)]
    [InlineData(16_385)]
    [InlineData(32_768)]
    public void OutputPagesOutliveTheLeaseAndHaveNoUnfilledSuffix(int size)
    {
        using var sorter = new BoundedCanonicalMidiRenderEventSorter();
        for (int i = size; i > 0; i--) sorter.Add(Item(i));
        var pages = sorter.ReadPages(default).ToArray();
        sorter.Dispose();
        using var other = new BoundedCanonicalMidiRenderEventSorter();
        other.Add(Item(size + 1));
        Assert.Equal(size + 1, other.ReadPages(default).Single().Items.Single().Tick);
        Assert.Throws<ObjectDisposedException>(() => sorter.ReadPages(default).ToArray());
        Assert.Equal((size + 16_383) / 16_384, pages.Length);
        int index = 0;
        foreach (var page in pages)
        {
            Assert.Equal(Math.Min(size - index, 16_384), page.Items.Count);
            foreach (var value in page.Items)
            {
                Assert.Equal(++index, value.Tick);
                Assert.Equal(MidoraId.FromSequence(index), value.StableObjectId);
            }
        }
        Assert.Equal(size, index);
    }

    [Fact]
    public void CancellationAndInterleavedReadersCannotLeakOrReorderEvents()
    {
        Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 4 }, iteration =>
        {
            using var sorter = new BoundedCanonicalMidiRenderEventSorter();
            using var stop = new CancellationTokenSource();
            int first = 1 + iteration * 64;
            for (int i = 63; i >= 0; --i) sorter.Add(Item(first + i));
            if (iteration % 2 == 0)
            {
                stop.Cancel();
                Assert.Throws<OperationCanceledException>(() => sorter.ReadPages(stop.Token).ToArray());
                return;
            }
            var page = Assert.Single(sorter.ReadPages(stop.Token));
            for (int i = 0; i < 64; ++i) Assert.Equal(first + i, page.Items[i].Tick);
        });
        var stats = BoundedCanonicalMidiRenderEventSorter.WorkspaceSnapshot;
        Assert.InRange(stats.PeakRetained, 64, 8_192);
    }

    [Fact]
    public void ShortAndEmptyWindowsDoNotAllocateFullPageArrays()
    {
        static long Measure()
        {
            long initial = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 128; i++)
            {
                using var sorter = new BoundedCanonicalMidiRenderEventSorter();
                if ((i & 1) == 1) sorter.Add(Item(1));
                foreach (var page in sorter.ReadPages(default)) GC.KeepAlive(page);
            }
            return GC.GetAllocatedBytesForCurrentThread() - initial;
        }
        Measure();
        long allocated = Measure();
        Assert.True(allocated < 256 * 1024, $"Allocated {allocated} bytes for 128 short windows.");
    }

    private static CanonicalMidiEvent Item(int tick)
    {
        MidoraId id = MidoraId.FromSequence(tick);
        return new(tick, 0, 0, MidiMessage.ProgramChange(0, 1), CanonicalEventRole.DirectMidi,
            tick, 0, 0, new SourceReference(TrackId: id, SegmentId: id, Tick: tick,
                Origin: SourceOrigin.DirectMidiChannelEvent, DirectMidiObjectId: id), id, 0, tick);
    }

    private sealed class Token;
}
