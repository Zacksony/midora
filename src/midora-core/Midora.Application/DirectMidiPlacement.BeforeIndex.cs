using Midora.Domain;

namespace Midora.Application;

internal static partial class DirectMidiPlacement
{
    // Physical patch membership is deliberately separate from selection.
    // It includes deletions and any displaced incumbents. Slice by actual
    // ID spread, never by project.NextStableId. Sparse IDs outside the budget
    // use the ordinary post-index merge instead of allocating a giant map.
    private sealed class Affected : IDisposable
    {
        private readonly long _minimum;
        private readonly uint[] _words;
        private readonly IDisposable _lease;
        internal Affected(long min, int count, BoundedEditResources resources)
        {
            _minimum = min;
            _lease = resources.ReserveWorking(4L * count);
            _words = new uint[count];
        }
        internal void Set(MidoraId id)
        {
            long d = id.Value - _minimum;
            _words[(int)(d >> 5)] |= 1u << (int)(d & 31);
        }
        internal bool Has(MidoraId id)
        {
            long d = id.Value - _minimum;
            return d >= 0 && (d >> 5) < _words.Length &&
                (_words[(int)(d >> 5)] & (1u << (int)(d & 31))) != 0;
        }
        public void Dispose() => _lease.Dispose();
    }

    // Dense edits plan their two endpoints against the *original* indexes
    // before Apply. Untouched slots stream from the old endpoint queries;
    // the patch contributes every live row (including stationary ends).
    // Order-only changes of patched rows merge into their physical slots.
    // Thus even in the presence of a million ties the new root builds once.
    private readonly record struct SlotOrder(int Ordinal, Part Part, long Order);
    private static readonly IComparer<SlotOrder> BySlot =
        Comparer<SlotOrder>.Create(static (x, y) => x.Ordinal.CompareTo(y.Ordinal));

