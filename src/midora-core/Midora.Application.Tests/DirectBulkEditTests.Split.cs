using System.Collections.Frozen;
using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed partial class DirectBulkEditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitCannotUseAnArbitrarySelectionComparerToExcludeAnIncumbent(bool frozen)
    {
        using var f = new Fixture();
        var original = f.Add(false, 0, 20, 60);
        var blocker = f.Add(false, 1, 1, 60);
        var comparer = EqualityComparer<MidoraId>.Create((_, _) => true, _ => 0);
        HashSet<MidoraId> set = new(comparer) { original };
        IReadOnlySet<MidoraId> ids = frozen ? set.ToFrozenSet(comparer) : set;
        Assert.True(ids.Contains(blocker)); // Not actually one of the requested stable IDs.
        var split = SplitDirectMidiNotes(f.Current.Id, ids,
            new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 });
        f.Document.Execute(split);
        Assert.Equal([original], split.ResultSelectionIds);
        Assert.Equal([original, blocker], f.Ids(false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(8195)]
    public void SplitTickIndexIsExactWithSpilledPagesAndUnorderedQueries(int count)
    {
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0, pageRecordCount: 64));
        using var ticks = new BoundedEditRecordStore<long>(resources);
        var expected = Enumerable.Range(0, count).Select(i => long.MaxValue - (count - 1L - i) * 5).ToArray();
        ticks.AddRange(expected);
        ticks.Seal();
        using (var lookup = new BoundedSplitTickIndex(ticks, resources, default))
        {
            Assert.False(lookup.Contains(-1));
            Assert.False(lookup.Contains(0));
            foreach (int i in Enumerable.Range(0, count).OrderBy(i => i * 2131 % 3917))
            {
                long value = expected[i];
                Assert.True(lookup.Contains(value));
                Assert.False(lookup.Contains(value - 1));
                if (i + 1 < count) Assert.False(lookup.Contains(value + 1));
            }
            Assert.True(resources.PeakWorkingBytes < 32 * 1024);
        }
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(count * sizeof(long), resources.SpillBytes);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => new BoundedSplitTickIndex(ticks, resources, cts.Token));
        Assert.Equal(0, resources.WorkingBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SplitRetainsAllEndpointKindsAndReservesOrdersEvenForARejectedHalf(int highest)
    {
        using var f = new Fixture();
        var a = f.Add(false, 10, 20, 60);
        var b = f.Add(false, 10, 22, 61);
        long Max(int i) => highest == i ? 90 : 43;
        var blocker = f.Add(false, 11, 1, 60); // Displaces A's right half.
        f.Add(false, 11, Max(0), 50);
        f.Add(false, 9, Max(1) - 1, 54); // NoteOff is at the cut.
        f.Add(true, 11, Max(2));
        f.Current.OpaqueEvents.Add(new(f.Project)
            { Tick = 11, Kind = OpaqueMidiEventKind.Meta, MetaType = 1, Payload = [], Order = Max(3) });
        var before = f.Current;
        var candidates = Enumerable.Range(0, 4095).Select(i => f.Add(false, 40 + i * 3, 5000 - i)).ToArray();
        var ids = candidates.Concat([b, a]).ToArray();
        using var scope = BulkEditPreparationContext.Enter(resources: new(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        var split = SplitDirectMidiNotes(before.Id, ids, new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 });
        using var ready = f.Document.PrepareEdit(split);
        Assert.Same(before, f.Current);
        f.Document.ExecutePrepared(ready);
        Assert.Equal(ids.Length * 2 - 1, split.ResultSelectionIds.Count);
        var after = f.Current;
        var values = after.Notes.QueryValues(10, 12).Where(v => v.Key >= 60).ToArray();
        Assert.Equal(4, values.Length);
        // ORD05: releases precede the incumbent attack, not the old
        // high-water mark. The unrelated late release keeps its number.
        Assert.Equal(0, values.Single(v => v.Id == a).NoteOffOrder);
        Assert.Equal(2, values.Single(v => v.Id == blocker).NoteOnOrder);
        Assert.Equal(1, values.Single(v => v.Id == b).NoteOffOrder);
        Assert.Equal(Max(1), after.Notes.QueryValues(9, 10).Single().NoteOffOrder);
        var half = values.Single(v => v.Key == 61 && v.StartTick == 11);
        Assert.Equal((94L, 23L, 73), (half.NoteOnOrder, half.NoteOffOrder, (int)half.NoteOffVelocity));
        Assert.Equal([a, b, half.Id], split.ResultSelectionIds.Take(3));
        f.Document.Undo();
        Assert.Same(before, f.Current);
        f.Document.Redo();
        Assert.Same(after, f.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitOfOverlappingNotesUsesIdenticalTieBreakWithAndWithoutUnselectedNotes(bool includeUnrelated)
    {
        using var f = new Fixture();
        // Later physical note has the earlier formal order. It owns tick 1
        // and the new tick 2 even though the other original starts at tick 0.
        var first = f.Add(false, 0, 50, 60);
        f.Current.Notes[0].LengthTicks = 3;
        var second = f.Add(false, 1, 10, 60);
        var ids = Enumerable.Range(0, 4095).Select(i => f.Add(false, 20 + i * 3, 100 + i))
            .Concat([first, second]).ToArray();
        if (includeUnrelated) f.Add(false, 90_000, 50);
        var split = SplitDirectMidiNotes(f.Current.Id, ids,
            new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 });
        f.Document.Execute(split);
        var notes = f.Current.Notes.QueryValues(0, 3).OrderBy(n => n.StartTick).ToArray();
        Assert.Equal(3, notes.Length);
        Assert.Equal(first, notes[0].Id);
        Assert.Equal(second, notes[1].Id);
        Assert.Equal((1L, 11L), (notes[2].NoteOnOrder, notes[2].NoteOffOrder));
        Assert.Equal([second, notes[2].Id, first], split.ResultSelectionIds.Take(3));
    }

    [Fact]
    public void SplitMakesRoomAtSaturatedOrderAndDisposesUncommittedPreparation()
    {
        using var f = new Fixture();
        var ids = Enumerable.Range(0, 4097).Select(i => f.Add(false, i * 3, i * 2)).ToArray();
        f.Current.OpaqueEvents.Add(new(f.Project)
            { Tick = 1, Kind = OpaqueMidiEventKind.Meta, MetaType = 1, Payload = [], Order = long.MaxValue - 1 });
        var original = f.Current;
        long first = f.Project.NextStableId;
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0));
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var split = SplitDirectMidiNotes(original.Id, ids, new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 });
        using (var ready = f.Document.PrepareEdit(split))
        {
            Assert.Same(original, f.Current);
            Assert.Equal(first, f.Project.NextStableId);
        }
        Assert.Same(original, f.Current);
        Assert.Equal(first, f.Project.NextStableId);
        Assert.Empty(f.Document.History);
        Assert.Equal(0, resources.SpillBytes + resources.ResidentBytes + resources.WorkingBytes);
    }
}
