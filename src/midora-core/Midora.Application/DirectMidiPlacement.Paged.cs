using Midora.Domain;

namespace Midora.Application;

internal static partial class DirectMidiPlacement
{
    // A segment transform passes through up to three detached roots. Do not
    // let a later reducer see an earlier stage as the original performance.
    // Only the current segment's surviving endpoints are held, never payloads.
    internal sealed class Pending(BulkEditPreparationContext scope) : IDisposable
    {
        private BoundedEditRecordStore<Item>? _rows;
        internal void Append(IEnumerable<Item> input)
        {
            foreach (var item in input)
                (_rows ??= new(scope.Resources)).Add(item, scope.Token);
        }

        internal MidiSegment Finish(MidoraProject project, MidiSegment segment, ProjectChangeSet changes)
        {
            using var rows = _rows;
            _rows = null;
            if (rows is null) return segment;
            rows.Seal();
            return Arrange(project, segment, segment, changes, scope, rows.ReadValues(scope.Token));
        }

        public void Dispose() => _rows?.Dispose();
    }

    // Independent low-TPQN paste needs both the landing and the original
    // clock. The optional cursor rereads immutable staging pages in physical
    // append order, including tombstones. Old rows displaced by an overwrite
    // do not consume source rows. Neither root nor protocol acquires a field.
    internal readonly record struct Origin(long Tick, long Gate = 0, bool TieChanged = false);
    private static Origin Next(IEnumerator<Origin> source) =>
        source.MoveNext() ? source.Current : throw new InvalidDataException("MIDI source timing is incomplete.");

    // In a detached edit the collision reducer has already produced the
    // complete physical patch. Only arrivals need matching against the new
    // timeline; deletions leave no slot and value-only updates do not move.
    internal static IEnumerable<Item> NoteArrivals(IEnumerable<BoundedDirectNoteDelta> patch, bool includeStationary = false,
        IEnumerable<Origin>? origins = null, bool generated = false)
    {
        using var cursor = origins?.GetEnumerator();
        foreach (var change in patch)
        {
            var v = change.Value;
            var old = change.Original;
            bool created = old.Id == default;
            var origin = created && cursor != null ? Next(cursor) : new Origin(v.StartTick, v.LengthTicks);
            if (change.Deleted) continue;
            // Generated/copied logical notes have no MIDI order to preserve.
            // Give the two kinds distinct chains so reverse generation also
            // closes the previous note before opening the next.
            var arrival = generated ? Placement.Fresh : Placement.Arrive;
            bool attack = created || old.StartTick != v.StartTick;
            if (attack || includeStationary)
                yield return Item.Note(v, true, created ? origin.Tick : old.StartTick,
                    attack ? arrival : Placement.Stay) with { Slot = change.Ordinal };
            long end = checked(v.StartTick + v.LengthTicks);
            long previous = created ? checked(origin.Tick + origin.Gate) : checked(old.StartTick + old.LengthTicks);
            bool release = created || end != previous;
            if (release || includeStationary)
                yield return Item.Note(v, false, previous, release ? arrival : Placement.Stay) with { Slot = change.Ordinal };
        }
    }

    internal static IEnumerable<Item> EventArrivals(IEnumerable<BoundedDirectEventDelta> patch,
        MidiSegment after, bool opaque, bool includeStationary = false, bool instrument = false,
        IEnumerable<Origin>? origins = null)
    {
        using var cursor = origins?.GetEnumerator();
        foreach (var change in patch)
        {
            var v = change.Value;
            var old = change.Original;
            bool created = old.Id == default;
            var origin = created && cursor != null ? Next(cursor) : new Origin(v.Tick);
            if (change.Deleted) continue;
            bool stationary = !created && old.Tick == v.Tick &&
                (opaque || BoundedDirectMidiEventSource.Key(old) == BoundedDirectMidiEventSource.Key(v));
            bool changed = created ? origin.TieChanged : !opaque && Item.IsRawOff(old) != Item.IsRawOff(v);
            if (stationary && !includeStationary && !changed) continue;
            long previous = created ? origin.Tick : old.Tick;
            var placement = stationary ? Placement.Stay : Placement.Arrive;
            if (instrument || (!stationary && !opaque && after.InstrumentChanges.TryGetByMember(v.Id, out var group) &&
                InstrumentChangeResolver.TryRead(after, group, out _))) placement = Placement.Instrument;
            yield return (opaque ? Item.Opaque(v.Tick, v.Order, v.Id, previous, placement) :
                Item.Event(v, previous, placement)) with { Slot = change.Ordinal, TieChanged = changed };
        }
    }

