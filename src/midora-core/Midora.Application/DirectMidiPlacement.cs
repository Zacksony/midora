using Midora.Domain;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application;

/// <summary>
/// ORD: an order is an authored property, not a global message-type sort.
/// The inputs here are survivors. Old positions stay in execution order;
/// only the arrivals at this content tick need a place in that sequence.
/// </summary>
internal static partial class DirectMidiPlacement
{
    // IDs and event orders are separate Int64 namespaces. Keep the
    // legacy spacing when representable, otherwise use a local run.
    internal static long FreshPairStart(long firstId, int count) =>
        count > 0 && firstId <= long.MaxValue / 2 - (count - 1L) ? firstId * 2 : 0;

    internal enum Part : byte { Off, Event, On, Opaque }
    internal enum Rank : byte { Off, Msb, Lsb, Program, Control, On, Special }
    internal enum Placement : byte { Stay, Arrive, Instrument, Fresh }

    internal readonly record struct Item(
        long Tick, long Order, MidoraId Id, long SourceTick, long SourceIdentity,
        Part Part, Rank Rank, Placement Placement, byte Data = 0, bool RawOff = false,
        bool TieChanged = false, int Slot = -1)
    {
        internal int Tie => Part == Part.Opaque ? 2 : Part == Part.Off || RawOff ? 0 : 1;
        // The incoming sequence is read with its ORIGINAL tie breaker. A
        // velocity-only update can change whether a raw NoteOn is a release.
        // CanShare tests the final tie breaker before reusing an equal order.
        internal int SourceTie => TieChanged ? 1 - Tie : Tie;
        internal static bool IsRawOff(in DirectMidiChannelEventValue value) =>
            value.Kind == Kind.NoteOff || value.Kind == Kind.NoteOn && value.Data2 == 0;
        internal bool Existing => Placement == Placement.Stay;
        internal bool Special => Rank == Rank.Special;
        // A surviving, retimed instrument has its own mandatory chain.
        // Neither an interleaved note nor a cycle among other arrivals
        // may separate its three members. Content ticks are non-negative.
        internal long Chain => Placement == Placement.Instrument ? -2 : SourceTick;
        internal Rank Group => Placement == Placement.Instrument ? Rank.Msb : Rank;
        internal static Item Note(in DirectMidiNoteValue note, bool on, long sourceTick,
            Placement placement, long sourceIdentity = 0) =>
            new(on ? note.StartTick : checked(note.StartTick + note.LengthTicks),
                on ? note.NoteOnOrder : note.NoteOffOrder, note.Id, sourceTick,
                sourceIdentity == 0 ? note.Id.Value : sourceIdentity,
                on ? Part.On : Part.Off, on ? Rank.On : Rank.Off, placement, (byte)note.Key);

        internal static Item Event(in DirectMidiChannelEventValue value, long sourceTick,
            Placement placement, long sourceIdentity = 0) =>
            new(value.Tick, value.Order, value.Id, sourceTick,
                sourceIdentity == 0 ? value.Id.Value : sourceIdentity, Part.Event,
                Classify(value.Kind, value.Data1), placement, (byte)value.Data1,
                IsRawOff(value));

        internal static Item Opaque(long tick, long order, MidoraId id, long sourceTick,
            Placement placement, long sourceIdentity = 0) =>
            new(tick, order, id, sourceTick, sourceIdentity == 0 ? id.Value : sourceIdentity,
                Part.Opaque, Rank.Special, placement);

        internal static Rank Classify(Kind kind, int number) => kind switch
        {
            Kind.ControlChange when number == 0 => Rank.Msb,
            Kind.ControlChange when number == 32 => Rank.Lsb,
            Kind.ControlChange when number is 6 or 38 or >= 96 and <= 101 or >= 120 => Rank.Special,
            Kind.ProgramChange => Rank.Program,
            Kind.ControlChange or Kind.PitchBend or Kind.ChannelPressure => Rank.Control,
            _ => Rank.Special
        };
    }

