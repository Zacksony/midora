using Midora.Domain;
using Midora.Application.MusicClipboard;
using Part = Midora.Application.DirectMidiPlacement.Part;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application;

// Structure transfer is not a set of independent insertions. Resolve old
// ID ties before dropping them and merge on pre-rounding time after drops.
// All scratch keys are local to preparation. Never materialize SysEx payloads.
internal sealed class MidiStructureOrder : IDisposable
{
    private readonly record struct End(long Tick, long Source, long Order, long Identity, int Index, Part Part, byte Tie);
    private readonly record struct Fix(int Index, Part Part, long Order);
    private readonly BoundedEditRecordStore<Fix>? _fixes;
    private readonly CancellationToken _token;

    private static readonly IComparer<End> Performance = Comparer<End>.Create(static (a, b) =>
    {
        int c = a.Tick.CompareTo(b.Tick);
        if (c == 0) c = a.Source.CompareTo(b.Source);
        if (c == 0) c = a.Order.CompareTo(b.Order);
        if (c == 0) c = a.Tie.CompareTo(b.Tie);
        if (c == 0) c = a.Identity.CompareTo(b.Identity);
        if (c == 0) c = a.Part.CompareTo(b.Part);
        return c != 0 ? c : a.Index.CompareTo(b.Index);
    });

    private static readonly IComparer<Fix> ByOwner = Comparer<Fix>.Create(static (a, b) =>
    {
        int c = Family(a.Part) - Family(b.Part);
        if (c == 0) c = a.Index.CompareTo(b.Index);
        return c != 0 ? c : a.Part.CompareTo(b.Part);
    });

    private static int Family(Part part) => part is Part.On or Part.Off ? 0 : part == Part.Event ? 1 : 2;
    private static byte Tie(Kind kind, int value) =>
        kind == Kind.NoteOff || kind == Kind.NoteOn && value == 0 ? (byte)0 : (byte)1;

    private MidiStructureOrder(BulkEditPreparationContext scope, IEnumerable<End> source, long count,
        bool projecting = false, bool validate = false, bool localClone = false)
    {
        _token = scope.Token;
        if (count <= 1 || !projecting && Unique(source, count, scope)) return;
        using var sorted = BoundedEditSort.Sort(source, Performance, scope.Resources, scope.Token);
        // Count the required labels in a parallel cursor, so even a dense
        // group at Int64.MaxValue can be relabelled with constant lookahead.
        using var sizes = Sizes().GetEnumerator();
        if (validate)
        {
            while (sizes.MoveNext()) { }
            return;
        }

        using var edits = new BoundedEditRecordStore<Fix>(scope.Resources);
        long tick = -1, current = -1;
        int remaining = 0;
        End last = default;
        foreach (var row in sorted.ReadValues(_token))
        {
            if (tick != row.Tick)
            {
                if (!sizes.MoveNext()) throw new InvalidDataException("Missing MIDI order group.");
                tick = row.Tick;
                remaining = sizes.Current;
                current = -1;
            }
            if (current == -1 || !CanShare(last, row))
                current = Math.Clamp(row.Order, checked(current + 1), long.MaxValue - --remaining);
            if (current != row.Order) edits.Add(new(row.Index, row.Part, current), _token);
            last = row;
        }
        edits.Seal();
        if (edits.Count != 0)
            _fixes = BoundedEditSort.Sort(edits.ReadValues(_token), ByOwner, scope.Resources, _token);

        // A direct duplicate allocates IDs by family, then by input ordinal.
        // A snapshot, unlike that local operation, must survive readers
        // with no owner IDs and no knowledge of the capture traversal.
        bool CanShare(End a, End b) => a.Source == b.Source && a.Order == b.Order &&
            (a.Tie < b.Tie || localClone && a.Tie == b.Tie &&
                (Family(a.Part), a.Index).CompareTo((Family(b.Part), b.Index)) < 0);

        IEnumerable<int> Sizes()
        {
            End previous = default;
            int size = 0;
            foreach (var row in sorted.ReadValues(_token))
            {
                if (size > 0 && previous.Tick != row.Tick)
                {
                    yield return size;
                    size = 0;
                }
                if (size != 0 && previous.Source == row.Source && previous.Order == row.Order
                    && previous.Tie == row.Tie && (validate || projecting))
                    throw new InvalidOperationException("This MIDI clipboard lacks the original same-tick order. " +
                        "Please copy the source again with this version of Midora.");
                if (size == 0 || !CanShare(previous, row)) size++;
                previous = row;
            }
            if (size != 0) yield return size;
        }
    }

