using System.Runtime.InteropServices;

namespace Midora.Domain;

public sealed partial class PureMidiContentPack
{
    // A cursor over an EXISTING immutable endpoint page. The decoded cache is
    // still the only owner between calls. No speculative file reads, event
    // materialization, exposed page arrays or locks on the audio threads.
    internal sealed partial class EndpointReader
    {
        private const int MaximumPositions = 8_192;
        private const int MaximumBytes = 2 * 1024 * 1024;
        // win-x64, .NET 10: <= 8419 entry slots + 4049 during growth,
        // 56 B entries + 4 B buckets, <= 8192 weak handles (including
        // target wrappers and list slack). Charge 192 B per position.
        // The live page data is not owned by this directory.
        private const int BytesPerPosition = 192;
        private readonly int _limit;
        private readonly Dictionary<SegmentSource.PageRangeIndex, Position> _positions = new(ReferenceEqualityComparer.Instance);
        private readonly List<WeakReference<object>> _handles = [];
        private int _used;

        internal long Lookups, PageRequests, Reuses, Merges, Overflows;
        internal int PeakPositions;

        internal EndpointReader(int capacity = MaximumPositions)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
            _limit = Math.Min(capacity, Math.Min(MaximumPositions, MaximumBytes / BytesPerPosition));
        }

        internal void Reset()
        {
            // The dictionary is the sole binding of a position to a page.
            // Recycle only weak handle storage; never consult an old target.
            _positions.Clear();
            _used = 0;
            ReleaseBatch();
        }

        private WeakReference<object> Bind(object page)
        {
            if (_used == _handles.Count) _handles.Add(new(page));
            else _handles[_used].SetTarget(page);
            return _handles[_used++];
        }

        internal NoteSlice Notes(DirectMidiNoteCollection notes, long start, long end, bool on,
            CancellationToken token)
        {
            if (start >= end || notes.Count == 0) return default;
            if (notes.IsPristinePagedSource && notes.PagedSource is SegmentSource source
                && TryRead(source, on ? source.Starts : source.Ends, start, end, token, out var page))
                return new(page);
            return new(on ? notes.QueryStartValues(start, end) : notes.QueryEndValues(start, end));
        }

        internal ChannelSlice Channels(DirectMidiChannelEventCollection events, long start, long end,
            CancellationToken token)
        {
            if (start >= end || events.Count == 0) return default;
            if (events.IsPristinePagedSource && events.PagedSource is SegmentSource source
                && TryRead(source, source.Channels, start, end, token, out var page))
                return new(page);
            return new(events.QueryOrderedValues(start, end));
        }