    private static readonly IComparer<Item> ByLocation = Comparer<Item>.Create(static (a, b) =>
    {
        int c = a.Tick.CompareTo(b.Tick);
        if (c == 0) c = (int)a.Part - (int)b.Part;
        if (c == 0) c = a.Order.CompareTo(b.Order);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    });

    // Project pages, edit indexes and the memory overlay already yield
    // ordered endpoints. Adapters which only implement an overlap query
    // are not required to do so. Bound their sort to the requested window.
    private static IEnumerable<DirectMidiNoteValue> Endpoints(DirectMidiNoteQuerySnapshot notes,
        long start, long end, bool attack, BulkEditPreparationContext scope)
    {
        var input = attack ? notes.QueryStartValues(start, end) : notes.QueryEndValues(start, end);
        bool indexed = notes.EndpointSource switch
        {
            BoundedDirectMidiNoteSource changes => changes.HasOrderedEndpoints,
            null or IPureMidiPlaybackEndpointSource => true,
            _ => false
        };
        if (indexed) return input;
        return Sorted();

        IEnumerable<DirectMidiNoteValue> Sorted()
        {
            using var sorted = BoundedEditSort.Sort(input, Comparer<DirectMidiNoteValue>.Create((a, b) =>
            {
                long ta = attack ? a.StartTick : checked(a.StartTick + a.LengthTicks);
                long tb = attack ? b.StartTick : checked(b.StartTick + b.LengthTicks);
                int c = ta.CompareTo(tb);
                if (c == 0) c = (attack ? a.NoteOnOrder : a.NoteOffOrder)
                    .CompareTo(attack ? b.NoteOnOrder : b.NoteOffOrder);
                return c != 0 ? c : a.Id.CompareTo(b.Id);
            }), scope.Resources, scope.Token);
            foreach (var note in sorted.ReadValues(scope.Token)) yield return note;
        }
    }

