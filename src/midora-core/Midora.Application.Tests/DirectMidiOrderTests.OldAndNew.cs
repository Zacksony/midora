using Midora.Domain;
using static Midora.Application.DirectMidiPlacement;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    // Mix held rows with multiple incoming chains. Verify the output as an
    // execution stream, not by the enumeration order of planner corrections.
    [Fact]
    public void OrderIsIndependentOfPageCutAndEnumerationEvenAtTheLongLimit()
    {
        var random = new Random(0x4f5244);
        int refused = 0, warned = 0, normal = 0;
        for (int trial = 0; trial < 240; ++trial)
        {
            int count = 65 + trial % 70;
            var input = new Item[count];
            bool dense = trial % 2 == 0;
            bool transfers = trial % 5 == 0;
            int old = 1 + trial % 13;
            for (int i = 0; i < count; ++i)
            {
                Rank rank = (Rank)random.Next(7);
                if (i >= old && trial % 4 == 1) rank = Rank.Control;
                int tie = random.Next(8);
                long order = dense ? long.MaxValue - tie : tie;
                var part = rank switch
                {
                    Rank.On => Part.On, Rank.Off => Part.Off,
                    Rank.Special when random.Next(2) == 0 => Part.Opaque,
                    _ => Part.Event
                };
                long id = i + 1;
                input[i] = new(768, order, new MidoraId(id), i < old ? 768 : 760 + random.Next(7),
                    transfers ? count + 1 - id : id, part, rank,
                    i < old ? Placement.Stay : Placement.Arrive, (byte)random.Next(16));
            }

            var expected = Run(input, 4096);
            random.Shuffle(input.AsSpan());
            var actual = Run(input, 64);
            Assert.Equal(expected.Orders, actual.Orders);
            Assert.Equal(expected.Failure, actual.Failure);
            Assert.Equal(expected.Warning, actual.Warning);
            if (actual.Failure != null)
            {
                Assert.Contains("tick 768", actual.Failure);
                refused++;
                continue;
            }

            static int Priority(Item value) => value.Part == Part.Opaque ? 2 : value.Part == Part.Off ? 0 : 1;
            static IEnumerable<MidoraId> Source(IEnumerable<Item> rows) =>
                rows.OrderBy(v => v.Order).ThenBy(Priority).ThenBy(v => v.SourceIdentity).Select(v => v.Id);
            var result = input.Select(v => v with { Order = actual.Orders![v.Id.Value - 1] })
                .OrderBy(v => v.Order).ThenBy(Priority).ThenBy(v => v.Id.Value).ToArray();
            Assert.Equal(Source(input.Where(v => v.Existing)), result.Where(v => v.Existing).Select(v => v.Id));
            foreach (var chain in input.Where(v => !v.Existing).GroupBy(v => v.SourceTick))
                Assert.Equal(Source(chain), result.Where(v => v.SourceTick == chain.Key).Select(v => v.Id));
            Assert.All(result, v => Assert.True(v.Order >= 0));
            foreach (var equal in result.GroupBy(v => v.Order).Where(g => g.Count() > 1))
                Assert.All(equal, x => Assert.True(x.Existing));
            if (actual.Warning == 1)
            {
                warned++;
                Assert.All(result.Take(old), x => Assert.True(x.Existing));
            }
            else
            {
                normal++;
                Assert.Equal(0, actual.Warning);
            }
        }
        Assert.True(refused > 0 && warned > 0 && normal > 0);

        static (long[]? Orders, string? Failure, int Warning) Run(Item[] items, int page)
        {
            using var scope = BulkEditPreparationContext.Enter(resources: new BoundedEditResources(
                new PagedEditResourceBudget(pageRecordCount: page, maximumResidentBytes: 0)));
            var orders = items.OrderBy(v => v.Id.Value).Select(v => v.Order).ToArray();
            int warning = 0;
            string? failure = null;
            using (var planner = new Planner(scope, c => orders[c.Item.Id.Value - 1] = c.Order, _ => warning++))
            {
                foreach (var item in items) planner.Add(item);
                try { planner.Flush(); }
                catch (InvalidOperationException ex) { failure = ex.Message; }
            }
            Assert.Equal((0L, 0L, 0L), (scope.Resources.WorkingBytes,
                scope.Resources.ResidentBytes, scope.Resources.SpillBytes));
            return (failure == null ? orders : null, failure, warning);
        }
    }
}
