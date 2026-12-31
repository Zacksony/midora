using Midora.Domain;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    // Per expansion, never part of an incremental checkpoint. A voice or a
    // second instance may ask for an earlier Tick; a cursor alone is not safe.
    private sealed class MappingTimelines(Segment segment, CompilerStorageBudget budget,
        CancellationToken token) : IDisposable
    {
        private readonly Dictionary<CurvePointCollection, OrderedPoints> _indexes = [];
        private readonly Dictionary<MidoraId, LogicalParameterLane> _lanes =
            segment.ParameterLanes.ToDictionary(p => p.ParameterId);

        public double Step(MidoraId parameter, long tick, double fallback) =>
            _lanes.TryGetValue(parameter, out var lane) ? Get(lane.Points).Step(tick, fallback) : fallback;

        public OrderedPoints Get(CurvePointCollection points)
        {
            if (!_indexes.TryGetValue(points, out var ordered))
            {
                ordered = new(points.CreateQuerySnapshot(), budget, token);
                _indexes.Add(points, ordered);
            }
            return ordered;
        }

        public void Dispose()
        {
            foreach (var ordered in _indexes.Values) ordered.Dispose();
        }
    }

    internal sealed class OrderedPoints : IDisposable
    {
        private readonly record struct Entry(CurvePointSnapshotValue Point, int Ordinal);
        private static readonly IComparer<Entry> Order = Comparer<Entry>.Create((a, b) =>
        {
            int byTick = a.Point.Tick.CompareTo(b.Point.Tick);
            return byTick != 0 ? byTick : a.Ordinal.CompareTo(b.Ordinal);
        });
        private readonly CurvePointQuerySnapshot _source;
        private readonly CompilerValueStore<CurvePointSnapshotValue>? _sorted;
        private readonly CompilerValueStore<CurvePointSnapshotValue>.RandomReader? _reader;
        private readonly long _firstTick;
        public long FirstTick => _firstTick;
        private int _left = -1;
        private CurvePointSnapshotValue _current, _next;

        public OrderedPoints(CurvePointQuerySnapshot source, CompilerStorageBudget budget, CancellationToken token)
        {
            _source = source;
            if (source.Count == 0) return;
            _firstTick = source.GetByOrdinal(0).Tick;
            long last = _firstTick;
            int ordinal = 0;
            foreach (var p in source.EnumerateAll())
            {
                if ((ordinal++ & 255) == 0) token.ThrowIfCancellationRequested();
                if (p.Tick < last) break;
                last = p.Tick;
                if (ordinal == source.Count) return;
            }

            using var sorter = new CompilerExternalSorter<Entry>(budget, Order, token, runSize: 4096);
            ordinal = 0;
            foreach (var p in source.EnumerateAll()) sorter.Add(new(p, ordinal++));
            _sorted = new(budget, token);
            try
            {
                foreach (var e in sorter.ReadSorted(token)) _sorted.Add(e.Point);
                _sorted.Seal();
                _reader = _sorted.OpenRandomReader(token);
                _firstTick = _reader.Read(0).Tick;
            }
            catch
            {
                _reader?.Dispose();
                _sorted.Dispose();
                throw;
            }
        }

        private CurvePointSnapshotValue At(int index) =>
            _reader is null ? _source.GetByOrdinal(index) : _reader.Read(index);

        // The common case advances at most one point. Binary search for a
        // jump, a loop wrap, or the start of a different voice/instance.
        private bool Seek(long tick)
        {
            int count = _source.Count;
            if (count == 0 || tick < _firstTick) return false;
            if (_left >= 0 && tick >= _current.Tick)
            {
                if (_left == count - 1 || tick < _next.Tick) return true;
                _current = _next;
                if (++_left == count - 1) return true;
                _next = At(_left + 1);
                if (tick < _next.Tick) return true;
            }
            int low = 0, high = count;
            while (low < high)
            {
                int middle = low + ((high - low) >> 1);
                if (At(middle).Tick <= tick) low = middle + 1;
                else high = middle;
            }
            _left = low - 1;
            if (_left < 0) return false;
            _current = At(_left);
            if (low < count) _next = At(low);
            return true;
        }

        // Semantic validation rejects ties (MIDORA1313).
        public double Step(long tick, double fallback) => Seek(tick) ? _current.Value : fallback;

        public bool TryCurve(long tick, out double value)
        {
            if (!Seek(tick))
            {
                value = default;
                return false;
            }
            value = _left == _source.Count - 1 || _current.Interpolation == CurveInterpolation.Step
                ? _current.Value
                : Interpolate(_current.Value, _next.Value, tick - _current.Tick, _next.Tick - _current.Tick);
            return true;
        }

        public void Dispose()
        {
            _reader?.Dispose();
            _sorted?.Dispose();
        }
    }
}
