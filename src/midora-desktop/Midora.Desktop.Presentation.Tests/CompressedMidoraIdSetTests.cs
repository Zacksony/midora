using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

public sealed class CompressedMidoraIdSetTests
{
    [Fact]
    public void RemovingSelectedIdsDoesNotReanchorOrInventAPrimary()
    {
        var selected = new WorkspaceSelection();
        var source = new WorkspaceTimelineSelectionSource(WorkspaceTimelineSelectionKind.DirectMidiNote, new(100));
        MidoraId first = new(1), second = new(2), third = new(3);
        selected.ApplyRange([first, second, third], WorkspaceSelectionRangeMode.Replace, source);
        selected.AdoptMaterialized(selected.SharedIds, second, third);
        var retained = selected.PrepareRetained(selected.SharedIds.Remove(first));
        Assert.Equal(3, selected.Ids.Count);
        selected.AdoptPrepared(retained);
        Assert.Equal(second, selected.Primary);
        Assert.Equal(third, selected.Anchor);
        Assert.Equal(source, selected.HomogeneousTimelineSource);
        selected.AdoptMaterialized(selected.SharedIds, null, third);
        selected.AdoptPrepared(selected.PrepareRetained(selected.SharedIds.Remove(second)));
        Assert.Null(selected.Primary);
        Assert.Equal(third, selected.Anchor);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(48)]
    [InlineData(49)]
    [InlineData(64)]
    [InlineData(4096)]
    public void RemovalMaskIsExactAcrossSparseDenseAndMissingPages(int pageFill)
    {
        var ids = Enumerable.Range(0, 13)
            .SelectMany(p => Enumerable.Range(0, pageFill).Select(i =>
                new MidoraId(1L + p * 8192 + (i * 37 % 4096))))
            .Append(new(long.MaxValue)).Order().ToArray();
        var original = CompressedMidoraIdSet.Create(ids);
        var expected = ids.ToHashSet();
        var remove = new CompressedMidoraIdSet.RemovalBuilder(original);
        var random = new Random(5311);
        foreach (var id in ids.Reverse())
        {
            if ((id.Value - 1) / 8192 == 0) continue; // no changes on the first page
            if ((id.Value - 1) / 8192 != 1 && id.Value != long.MaxValue && random.Next(3) == 0) continue;
            expected.Remove(id);
            remove.Remove(id);
            remove.Remove(id);
        }
        remove.Remove(new(4097)); // missing page
        remove.Remove(new(long.MaxValue - 1)); // missing ID on a sparse page
        var result = remove.Build(default);
        Assert.Equal(expected.Count, result.Count);
        Assert.Equal(expected.Order(), result.Order());
        Assert.Equal(ids, original);
        Assert.Throws<InvalidOperationException>(() => remove.Remove(ids[0]));
        Assert.Throws<InvalidOperationException>(() => remove.Build(default));
        var unchanged = new CompressedMidoraIdSet.RemovalBuilder(result);
        unchanged.Remove(new(long.MaxValue));
        Assert.Same(result, unchanged.Build(default));
    }

    [Fact]
    public void DenseRemovalCanCompactAndCancelWithoutMutatingTheOriginal()
    {
        var original = CompressedMidoraIdSet.Create(Enumerable.Range(1, 1_000_000)
            .Select(i => new MidoraId(i)));
        var sparse = new CompressedMidoraIdSet.RemovalBuilder(original);
        var canceled = new CompressedMidoraIdSet.RemovalBuilder(original);
        long allocationStart = GC.GetAllocatedBytesForCurrentThread();
        foreach (var id in original)
        {
            if (id.Value % 4096 != 0) sparse.Remove(id);
            if (id.Value % 2 == 0) canceled.Remove(id);
        }
        var retained = sparse.Build(default);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        // Dense masks are bounded by the compressed pages, not a per-ID hash table.
        Assert.InRange(bytes, 1, 2 * 1024 * 1024);
        Assert.Throws<OperationCanceledException>(() => canceled.Build(new CancellationToken(true)));
        Assert.Equal(1_000_000, original.Count);
        Assert.Equal(Enumerable.Range(1, 1_000_000 / 4096).Select(i => new MidoraId(i * 4096L)), retained.Order());
        Assert.Contains(new MidoraId(999_999), original);
        var empty = new CompressedMidoraIdSet.RemovalBuilder(retained);
        foreach (var id in retained) empty.Remove(id);
        Assert.Same(CompressedMidoraIdSet.Empty, empty.Build(default));
    }

    [Fact]
    public void ContiguousPagesKeepTheCorrectInsertionOrderWhenAGapAppears()
    {
        const int page = 4096;
        MidoraId[] ids = [new(page + 71), new(2 * page + 50), new(3 * page + 29)];
        var set = CompressedMidoraIdSet.Create(ids);
        Assert.All(ids, id => Assert.Contains(id, set));
        Assert.False(set.Contains(new(2 * page + 51)));
        Assert.True(set.MayContainIdInRange(new(5), new(page + 71)));
        Assert.False(set.MayContainIdInRange(new(1), new(page)));
        Assert.False(set.MayContainIdInRange(new(4 * page + 1), new(long.MaxValue)));
        var sparse = set.Add(new(6)).Add(new(long.MaxValue)).Remove(ids[1]);
        Assert.Equal(new MidoraId[] { new(6), ids[0], ids[2], new(long.MaxValue) }, sparse);
        Assert.Equal(ids, sparse.Add(ids[1]).Remove(new(6)).Remove(new(long.MaxValue)));
    }

