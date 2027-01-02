using Midora.Domain;

namespace Midora.Application;

public static partial class ProjectDomainEditCommands
{
    // Two bits per cell: empty, original occupant, single arrival, competing
    // arrivals. Only the latter need a source-order comparison (Q-ORD17).
    // Generated/pasted rows have their own first-iteration rule and need
    // only one bit. Wide/sparse or formal edits use the external merge.
    private static BoundedEditRecordStore<int>? DenseNoteDiscards(
        BoundedDirectMidiNoteSource source, BoundedImmutableValueSource<BoundedDirectNoteDelta> planned,
        BulkEditPreparationContext scope, bool bySource)
    {
        var resources = scope.Resources;
        if (planned.Count < 4096 || planned.Count < source.FormalExtent / 8 ||
            resources.Budget.MaximumWorkingBytes - resources.WorkingBytes <
                4L * scope.PreferredPageRecordCount * System.Runtime.CompilerServices.Unsafe.SizeOf<BoundedDirectNoteDelta>() ||
            (long)source.NoteCount + planned.Count > resources.Budget.MaximumRecordCount)
            return null;

        static bool Vacates(in BoundedDirectNoteDelta d) =>
            d.Deleted || d.Original.Id == default || d.Value.StartTick != d.Original.StartTick || d.Value.Key != d.Original.Key;

        var token = scope.Token;
        long minimum = long.MaxValue, maximum = -1;
        int last = -1, arrivals = 0, departures = 0;
        foreach (var d in planned)
        {
            token.ThrowIfCancellationRequested();
            if (d.Ordinal <= last) return null;
            last = d.Ordinal;
            if (!Vacates(d)) continue;
            if (d.Ordinal < source.FormalExtent) departures++;
            if (d.Deleted) continue;
            minimum = Math.Min(minimum, d.Value.StartTick);
            maximum = Math.Max(maximum, d.Value.StartTick);
            arrivals++;
        }
        long capacity = Math.Min(Math.Min(8L << 20, 16L * planned.Count),
            (resources.Budget.MaximumWorkingBytes - resources.WorkingBytes) / 4);
        if (arrivals < 4096 || arrivals < source.FormalExtent / 8 || maximum - minimum >= capacity / 16)
            return null;

        int cells = checked((int)(maximum - minimum + 1));
        long bytes = cells * (bySource ? 32L : 16L);
        if (bytes > (resources.Budget.MaximumWorkingBytes - resources.WorkingBytes) / 2) return null;
        using var lease = resources.ReserveWorking(bytes);
        var keys = new UInt128[cells];
        var incoming = bySource ? new UInt128[cells] : null;
        bool conflicts = false;
        // Every old slot in a validated plan is live and distinct. When
        // they all leave, do not decode the entire source again.
        if (departures != source.NoteCount)
        {
            // The two cursors are in the same frozen *physical* order.
            // A tombstone is not a slot in the visible collection. Don't
            // accidentally mark a neighbour vacated after an earlier edit.
            using var changes = planned.GetEnumerator();
            bool more = changes.MoveNext();
            foreach (var old in source.LiveByOrdinal(token))
            {
                if ((old.Ordinal & 255) == 0)
                    scope.Checkpoint(old.Ordinal, source.FormalExtent,
                        TimelineEditPreparationPhase.ResolvingCollisions, 0.55, 0.10);
                if (more && changes.Current.Ordinal == old.Ordinal)
                {
                    bool leave = Vacates(changes.Current);
                    more = changes.MoveNext();
                    if (leave) continue;
                }
                if (old.Value.StartTick >= minimum && old.Value.StartTick <= maximum)
                    keys[(int)(old.Value.StartTick - minimum)] |= (UInt128)1 << old.Value.Key;
            }
            if (more && changes.Current.Ordinal < source.FormalExtent)
                throw new InvalidOperationException("The edited MIDI Note slot is no longer present.");
        }
        scope.Checkpoint(1, 1, TimelineEditPreparationPhase.ResolvingCollisions, 0.55, 0.10);
        var discarded = new BoundedEditRecordStore<int>(resources);
        try
        {
            int completed = 0;
            foreach (var d in planned)
            {
                token.ThrowIfCancellationRequested();
                if ((++completed & 255) == 0)
                    scope.Checkpoint(completed, planned.Count,
                        TimelineEditPreparationPhase.ResolvingCollisions, 0.65, 0.075);
                if (d.Deleted || !Vacates(d)) continue;
                int index = (int)(d.Value.StartTick - minimum);
                UInt128 bit = (UInt128)1 << d.Value.Key;
                if (incoming is not null && (incoming[index] & bit) != 0)
                {
                    keys[index] |= bit;
                    conflicts = true;
                }
                else if ((keys[index] & bit) != 0) discarded.Add(d.Ordinal, token);
                else if (incoming is null) keys[index] |= bit;
                else incoming[index] |= bit;
            }
            if (conflicts)
            {
                using (var contested = BoundedEditSort.Sort(Contested(), BoundedDirectNoteCollisionComparer, resources, token))
                {
                    (long Tick, int Key)? lastKey = null;
                    foreach (var item in contested)
                    {
                        token.ThrowIfCancellationRequested();
                        if (lastKey == (item.Tick, item.Key)) discarded.Add(item.Ordinal, token);
                        lastKey = (item.Tick, item.Key);
                    }
                    discarded.Seal();
                }
                var sorted = BoundedEditSort.Sort(discarded, Comparer<int>.Default, resources, token);
                discarded.Dispose();
                return sorted;
            }
            discarded.Seal();
            return discarded;
        }
        catch { discarded.Dispose(); throw; }

        IEnumerable<BoundedDirectNoteCollision> Contested()
        {
            foreach (var d in planned)
            {
                token.ThrowIfCancellationRequested();
                if (d.Deleted || !Vacates(d)) continue;
                int index = (int)(d.Value.StartTick - minimum);
                if ((keys[index] & incoming![index] & ((UInt128)1 << d.Value.Key)) != 0)
                    yield return Arrival(d, bySource: true);
            }
        }
    }
}
