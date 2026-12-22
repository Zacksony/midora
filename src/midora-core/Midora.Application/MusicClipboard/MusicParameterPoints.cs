using Midora.Domain;
using Code = Midora.Application.MusicClipboard.MusicEventCode;
using P = Midora.Domain.LogicalParameterType;

namespace Midora.Application.MusicClipboard;

// One domain per non-empty source, never per point. Source a local directory index;
// names are for a review, not for resolving a destination.
internal sealed record MusicSeriesDomain(string Name, P Type, double Minimum, double Maximum, byte[]? EnumDigest)
{
    internal bool Accepts(double value) => double.IsFinite(value) && value >= Minimum && value <= Maximum &&
        (Type == P.Double || Math.Truncate(value) == value) &&
        (Type != P.Enum || value is >= int.MinValue and <= int.MaxValue);
}

internal sealed partial class MusicEventWriter
{
    private readonly record struct ParameterPoint(long Tick, int Source, double Value);

    internal FrozenObjects Series(MusicEndpoint source, Segment segment, IReadOnlySet<MidoraId> ids)
    {
        var instrument = MusicParameters.Definition(document.Project, segment.Id);
        using var budget = scope.Resources.ReserveWorking(checked(128L * instrument.LogicalParameters.Count +
            192L * Math.Min(segment.ParameterLanes.Count, ids.Count)));
        var definitions = instrument.LogicalParameters.ToDictionary(d => d.Id);
        var included = new List<(LogicalParameterDefinition Definition, byte[]? Table)>();
        using var sorted = BoundedEditSort.Sort(Read(), Comparer<ParameterPoint>.Create(static (x, y) =>
        {
            int c = x.Tick.CompareTo(y.Tick);
            return c != 0 ? c : x.Source.CompareTo(y.Source); // frozen Segment lane order also breaks same-tick paste ties
        }), scope.Resources, Token, scope.ProgressInRange(.4, .3));
        if (sorted.Count != ids.Count || included.Count == 0)
            throw new InvalidOperationException("Every point must belong to a selected parameter lane.");

        return Build(MusicType.ParameterSeries, ids.Count, () =>
        {
            int index = 0;
            foreach (var (definition, table) in included)
            {
                Code type = definition.Type switch
                {
                    P.Integer => Code.Integer, P.Double => Code.Double, P.Enum => Code.Enum,
                    _ => throw new InvalidDataException()
                };
                MusicCodec.AppendText(_cells, ++index, new(0, type), definition.Name, Token);
                _cells.Add(MusicCodec.EventCell(index, new(BitConverter.DoubleToInt64Bits(definition.Minimum),
                    Code.Bounds, Order: BitConverter.DoubleToInt64Bits(definition.Maximum))), Token);
                if (table != null) MusicCodec.AppendBytes(_cells, table, Token);
            }
            int last = 0;
            foreach (var point in sorted.ReadValues(Token))
            {
                if (_anchor >= 0 && point.Tick - _anchor == _last && point.Source == last)
                    throw new InvalidOperationException("A Logical Parameter Lane cannot contain two points at the same tick.");
                Append(new(point.Tick, Code.Step, point.Source, Order: BitConverter.DoubleToInt64Bits(point.Value)));
                last = point.Source;
            }
        }, included[0].Definition.Id.Value, included.Count);

        IEnumerable<ParameterPoint> Read()
        {
            int found = 0;
            foreach (var lane in segment.ParameterLanes)
            {
                Token.ThrowIfCancellationRequested();
                if (source.ParameterLane != default && source.ParameterLane != lane.Id) continue;
                var points = lane.Points.CreateQuerySnapshot();
                if (points.Count == 0) continue;
                using var selected = (points.Count > 4096 && ids.Count * 8L < points.Count
                    ? ProjectTimelineReadPreparation.ReadSelectedValues(document.Project, points, ids, Token, requireAll: false)
                    : Scan(points)).GetEnumerator();
                if (!selected.MoveNext()) continue;
                if (!definitions.TryGetValue(lane.ParameterId, out var definition))
                    throw new InvalidOperationException("Rebind the broken Logical Parameter Lane before copying.");
                if (included.Count == 65536)
                    throw new InvalidOperationException("The parameter selection exceeds the shared lane directory limit.");
                using var table = scope.Resources.ReserveWorking(definition.EnumItems.Count * 128L);
                var contract = MusicParameters.Describe(definition, Token);
                included.Add((definition, contract.EnumDigest));
                do
                {
                    var point = selected.Current;
                    if (point.Interpolation != CurveInterpolation.Step || !contract.Accepts(point.Value) ||
                        point.Tick is < 0 or long.MaxValue)
                        throw new InvalidOperationException("Only valid discrete Step points can be shared.");
                    if ((++found & 255) == 0)
                        scope.Checkpoint(found, ids.Count, TimelineEditPreparationPhase.ReadingSelection, 0, .4);
                    yield return new(point.Tick, included.Count, point.Value);
                } while (selected.MoveNext());
            }
        }

        IEnumerable<CurvePointSnapshotValue> Scan(CurvePointQuerySnapshot points)
        {
            foreach (var point in points.EnumerateAll())
            {
                Token.ThrowIfCancellationRequested();
                if (ids.Contains(point.Id)) yield return point;
            }
        }
    }
}