    private static bool TryPlace<T>(MidiSegment segment,
        BoundedImmutableValueSource<T> patch, BulkEditPreparationContext scope,
        int oldCount, Part type, Func<T, MidoraId> getOriginal, Func<T, int> getOrdinal,
        Func<T, Part, long, T> revise, IEnumerable<Item> survivors,
        Func<BoundedEditRecordStore<Correction>, BoundedImmutableValueSource<T>> fixOld,
        IComparer<T> comparer, out BoundedImmutableValueSource<T>? result)
        where T : unmanaged
    {
        result = null;
        // No value is lost if the estimate rejects: the final indexed merge
        // is equivalent, and avoids work proportional to old content for tiny
        // changes or sparse, non-local IDs.
        if (patch.Count < 512 || (type == Part.On && patch.Count > scope.Resources.Budget.MaximumRecordCount / 2))
            return false;
        long min = long.MaxValue, max = 0;
        int modified = 0;
        foreach (var delta in patch)
        {
            MidoraId id = getOriginal(delta);
            if (id == default) continue;
            min = Math.Min(min, id.Value);
            max = Math.Max(max, id.Value);
            modified++;
        }
        bool all = modified == oldCount;
        long words = modified == 0 || all ? 0 : ((max - min) >> 5) + 1;
        if (words * 4 > Math.Min(8L << 20, scope.Resources.Budget.MaximumWorkingBytes / 8)) return false;
        using var excluded = new Affected(min, (int)words, scope.Resources);
        if (words > 0)
            foreach (var delta in patch)
            {
                MidoraId id = getOriginal(delta);
                if (id != default) excluded.Set(id);
            }
        using var slotEdits = new BoundedEditRecordStore<SlotOrder>(scope.Resources);
        using var previous = new BoundedEditRecordStore<Correction>(scope.Resources);

        var token = scope.Token;
        bool ordered = true;
        long last = -1, firstTick = long.MaxValue, lastTick = 0;
        foreach (var item in survivors)
        {
            if (item.Tick == long.MaxValue) return false;
            if (item.Tick < last) ordered = false;
            firstTick = Math.Min(firstTick, item.Tick);
            lastTick = Math.Max(lastTick, item.Tick);
            last = item.Tick;
        }
        // For a dense note replacement we would otherwise decode nearly the
        // entire old start index AND end index, including rows just discarded.
        // One interval query supplies both ends of every untouched note. Feed
        // these to the same bounded merge; ticks without arrivals are no-ops.
        // Already chronological traffic (e.g. disjoint moved or split notes)
        // can merge directly with both ordered indexes. Including every
        // untouched endpoint in a new external sort would discard that win.
        if (!all && !ordered && type == Part.On && modified >= oldCount / 4 && firstTick <= lastTick
            && 2L * (patch.Count + (long)oldCount - modified) <= scope.Resources.Budget.MaximumRecordCount)
        {
            var notes = segment.Notes.CreateQuerySnapshot();
            survivors = survivors.Concat(OutsidePatch());
            ordered = false;
            all = true;

            IEnumerable<Item> OutsidePatch()
            {
                foreach (var v in notes.QueryValues(Math.Max(0, firstTick - 1), lastTick + 1))
                {
                    token.ThrowIfCancellationRequested();
                    if (excluded.Has(v.Id)) continue;
                    long release = checked(v.StartTick + v.LengthTicks);
                    if (v.StartTick >= firstTick && v.StartTick <= lastTick)
                        yield return Item.Note(v, true, v.StartTick, Placement.Stay);
                    if (release >= firstTick && release <= lastTick)
                        yield return Item.Note(v, false, release, Placement.Stay);
                }
            }
        }
        bool slotOrder = true;
        int lastSlot = -1;
        using (var sorted = ordered ? null : BoundedEditSort.Sort(survivors, ByLocation, scope.Resources, token))
        using (var planner = new Planner(scope, Correct, tick => scope.PlacementWarnings.Add(segment.Id, tick)))
        using (var cursor = (sorted ?? survivors).GetEnumerator())
        {
            bool more = cursor.MoveNext();
            if (all)
            {
                while (more)
                {
                    planner.Add(cursor.Current);
                    more = cursor.MoveNext();
                }
            }
            else
            {
                var notes = type == Part.On ? segment.Notes.CreateQuerySnapshot() : null;
                var points = type == Part.Event ? segment.ChannelEvents.CreateQuerySnapshot() : null;
                while (more)
                {
                    long start = cursor.Current.Tick;
                    long end = WindowEnd(start, lastTick);
                    using var ons = notes is null ? null : Endpoints(notes, start, end, true, scope).GetEnumerator();
                    using var offs = notes is null ? null : Endpoints(notes, start, end, false, scope).GetEnumerator();
                    using var events = points is null ? null
                        : BoundedDirectMidiEventSource.OrderedForEdit(points, start, end, scope).GetEnumerator();
                    bool on = ons?.MoveNext() == true;
                    bool off = offs?.MoveNext() == true;
                    bool point = events?.MoveNext() == true;
                    long tick = start;
                    do
                    {
                        tick = cursor.Current.Tick;
                        while (on && ons!.Current.StartTick <= tick)
                        {
                            var v = ons.Current;
                            if (v.StartTick == tick && !excluded.Has(v.Id))
                                planner.Add(Item.Note(v, true, tick, Placement.Stay));
                            token.ThrowIfCancellationRequested();
                            on = ons.MoveNext();
                        }

                        while (off)
                        {
                            var v = offs!.Current;
                            long t = checked(v.StartTick + v.LengthTicks);
                            if (t > tick) break;
                            if (t == tick && !excluded.Has(v.Id))
                                planner.Add(Item.Note(v, false, tick, Placement.Stay));
                            token.ThrowIfCancellationRequested();
                            off = offs.MoveNext();
                        }
                        while (point && events!.Current.Tick <= tick)
                        {
                            var v = events.Current;
                            if (v.Tick == tick && !excluded.Has(v.Id))
                                planner.Add(Item.Event(v, tick, Placement.Stay));
                            token.ThrowIfCancellationRequested();
                            point = events.MoveNext();
                        }
                        do
                        {
                            planner.Add(cursor.Current);
                            more = cursor.MoveNext();
                        }
                        while (more && cursor.Current.Tick == tick);
                    }
                    while (more && cursor.Current.Tick < end);
                }
            }
            planner.Flush();
        }
        if (slotEdits.Count + previous.Count == 0) return true;
        slotEdits.Seal();
        previous.Seal();
        using var untouched = previous.Count > 0 ? fixOld(previous) : null;
        using var slots = slotOrder ? null : BoundedEditSort.Sort(slotEdits, BySlot, scope.Resources, token);
        result = Union(Updated(), untouched ?? Enumerable.Empty<T>(), comparer,
            static (_, _) => throw new InvalidOperationException("A MIDI position cannot be both changed and untouched."), scope);
        return true;

        void Correct(Change change)
        {
            if (change.Item.Slot >= 0)
            {
                slotOrder &= lastSlot <= change.Item.Slot;
                lastSlot = change.Item.Slot;
                slotEdits.Add(new(lastSlot, change.Item.Part, change.Order), token);
            }
            else previous.Add(new(change.Item.Id, change.Order, change.Item.Part), token);
        }

        IEnumerable<T> Updated()
        {
            using var updates = (slots ?? slotEdits).ReadValues(token).GetEnumerator();
            bool more = updates.MoveNext();
            foreach (T delta in patch)
            {
                T item = delta;
                while (more && updates.Current.Ordinal == getOrdinal(delta))
                {
                    var correction = updates.Current;
                    item = revise(item, correction.Part, correction.Order);
                    more = updates.MoveNext();
                }

                yield return item;
            }
            if (more) throw new InvalidOperationException("MIDI position has no surviving edit.");
        }
    }

