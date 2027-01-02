using Midora.Application;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

internal readonly record struct MidiMemberPositions(int Msb, int Lsb, int Program)
{
    internal bool HasWarning => Msb != 0 && (Lsb - Msb != 1 || Program - Lsb != 1);
}

public sealed partial class TimelineObjectListSource
{
    internal string GetRowToolTip(TimelineObjectListRow row)
    {
        string text = $"{row.Tick} · {GetRowTypeLabel(row)}\n{GetValueLabel(row)}";
        var positions = row.Positions;
        if (!positions.HasWarning) return text;
        return text + "\nListed at Program Change. Members did not run consecutively in Bank → Program order."
            + $"\nPositions at this tick before filtering: CC0 #{positions.Msb}, CC32 #{positions.Lsb}, PC #{positions.Program}.";
    }

    private static bool IsBank(in TimelineObjectListRow row) => row.Kind == TimelineItemKind.DirectMidiEvent
        && row.DirectKind == DirectMidiChannelEventKind.ControlChange && row.Number is 0 or 32;

    // Only three types of visible raw row can be members. All rows contribute to
    // position, even those hidden by a different group or a later filter.
    private enum Role : byte { Other, Msb, Lsb, Program }

    private readonly record struct Stamp(long Tick, long Order, MidoraId Id, byte Tie, Role Role, byte Data)
        : IComparable<Stamp>
    {
        public int CompareTo(Stamp other)
        {
            return Compare(Tick, Order, Tie, Id, other.Tick, other.Order, other.Tie, other.Id);
        }

        internal static int Compare(long tick, long order, byte tie, MidoraId id,
            long otherTick, long otherOrder, byte otherTie, MidoraId otherId)
        {
            int result = tick.CompareTo(otherTick);
            if (result == 0) result = order.CompareTo(otherOrder);
            if (result == 0) result = tie.CompareTo(otherTie);
            return result != 0 ? result : id.CompareTo(otherId);
        }

        internal static Stamp From(in TimelineObjectListRow row)
        {
            Role role = IsBank(row) ? row.Number == 0 ? Role.Msb : Role.Lsb :
                row.Kind == TimelineItemKind.DirectMidiEvent && row.DirectKind == DirectMidiChannelEventKind.ProgramChange
                    ? Role.Program : Role.Other;
            return new(row.Tick, row.Order, row.Id, RowComparer.MidiTie(row), role,
                role == Role.Other ? (byte)0 : checked((byte)row.Value));
        }
    }

    private readonly record struct Member(MidoraId Group, Stamp Raw, int Position) : IComparable<Member>
    {
        public int CompareTo(Member other)
        {
            int result = Group.CompareTo(other.Group);
            return result != 0 ? result : Raw.Role.CompareTo(other.Raw.Role);
        }
    }

    private static InvalidOperationException Incomplete() => new("The Instrument Change list source is incomplete.");

    private static TimelineObjectListRow Combine(InstrumentChange group, Member msb, Member lsb, Member pc)
    {
        var program = pc.Raw;
        if (msb.Group != group.Id || lsb.Group != group.Id || pc.Group != group.Id
            || msb.Raw.Role != Role.Msb || lsb.Raw.Role != Role.Lsb || program.Role != Role.Program
            || msb.Raw.Id != group.BankEventId || lsb.Raw.Id != group.BankLsbEventId || program.Id != group.ProgramEventId
            || msb.Raw.Tick != program.Tick || lsb.Raw.Tick != program.Tick) throw Incomplete();
        return new(program.Id, TimelineItemKind.DirectMidiEvent, program.Tick,
            Value: program.Data, DirectKind: DirectMidiChannelEventKind.ProgramChange, Number: program.Data, Order: program.Order,
            InstrumentChange: new(group.Id, program.Tick, msb.Raw.Data, lsb.Raw.Data, program.Data, program.Order,
                msb.Raw.Id, lsb.Raw.Id, program.Id)) { Positions = new(msb.Position, lsb.Position, pc.Position) };
    }

    private void DecorateFirstPage(TimelineObjectListRow[] rows, InstrumentChangeSet groups,
        long? prefixEnd, CancellationToken token)
    {
        Dictionary<MidoraId, int> visible = [];
        foreach (var (index, row) in rows.Index())
            if (row.Kind == TimelineItemKind.DirectMidiEvent && row.DirectKind == DirectMidiChannelEventKind.ProgramChange &&
                groups.TryGetByMember(row.Id, out var group))
                visible.Add(group.Id, index);
        if (visible.Count == 0) return;
        foreach (var replacement in ProjectSmallSet(visible.Keys.Select(id =>
                     groups.TryGet(id, out var group) ? group : throw Incomplete()), prefixEnd, token))
            rows[visible[replacement.InstrumentChange.Id]] = replacement;
    }