    internal static int Execution(in Item x, in Item y)
    {
        int c = x.Order.CompareTo(y.Order);
        if (c == 0) c = x.Tie.CompareTo(y.Tie);
        return c != 0 ? c : x.Id.CompareTo(y.Id);
    }

    internal static int CompareEvents(DirectMidiChannelEventValue x, DirectMidiChannelEventValue y) =>
        Execution(Item.Event(x, x.Tick, Placement.Stay), Item.Event(y, y.Tick, Placement.Stay));

    // The winner is chosen from the source revision, before any placement.
    // The two time keys may differ even when the final coordinates coincide.
    internal static int CompareSource(long tick, long order, bool release, MidoraId id,
        long otherTick, long otherOrder, bool otherRelease, MidoraId otherId)
    {
        int c = tick.CompareTo(otherTick);
        if (c == 0) c = order.CompareTo(otherOrder);
        if (c == 0) c = otherRelease.CompareTo(release);
        return c != 0 ? c : id.CompareTo(otherId);
    }

    private static int Source(in Item x, in Item y)
    {
        int c = x.Chain.CompareTo(y.Chain);
        if (c == 0 && x.Placement == Placement.Instrument) c = (int)x.Rank - (int)y.Rank;
        if (c == 0) c = x.Order.CompareTo(y.Order);
        if (c == 0) c = x.SourceTie.CompareTo(y.SourceTie);
        if (c == 0) c = x.SourceIdentity.CompareTo(y.SourceIdentity);
        return c != 0 ? c : x.Id.CompareTo(y.Id);
    }

    // Monotone chains require no dependency work. Count only when a
    // real inversion occurs; this is also true for a protected raw suffix.
    private struct Dependencies
    {
        private long _tick;
        private Rank _last;
        internal bool Inverted;
        internal void Observe(in Item item)
        {
            if (item.Placement != Placement.Arrive) return;
            Inverted |= _tick == item.SourceTick && _last > item.Rank;
            _last = item.Rank;
            _tick = item.SourceTick;
        }
    }

    // Keep the delegate for Span.Sort too. Array.Sort(IComparer<T>) wraps
    // comparer.Compare in a new delegate for every non-trivial tick.
    private static readonly Comparison<Item> SourceComparison = static (a, b) =>
    {
        int c = a.Tick.CompareTo(b.Tick);
        if (c != 0) return c;
        if (a.Existing != b.Existing) return a.Existing ? -1 : 1;
        return Source(a, b);
    };
    private static readonly IComparer<Item> BySource = Comparer<Item>.Create(SourceComparison);

    // At most six normal insertion positions plus the special tail. A slot
    // is a gap in the OLD stream; order numbers and storage ordinals are not
    // positions. A program must not consume a bank authored after onset A.
    private struct Layout
    {
        private int _afterOff, _afterMsb, _afterLsb, _afterProgram;
        private int _firstOn, _firstState, _firstLsb, _firstPc;
        private int _firstProtected, _afterProtected, _firstControl;
        private int _mask;
        private bool _instrument;
        private UInt128 _onKeys, _offKeys, _lateOffKeys;
        private Dependencies _dependencies;
        internal int OldCount;
        public Layout()
        {
            _firstOn = _firstState = _firstLsb = _firstPc = _firstProtected = _firstControl = int.MaxValue;
        }

        internal void Read(in Item item)
        {
            if (!item.Existing)
            {
                _dependencies.Observe(item);
                _instrument |= item.Placement == Placement.Instrument;
                _mask |= 1 << (int)item.Rank;
                if (item.Part == Part.Off) _offKeys |= (UInt128)1 << item.Data;
                return;
            }
            int index = OldCount++;
            if (item.Part == Part.On)
            {
                _firstOn = Math.Min(_firstOn, index);
                _onKeys |= (UInt128)1 << item.Data;
            }
            if (item.Rank == Rank.Off)
            {
                _afterOff = index + 1;
                if (index > _firstState || index > _firstOn)
                    _lateOffKeys |= (UInt128)1 << item.Data;
            }
            if (item.Special)
            {
                _firstProtected = Math.Min(_firstProtected, index);
                _afterProtected = index + 1;
                return;
            }
            if (index >= _firstOn || item.Rank == Rank.Off) return;
            _firstState = Math.Min(_firstState, index);
            switch (item.Rank)
            {
                case Rank.Msb: _afterMsb = index + 1; break;
                case Rank.Lsb: _afterLsb = index + 1; _firstLsb = Math.Min(_firstLsb, index); break;
                case Rank.Program: _afterProgram = index + 1; _firstPc = Math.Min(_firstPc, index); break;
                case Rank.Control: _firstControl = Math.Min(_firstControl, index); break;
            }
        }

