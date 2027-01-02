using Midora.Domain;

namespace Midora.Application;

internal static partial class DirectMidiPlacement
{
    // Collected while streaming the final survivors. The fast path requires
    // an actual proof: strict disjoint intervals (also in reverse order),
    // or a unique bit for every endpoint. Long tick values may alias in the
    // fixed budget bitset; that only *disables* the optimization.
    internal sealed class Isolation : IDisposable
    {
        private readonly BoundedEditResources _resources;
        private readonly int _capacity;
        private long _lastStart, _lastEnd;
        private bool _ascending = true, _descending = true, _unique = true;
        private uint[]? _bits;
        private IDisposable? _lease;
        private int _survivors;
        private bool _moved;
        private readonly long? _copiedBy;
        private readonly int _planned;

        // Only direct Ctrl-duplicate can provide the exact source displacement.
        // The caller has verified distinct IDs, complete selection, and one
        // output for each original. Paste and arbitrary generators never do.
        internal Isolation(BoundedEditResources resources, int planned, long? copiedBy = null)
        {
            _resources = resources;
            _copiedBy = copiedBy;
            _planned = planned;
            long bytes = Math.Min(4L << 20, resources.Budget.MaximumWorkingBytes / 32);
            _capacity = planned < 4096 ? 0 : (int)Math.Min(bytes / 4, (long)planned / 2 + 1);
        }

        internal void Observe(in DirectMidiNoteValue before, in DirectMidiNoteValue value)
        {
            long end = checked(value.StartTick + value.LengthTicks);
            _moved |= before.Id != value.Id || before.StartTick != value.StartTick ||
                before.LengthTicks != value.LengthTicks;
            Add(value.StartTick, end);
        }

        internal void Observe(in DirectMidiChannelEventValue before, in DirectMidiChannelEventValue value)
        {
            _moved |= before.Id != value.Id ||
                BoundedDirectMidiEventSource.Key(before) != BoundedDirectMidiEventSource.Key(value) ||
                Item.IsRawOff(before) != Item.IsRawOff(value);
            Add(value.Tick, value.Tick);
        }

        private void Add(long start, long end)
        {
            if (_survivors++ != 0)
            {
                _ascending &= start > _lastEnd;
                _descending &= end < _lastStart;
            }
            _lastStart = start;
            _lastEnd = end;
            if (!_unique || _capacity == 0) return;
            if (_bits is null)
            {
                _lease = _resources.ReserveWorking(_capacity * 4L);
                _bits = new uint[_capacity];
            }
            _unique &= Mark(start) && (start == end || Mark(end));
            if (_unique && _copiedBy is { } delta)
                _unique = Mark(checked(start - delta)) && (start == end || Mark(checked(end - delta)));
        }

        private bool Mark(long tick)
        {
            int index = (int)((tick >> 5) % _capacity);
            uint bit = 1u << (int)(tick & 31);
            if ((_bits![index] & bit) != 0) return false;
            _bits[index] |= bit;
            return true;
        }

        internal bool CanSkip(int total, bool otherMessages) =>
            !_moved || !otherMessages && (
                _survivors == total && (_ascending || _descending || _bits != null && _unique) ||
                _copiedBy.HasValue && _survivors == _planned && 2L * _planned == total && _bits != null && _unique);

        public void Dispose()
        {
            _lease?.Dispose();
            _lease = null;
            _bits = null;
        }
    }
}
