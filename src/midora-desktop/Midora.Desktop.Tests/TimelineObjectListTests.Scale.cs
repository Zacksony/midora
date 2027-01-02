using System.Diagnostics;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class TimelineObjectListTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MillionCoincidentOrSparseListUsesTheSameDirectoryForEveryProjection(bool dense)
    {
        using MidoraProject project = new(192);
        const int count = 1_000_000;
        SyntheticSource values = new(count, dense ? static _ => 0 : static i => i);
        using var source = new TimelineObjectListSource(project, values, useRangeCandidates: !dense);
        Assert.False(source.IsActivated);
        Assert.Equal(0, values.ReadCount);
        Stopwatch timer = Stopwatch.StartNew();
        var first = await source.ReadRowsAsync(0, 256);
        double cold = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        await source.PrepareAsync();
        double prepare = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(first, await source.ReadRowsAsync(0, 256));
        timer.Restart();
        var last = await source.ReadRowsAsync(count - 128, 128);
        double end = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(count, last[^1].Id.Value);
        timer.Restart();
        source.ApplyFilter(new() { Key = ListIntervals<int>.Parse("0..63", "Key", 0, 127) });
        var view = source.View;
        await view.PrepareAsync(default);
        double filter = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(500_032, view.Count);
        timer.Restart();
        var target = last[^1].Id;
        var found = await view.LocateAsync(target, CompressedMidoraIdSet.Create([target]));
        double locate = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(500_031, found.Index);
        timer.Restart();
        var range = await view.ReadSelectionAsync(128, 4096);
        int expected = 4096 - 128 + 1;
        Assert.Equal(expected, range.Count);
        Assert.Contains(new MidoraId(257), range);
        Assert.Contains(new MidoraId(8193), range);
        Assert.DoesNotContain(new MidoraId(330), range);
        double selection = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(dense ? 2 * count : count, values.ReadCount);
        Assert.Equal(dense ? 0 : 273, values.RangeReadCount);
        Assert.InRange(view.IndexBytes, 1, count);
        Assert.Equal(0, source.RetainedScalarBytes);
        Assert.InRange(source.DirectorySpillBytes, count * 32L, count * 256L);
        long spill = source.DirectorySpillBytes;
        timer.Restart();
        source.Dispose();
        Assert.False(view.Current);
        output.WriteLine($"ord_list dense={dense} cold_ms={cold:F2} directory_ms={prepare:F2} end_ms={end:F2} " +
            $"filter_ms={filter:F2} locate_ms={locate:F2} selection_ms={selection:F2} close_ms={timer.Elapsed.TotalMilliseconds:F2} " +
            $"spill={spill} source_reads={values.ReadCount} candidates={values.RangeReadCount}");
    }
}
