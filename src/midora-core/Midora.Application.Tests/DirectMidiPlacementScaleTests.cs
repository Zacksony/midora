using System.Diagnostics;
using Midora.Domain;
using Xunit.Abstractions;
using static Midora.Application.DirectMidiPlacement;

namespace Midora.Application.Tests;

public sealed class DirectMidiPlacementScaleTests(ITestOutputHelper output)
{
    // No result array: each slot is checked against an independently known
    // order. In the alternating case, every adjacent pair of PC -> MSB
    // chains forms a cycle (the later MSB also precedes the earlier PC).
    [Theory]
    [InlineData(65_536, 1, false)]
    [InlineData(262_144, 1, false)]
    [InlineData(1_048_576, 1, false)]
    [InlineData(65_536, 1, true)]
    [InlineData(262_144, 1, true)]
    [InlineData(1_048_576, 1, true)]
    [InlineData(64, 4096, true)]
    public void HotTicksAreLinearSpaceAndReturnEveryPage(int width, int ticks, bool cycle)
    {
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0));
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        int writes = 0;
        var watch = Stopwatch.StartNew();
        using (var planner = new Planner(scope, change =>
        {
            long row = change.Item.Id.Value - 1, ordinal = row % width;
            Assert.Equal(ordinal, change.Order);
            Assert.Equal(row / width, change.Item.Tick);
            Assert.Equal(row - row / width - 1, writes++);
        }, _ => Assert.Fail("No stationary rows.")))
        {
            for (int tick = 0; tick < ticks; tick++)
                for (int i = width - 1; i >= 0; i--)
                {
                    int id = tick * width + i + 1;
                    planner.Add(new(tick, 0, new(id), i / 2, id,
                        cycle ? Part.Event : Part.Off,
                        !cycle ? Rank.Off : i % 2 == 0 ? Rank.Program : Rank.Msb, Placement.Arrive));
                }
            planner.Flush();
        }
        watch.Stop();
        Assert.Equal((width - 1) * ticks, writes);
        Assert.Equal(width > resources.Budget.PageRecordCount, resources.PeakSpillBytes > 0);
        Assert.InRange(resources.PeakWorkingBytes, 1, 64L << 20);
        Assert.Equal(0, resources.PeakResidentBytes);
        Assert.Equal((0L, 0L, 0L), (resources.SpillBytes, resources.WorkingBytes, resources.ResidentBytes));
        output.WriteLine($"ord_dense width={width} ticks={ticks} cycle={cycle} changes={writes} " +
            $"ms={watch.Elapsed.TotalMilliseconds:F2} working={resources.PeakWorkingBytes} spill={resources.PeakSpillBytes}");
    }
}