internal static partial class MusicCodec
{
    // Versioned by the new standalone capability code. No extension is silently
    // accepted on an old 0x3005/0x3006 payload. Validate both publication and read.
    private sealed class SeriesReader : IDisposable
    {
        private enum State { Header, Name, Bounds, Digest, Points }
        private readonly MusicObjectDescriptor _descriptor;
        private readonly MusicEventStaging? _sink;
        private readonly MusicSeriesDomain[] _domains;
        private readonly byte[] _text = new byte[MaxText];
        private IDisposable? _budget;
        private readonly bool[] _used;
        private State _state;
        private P _type;
        private string _name = "";
        private int _length, _filled, _sources, _keys, _priorSource, _cells;
        private long _previous = -1;
        private double _low, _high;

        internal SeriesReader(MusicObjectDescriptor descriptor, MusicEventStaging? sink)
        {
            _descriptor = descriptor;
            _sink = sink;
            _budget = BulkEditPreparationContext.Current?.Resources.ReserveWorking(
                checked(descriptor.Items * 192L + Math.Min((long)(descriptor.Cells - descriptor.Count) * 64, descriptor.Items * 2048L)));
            _domains = new MusicSeriesDomain[descriptor.Items];
            _used = new bool[descriptor.Items];
        }

        internal void Accept(MusicCell cell, CancellationToken token)
        {
            _cells++;
            if (_state == State.Name)
            {
                int take = Math.Min(_length - _filled, MusicCell.Width);
                Require(cell[take..].IndexOfAnyExcept((byte)0) == -1);
                cell[..take].CopyTo(_text.AsSpan(_filled));
                _filled += take;
                if (_filled < _length) return;
                _name = Text(_text.AsSpan(0, _filled));
                Require(!string.IsNullOrWhiteSpace(_name));
                _state = State.Bounds;
                return;
            }
            if (_state == State.Digest) { AddDomain(cell[..].ToArray()); return; }
            int key = I(cell[8..]);
            var e = EventValue(cell);
            Require(e.Auxiliary == 0 && e.B == 0);
            switch (_state)
            {
                case State.Header:
                    Require(key == _sources + 1 && e.Tick == 0 && e.Order == 0 && e.A is > 0 and <= MaxText);
                    _type = e.Code switch
                    {
                        Code.Integer => P.Integer, Code.Double => P.Double, Code.Enum => P.Enum,
                        _ => throw new InvalidDataException("Invalid source parameter type.")
                    };
                    _length = e.A;
                    _filled = 0;
                    _state = State.Name;
                    break;
                case State.Bounds:
                    _low = BitConverter.Int64BitsToDouble(e.Tick);
                    _high = e.Value;
                    Require(key == _sources + 1 && e.Code == Code.Bounds && e.A == 0 &&
                        double.IsFinite(_low) && double.IsFinite(_high) && _low <= _high &&
                        (_type != P.Integer || Math.Truncate(_low) == _low && Math.Truncate(_high) == _high));
                    if (_type == P.Enum) _state = State.Digest;
                    else AddDomain(null);
                    break;
                case State.Points:
                    Require(key == ++_keys && key <= _descriptor.Count && e.Code == Code.Step &&
                        e.Tick >= 0 && e.Tick <= _descriptor.LastOffset && (key != 1 || e.Tick == 0) &&
                        (e.Tick > _previous || e.Tick == _previous && e.A > _priorSource) &&
                        e.A >= 1 && e.A <= _sources && _domains[e.A - 1].Accepts(e.Value));
                    _previous = e.Tick;
                    _priorSource = e.A;
                    _used[e.A - 1] = true;
                    _sink?.Append(e, token);
                    break;
                default: throw new InvalidDataException("Incomplete parameter series.");
            }
        }

        private void AddDomain(byte[]? digest)
        {
            _domains[_sources++] = new(_name, _type, _low, _high, digest);
            _state = _sources == _domains.Length ? State.Points : State.Header;
        }

        internal void Complete()
        {
            Require(_state == State.Points && _cells == _descriptor.Cells && _keys == _descriptor.Count &&
                _previous == _descriptor.LastOffset && !_used.AsSpan().Contains(false));
            if (_sink != null)
            {
                _sink.SetSeries(_domains);
                _sink.OwnDirectory(_budget);
                _budget = null;
            }
        }

        public void Dispose() => _budget?.Dispose();
    }
}
