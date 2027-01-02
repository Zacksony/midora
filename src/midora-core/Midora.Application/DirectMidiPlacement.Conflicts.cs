namespace Midora.Application;

internal static partial class DirectMidiPlacement
{
    // Every pair has exactly one precedence: source order inside a
    // chain, rank (then source order) across chains. Score = number
    // of predecessors. Sorting the scores gives the component order:
    // the first k items have exactly k(k-1)/2 incoming edges iff
    // there is NO edge from the suffix into that prefix. These cuts
    // separate precisely the strongly connected components. Use
    // chronology only WITHIN a component. Never build the edge graph.
    private readonly record struct Score(Item Message, int Predecessors);

    [System.Runtime.CompilerServices.InlineArray(7)]
    private struct Counts
    {
        private int _value;
    }

    private struct GroupCounts
    {
        private Counts _totals;
        internal void Add(Rank rank) => _totals[(int)rank]++;
        internal int Before(Rank rank)
        {
            int sum = 0;
            for (int i = 0; i < (int)rank; ++i) sum += _totals[i];
            return sum;
        }
        internal int Same(Rank rank) => _totals[(int)rank];
    }

    private static readonly IComparer<Score> ByDegree = Comparer<Score>.Create(static (a, b) =>
        a.Predecessors.CompareTo(b.Predecessors));
    private static readonly IComparer<Score> ByComponent = Comparer<Score>.Create(static (a, b) =>
    {
        int c = a.Predecessors.CompareTo(b.Predecessors);
        if (c != 0) return c;
        return Source(a.Message, b.Message);
    });

    private static IEnumerable<Score> Degrees(IEnumerable<Item> arrivals, GroupCounts totals)
    {
        // A second forward reader counts the current chain. Even a chain
        // larger than the resident budget never has to be buffered here.
        using var ahead = arrivals.GetEnumerator();
        bool more = ahead.MoveNext();
        GroupCounts preceding = default, chain = default, seen = default;
        int index = 0;
        long tick = -1;
        foreach (Item item in arrivals)
        {
            if (tick != item.Chain)
            {
                tick = item.Chain;
                preceding = seen;
                chain = default;
                index = 0;
                while (more && ahead.Current.Chain == tick)
                {
                    chain.Add(ahead.Current.Group);
                    more = ahead.MoveNext();
                }
            }
            int degree = totals.Before(item.Group) - chain.Before(item.Group)
                + preceding.Same(item.Group) + index;
            yield return new(item, degree);
            index++;
            seen.Add(item.Group);
        }
    }

    private struct ComponentCursor
    {
        private int _component;
        private long _incoming;
        private int _count;
        internal Score Next(Score s)
        {
            int id = _component;
            _incoming += s.Predecessors - _count++;
            if (_incoming == 0) _component = _count;
            return new(s.Message, id);
        }
    }

    private static IEnumerable<Score> Components(IEnumerable<Score> scored)
    {
        var cursor = new ComponentCursor();
        foreach (var score in scored) yield return cursor.Next(score);
    }

    internal sealed partial class Planner
    {
        // Small chains are very common when moving dense chords. Reuse a
        // single bounded array across ticks, including in large edits.
        private Score[] _scores = [];
        private IDisposable? _scoreLease;
        private void ResolveResident()
        {
            if (_scores.Length < _incoming)
            {
                int size = Math.Min(scope.Resources.Budget.PageRecordCount,
                    Math.Max(_incoming, Math.Max(8, _scores.Length * 2)));
                var reservation = scope.Resources.ReserveWorking((long)size *
                    System.Runtime.CompilerServices.Unsafe.SizeOf<Score>());
                try { _scores = new Score[size]; }
                catch { reservation.Dispose(); throw; }
                _scoreLease?.Dispose();
                _scoreLease = reservation;
            }

            int first = _layout.OldCount;
            GroupCounts totals = default;
            for (int i = first; i < _count; i++)
            {
                Checkpoint(i);
                totals.Add(_items[i].Group);
            }
            GroupCounts seen = default;
            for (int i = first; i < _count;)
            {
                int end = i;
                GroupCounts chain = default;
                while (end < _count && _items[end].Chain == _items[i].Chain)
                {
                    Checkpoint(end);
                    chain.Add(_items[end++].Group);
                }
                GroupCounts preceding = seen;
                for (int j = i; j < end; j++)
                {
                    Checkpoint(j);
                    Item item = _items[j];
                    int degree = totals.Before(item.Group) - chain.Before(item.Group)
                        + preceding.Same(item.Group) + (j - i);
                    _scores[j - first] = new(item, degree);
                    seen.Add(item.Group);
                }
                i = end;
            }
            Array.Sort(_scores, 0, _incoming, ByDegree);
            var boundaries = new ComponentCursor();
            for (int i = 0; i < _incoming; i++)
            {
                Checkpoint(i);
                _scores[i] = boundaries.Next(_scores[i]);
            }
            Array.Sort(_scores, 0, _incoming, ByComponent);

            bool safe = Plan();
            int last = 0;
            for (int i = 0; i < _incoming; i++)
            {
                Checkpoint(i);
                var message = _scores[i].Message;
                int pos = Slot(message);
                if (last > pos && !_layout.CanDelay(message, last, _tick)) safe = false;
                _items[first + i] = message;
                last = Math.Max(pos, last);
            }
            if (!safe)
            {
                _slots.AsSpan().Fill(first);
                fallback(_tick);
            }

            last = 0;
            for (int i = first; i < _count; i++)
            {
                Checkpoint(i);
                last = Math.Max(last, Slot(_items[i]));
                CountSlot(last);
            }
        }

        private void ResolveInversions(BoundedEditRecordStore<Item> ordered)
        {
            var rows = Arrivals();
            GroupCounts totals = default;
            foreach (var row in rows) totals.Add(row.Group);
            using var byDegree = BoundedEditSort.Sort(Degrees(rows, totals), ByDegree, scope.Resources, scope.Token);
            using var byComponent = BoundedEditSort.Sort(Components(byDegree.ReadValues(scope.Token)),
                ByComponent, scope.Resources, scope.Token);
            int last = 0;
            bool safe = Plan();
            foreach (var s in byComponent.ReadValues(scope.Token))
            {
                int position = Slot(s.Message);
                if (last > position && !_layout.CanDelay(s.Message, last, _tick)) safe = false;
                last = Math.Max(position, last);
            }
            if (!safe)
            {
                _slots.AsSpan().Fill(_layout.OldCount);
                fallback(_tick);
            }

            last = 0;
            foreach (var s in byComponent.ReadValues(scope.Token))
            {
                last = Math.Max(last, Slot(s.Message));
                CountSlot(last);
            }
            BeginAllocation();
            int index = 0;
            foreach (var old in Old()) Measure(old, index++);
            ResetOutput();
            index = 0;
            using var existing = Old().GetEnumerator();
            foreach (var s in byComponent.ReadValues(scope.Token))
            {
                int position = Slot(s.Message);
                while (index < position && existing.MoveNext())
                {
                    Keep(existing.Current);
                    index++;
                }
                Insert(s.Message);
            }
            while (existing.MoveNext()) Keep(existing.Current);

            IEnumerable<Item> Arrivals() => SourceRows().Skip(_layout.OldCount);
            IEnumerable<Item> Old() => SourceRows().Take(_layout.OldCount);
            IEnumerable<Item> SourceRows() => ordered.ReadValues(scope.Token);
        }
    }
}
