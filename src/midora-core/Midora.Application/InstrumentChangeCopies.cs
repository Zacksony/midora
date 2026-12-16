using Midora.Domain;

namespace Midora.Application;

// Ordinals belong only to the frozen clipboard source, never to Project
// persistence. Allocation during a full-owner copy is consecutive for events.
internal readonly record struct InstrumentChangeClipboardRecord(int BankOrdinal, int LsbOrdinal, int ProgramOrdinal);

internal static class InstrumentChangeCopies
{
    internal static void ValidateMembership(InstrumentChangeSet groups, InstrumentChange group, bool direct)
    {
        group.ValidateShape(direct);
        foreach (var id in group.MemberIds)
            if (!groups.TryGetByMember(id, out var found) || found != group)
                throw new InvalidOperationException("Inconsistent Instrument Change membership.");
    }

    internal static IEnumerable<InstrumentChangeClipboardRecord> Capture(InstrumentChangeSet groups,
        DirectMidiChannelEventObjectSource source)
    {
        foreach (var group in groups.Values)
        {
            BulkEditPreparationContext.Current?.Token.ThrowIfCancellationRequested();
            ValidateMembership(groups, group, direct: true);
            int bank = Ordinal(source, group.BankEventId);
            int lsb = Ordinal(source, group.BankLsbEventId!.Value);
            int program = Ordinal(source, group.ProgramEventId);
            var msbEvent = source.GetByOrdinal(bank);
            var lsbEvent = source.GetByOrdinal(lsb);
            var pc = source.GetByOrdinal(program);
            if (msbEvent.Id != group.BankEventId || lsbEvent.Id != group.BankLsbEventId || pc.Id != group.ProgramEventId
                || msbEvent.Kind != DirectMidiChannelEventKind.ControlChange || msbEvent.Data1 != 0
                || lsbEvent.Kind != DirectMidiChannelEventKind.ControlChange || lsbEvent.Data1 != 32
                || pc.Kind != DirectMidiChannelEventKind.ProgramChange
                || msbEvent.Tick != pc.Tick || lsbEvent.Tick != pc.Tick)
                throw new InvalidOperationException("Invalid MIDI Segment Instrument Change members.");
            yield return new(bank, lsb, program);
        }
    }

    internal static IEnumerable<InstrumentChangeClipboardRecord> Capture(InstrumentChangeSet groups,
        TemplateEventQuerySnapshot source)
    {
        if (groups.Count == 0) yield break;
        InstrumentChangeSelectionQuery.PrepareSource(source, BulkEditPreparationContext.Current?.Token ?? default);
        foreach (var group in groups.Values)
        {
            BulkEditPreparationContext.Current?.Token.ThrowIfCancellationRequested();
            ValidateMembership(groups, group, direct: false);
            if (!InstrumentChangeResolver.TryRead(source, group, out var value))
                throw new InvalidOperationException("Invalid SubVoice Instrument Change members.");
            yield return new(Ordinal(source, group.BankEventId), -1, checked((int)value.Order));
        }
    }

    private static int Ordinal<T>(ITimelineObjectSource<T> source, MidoraId id) =>
        source.TryFindOrdinalById(id, out int ordinal) && (uint)ordinal < (uint)source.Count ? ordinal
            : throw new InvalidOperationException("Instrument Change member is missing from its frozen source.");

    internal static InstrumentChangeSet Restore(MidoraProject project,
        IEnumerable<InstrumentChangeClipboardRecord> records, long firstEventId, bool direct,
        Func<InstrumentChange, bool> valid)
    {
        return new InstrumentChangeSet(BoundedInstrumentChangeStorage.Create(Read()));
        IEnumerable<InstrumentChange> Read()
        {
            // The event ID run is closed before assigning any new wrapper IDs.
            long count = checked(project.NextStableId - firstEventId);
            foreach (var record in records)
            {
                BulkEditPreparationContext.Current?.Token.ThrowIfCancellationRequested();
                if (record.BankOrdinal < 0 || record.BankOrdinal >= count
                    || record.ProgramOrdinal < 0 || record.ProgramOrdinal >= count
                    || (direct ? record.LsbOrdinal < 0 || record.LsbOrdinal >= count : record.LsbOrdinal != -1))
                    throw new InvalidDataException("An Instrument Change references events outside its owner.");
                var group = new InstrumentChange(project.AllocateStableId(),
                    new(checked(firstEventId + record.BankOrdinal)),
                    direct ? new MidoraId(checked(firstEventId + record.LsbOrdinal)) : null,
                    new(checked(firstEventId + record.ProgramOrdinal)));
                group.ValidateShape(direct);
                if (!valid(group)) throw new InvalidDataException("Instrument Change member targets or times do not match.");
                yield return group;
            }
        }
    }
}