    // Top K cannot wait for the directory, even when a million rows have one
    // tick. Track at most 3*K stamps. Each raw row increases the rank of all
    // later stamps on that tick: increment the first one, prefix-sum at the end.
    private IEnumerable<TimelineObjectListRow> ProjectSmallSet(IEnumerable<InstrumentChange> selected,
        long? prefixEnd, CancellationToken token, bool includeOrdinary = false)
    {
        token.ThrowIfCancellationRequested();
        var target = selected.Take(FirstPageSize + 1).ToArray();
        if (target.Length > FirstPageSize) throw Incomplete();
        var wanted = target.SelectMany(group => group.MemberIds).ToHashSet();
        List<Stamp> marks = new(wanted.Count);
        foreach (var row in RawRows(channelOnly: true))
            if (wanted.Remove(row.Id)) marks.Add(Stamp.From(row));
        if (marks.Count != target.Length * 3) throw Incomplete();
        marks.Sort();
        foreach (var mark in marks) wanted.Add(mark.Id);
        int[] preceding = new int[marks.Count];
        var ticks = marks.Select(item => item.Tick).ToHashSet();
        foreach (var row in RawRows(channelOnly: false))
        {
            if (includeOrdinary && !wanted.Contains(row.Id)) yield return row;
            if (!ticks.Contains(row.Tick)) continue;
            int match = marks.BinarySearch(Stamp.From(row));
            int next = match >= 0 ? match + 1 : ~match;
            if (next < marks.Count && marks[next].Tick == row.Tick) preceding[next]++;
        }

        int prior = 0;
        Dictionary<MidoraId, (Stamp Raw, int Position)> members = new(marks.Count);
        for (int i = 0; i < marks.Count; i++)
        {
            if (i == 0 || marks[i].Tick != marks[i - 1].Tick) prior = 0;
            prior = checked(prior + preceding[i]);
            members.Add(marks[i].Id, (marks[i], checked(prior + 1)));
        }
        foreach (var group in target)
        {
            token.ThrowIfCancellationRequested();
            Member Read(MidoraId id)
            {
                var member = members[id];
                return new(group.Id, member.Raw, member.Position);
            }
            yield return Combine(group, Read(group.BankEventId), Read(group.BankLsbEventId ?? throw Incomplete()),
                Read(group.ProgramEventId));
        }

        IEnumerable<TimelineObjectListRow> RawRows(bool channelOnly)
        {
            foreach (var component in _components)
            {
                if (channelOnly && component.Groups is null) continue;
                var source = prefixEnd is { } end ? component.Candidates!(end, token) : component.All(token);
                foreach (var row in source) { token.ThrowIfCancellationRequested(); yield return row; }
            }
        }
    }

    private TimelineReadOnlySortedStore<TimelineObjectListRow> BuildMidiDirectory(InstrumentChangeSet groups,
        CancellationToken token)
    {
        BoundedEditResources resources = new();
        if (groups.Count <= FirstPageSize)
            return TimelineReadOnlySortedStore<TimelineObjectListRow>.Create(
                ProjectSmallSet(groups.Values, null, token, includeOrdinary: true), RowComparer.Instance, resources, token);

        // With many wrappers even one tick may be too big for a dictionary.
        // Sort small ordering stamps, then regroup *only* members by identity.
        // No extra full-row copy of every note. All sorts share one budget.
        using var members = ReadMembers();
        return TimelineReadOnlySortedStore<TimelineObjectListRow>.Create(VisibleRows(), RowComparer.Instance, resources, token);

        BoundedEditRecordStore<Member> ReadMembers()
        {
            using var raw = BoundedEditSort.Sort(EnumerateAll(token).Select(row => Stamp.From(row)),
                Comparer<Stamp>.Default, resources, token);
            return BoundedEditSort.Sort(Positioned(), Comparer<Member>.Default, resources, token);

            IEnumerable<Member> Positioned()
            {
                long tick = -1;
                int position = 0;
                foreach (var stamp in raw.ReadValues(token))
                {
                    if (tick != stamp.Tick) { tick = stamp.Tick; position = 0; }
                    position++;
                    if (stamp.Role != Role.Other && groups.TryGetByMember(stamp.Id, out var group))
                        yield return new(group.Id, stamp, position);
                }
            }
        }

        IEnumerable<TimelineObjectListRow> VisibleRows()
        {
            if (members.Count != (long)groups.Count * 3) throw Incomplete();
            using (var cursor = members.ReadValues(token).GetEnumerator())
            {
                while (cursor.MoveNext())
                {
                    var msb = cursor.Current;
                    if (!groups.TryGet(msb.Group, out var group) || !cursor.MoveNext()) throw Incomplete();
                    var lsb = cursor.Current;
                    if (!cursor.MoveNext()) throw Incomplete();
                    yield return Combine(group, msb, lsb, cursor.Current);
                }
            }
            foreach (var row in EnumerateAll(token))
                if ((!IsBank(row) && !(row.Kind == TimelineItemKind.DirectMidiEvent &&
                    row.DirectKind == DirectMidiChannelEventKind.ProgramChange)) ||
                    !groups.TryGetByMember(row.Id, out _)) yield return row;
        }
    }
}
