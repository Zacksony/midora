using System.Collections;

namespace Midora.Domain;

/// <summary>OR missing source records into a page-local bit mask, in the
/// actual (possibly endpoint-sorted) order of the supplied records.</summary>
internal interface IPureMidiNotePageExclusions
{
    void MarkExcluded(PureMidiNotePage notes, int firstOrdinal,
        MidoraId minimumId, MidoraId maximumId, Span<ulong> bits, CancellationToken cancellationToken);

    static void Mark(IReadOnlySet<MidoraId> ids, PureMidiNotePage notes,
        int firstOrdinal, MidoraId minimumId, MidoraId maximumId, Span<ulong> bits, CancellationToken token)
    {
        if (ids is IPureMidiNotePageExclusions pages)
        {
            pages.MarkExcluded(notes, firstOrdinal, minimumId, maximumId, bits, token);
            return;
        }
        if (ids is IPureMidiIdRangeSet range && !range.MayContain(minimumId, maximumId)) return;
        for (int i = 0; i < notes.Length; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            if (ids.Contains(notes.IdAt(i))) bits[i >> 6] |= 1UL << i;
        }
    }
}

/// <summary>A non-copying union used only for immutable source exclusions.
/// Overlay indices refer to the edited root, not to its original backing pack.</summary>
internal sealed class PureMidiUnionIdSet(IReadOnlySet<MidoraId> left, IReadOnlySet<MidoraId> right,
    bool rightUsesVisibleOrdinals = false)
    : IReadOnlySet<MidoraId>, IPureMidiIdRangeSet, IPureMidiCachedOrdinalRangeSet, IPureMidiNotePageExclusions
{
    private IPureMidiOrdinalRangeSet? RightOrdinals =>
        rightUsesVisibleOrdinals ? null : right as IPureMidiOrdinalRangeSet;
    public void MarkExcluded(PureMidiNotePage notes, int firstOrdinal,
        MidoraId minimumId, MidoraId maximumId, Span<ulong> bits, CancellationToken cancellationToken)
    {
        IPureMidiNotePageExclusions.Mark(left, notes, firstOrdinal, minimumId, maximumId, bits, cancellationToken);
        IPureMidiNotePageExclusions.Mark(right, notes, firstOrdinal, minimumId, maximumId, bits, cancellationToken);
    }
    public int Count => checked(left.Count + right.Count -
        (left.Count <= right.Count ? left.Count(right.Contains) : right.Count(left.Contains)));
    public bool Contains(MidoraId id) => left.Contains(id) || right.Contains(id);
    public void PrefetchOrdinals(int firstOrdinal, int count, CancellationToken token)
    {
        (left as IPureMidiOrdinalRangeSet)?.PrefetchOrdinals(firstOrdinal, count, token);
        RightOrdinals?.PrefetchOrdinals(firstOrdinal, count, token);
    }
    public bool MayContain(MidoraId minimumId, MidoraId maximumId) =>
        left is not IPureMidiIdRangeSet l || l.MayContain(minimumId, maximumId)
        || right is not IPureMidiIdRangeSet r || r.MayContain(minimumId, maximumId);
    public bool HasUnknownOrdinals =>
        left is not IPureMidiOrdinalRangeSet l || l.HasUnknownOrdinals
        || RightOrdinals is not { HasUnknownOrdinals: false };
    public bool ContainsUnknownOrdinalId(MidoraId id) =>
        (left is IPureMidiOrdinalRangeSet l ? l.ContainsUnknownOrdinalId(id) : left.Contains(id))
        || (RightOrdinals?.ContainsUnknownOrdinalId(id) ?? right.Contains(id));
    public bool MayContainOrdinalRange(int firstOrdinal, int count) =>
        left is not IPureMidiOrdinalRangeSet l || l.MayContainOrdinalRange(firstOrdinal, count)
        || RightOrdinals?.MayContainOrdinalRange(firstOrdinal, count) != false;
    public bool ContainsAllOrdinals(int firstOrdinal, int count) =>
        left is IPureMidiOrdinalRangeSet l && l.ContainsAllOrdinals(firstOrdinal, count)
        || RightOrdinals?.ContainsAllOrdinals(firstOrdinal, count) == true;
    public ArraySegment<int> GetOrdinalsInRange(int firstOrdinal, int count) => Merge(
        left is IPureMidiOrdinalRangeSet l ? l.GetOrdinalsInRange(firstOrdinal, count) : default,
        RightOrdinals?.GetOrdinalsInRange(firstOrdinal, count) ?? default);
    public bool TryGetOrdinalsInRange(int firstOrdinal, int count, out ArraySegment<int> ordinals)
    {
        ordinals = default;
        if (!TryRead(left, firstOrdinal, count, out var l)) return false;
        if (rightUsesVisibleOrdinals) { ordinals = l; return true; }
        if (!TryRead(right, firstOrdinal, count, out var r)) return false;
        ordinals = Merge(l, r);
        return true;
    }
    private static bool TryRead(IReadOnlySet<MidoraId> ids, int first, int count, out ArraySegment<int> ordinals)
    {
        if (ids is IPureMidiCachedOrdinalRangeSet cached)
            return cached.TryGetOrdinalsInRange(first, count, out ordinals);
        ordinals = ids is IPureMidiOrdinalRangeSet known ? known.GetOrdinalsInRange(first, count) : default;
        return true;
    }
    private static ArraySegment<int> Merge(ArraySegment<int> left, ArraySegment<int> right)
    {
        if (left.Count == 0) return right;
        if (right.Count == 0) return left;
        int[] values = new int[checked(left.Count + right.Count)];
        int l = 0, r = 0, count = 0;
        while (l < left.Count || r < right.Count)
        {
            int value;
            if (r == right.Count || l < left.Count && left[l] < right[r]) value = left[l++];
            else if (l == left.Count || right[r] < left[l]) value = right[r++];
            else { value = left[l++]; r++; }
            values[count++] = value;
        }
        return new(values, 0, count);
    }
    public IEnumerator<MidoraId> GetEnumerator()
    {
        foreach (MidoraId id in left) yield return id;
        foreach (MidoraId id in right) if (!left.Contains(id)) yield return id;
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public bool IsProperSubsetOf(IEnumerable<MidoraId> other) => throw new NotSupportedException();
    public bool IsProperSupersetOf(IEnumerable<MidoraId> other) => throw new NotSupportedException();
    public bool IsSubsetOf(IEnumerable<MidoraId> other) => throw new NotSupportedException();
    public bool IsSupersetOf(IEnumerable<MidoraId> other) => other.All(Contains);
    public bool Overlaps(IEnumerable<MidoraId> other) => other.Any(Contains);
    public bool SetEquals(IEnumerable<MidoraId> other) => throw new NotSupportedException();
}