    // Endpoint sources are ordered by time/order/ID, not by the semantic
    // tie-break. The latter is applied only inside Planner. No per-item
    // random probes into an old or a spilled ordinal directory.
    private static void Collect(MidoraProject project, MidiSegment after, IEnumerable<Item> incoming,
        BulkEditPreparationContext scope, Action<Change> write)
    {
        int arrivals = 0;
        long upper = 0;
        bool ordered = true;
        Item last = default;
        foreach (var item in incoming)
        {
            if ((arrivals & 255) == 0) scope.Token.ThrowIfCancellationRequested();
            if (arrivals > 0 && ByLocation.Compare(last, item) > 0) ordered = false;
            last = item;
            upper = Math.Max(upper, item.Tick);
            arrivals = checked(arrivals + 1);
        }
        if (arrivals == 0) return;
        using var planner = new Planner(scope, write, tick => scope.PlacementWarnings.Add(after.Id, tick));
        using var sorted = ordered ? null : BoundedEditSort.Sort(incoming, ByLocation, scope.Resources, scope.Token);
        var stream = sorted ?? incoming;
        if (arrivals == 2L * after.Notes.Count + after.ChannelEvents.Count + after.OpaqueEvents.Count)
        {
            foreach (var item in stream) planner.Add(item);
            planner.Flush();
            return;
        }
        var notes = after.Notes.CreateQuerySnapshot();
        var events = after.ChannelEvents.CreateQuerySnapshot();
        var opaque = after.OpaqueEvents.Count == 0 ? null :
            BoundedOpaqueMidiSource.Capture(project, after.OpaqueEvents).Metadata;
        using var cursor = stream.GetEnumerator();
        bool more = cursor.MoveNext();

        while (more)
        {
            long first = cursor.Current.Tick;
            // Open each spatial cursor once for a run of nearby ticks. End on
            // a large gap: a two-point edit must not scan the intervening song.
            long end = WindowEnd(first, arrivals <= 16 ? first : upper);
            using var ons = after.Notes.Count > 0 ? Endpoints(notes, first, end, true, scope).GetEnumerator() : null;
            using var offs = after.Notes.Count > 0 ? Endpoints(notes, first, end, false, scope).GetEnumerator() : null;
            using var points = after.ChannelEvents.Count > 0
                ? BoundedDirectMidiEventSource.OrderedForEdit(events, first, end, scope).GetEnumerator() : null;
            using var meta = opaque is null ? null : BoundedEditSort.Sort(
                opaque.QueryChannelEvents(first, end).Select(static v =>
                    Item.Opaque(v.Tick, v.Order, v.Id, v.Tick, Placement.Stay)), ByLocation, scope.Resources, scope.Token);
            using var other = meta?.GetEnumerator();
            bool on = ons?.MoveNext() == true;
            bool off = offs?.MoveNext() == true;
            bool point = points?.MoveNext() == true;
            bool raw = other?.MoveNext() == true;
            while (more && cursor.Current.Tick < end)
            {
                long tick = cursor.Current.Tick;
                while (off)
                {
                    var v = offs!.Current;
                    long t = checked(v.StartTick + v.LengthTicks);
                    if (t > tick) break;
                    if (t == tick) Match(Item.Note(v, false, t, Placement.Stay));
                    scope.Token.ThrowIfCancellationRequested();
                    off = offs.MoveNext();
                }
                while (point && points!.Current.Tick <= tick)
                {
                    if (points.Current.Tick == tick) Match(Item.Event(points.Current, tick, Placement.Stay));
                    scope.Token.ThrowIfCancellationRequested();
                    point = points.MoveNext();
                }
                while (on && ons!.Current.StartTick <= tick)
                {
                    if (ons.Current.StartTick == tick) Match(Item.Note(ons.Current, true, tick, Placement.Stay));
                    scope.Token.ThrowIfCancellationRequested();
                    on = ons.MoveNext();
                }
                while (raw && other!.Current.Tick <= tick)
                {
                    if (other.Current.Tick == tick) Match(other.Current);
                    raw = other.MoveNext();
                }
                if (more && cursor.Current.Tick == tick)
                    throw new InvalidOperationException($"Missing MIDI endpoint in the edited source at tick {tick}.");
            }
            if (first == long.MaxValue)
            {
                // There is no representable exclusive upper bound for the
                // last tick. Read the final interval, not an overflowing range.
                using var tail = BoundedEditSort.Sort(Terminal(), ByLocation, scope.Resources, scope.Token);
                foreach (var item in tail) Match(item);
                if (more) throw new InvalidOperationException("MIDI position is outside the supported content range.");
            }
        }
        planner.Flush();

        IEnumerable<Item> Terminal()
        {
            foreach (var v in notes.QueryValues(long.MaxValue - 1, long.MaxValue))
            {
                scope.Token.ThrowIfCancellationRequested();
                if (checked(v.StartTick + v.LengthTicks) == long.MaxValue)
                    yield return Item.Note(v, false, long.MaxValue, Placement.Stay);
            }
            // Point events (unlike positive-length notes) can themselves be
            // at MaxValue. An exclusive range cannot include that last tick.
            foreach (var v in after.ChannelEvents.EnumerateValues(scope.Token))
                if (v.Tick == long.MaxValue)
                    yield return Item.Event(v, long.MaxValue, Placement.Stay);
            if (opaque is null) yield break;
            for (int i = 0; i < opaque.ChannelEventCount; i++)
            {
                scope.Token.ThrowIfCancellationRequested();
                var v = opaque.GetChannelEvent(i);
                if (v.Tick == long.MaxValue)
                    yield return Item.Opaque(v.Tick, v.Order, v.Id, v.Tick, Placement.Stay);
            }
        }

        void Match(in Item value)
        {
            if (more && ByLocation.Compare(cursor.Current, value) == 0)
            {
                planner.Add(cursor.Current);
                more = cursor.MoveNext();
            }
            else planner.Add(value);
        }
    }

    // The pack primes one merge cursor per intersecting page. Merely
    // stopping the enumeration early would still decode every later page.
    private static long WindowEnd(long first, long last) =>
        last - first >= 16384 ? first + 16384 : last == long.MaxValue ? last : last + 1;