        private bool TryRead(SegmentSource source, SegmentSource.PageRangeIndex index, long start,
            long end, CancellationToken token, out Slice slice)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(source.Pack._disposed, source.Pack);
            source.Pack._decodedCache.ThrowIfDisposed();
            slice = default;
            ref Position pos = ref CollectionsMarshal.GetValueRefOrNullRef(_positions, index);
            if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref pos))
            {
                if (_positions.Count >= _limit)
                {
                    Overflows++;
                    return false;
                }
                pos = ref CollectionsMarshal.GetValueRefOrAddDefault(_positions, index, out _);
                PeakPositions = Math.Max(PeakPositions, _positions.Count);
            }

            object? items = null;
            int first = 0;
            if (pos.Through == start && pos.NextPageTick >= end && pos.Page is not null
                && pos.Items is not null && pos.Items.TryGetTarget(out items))
            {
                Reuses++;
                first = pos.Offset;
            }
            else
            {
                Lookups++;
                if (!index.TrySingle(start, end, out var descriptor, out long nextTick))
                {
                    Merges++;
                    return false;
                }
                if (descriptor is null) return true;
                PageRequests++;
                items = _batch?.Take(descriptor) ?? source.Pack.GetDecodedPage(descriptor.Index, token);
                pos.Page = descriptor;
                pos.NextPageTick = nextTick;
                if (pos.Items is null) pos.Items = Bind(items);
                else pos.Items.SetTarget(items);
                first = SegmentSource.FindEndpoint(items, descriptor.Kind, start);
            }
            int last = SegmentSource.FindEndpoint(items, pos.Page!.Kind, end, first);
            slice = new(items, first, last);
            pos.Offset = last;
            pos.Through = end;
            return true;
        }

        private struct Position
        {
            public PageDescriptor? Page;
            public WeakReference<object>? Items;
            public long Through;
            public long NextPageTick;
            public int Offset;
        }

        internal readonly record struct Slice(object Items, int Start, int End);

        internal readonly struct NoteSlice
        {
            private readonly Slice _slice;
            private readonly IEnumerable<DirectMidiNoteValue>? _slow;
            internal NoteSlice(Slice slice) => _slice = slice;
            internal NoteSlice(IEnumerable<DirectMidiNoteValue> slow) => _slow = slow;
            public Enumerator GetEnumerator() => new(_slice, _slow?.GetEnumerator());

            public struct Enumerator(Slice slice, IEnumerator<DirectMidiNoteValue>? slow) : IDisposable
            {
                private readonly object? _items = slice.Items;
                private readonly int _end = slice.End;
                private int _index = slice.Start - 1;
                public readonly DirectMidiNoteValue Current => slow is null
                    ? new PureMidiNotePage(_items!)[_index] : slow.Current;
                public bool MoveNext() => slow?.MoveNext() ?? ++_index < _end;
                public readonly void Dispose() => slow?.Dispose();
            }
        }

        internal readonly struct ChannelSlice
        {
            private readonly Slice _slice;
            private readonly IEnumerable<DirectMidiChannelEventValue>? _slow;
            internal ChannelSlice(Slice slice) => _slice = slice;
            internal ChannelSlice(IEnumerable<DirectMidiChannelEventValue> slow) => _slow = slow;
            public Enumerator GetEnumerator() => new(_slice, _slow?.GetEnumerator());

            public struct Enumerator(Slice slice, IEnumerator<DirectMidiChannelEventValue>? slow) : IDisposable
            {
                private readonly object? _items = slice.Items;
                private readonly int _end = slice.End;
                private int _index = slice.Start - 1;
                public readonly DirectMidiChannelEventValue Current => slow is null
                    ? ((DirectMidiChannelEventValue[])_items!)[_index] : slow.Current;
                public bool MoveNext() => slow?.MoveNext() ?? ++_index < _end;
                public readonly void Dispose() => slow?.Dispose();
            }
        }
    }

    private sealed partial class SegmentSource
    {
        internal PureMidiContentPack Pack => _owner;
        internal PageRangeIndex Starts => _noteOnRangeIndex;
        internal PageRangeIndex Ends => _noteOffRangeIndex;
        internal PageRangeIndex Channels => _channelEndpointRangeIndex;

        internal static int FindEndpoint(object values, PureMidiContentRecordKind kind, long tick, int first = 0) =>
            kind == PureMidiContentRecordKind.ChannelEventEndpoint
                ? LowerBoundChannel((DirectMidiChannelEventValue[])values, tick, first)
                : LowerBoundNote(new(values), tick, kind == PureMidiContentRecordKind.NoteOnEndpoint, first);

        internal sealed partial class PageRangeIndex
        {
            internal bool TrySingle(long start, long end, out PageDescriptor? result, out long nextTick)
            {
                Validate(start, end, int.MinValue, int.MaxValue);
                result = null;
                nextTick = long.MaxValue;
                int i = FirstPotential(start);
                if (i == _pages.Length || _pages[i].MinimumTick >= end) return true;
                // The prefix maximum first crosses start on i. Every earlier
                // page therefore ends before start. Even an ambiguous tie at
                // the next minimum must use the existing stable k-way merge.
                if (i + 1 < _pages.Length) nextTick = _pages[i + 1].MinimumTick;
                if (nextTick < end) return false;
                result = _pages[i];
                return true;
            }
        }
    }
}