    internal static bool TryPlaceNotes(MidiSegment segment, BoundedDirectMidiNoteSource source,
        BoundedImmutableValueSource<BoundedDirectNoteDelta> patch, BulkEditPreparationContext scope,
        out BoundedImmutableValueSource<BoundedDirectNoteDelta>? result, IEnumerable<Item>? endpoints = null,
        IEnumerable<Origin>? origins = null, bool generated = false)
    {
        result = null;
        if (segment.ChannelEvents.Count != 0 || segment.OpaqueEvents.Count != 0) return false;
        return TryPlace(segment, patch, scope, source.NoteCount, Part.On,
            static v => v.Original.Id, static v => v.Ordinal,
            static (d, part, order) => d with
            {
                Value = part == Part.On ? d.Value with { NoteOnOrder = order } : d.Value with { NoteOffOrder = order }
            }, endpoints ?? NoteArrivals(patch, includeStationary: true, origins: origins, generated: generated),
            values => FixNotes(source, values, scope), BoundedDirectMidiNoteSource.OrdinalComparer, out result);
    }

    internal static bool TryPlaceEvents(MidiSegment segment, BoundedDirectMidiEventSource source,
        BoundedImmutableValueSource<BoundedDirectEventDelta> patch, BulkEditPreparationContext scope,
        out BoundedImmutableValueSource<BoundedDirectEventDelta>? result, IEnumerable<Origin>? origins = null)
    {
        result = null;
        if (segment.Notes.Count != 0 || segment.OpaqueEvents.Count != 0 || segment.InstrumentChanges.Count != 0)
            return false;
        return TryPlace(segment, patch, scope, source.ChannelEventCount, Part.Event,
            static v => v.Original.Id, static v => v.Ordinal,
            static (d, _, order) => d with { Value = d.Value with { Order = order } },
            EventArrivals(patch, segment, false, includeStationary: true, origins: origins),
            values => FixEvents(source, values, scope), BoundedDirectMidiEventSource.OrdinalComparer, out result);
    }
}