    // Reorder only corrections, never the frozen selection or the winners.
    // The ordered record stores use the transaction's shared resident/spill budgets.
    internal static MidiSegment Arrange(MidoraProject project, MidiSegment before, MidiSegment after,
        ProjectChangeSet changes, BulkEditPreparationContext scope, IEnumerable<Item> arrivals,
        BoundedImmutableValueSource<BoundedDirectNoteDelta>? notePatch = null,
        BoundedImmutableValueSource<BoundedDirectEventDelta>? eventPatch = null,
        bool appendOnly = false)
    {
        BoundedEditRecordStore<Correction>? notes = null, events = null, opaque = null;
        try
        {
            Collect(project, after, arrivals, scope, c =>
            {
                var store = c.Item.Part switch
                {
                    Part.On or Part.Off => notes ??= new(scope.Resources),
                    Part.Event => events ??= new(scope.Resources),
                    _ => opaque ??= new(scope.Resources)
                };
                store.Add(new(c.Item.Id, c.Order, c.Item.Part), scope.Token);
            });
            var result = notes is null && events is null && opaque is null ? after : new MidiSegment(project, before.Id)
            {
                ProjectStartTick = after.ProjectStartTick, ContentOffsetTick = after.ContentOffsetTick,
                LengthTicks = after.LengthTicks, InstrumentChanges = after.InstrumentChanges
            };
            if (notes is not null)
            {
                notes.Seal();
                var indexed = BoundedDirectMidiNoteSource.Capture(after.Notes);
                using var fix = FixNotes(indexed, notes, scope);
                var final = indexed.Apply(fix, scope.Resources, scope.Token);
                result.Notes.AdoptContentSource(final, checked(before.Notes.Generation + 1));
                var old = BoundedDirectMidiNoteSource.Capture(before.Notes);
                if (notePatch is not null)
                {
                    using var merged = Union(notePatch, fix, BoundedDirectMidiNoteSource.OrdinalComparer,
                        static (old, patch) => old with { Value = patch.Value }, scope);
                    ProjectTimelineOwnerChangeSetBuilder.AddDirectNotePatch(changes, before, result, old, merged);
                }
                else ProjectTimelineOwnerChangeSetBuilder.AddDirectNotePatch(changes, before, result, old, fix);
            }
            else
            {
                if (!ReferenceEquals(after, result)) after.Notes.CloneTo(result.Notes, scope.Token);
                if (notePatch is not null)
                {
                    var old = BoundedDirectMidiNoteSource.Capture(before.Notes);
                    if (appendOnly)
                        ProjectTimelineOwnerChangeSetBuilder.AddAppendedDirectNotes(changes, before, result, old.FormalExtent, notePatch);
                    else ProjectTimelineOwnerChangeSetBuilder.AddDirectNotePatch(changes, before, result, old, notePatch);
                }
            }

            if (events is not null)
            {
                events.Seal();
                var indexed = BoundedDirectMidiEventSource.Capture(after.ChannelEvents);
                using var fix = FixEvents(indexed, events, scope);
                var final = indexed.Apply(fix, scope.Resources, scope.Token);
                result.ChannelEvents.AdoptContentSource(final, checked(before.ChannelEvents.Generation + 1));
                var old = BoundedDirectMidiEventSource.Capture(before.ChannelEvents);
                if (eventPatch is not null)
                {
                    using var merged = Union(eventPatch, fix, BoundedDirectMidiEventSource.OrdinalComparer,
                        static (old, patch) => old with { Value = patch.Value }, scope);
                    ProjectTimelineOwnerChangeSetBuilder.AddDirectEventPatch(changes, before, result, old, merged);
                }
                else ProjectTimelineOwnerChangeSetBuilder.AddDirectEventPatch(changes, before, result, old, fix);
            }
            else
            {
                if (!ReferenceEquals(after, result)) after.ChannelEvents.CloneTo(result.ChannelEvents, scope.Token);
                if (eventPatch is not null)
                    ProjectTimelineOwnerChangeSetBuilder.AddDirectEventPatch(changes, before, result,
                        BoundedDirectMidiEventSource.Capture(before.ChannelEvents), eventPatch);
            }
            if (opaque is not null)
            {
                opaque.Seal();
                var indexed = BoundedOpaqueMidiSource.Capture(project, after.OpaqueEvents);
                using var fix = FixEvents(indexed.Metadata, opaque, scope);
                result.OpaqueEvents.AdoptContentSource(indexed.Apply(fix, scope), checked(before.OpaqueEvents.Generation + 1));
            }
            else if (!ReferenceEquals(after, result)) after.OpaqueEvents.CloneTo(result.OpaqueEvents, scope.Token);
            return result;
        }
        finally { notes?.Dispose(); events?.Dispose(); opaque?.Dispose(); }
    }

