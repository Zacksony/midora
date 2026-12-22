using System.Numerics;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;

namespace Midora.Desktop;

public sealed partial class TimelineObjectListSource
{
    // A different object even when reapplying the same condition: stale reads,
    // drag anchors and menu scopes must not escape a filter change.
    internal Projection View { get; private set; }
    internal event Action? ViewChanged;
    internal void ApplyFilter(ObjectListFilter? filter)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (filter?.IsEmpty == true) filter = null;
        if (ReferenceEquals(View.Filter, filter)) return;
        View.Cancel();
        View = new(this, filter);
        ViewChanged?.Invoke();
    }

    internal readonly record struct Location(int Index, MidoraId Id, bool Filtered = false)
    {
        internal static readonly Location Missing = new(-1, default);
    }

    internal sealed class Projection
    {
        private static long _sequence;
        internal long Version { get; } = Interlocked.Increment(ref _sequence);
        internal long FilterVersion => Filter == null ? 0 : Version;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Lazy<Task<RankMap>>? _index;
        private readonly SemaphoreSlim _intersectionGate = new(1, 1);
        private sealed record Intersection(CompressedMidoraIdSet Selection, CompressedMidoraIdSet Visible);
        private Intersection? _last;
        // A cancelled waiter never cancels a shared index. Replacing the filter
        // or releasing the owner does, including the scan already in progress.
        internal Projection(TimelineObjectListSource source, ObjectListFilter? filter)
        {
            (Source, Filter) = (source, filter);
            if (filter != null)
                _index = new(() => Task.Run(async () =>
                {
                    var token = _lifetime.Token;
                    token.ThrowIfCancellationRequested();
                    var sorted = await source._directory.Value.WaitAsync(token).ConfigureAwait(false);
                    await FilterGate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        using var reader = source.AcquireReader();
                        return new RankMap(sorted, filter, token);
                    }
                    finally { FilterGate.Release(); }
                }));
        }

        private static readonly SemaphoreSlim FilterGate = new(1, 1);
        internal TimelineObjectListSource Source { get; }
        internal ObjectListFilter? Filter { get; }
        internal bool Current => !_lifetime.IsCancellationRequested && ReferenceEquals(this, Source.View);
        private RankMap? Ready => _index?.IsValueCreated == true && _index.Value.IsCompletedSuccessfully
            ? _index.Value.Result : null;
        internal int? Count => _index == null ? Source.Count : Ready?.Count;
        internal long IndexBytes => Ready?.Bytes ?? 0;
        internal Task PrepareAsync(CancellationToken token) => _index?.Value.WaitAsync(token) ?? Task.CompletedTask;

        internal void Cancel()
        {
            _lifetime.Cancel();
            Volatile.Write(ref _last, null);
            if (_index?.IsValueCreated == true)
                _ = _index.Value.ContinueWith(static t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async Task<T> Query<T>(Func<TimelineReadOnlySortedStore<TimelineObjectListRow>, RankMap?, CancellationToken, T> read,
            CancellationToken cancellation)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellation);
            var token = stop.Token;
            token.ThrowIfCancellationRequested();
            await PrepareAsync(token).ConfigureAwait(false);
            var directory = await Source._directory.Value.WaitAsync(token).ConfigureAwait(false);
            return await Task.Run(() =>
            {
                using var reader = Source.AcquireReader();
                var value = read(directory, Ready, token);
                token.ThrowIfCancellationRequested();
                return value;
            }, token).ConfigureAwait(false);
        }

        internal Task<TimelineObjectListRow[]> ReadRowsAsync(int first, int count, CancellationToken token = default)
        {
            if (_index == null) return Source.ReadRowsAsync(first, count, token);
            if (count is < 0 or > 4096) throw new ArgumentOutOfRangeException(nameof(count));
            return Query((store, map, stop) => map!.Rows(store, first, count, stop).ToArray(), token);
        }

        internal Task<IReadOnlyCollection<MidoraId>> ReadSelectionAsync(int start, int end, CancellationToken token = default)
        {
            if (_index == null) return Source.ReadSelectionAsync(start, end, token);
            return Query<IReadOnlyCollection<MidoraId>>((store, map, stop) =>
            {
                var builder = CompressedMidoraIdSet.CreateBuilder();
                foreach (var item in map!.Rows(store, start, checked(end - start + 1), stop))
                    Add(builder, item);
                return builder.Build();
            }, token);
        }

        private static void Add(CompressedMidoraIdSet.Builder builder, in TimelineObjectListRow item)
        {
            builder.Add(item.Id);
            if (item.IsInstrumentChange)
            {
                builder.Add(item.InstrumentChange.BankEventId);
                if (item.InstrumentChange.BankLsbEventId is { } lsb) builder.Add(lsb);
            }
            if (builder.PageCount > PagedEditResourceBudget.DefaultMaximumWorkingBytes / (4 * 1536))
                throw new InvalidOperationException("The List selection exceeds its working-memory budget. Select fewer objects.");
        }

        // A List gesture already knows its exact visible subset. Store only
        // the last immutable selection pair, never an unbounded history.
        internal void Remember(CompressedMidoraIdSet selection, CompressedMidoraIdSet visible)
        {
            if (Filter != null && Current) Volatile.Write(ref _last, new(selection, visible));
        }

        // A wrapper row participates only when all members are selected. A
        // partial selection remains a raw selection in the editor; locating it
        // does not silently turn it into a group command.
        internal async Task<CompressedMidoraIdSet> IntersectAsync(CompressedMidoraIdSet ids, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            _lifetime.Token.ThrowIfCancellationRequested();
            if (ids.Count == 0 || _index == null) return ids;
            if (Volatile.Read(ref _last) is { } prior && ReferenceEquals(prior.Selection, ids))
                return prior.Visible;
            await _intersectionGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _last) is { } cached && ReferenceEquals(cached.Selection, ids))
                    return cached.Visible;
                var visible = await Query((store, map, stop) =>
                {
                    var matched = CompressedMidoraIdSet.CreateBuilder();
                    foreach (var row in map!.Rows(store, 0, map.Count, stop))
                    {
                        if (!row.IsSelected(ids)) continue;
                        Add(matched, row);
                        if (matched.Count == ids.Count) return ids;
                    }
                    return matched.Build();
                }, token).ConfigureAwait(false);
                Remember(ids, visible);
                return visible;
            }
            finally { _intersectionGate.Release(); }
        }

        // Called only on the preparation thread for a filtered edit. Compare
        // raw members, not just representative IDs or selected wrappers.
        internal int CountHidden(CompressedMidoraIdSet removed, CancellationToken token)
        {
            if (removed.Count == 0 || Filter == null) return 0;
            if (!Current || Ready is not { } index || !Source.DirectoryReady)
                throw new InvalidOperationException("Wait for the List filter to finish and try again.");
            using var reader = Source.AcquireReader();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
            int hidden = 0, ordinal = 0, found = 0;
            var directory = Source._directory.Value.Result;
            foreach (var row in directory.EnumerateRange(0, directory.Count, stop.Token))
            {
                int n = removed.Contains(row.Id) ? 1 : 0;
                if (row.IsInstrumentChange)
                {
                    if (removed.Contains(row.InstrumentChange.BankEventId)) n++;
                    if (row.InstrumentChange.BankLsbEventId is { } lsb && removed.Contains(lsb)) n++;
                }
                if (n != 0 && !index.Contains(ordinal)) hidden += n;
                if ((found += n) == removed.Count) break;
                ordinal++;
            }
            return hidden;
        }

        internal Task<Location> LocateAsync(MidoraId? primary, CompressedMidoraIdSet ids,
            CancellationToken token = default) => Query((store, map, stop) =>
        {
            if (ids.Count > 0 && primary.HasValue && !ids.Contains(primary.Value)) primary = null;
            var fallback = Location.Missing;
            int ordinal = 0;
            // Search the unfiltered stream. A hidden primary beats a visible
            // secondary, and a partial Inst. member can reveal its row.
            foreach (var row in store.EnumerateRange(0, store.Count, stop))
            {
                if (primary.HasValue && row.Contains(primary.Value)) return At(ordinal, row.Id);
                if (fallback == Location.Missing && (ids.Contains(row.Id) || row.IsInstrumentChange &&
                    (ids.Contains(row.InstrumentChange.BankEventId) ||
                    row.InstrumentChange.BankLsbEventId is { } lsb && ids.Contains(lsb))))
                {
                    fallback = At(ordinal, row.Id);
                    if (primary == null) return fallback;
                }
                ordinal++;
            }
            return fallback;

            Location At(int index, MidoraId id) => map == null ? new(index, id)
                : map.Contains(index) ? new(map.Rank(index), id) : new(-1, id, true);
        }, token);
    }

    // One bit per original row and one absolute rank per 512 rows. A seek
    // binary searches the prefix, then touches <= 8 words. Work for sparse
    // pages is proportional to touched disk pages, not the gaps between them.
    private sealed class RankMap
    {
        private const int Shift = 9, Words = 1 << (Shift - 6);
        private readonly ulong[] _bits;
        private readonly int[] _prefix;
        internal int Count => _prefix[^1];
        internal long Bytes => 8L * _bits.Length + 4L * _prefix.Length;

        internal RankMap(TimelineReadOnlySortedStore<TimelineObjectListRow> store, ObjectListFilter filter,
            CancellationToken token)
        {
            int blocks = (int)((store.Count + 511L) >> Shift);
            if ((long)blocks * (Words * 8 + 4) + 4 > 32L * 1024 * 1024)
                throw new InvalidOperationException("This object list exceeds the 32 MiB filter index limit.");
            _bits = new ulong[blocks * Words];
            _prefix = new int[blocks + 1];
            int ordinal = 0, hits = 0;
            foreach (var row in store.EnumerateRange(0, store.Count, token))
            {
                if ((ordinal & 511) == 0) _prefix[ordinal >> Shift] = hits;
                if (filter.Matches(row))
                {
                    _bits[ordinal >> 6] |= 1UL << (ordinal & 63);
                    hits++;
                }
                ordinal++;
            }
            _prefix[blocks] = hits;
        }
        internal bool Contains(int i) => (_bits[i >> 6] & (1UL << (i & 63))) != 0;
        internal int Rank(int ordinal)
        {
            int block = ordinal >> Shift;
            int count = _prefix[block];
            for (int i = block * Words; i < ordinal >> 6; i++) count += BitOperations.PopCount(_bits[i]);
            return count + BitOperations.PopCount(_bits[ordinal >> 6] & ((1UL << (ordinal & 63)) - 1));
        }

        private int Original(int index)
        {
            int start = 0, end = _prefix.Length - 1;
            while (start + 1 < end)
            {
                int mid = (start + end) / 2;
                if (_prefix[mid] <= index) start = mid; else end = mid;
            }
            int offset = index - _prefix[start];
            for (int i = start * Words; i < (start + 1) * Words; i++)
            {
                ulong word = _bits[i];
                int n = BitOperations.PopCount(word);
                if (n <= offset) { offset -= n; continue; }
                while (offset-- > 0) word &= word - 1;
                return i * 64 + BitOperations.TrailingZeroCount(word);
            }
            throw new InvalidOperationException("Inconsistent list filter index.");
        }

        internal IEnumerable<TimelineObjectListRow> Rows(TimelineReadOnlySortedStore<TimelineObjectListRow> store,
            int first, int count, CancellationToken token)
        {
            if (count < 0 || first < 0 || first > Count || count > Count - first)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) yield break;
            int last = Original(first + count - 1);
            int logical = first;
            while (logical < first + count)
            {
                token.ThrowIfCancellationRequested();
                int offset = Original(logical);
                int page = store.PageCapacity;
                int length = Math.Min(page - offset % page, last - offset + 1);
                foreach (var row in store.EnumerateRange(offset, length, token))
                {
                    if (!Contains(offset++)) continue;
                    logical++;
                    yield return row;
                }
            }
        }
    }
}