    // A collision in this filter only triggers an exact check. Most imported
    // tracks have globally distinct indices (including their release events).
    private static bool Unique(IEnumerable<End> source, long count, BulkEditPreparationContext scope)
    {
        long bytes = Math.Min(8L << 20, scope.Resources.Budget.MaximumWorkingBytes / 8);
        int words = (int)Math.Min(bytes / 4, Math.Max(32, (count + 15) / 16));
        if (words * 32L < count) return false;
        using var lease = scope.Resources.ReserveWorking(4L * words);
        var bits = new uint[words];
        int n = 0;
        foreach (var value in source)
        {
            if ((n++ & 255) == 0) scope.Token.ThrowIfCancellationRequested();
            if (value.Order < 0) throw new InvalidDataException("Invalid explicit MIDI order.");
            ref uint word = ref bits[(int)((value.Order >> 5) % words)];
            uint bit = 1u << (int)(value.Order & 31);
            if ((word & bit) != 0) return false;
            word |= bit;
        }
        return true;
    }

    internal static MidiStructureOrder Capture(BulkEditPreparationContext scope, IEnumerable<DirectMidiNoteValue> notes,
        IEnumerable<DirectMidiChannelEventValue> channels, IEnumerable<OpaqueMidiEventValue> opaque, long count,
        bool localClone = false)
    {
        return new(scope, Rows(), count, localClone: localClone);

        IEnumerable<End> Rows()
        {
            int index = 0;
            foreach (var n in notes)
            {
                long end = checked(n.StartTick + n.LengthTicks);
                yield return new(n.StartTick, n.StartTick, n.NoteOnOrder, n.Id.Value, index, Part.On, 1);
                yield return new(end, end, n.NoteOffOrder, n.Id.Value, index++, Part.Off, 0);
            }
            index = 0;
            foreach (var e in channels)
                yield return new(e.Tick, e.Tick, e.Order, e.Id.Value, index++, Part.Event, Tie(e.Kind, e.Data2));
            index = 0;
            foreach (var o in opaque)
                yield return new(o.Tick, o.Tick, o.Order, o.Id.Value, index++, Part.Opaque, 2);
        }
    }

    internal static MidiStructureOrder Project(BulkEditPreparationContext scope,
        IEnumerable<DirectMidiNoteClipboardSnapshot> notes, IEnumerable<DirectMidiEventClipboardSnapshot> events,
        IReadOnlyList<MusicOpaqueHeader> opaque, long count, Func<long, long>? map)
    {
        long Local(long tick) => map?.Invoke(tick) ?? tick;
        return new(scope, Rows(), count, projecting: map != null, validate: map == null);
        IEnumerable<End> Rows()
        {
            int index = 0;
            foreach (var n in notes)
            {
                long start = Local(n.StartOffset), end = checked(n.StartOffset + n.LengthTicks);
                yield return new(start, n.StartOffset, n.NoteOnOrder, 0, index, Part.On, 1);
                yield return new(Math.Max(checked(start + 1), Local(end)), end, n.NoteOffOrder, 0, index++, Part.Off, 0);
            }
            index = 0;
            foreach (var e in events)
                yield return new(Local(e.Tick), e.Tick, e.Order, 0, index++, Part.Event, Tie(e.Kind, e.Data2));
            index = 0;
            foreach (var o in opaque)
                yield return new(Local(o.Tick), o.Tick, o.Order, 0, index++, Part.Opaque, 2);
        }
    }

