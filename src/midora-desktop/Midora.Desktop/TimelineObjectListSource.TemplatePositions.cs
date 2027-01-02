using Midora.Application;
using Midora.Domain;

namespace Midora.Desktop;

public sealed partial class TimelineObjectListSource
{
    private static TimelineObjectListRow WithBank(TimelineObjectListRow program, InstrumentChange group,
        MidoraId id, long tick, int msb, int lsb)
    {
        if (group.BankLsbEventId.HasValue || group.BankEventId != id || program.Tick != tick ||
            group.ProgramEventId != program.Id || program.TemplateKind != TemplateEventKind.Program) throw Incomplete();
        return program with { InstrumentChange = new(group.Id, tick, msb, lsb, (int)program.Value, program.Order,
            id, null, program.Id) };
    }

    private void DecorateTemplatePage(TimelineObjectListRow[] page, InstrumentChangeSet groups,
        long? prefixEnd, CancellationToken token)
    {
        Dictionary<MidoraId, (int At, InstrumentChange Group)> wanted = [];
        foreach (var (index, row) in page.Index())
            if (row.TemplateKind == TemplateEventKind.Program && groups.TryGetByMember(row.Id, out var group))
                wanted.Add(group.BankEventId, (index, group));
        if (wanted.Count == 0) return;
        var events = _components[0];
        var raw = prefixEnd is { } end ? events.Candidates!(end, token) : events.All(token);
        foreach (var bank in raw)
        {
            token.ThrowIfCancellationRequested();
            if (!wanted.Remove(bank.Id, out var target)) continue;
            if (bank.TemplateKind != TemplateEventKind.Bank || !bank.HasBankMsb || !bank.HasBankLsb)
                throw Incomplete();
            page[target.At] = WithBank(page[target.At], target.Group, bank.Id, bank.Tick, (int)bank.Value, bank.SecondaryValue);
            if (wanted.Count == 0) return;
        }
        throw Incomplete();
    }

    private readonly record struct TemplateMember(MidoraId Group, long Ordinal, long Tick, MidoraId Id,
        int Value, int Secondary, bool Program) : IComparable<TemplateMember>
    {
        public int CompareTo(TemplateMember other)
        {
            int result = Group.CompareTo(other.Group);
            return result != 0 ? result : Program.CompareTo(other.Program);
        }
    }

    private TimelineReadOnlySortedStore<TimelineObjectListRow> BuildTemplateDirectory(
        InstrumentChangeSet groups, CancellationToken token)
    {
        BoundedEditResources resources = new();
        using var ordered = ReadBanks();
        return TimelineReadOnlySortedStore<TimelineObjectListRow>.Create(VisibleRows(), RowComparer.Instance, resources, token);

        IEnumerable<TemplateMember> ReadMembers()
        {
            foreach (var row in EnumerateAll(token))
            {
                if (row.TemplateKind is not (TemplateEventKind.Bank or TemplateEventKind.Program) ||
                    !groups.TryGetByMember(row.Id, out var group)) continue;
                if (row.TemplateKind == TemplateEventKind.Bank && !(row.HasBankMsb && row.HasBankLsb)) throw Incomplete();
                yield return new(group.Id, row.Order, row.Tick, row.Id, (int)row.Value, row.SecondaryValue,
                    row.TemplateKind == TemplateEventKind.Program);
            }
        }

        BoundedEditRecordStore<TemplateMember> ReadBanks()
        {
            using var members = BoundedEditSort.Sort(ReadMembers(), Comparer<TemplateMember>.Default, resources, token);
            if (members.Count != 2L * groups.Count) throw Incomplete();
            return BoundedEditSort.Sort(ByProgram(), Comparer<TemplateMember>.Create(static (a, b) =>
                a.Ordinal.CompareTo(b.Ordinal)), resources, token);

            IEnumerable<TemplateMember> ByProgram()
            {
                using var cursor = members.ReadValues(token).GetEnumerator();
                while (cursor.MoveNext())
                {
                    var bank = cursor.Current;
                    if (bank.Program || !cursor.MoveNext() || !cursor.Current.Program ||
                        bank.Group != cursor.Current.Group) throw Incomplete();
                    yield return bank with { Ordinal = cursor.Current.Ordinal };
                }
            }
        }

        IEnumerable<TimelineObjectListRow> VisibleRows()
        {
            using var cursor = ordered.ReadValues(token).GetEnumerator();
            bool more = cursor.MoveNext();
            foreach (var row in EnumerateAll(token))
            {
                if (more && row.Order == cursor.Current.Ordinal)
                {
                    var bank = cursor.Current;
                    if (!groups.TryGet(bank.Group, out var group)) throw Incomplete();
                    yield return WithBank(row, group, bank.Id, bank.Tick, bank.Value, bank.Secondary);
                    more = cursor.MoveNext();
                }
                else if (row.TemplateKind != TemplateEventKind.Bank || !groups.TryGetByMember(row.Id, out _)) yield return row;
            }
            if (more) throw Incomplete();
        }
    }
}