    private readonly record struct Correction(MidoraId Id, long Order, Part Part);
    private static readonly IComparer<Correction> ByIdentity =
        Comparer<Correction>.Create(static (a, b) => a.Id.CompareTo(b.Id));

    // A correction is sparse relative to the patch. Batch the ID lookups
    // (including old, unselected occupants) in ascending ID order.
    private static IEnumerable<Dictionary<MidoraId, (long On, long Off)>> Batches(
        BoundedEditRecordStore<Correction> source, BulkEditPreparationContext scope)
    {
        using var ordered = BoundedEditSort.Sort(source, ByIdentity, scope.Resources, scope.Token);
        int size = Math.Min(ordered.Count, scope.Resources.Budget.PageRecordCount);
        using var lease = scope.Resources.ReserveWorking(128L * size);
        Dictionary<MidoraId, (long On, long Off)> batch = new(size);
        foreach (var item in ordered)
        {
            if (batch.Count == size && !batch.ContainsKey(item.Id))
            {
                yield return batch;
                batch.Clear();
            }
            if (!batch.TryGetValue(item.Id, out var previous)) previous = (-1, -1);
            batch[item.Id] = item.Part == Part.Off ? (previous.On, item.Order) : (item.Order, previous.Off);
        }
        if (batch.Count > 0) yield return batch;
    }

    private static BoundedImmutableValueSource<BoundedDirectNoteDelta> FixNotes(
        BoundedDirectMidiNoteSource source, BoundedEditRecordStore<Correction> changes,
        BulkEditPreparationContext scope)
    {
        return new(BoundedEditSort.Sort(Read(), BoundedDirectMidiNoteSource.OrdinalComparer, scope.Resources, scope.Token));
        IEnumerable<BoundedDirectNoteDelta> Read()
        {
            foreach (var batch in Batches(changes, scope))
            foreach (var delta in source.ResolveIds(batch.Keys, scope.Token))
            {
                var (on, off) = batch[delta.Value.Id];
                yield return delta with { Value = delta.Value with
                {
                    NoteOnOrder = on < 0 ? delta.Value.NoteOnOrder : on,
                    NoteOffOrder = off < 0 ? delta.Value.NoteOffOrder : off
                }};
            }
        }
    }

    private static BoundedImmutableValueSource<BoundedDirectEventDelta> FixEvents(
        BoundedDirectMidiEventSource source, BoundedEditRecordStore<Correction> changes,
        BulkEditPreparationContext scope)
    {
        return new(BoundedEditSort.Sort(Read(), BoundedDirectMidiEventSource.OrdinalComparer, scope.Resources, scope.Token));
        IEnumerable<BoundedDirectEventDelta> Read()
        {
            foreach (var batch in Batches(changes, scope))
            foreach (var delta in source.ResolveIds(batch.Keys, scope.Token))
                yield return delta with { Value = delta.Value with { Order = batch[delta.Value.Id].On } };
        }
    }

    private static BoundedImmutableValueSource<T> Union<T>(IEnumerable<T> primary,
        IEnumerable<T> order, IComparer<T> comparer, Func<T, T, T> replace,
        BulkEditPreparationContext scope) where T : unmanaged
    {
        var result = new BoundedEditRecordStore<T>(scope.Resources);
        try
        {
            using var corrections = order.GetEnumerator();
            bool more = corrections.MoveNext();
            foreach (var value in primary)
            {
                while (more && comparer.Compare(corrections.Current, value) < 0)
                {
                    result.Add(corrections.Current, scope.Token);
                    more = corrections.MoveNext();
                }
                if (more && comparer.Compare(corrections.Current, value) == 0)
                {
                    result.Add(replace(value, corrections.Current), scope.Token);
                    more = corrections.MoveNext();
                }
                else result.Add(value, scope.Token);
            }
            while (more)
            {
                result.Add(corrections.Current, scope.Token);
                more = corrections.MoveNext();
            }
            result.Seal();
            return new(result);
        }
        catch { result.Dispose(); throw; }
    }
}
