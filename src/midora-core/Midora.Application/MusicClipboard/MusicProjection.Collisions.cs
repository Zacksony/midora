namespace Midora.Application.MusicClipboard;

// Group on the destination key but decide on ORIGINAL time, not page order.
// Stream the sorted rejected ordinals alongside the original series so survivors
// keep their original order and remapping doesn't need a per-event dictionary.
internal sealed partial class MusicProjection
{
    private enum Collision { Logical, Midi, Channel, Template }
    private readonly record struct CollisionKey(long Tick, long Source, int Target);
    private readonly record struct Candidate(CollisionKey Key, int Ordinal);
    private readonly record struct Ranked<T>(T Item, int Ordinal) where T : unmanaged;

    private static BoundedEditRecordStore<Ranked<T>> Ordered<T>(IEnumerable<T> input, Func<T, long> tick,
        Func<T, long> order, BulkEditPreparationContext scope) where T : unmanaged =>
        BoundedEditSort.Sort(input.Select((item, i) => new Ranked<T>(item, i)),
            Comparer<Ranked<T>>.Create((a, b) =>
            {
                int c = tick(a.Item).CompareTo(tick(b.Item));
                if (c == 0) c = order(a.Item).CompareTo(order(b.Item));
                return c != 0 ? c : a.Ordinal.CompareTo(b.Ordinal);
            }), scope.Resources, scope.Token);

    private static BoundedEditRecordStore<int> Rejected<T>(IEnumerable<T> input, Func<T, CollisionKey?> key,
        Collision kind, BulkEditPreparationContext scope) where T : unmanaged
    {
        using var sorted = BoundedEditSort.Sort(Keys(), Comparer<Candidate>.Create((a, b) =>
        {
            int c = a.Key.Tick.CompareTo(b.Key.Tick);
            if (c == 0) c = a.Key.Target.CompareTo(b.Key.Target);
            if (c == 0) c = kind == Collision.Channel || kind == Collision.Template && a.Key.Target >= 0
                ? b.Key.Source.CompareTo(a.Key.Source) : a.Key.Source.CompareTo(b.Key.Source);
            return c != 0 ? c : a.Ordinal.CompareTo(b.Ordinal);
        }), scope.Resources, scope.Token);

        return BoundedEditSort.Sort(Drops(), Comparer<int>.Default, scope.Resources, scope.Token);

        IEnumerable<Candidate> Keys()
        {
            int i = 0;
            foreach (var item in input)
            {
                scope.Token.ThrowIfCancellationRequested();
                if (key(item) is { } value) yield return new(value, i);
                i++;
            }
        }
        IEnumerable<int> Drops()
        {
            CollisionKey? winner = null, fullBank = null;
            foreach (var item in sorted.ReadValues(scope.Token))
            {
                if (kind == Collision.Template)
                {
                    // A full Bank (target 0) sorts before either single component.
                    // Never discard its other component to resolve a partial conflict.
                    if (item.Key.Target == 0 && fullBank?.Tick != item.Key.Tick) fullBank = item.Key;
                    if (item.Key.Target is TemplateEventExactCollision.BankMsb or TemplateEventExactCollision.BankLsb
                        && fullBank is { } pair && pair.Tick == item.Key.Tick && pair.Source != item.Key.Source)
                        throw new InvalidOperationException($"Ambiguous Bank collision at tick {pair.Tick}. Try Keep Original Ticks.");
                }
                if (winner is not { } first || first.Tick != item.Key.Tick || first.Target != item.Key.Target)
                    winner = item.Key;
                else if (kind == Collision.Logical || first.Source != item.Key.Source)
                    yield return item.Ordinal;
            }
        }
    }

    private static IEnumerable<T> Survivors<T>(IEnumerable<T> input, BoundedEditRecordStore<int>? removed,
        CancellationToken cancel, Action<T>? onDrop = null)
    {
        using var drops = removed?.ReadValues(cancel).GetEnumerator();
        bool more = drops?.MoveNext() == true;
        int i = 0;
        foreach (var item in input)
        {
            cancel.ThrowIfCancellationRequested();
            if (more && drops!.Current == i) { onDrop?.Invoke(item); more = drops.MoveNext(); }
            else yield return item;
            i++;
        }
        if (more) throw new InvalidDataException("Invalid dropped ordinal.");
    }

    private readonly record struct Member(int Ordinal, int Position);

    private static IReadOnlyList<InstrumentChangeClipboardRecord> RemapGroups(
        IReadOnlyList<InstrumentChangeClipboardRecord> groups, BoundedEditRecordStore<int> removed,
        BulkEditPreparationContext scope, bool direct = true)
    {
        using var byEvent = BoundedEditSort.Sort(Original(), Comparer<Member>.Create(static (a, b) =>
            a.Ordinal.CompareTo(b.Ordinal)), scope.Resources, scope.Token);
        using var byGroup = BoundedEditSort.Sort(Mapped(), Comparer<Member>.Create(static (a, b) =>
            a.Position.CompareTo(b.Position)), scope.Resources, scope.Token);
        return ClipboardCaptureScope.Capture(Complete(), reportReadProgress: false, reportStorageProgress: false);

        IEnumerable<Member> Original()
        {
            int position = 0;
            foreach (var group in groups)
            {
                yield return new(group.BankOrdinal, position++);
                if (direct) yield return new(group.LsbOrdinal, position++);
                yield return new(group.ProgramOrdinal, position++);
            }
        }

        IEnumerable<Member> Mapped()
        {
            int offset = 0;
            using var dropped = removed.ReadValues(scope.Token).GetEnumerator();
            bool more = dropped.MoveNext();
            foreach (var member in byEvent.ReadValues(scope.Token))
            {
                while (more && dropped.Current < member.Ordinal)
                {
                    more = dropped.MoveNext();
                    offset++;
                }
                int ordinal = more && dropped.Current == member.Ordinal ? -1 : member.Ordinal - offset;
                yield return member with { Ordinal = ordinal };
            }
        }

        IEnumerable<InstrumentChangeClipboardRecord> Complete()
        {
            using var mapped = byGroup.ReadValues(scope.Token).GetEnumerator();
            int Next() => mapped.MoveNext() ? mapped.Current.Ordinal : throw new InvalidDataException("Incomplete group.");
            for (int i = 0; i < groups.Count; i++)
            {
                int bank = Next(), low = direct ? Next() : -1, program = Next();
                if (!direct && (bank >= 0) != (program >= 0))
                    throw new InvalidOperationException("Rounding would split a SubVoice Instrument Change. Try Keep Original Ticks.");
                if (bank >= 0 && (!direct || low >= 0) && program >= 0) yield return new(bank, low, program);
            }
        }
    }
}