        internal bool Inverted => _dependencies.Inverted;
        internal bool CanDelay(in Item item, int position, long tick)
        {
            int max = item.Rank switch
            {
                Rank.Off => Math.Min(_firstState, _firstOn),
                Rank.Msb when item.Placement != Placement.Instrument => Math.Min(_firstOn, Math.Min(_firstPc, _firstLsb)),
                Rank.Lsb when item.Placement != Placement.Instrument => Math.Min(_firstOn, _firstPc),
                Rank.On or Rank.Special => OldCount,
                _ => _firstOn
            };
            if (position <= max) return true;
            if (_instrument || (_offKeys & _onKeys) != 0)
                throw new InvalidOperationException($"At tick {tick}, preserving MIDI source order would miss the required note boundary.");
            return false;
        }

        internal bool FindSlots(Span<int> positions, long tick)
        {
            positions.Fill(OldCount);
            if (OldCount == 0 || _mask == 0) return true;
            int onset = Math.Min(_firstOn, OldCount);
            int beforePc = Math.Min(onset, _firstPc);
            int afterBank = Math.Max(_afterMsb, _afterLsb);
            int previous = 0;
            for (var rank = Rank.Off; rank <= Rank.Control; rank++)
            {
                if ((_mask & (1 << (int)rank)) == 0) continue;
                if (_instrument && rank is Rank.Lsb or Rank.Program) continue;
                int min = rank switch
                {
                    Rank.Off => _afterOff,
                    Rank.Msb => _afterOff,
                    Rank.Lsb => Math.Max(_afterOff, Math.Min(beforePc, _afterMsb)),
                    Rank.Program => Math.Max(_afterOff, afterBank),
                    _ => Math.Max(_afterOff, Math.Max(afterBank, _afterProgram))
                };
                min = Math.Max(min, previous);
                int max = rank switch
                {
                    Rank.Off => Math.Min(_firstState, onset),
                    Rank.Msb when !_instrument => Math.Min(beforePc, _firstLsb),
                    Rank.Lsb => beforePc,
                    _ => onset
                };
                // A pre-existing late release of a different key does not
                // prevent a split from closing its own key before the attack.
                // Do not jump over an older release on that key (FIFO).
                if (rank == Rank.Off && (_lateOffKeys & _offKeys) == 0)
                    min = Math.Min(min, max);
                int preferred = rank == Rank.Control ? max : Math.Min(_firstControl, max);
                if (_instrument && rank == Rank.Msb) preferred = min;
                int slot = Math.Max(min, preferred);
                if (slot > _firstProtected && slot < _afterProtected)
                    slot = _afterProtected <= max ? _afterProtected : _firstProtected;
                if (min > slot || slot > max)
                {
                    if (_instrument || (_onKeys & _offKeys) != 0)
                        throw new InvalidOperationException($"At tick {tick}, the MIDI sequence has no safe slot before the note. " +
                            "Move the instrument change or note endpoint to a different tick.");
                    positions.Fill(OldCount);
                    return false;
                }
                previous = positions[(int)rank] = slot;
            }
            return true;
        }
    }

    internal readonly record struct Change(Item Item, long Order);

