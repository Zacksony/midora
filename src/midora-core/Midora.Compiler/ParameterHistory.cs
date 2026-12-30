using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    // The unfolded logical stream already resolves instance/lane ownership.
    // As soon as a handwritten protocol byte occurs, mix it with the actual
    // advanced writes in timeline order. The common path keeps the bounded
    // last-group representation; no per-packet allocation for dense templates.
    private sealed class LogicalParameterHistory
    {
        private readonly record struct Witness(long Ordinal, CompactCanonicalEvent Row, CanonicalStateGroup? Group);
        private readonly ParameterHistory<Witness> _history = new(static w => w.Row.Message);
        private long _ordinal;

        public void Append(CompactCanonicalEvent value, CanonicalStateGroup? group)
        {
            _history.Apply(new(++_ordinal, value, group));
        }

        public IEnumerable<CompactCanonicalEvent> Restore(CancellationToken token)
        {
            SortedDictionary<long, Witness> rows = [];
            HashSet<CanonicalStateGroup> seen = [];
            _history.Collect(w => rows.TryAdd(w.Ordinal, w), token);
            foreach (var item in rows.Values)
            {
                token.ThrowIfCancellationRequested();
                if (item.Group is not { } group) yield return item.Row;
                else if (seen.Add(group))
                    foreach (var e in group.Events) yield return e;
            }
        }
    }

    // A byte retains its actual source. For each known data component keep
    // the two selectors that made the write meaningful, not merely the two
    // selectors that happened to be last at the cursor.
    private readonly record struct Selection<T>(T? High, T? Low) where T : struct;
    private readonly record struct SelectedWrite<T>(Selection<T> Address, T Value) where T : struct;
    private readonly record struct Unresolved<T>(T First, T Last, int Mask) where T : struct;
    private readonly record struct ParameterValue<T>(
        SelectedWrite<T>? High, SelectedWrite<T>? Low, Unresolved<T>? Missing) where T : struct;

    private sealed class ParameterHistory<T> where T : struct
    {
        private const int High = 1, Low = 2, Both = High | Low;
        private readonly Func<T, MidiMessage> _message;
        private readonly ImmutableDictionary<int, ParameterValue<T>>.Builder _parameters;
        private readonly HashSet<int> _dirty = [];
        private Selection<T> _registered, _unregistered;
        private bool _isNrpn;
        private Unresolved<T>? _unaddressed;

        internal ParameterHistory(Func<T, MidiMessage> message, Snapshot? snapshot = null)
        {
            _message = message;
            _parameters = snapshot?.Parameters.ToBuilder() ?? ImmutableDictionary.CreateBuilder<int, ParameterValue<T>>();
            if (snapshot is not null)
            {
                _registered = snapshot.Registered;
                _unregistered = snapshot.Unregistered;
                _isNrpn = snapshot.IsNrpn;
                _unaddressed = snapshot.Unaddressed;
            }
        }

        public sealed record Snapshot(Selection<T> Registered, Selection<T> Unregistered, bool IsNrpn,
            Unresolved<T>? Unaddressed, ImmutableDictionary<int, ParameterValue<T>> Parameters,
            int UpdatedAddresses)
        {
            // Distinct Int32 keys in [0,32767] have no hash collisions.
            // An update to the immutable AVL tree can copy one path and
            // rebalance it. Charge conservatively, capped by the whole tree.
            public long TreeBytes(bool rebase)
            {
                long nodes = rebase ? Parameters.Count : Math.Min(Parameters.Count, UpdatedAddresses * 96);
                return 64 + nodes * (96L + Unsafe.SizeOf<ParameterValue<T>>());
            }
        }

        public Snapshot Freeze()
        {
            var result = new Snapshot(_registered, _unregistered, _isNrpn, _unaddressed,
                _parameters.ToImmutable(), _dirty.Count);
            _dirty.Clear();
            return result;
        }

        public bool HasBendRange => _parameters.TryGetValue(0, out var range)
            && (range.High.HasValue || range.Low.HasValue);

        public void ResetSelection()
        {
            _registered = _unregistered = default;
            _isNrpn = false;
        }

        public void Apply(T row)
        {
            int cc = _message(row).Byte1;
            if (cc is >= 98 and <= 101)
            {
                _isNrpn = cc < 100;
                ref Selection<T> selected = ref (_isNrpn ? ref _unregistered : ref _registered);
                selected = (cc & 1) != 0 ? selected with { High = row } : selected with { Low = row };
                return;
            }

            Selection<T> address = _isNrpn ? _unregistered : _registered;
            if (address.High is not T msb || address.Low is not T lsb)
            {
                // A partially selected address cannot be safely completed.
                // No selector at all after a reset means no selected target.
                if (address != default)
                    _unaddressed = new(_unaddressed?.First ?? row, row, Both);
                return;
            }
            int number = (_message(msb).Byte2 << 7) | _message(lsb).Byte2;
            if (!_isNrpn && number == 16_383) return;
            int id = _isNrpn ? number + 16_384 : number;
            _dirty.Add(id);
            _parameters.TryGetValue(id, out ParameterValue<T> previous);
            if (cc is 96 or 97)
            {
                // Relative operations do not specify a portable step size.
                _parameters[id] = new(null, null, new(previous.Missing?.First ?? row, row, Both));
                return;
            }
            SelectedWrite<T> value = new(address, row);
            int remaining = (previous.Missing?.Mask ?? 0) & ~(cc == 6 ? High : Low);
            _parameters[id] = new(cc == 6 ? value : previous.High, cc == 38 ? value : previous.Low,
                remaining == 0 ? null : previous.Missing!.Value with { Mask = remaining });
        }

        public IEnumerable<Unresolved<T>> Unknown(CancellationToken token)
        {
            if (_unaddressed is { } unknown) yield return unknown;
            foreach (var pair in _parameters)
            {
                token.ThrowIfCancellationRequested();
                if (pair.Value.Missing is { } missing) yield return missing;
            }
        }

        public void Collect(Action<T> add, CancellationToken token)
        {
            // The union is replayed in original order. Include the inactive
            // family too: a subsequent single selector can reuse its other half.
            Select(_registered);
            Select(_unregistered);
            foreach (var pair in _parameters)
            {
                token.ThrowIfCancellationRequested();
                Data(pair.Value.High);
                Data(pair.Value.Low);
            }

            void Data(SelectedWrite<T>? write)
            {
                if (write is not { } data) return;
                Select(data.Address);
                add(data.Value);
            }

            void Select(Selection<T> selection)
            {
                if (selection.High is T hi) add(hi);
                if (selection.Low is T lo) add(lo);
            }
        }
    }
}
