using Midora.Domain;
using static Midora.Application.DirectMidiPlacement;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(64)]
    [InlineData(4096)]
    public void InstrumentAndInvertedChainsDoNotShareAnOrderingSlot(int capacity)
    {
        using var scope = BulkEditPreparationContext.Enter(resources:
            new BoundedEditResources(new PagedEditResourceBudget(pageRecordCount: capacity,
                maximumResidentBytes: 0)));
        long[] order = new long[132];
        using (var planner = new Planner(scope, c => order[(int)c.Item.Id.Value - 1] = c.Order,
            _ => Assert.Fail("Nothing stationary.")))
        {
            planner.Add(new(7, 0, new(3), 41, 3, Part.Event, Rank.Program, Placement.Instrument));
            planner.Add(new(7, 0, new(4), 41, 4, Part.On, Rank.On, Placement.Arrive));
            planner.Add(new(7, 0, new(2), 41, 2, Part.Event, Rank.Lsb, Placement.Instrument));
            for (int i = 5; i <= 132; i++)
                planner.Add(new(7, 0, new(i), 41, i, Part.Event, Rank.Control, Placement.Arrive));
            planner.Add(new(7, 0, new(1), 41, 1, Part.Event, Rank.Msb, Placement.Instrument));
            planner.Flush();
        }
        Assert.Equal(Enumerable.Range(0, 132).Select(i => (long)i), order);
        Assert.Equal((0L, 0L, 0L), (scope.Resources.WorkingBytes, scope.Resources.ResidentBytes, scope.Resources.SpillBytes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RawSuffixDoesNotLeapfrogPressureAndReportsAnOldAttack(bool attack)
    {
        static (long[] Orders, int Fallback) Resolve(bool attack, int page)
        {
            using var scope = BulkEditPreparationContext.Enter(resources:
                new BoundedEditResources(new PagedEditResourceBudget(pageRecordCount: page,
                    maximumResidentBytes: 0)));
            int notices = 0;
            long[] orders = new long[129];
            using (var planner = new Planner(scope, c => orders[(int)c.Item.Id.Value - 1] = c.Order,
                _ => notices++))
            {
                if (attack)
                    planner.Add(new(7, 0, new(129), 7, 129, Part.On, Rank.On, Placement.Stay));
                // 126 pressure messages then PC, then another tick's earlier bank.
                for (int i = 1; i <= 126; i++)
                    planner.Add(new(7, 0, new(i), 41, i, Part.Event, Rank.Special, Placement.Arrive));
                planner.Add(new(7, 0, new(127), 41, 127, Part.Event, Rank.Program, Placement.Arrive));
                planner.Add(new(7, 0, new(128), 42, 128, Part.Event, Rank.Msb, Placement.Arrive));
                planner.Flush();
            }
            Assert.Equal(page == 64, scope.Resources.PeakSpillBytes > 0);
            Assert.Equal((0L, 0L, 0L), (scope.Resources.WorkingBytes,
                scope.Resources.ResidentBytes, scope.Resources.SpillBytes));
            return (orders, notices);
        }

        var small = Resolve(attack, 4096);
        var paged = Resolve(attack, 64);
        Assert.Equal(small.Orders, paged.Orders);
        Assert.Equal(attack ? 1 : 0, small.Fallback);
        Assert.Equal(small.Fallback, paged.Fallback);
        Assert.Equal(attack ? 1 : 0, small.Orders[127]);
        Assert.Equal(attack ? 127 : 126, small.Orders[125]);
        Assert.Equal(attack ? 128 : 127, small.Orders[126]);
    }

    // Deliberately independent O(n^3) reachability oracle for small arrivals.
    // Same source tick and same class are chronological. Between ticks the
    // class wins. Only mutually reachable messages revert to chronology.
    [Fact]
    public void ConflictsAreLocalEvenWhenOneClassStraddlesTheCycle()
    {
        using var scope = BulkEditPreparationContext.Enter();
        var random = new Random(0x15);
        for (int trial = 0; trial < 8192; trial++)
        {
            int count = random.Next(2, 12);
            int tick = 0;
            var input = new (int Tick, Rank Rank)[count];
            for (int i = 0; i < count; i++)
                input[i] = (tick += random.Next(2), (Rank)random.Next(6));
            if (trial == 0)
                input = [(1, Rank.On), (1, Rank.Off), (1, Rank.On), (2, Rank.Off)];
            else if (trial == 1)
                input = [(1, Rank.Control), (2, Rank.Program), (2, Rank.Control), (2, Rank.Msb)];
            int n = input.Length;
            bool[,] reach = new bool[n, n];
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                    if (input[a].Tick == input[b].Tick || input[a].Rank <= input[b].Rank) reach[a, b] = true;
                    else reach[b, a] = true;
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                        reach[i, j] |= reach[i, k] && reach[k, j];

            var expected = Enumerable.Range(0, n).ToArray();
            Array.Sort(expected, (a,b) => a == b || reach[a,b] == reach[b,a] ? a - b : reach[a,b] ? -1 : 1);
            var orders = new long[n];
            using var planner = new Planner(scope,
                change => orders[(int)change.Item.Id.Value - 1] = change.Order,
                _ => Assert.Fail("No stationary messages."));
            for (int i = n - 1; i >= 0; --i)
                planner.Add(new(768, 0, new(i + 1), input[i].Tick, i + 1,
                    Part.Event, input[i].Rank, Placement.Arrive));
            planner.Flush();
            Assert.Equal(Enumerable.Range(0, n).Select(i => (long)i), orders.Order());
            Assert.Equal(expected, Enumerable.Range(0, n).OrderBy(i => orders[i]));
        }
    }
}