    [Fact]
    public void PageRangeRejectionHasNoFalseNegativesAtIdBoundaries()
    {
        MidoraId[] ids = [new(1), new(4096), new(4097), new(16_385), new(long.MaxValue)];
        var set = CompressedMidoraIdSet.Create(ids);
        foreach (MidoraId first in ids)
            foreach (MidoraId last in ids)
                Assert.Equal(first.Value <= last.Value, set.MayContainIdInRange(first, last));
        Assert.True(set.MayContainIdInRange(new(8193), new(16_385)));
        Assert.False(set.MayContainIdInRange(new(8193), new(16_384)));
        Assert.False(set.MayContainIdInRange(new(20_481), new(long.MaxValue - 4096)));
        Assert.False(CompressedMidoraIdSet.Empty.MayContainIdInRange(new(1), new(long.MaxValue)));
    }

    [Fact]
    public void SetOperationsMatchHashSetOracle()
    {
        Random random = new(0x4d49444f);
        for (int iteration = 0; iteration < 100; iteration++)
        {
            HashSet<MidoraId> left = RandomSet(random);
            HashSet<MidoraId> right = RandomSet(random);
            CompressedMidoraIdSet compressedLeft = CompressedMidoraIdSet.Create(left);
            CompressedMidoraIdSet compressedRight = CompressedMidoraIdSet.Create(right);

            Assert.Equal(left.Order().ToArray(), compressedLeft.ToArray());
            Assert.Equal(
                left.Union(right).Order().ToArray(),
                compressedLeft.Union(compressedRight).ToArray());
            Assert.Equal(
                left.Except(right).Order().ToArray(),
                compressedLeft.Except(compressedRight).ToArray());
            Assert.Equal(
                left.Intersect(right).Order().ToArray(),
                compressedLeft.Intersect(compressedRight).ToArray());
            Assert.Equal(
                left.SymmetricExcept(right).Order().ToArray(),
                compressedLeft.SymmetricExcept(compressedRight).ToArray());
            Assert.Equal(left.SetEquals(right), compressedLeft.SetEquals(compressedRight));
            Assert.Equal(left.IsSubsetOf(right), compressedLeft.IsSubsetOf(compressedRight));
            Assert.Equal(left.IsSupersetOf(right), compressedLeft.IsSupersetOf(compressedRight));
            Assert.Equal(left.Overlaps(right), compressedLeft.Overlaps(compressedRight));
        }
    }

    [Fact]
    public void BuilderDeduplicatesAndFreezesItsResult()
    {
        CompressedMidoraIdSet.Builder builder = CompressedMidoraIdSet.CreateBuilder();
        Assert.True(builder.Add(new MidoraId(1)));
        Assert.False(builder.Add(new MidoraId(1)));
        Assert.True(builder.Add(new MidoraId(4_097)));

        CompressedMidoraIdSet result = builder.Build();

        Assert.Equal(2, result.Count);
        Assert.True(result.Contains(new MidoraId(1)));
        Assert.True(result.Contains(new MidoraId(4_097)));
        Assert.Throws<InvalidOperationException>(() => builder.Add(new MidoraId(2)));
        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void MillionContiguousIdsUseBoundedPagePayload()
    {
        CompressedMidoraIdSet selection = CompressedMidoraIdSet.Create(
            Enumerable.Range(1, 1_000_000).Select(static value => new MidoraId(value)));

        Assert.Equal(1_000_000, selection.Count);
        Assert.Equal(245, selection.PageCount);
        Assert.InRange(selection.EstimatedPayloadBytes, 120_000, 130_000);
        Assert.True(selection.TryGetMinimum(out MidoraId minimum));
        Assert.Equal(new MidoraId(1), minimum);
    }

    [Fact]
    public void SparseAndDensePagesRemainOrderedAcrossMutation()
    {
        CompressedMidoraIdSet source = CompressedMidoraIdSet.Create(
            Enumerable.Range(1, 100).Select(static value => new MidoraId(value))
                .Append(new MidoraId(10_000)));

        CompressedMidoraIdSet result = source
            .Remove(new MidoraId(50))
            .Add(new MidoraId(9_999));

        Assert.Equal(101, result.Count);
        Assert.DoesNotContain(new MidoraId(50), result);
        Assert.Equal(result.Order().ToArray(), result.ToArray());
    }

    private static HashSet<MidoraId> RandomSet(Random random)
    {
        HashSet<MidoraId> result = [];
        int count = random.Next(0, 2_000);
        for (int index = 0; index < count; index++)
            result.Add(new MidoraId(random.NextInt64(1, 1_000_000)));
        return result;
    }
}

internal static class HashSetTestExtensions
{
    public static IEnumerable<T> SymmetricExcept<T>(this HashSet<T> source, HashSet<T> other)
    {
        HashSet<T> result = new(source);
        result.SymmetricExceptWith(other);
        return result;
    }
}