    // Buffer a small tick in one reusable page. Very dense ticks use the same
    // two orderings and the same allocator, but sort through bounded runs.
    internal sealed partial class Planner(BulkEditPreparationContext scope, Action<Change> write,
        Action<long> fallback) : IDisposable
    {
        private Item[] _items = [];
        private IDisposable? _lease;
        private int _count;
        private int _incoming;
        private bool _transferred;
        private BoundedEditRecordStore<Item>? _spill;
        private Layout _layout;
        private readonly int[] _slots = new int[7];
        private readonly int[] _sizes = new int[7];
        private readonly long[] _next = new long[7];
        private readonly int[] _slotIds = new int[7];
        private long _tick;
        private int _positions;
        private int _slotCount;

        // The resident path has no store enumerator to observe cancellation.
        private void Checkpoint(int index)
        {
            if ((index & 255) == 0) scope.Token.ThrowIfCancellationRequested();
        }

        internal void Add(in Item item)
        {
            if (item.Order < 0) throw new InvalidOperationException("A MIDI order cannot be negative.");
            if (_count > 0 && item.Tick != _tick) Flush();
            Checkpoint(_count);
            _tick = item.Tick;
            if (!item.Existing) _incoming++;
            else _transferred |= item.SourceIdentity != item.Id.Value || item.TieChanged;
            if (_count == _items.Length && _spill is null)
            {
                int capacity = Math.Min(scope.Resources.Budget.PageRecordCount, Math.Max(16, _count * 2));
                if (capacity > _count)
                {
                    var nextLease = scope.Resources.ReserveWorking((long)capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<Item>());
                    try { Array.Resize(ref _items, capacity); }
                    catch { nextLease.Dispose(); throw; }
                    _lease?.Dispose();
                    _lease = nextLease;
                }
                else
                {
                    _spill = new(scope.Resources);
                    _spill.AddRange(_items, scope.Token);
                }
            }
            if (_spill is not null) _spill.Add(item, scope.Token);
            else _items[_count] = item;
            _count++;
        }

        private static readonly Comparison<Item> CompareArrivals = static (a, b) =>
        {
            int c = (int)a.Group - (int)b.Group;
            return c != 0 ? c : Source(a, b);
        };
        private static readonly IComparer<Item> Arrivals = Comparer<Item>.Create(CompareArrivals);

        internal void Flush()
        {
            if (_count > 1 && (_incoming > 0 || _transferred))
            {
                _layout = new Layout();
                if (_spill is null)
                {
                    _items.AsSpan(0, _count).Sort(SourceComparison);
                    for (int i = 0; i < _count; i++)
                    {
                        Checkpoint(i);
                        _layout.Read(_items[i]);
                    }
                    if (_layout.Inverted) ResolveResident();
                    else
                    {
                        if (!Plan()) fallback(_tick);
                        for (int i = _layout.OldCount; i < _count; i++)
                        {
                            Checkpoint(i);
                            CountSlot(_items[i]);
                        }
                        if (_incoming > 1) _items.AsSpan(_layout.OldCount, _incoming).Sort(CompareArrivals);
                    }
                    BeginAllocation();
                    for (int i = 0; i < _layout.OldCount; i++) Measure(_items[i], i);
                    ResetOutput();
                    int j = _layout.OldCount;
                    for (int i = 0; i < _layout.OldCount; i++)
                    {
                        while (j < _count && Slot(_items[j]) <= i) Insert(_items[j++]);
                        Keep(_items[i]);
                    }
                    while (j < _count) Insert(_items[j++]);
                }
                else Spill(_spill);
                scope.Token.ThrowIfCancellationRequested();
            }
            _spill?.Dispose();
            _spill = null;
            _count = _incoming = 0;
            _transferred = false;
        }

        private int Slot(in Item item) => _slots[(int)item.Group];
        private bool Plan()
        {
            _slotCount = 0;
            return _layout.FindSlots(_slots, _tick);
        }

        private void CountSlot(in Item item) => CountSlot(Slot(item));
        private void CountSlot(int slot)
        {
            int p = 0;
            while (p < _slotCount && _slotIds[p] < slot) ++p;
            if (p == _slotCount || _slotIds[p] != slot)
            {
                for (int k = _slotCount++; k > p; k--)
                {
                    _slotIds[k] = _slotIds[k - 1];
                    _sizes[k] = _sizes[k - 1];
                }
                _slotIds[p] = slot;
                _sizes[p] = 0;
            }
            _sizes[p]++;
        }

        private long _lastOld, _order;
        private Item _previous;

        // Split and Join may give an existing release to a different note.
        // Leave a tie implicit only if execution under the NEW IDs preserves it.
        private bool CanShare(in Item item) => _lastOld == item.Order &&
            (!_transferred || Execution(_previous, item) < 0);
        private int _nextSlot, _remaining, _emitted;
        private bool _old;
        private void BeginAllocation()
        {
            _positions = _incoming;
            _nextSlot = 0;
            _lastOld = -1;
            Array.Fill(_next, long.MaxValue);
        }

        private void Measure(in Item item, int index)
        {
            Checkpoint(index);
            bool split = _nextSlot < _slotCount && _slotIds[_nextSlot] == index;
            if (split) _next[_nextSlot++] = item.Order;
            if (!CanShare(item) || split) _positions++;
            _previous = item;
            _lastOld = item.Order;
        }

        private void ResetOutput()
        {
            _remaining = _positions;
            _emitted = 0;
            _order = -1;
            _old = false;
            _nextSlot = 0;
        }

        private void Keep(in Item item)
        {
            Checkpoint(_emitted++);
            if (!_old || !CanShare(item))
            {
                _order = Math.Clamp(item.Order, checked(_order + 1), long.MaxValue - --_remaining);
                _lastOld = item.Order;
            }
            _old = true;
            _previous = item;
            if (_order != item.Order) write(new(item, _order));
        }

        private void Insert(in Item item)
        {
            // Preserve a legal source number if it fits the gap. Reserve space
            // for the rest of this run and, near Int64.MaxValue, the whole tail.
            Checkpoint(_emitted++);
            long minimum = checked(_order + 1);
            long maximum = long.MaxValue - --_remaining;
            if (_slotIds[_nextSlot] < _layout.OldCount)
                maximum = Math.Min(maximum, Math.Max(minimum, _next[_nextSlot] - _sizes[_nextSlot]));
            long seed = item.Placement == Placement.Instrument ? item.Rank - Rank.Msb : item.Order;
            _order = Math.Clamp(seed, minimum, maximum);
            _old = false;
            if (_order != item.Order) write(new(item, _order));
            if (--_sizes[_nextSlot] == 0) _nextSlot++;
        }

        private void Spill(BoundedEditRecordStore<Item> input)
        {
            input.Seal();
            using var ordered = BoundedEditSort.Sort(input, BySource, scope.Resources, scope.Token);
            foreach (var item in ordered.ReadValues(scope.Token)) _layout.Read(item);
            if (_layout.Inverted)
            {
                ResolveInversions(ordered);
                return;
            }
            if (!Plan()) fallback(_tick);
            foreach (var item in ordered) if (!item.Existing) CountSlot(item);
            BeginAllocation();
            using var arrivals = BoundedEditSort.Sort(Read(), Arrivals, scope.Resources, scope.Token);
            using var cursor = arrivals.GetEnumerator();
            bool more = cursor.MoveNext();
            ResetOutput();
            int i = 0;
            foreach (var item in ordered)
            {
                if (!item.Existing) break;
                while (more && Slot(cursor.Current) == i)
                {
                    Insert(cursor.Current);
                    more = cursor.MoveNext();
                }
                Keep(item);
                i++;
            }
            while (more) { Insert(cursor.Current); more = cursor.MoveNext(); }

            IEnumerable<Item> Read()
            {
                int index = 0;
                foreach (var item in ordered)
                {
                    if (item.Existing) Measure(item, index++);
                    else yield return item;
                }
            }
        }

        public void Dispose()
        {
            _lease?.Dispose();
            _scoreLease?.Dispose();
            _spill?.Dispose();
        }
    }
}