    internal static MidiStructureOrder ForRows(BulkEditPreparationContext scope,
        IEnumerable<(MusicRow Value, long Id)> source, bool notes, int count)
    {
        return new(scope, Rows(), notes ? 2L * count : count, localClone: true);
        IEnumerable<End> Rows()
        {
            int index = 0;
            foreach (var (row, id) in source)
            {
                if (notes)
                {
                    var end = checked(row.Tick + row.Gate);
                    yield return new(row.Tick, row.Tick, row.Order, id, index, Part.On, 1);
                    yield return new(end, end, row.EndOrder, id, index++, Part.Off, 0);
                }
                else
                {
                    var tie = row.Shape == default ? Tie((Kind)row.Number, row.Secondary) : (byte)1;
                    yield return new(row.Tick, row.Tick, row.Order, id, index++, Part.Event, tie);
                }
            }
        }
    }

    internal IEnumerable<MusicRow> Rows(IEnumerable<MusicRow> input, bool notes, CancellationToken token) =>
        Apply(input, notes ? Part.On : Part.Event,
            static (r, p, o) => p == Part.Off ? r with { EndOrder = o } : r with { Order = o }, token);

    private IEnumerable<T> Apply<T>(IEnumerable<T> source, Part part, Func<T, Part, long, T> write,
        CancellationToken? cancellation = null)
    {
        if (_fixes == null) return source;
        var token = cancellation ?? _token;
        return Merge();

        IEnumerable<T> Merge()
        {
            int family = Family(part);
            using var fix = _fixes.ReadValues(token).GetEnumerator();
            bool more = fix.MoveNext();
            while (more && Family(fix.Current.Part) < family) more = fix.MoveNext();
            int index = 0;
            foreach (var original in source)
            {
                if ((index & 255) == 0) token.ThrowIfCancellationRequested();
                T value = original;
                while (more && Family(fix.Current.Part) == family && fix.Current.Index == index)
                {
                    value = write(value, fix.Current.Part, fix.Current.Order);
                    more = fix.MoveNext();
                }
                index++;
                yield return value;
            }
            if (more && Family(fix.Current.Part) == family)
                throw new InvalidDataException("A MIDI order refers to a missing clipboard row.");
        }
    }

    internal IEnumerable<DirectMidiNoteValue> Notes(IEnumerable<DirectMidiNoteValue> input) =>
        Apply(input, Part.On, static (n, p, o) => p == Part.On ? n with { NoteOnOrder = o } : n with { NoteOffOrder = o });
    internal IEnumerable<DirectMidiChannelEventValue> Channels(IEnumerable<DirectMidiChannelEventValue> input) =>
        Apply(input, Part.Event, static (e, _, o) => e with { Order = o });
    internal IEnumerable<OpaqueMidiEventValue> Opaque(IEnumerable<OpaqueMidiEventValue> input) =>
        Apply(input, Part.Opaque, static (e, _, o) => e with { Order = o });

    internal IEnumerable<DirectMidiNoteClipboardSnapshot> Notes(IEnumerable<DirectMidiNoteClipboardSnapshot> input) =>
        Apply(input, Part.On, static (n, p, o) => p == Part.On ? n with { NoteOnOrder = o } : n with { NoteOffOrder = o });
    internal IEnumerable<DirectMidiEventClipboardSnapshot> Channels(IEnumerable<DirectMidiEventClipboardSnapshot> input) =>
        Apply(input, Part.Event, static (e, _, o) => e with { Order = o });
    internal IEnumerable<MusicOpaqueHeader> Headers(IEnumerable<MusicOpaqueHeader> input) =>
        Apply(input, Part.Opaque, static (e, _, o) => e with { Order = o });

    internal bool HasChanges => _fixes != null;
    public void Dispose() => _fixes?.Dispose();
}
