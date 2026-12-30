using Midora.Domain;

namespace Midora.Application.MusicClipboard;

internal sealed partial class MusicStructureCodec
{
    private MidiInitialStateClipboardSnapshot State(MidiInitialStateClipboardSnapshot? s)
    {
        var result = new MidiInitialStateClipboardSnapshot(
            Optional(s?.BankMsb), Optional(s?.BankLsb), Optional(s?.Program), Optional(s?.PitchBend),
            Optional(s?.PitchBendRangeSemitones), Optional(s?.PitchBendRangeCents),
            Values(s?.Controllers, MidiValueKind.ControlChange),
            Values(s?.RegisteredParameters, MidiValueKind.RegisteredParameter),
            Values(s?.NonRegisteredParameters, MidiValueKind.NonRegisteredParameter));
        MidiStateValueRules.Validate(MidiValueTarget.BankMsb, result.BankMsb);
        MidiStateValueRules.Validate(MidiValueTarget.BankLsb, result.BankLsb);
        MidiStateValueRules.Validate(MidiValueTarget.Program, result.Program);
        MidiStateValueRules.Validate(MidiValueTarget.PitchBend, result.PitchBend);
        MidiStateValueRules.Validate(MidiValueTarget.PitchBendRangeSemitones, result.PitchBendRangeSemitones);
        MidiStateValueRules.Validate(MidiValueTarget.PitchBendRangeCents, result.PitchBendRangeCents);
        return result;
    }

    private KeyValuePair<int, int>[] Values(KeyValuePair<int, int>[]? entries, MidiValueKind kind)
    {
        int previous = -1;
        return ArrayOf(entries, pair =>
        {
            int key = I(pair.Key), value = I(pair.Value);
            Require(key > previous);
            previous = key;
            MidiStateValueRules.Validate(new(kind, key), value);
            return new(key, value);
        }, 128);
    }

    private long _requiredLength;

    private MusicVoice Voice(MusicVoice? source)
    {
        var id = Owned(MusicDependency.Voice);
        var v = source?.Value;
        string? name = NullableName(v?.Name);
        int? note = Optional(v?.RootNoteOverride);
        Require(note is null or >= 0 and <= 127);
        var state = State(v?.InitialState);
        var mappings = ArrayOf(v?.EventMappings, EventMapping);
        Require(mappings.Select(m => m.Target).Distinct().Count() == mappings.Length);
        bool notes = false;
        var events = Series(v?.Events, 32, e =>
        {
            var item = Event(e);
            notes |= item.Kind == TemplateEventKind.Note;
            return item;
        });
        if (notes)
            Require(mappings.Any(m => m.Target == new TemplateEventMappingTarget(TemplateEventKind.Note, 0, TemplateEventMappingParameter.Number))
                && mappings.Any(m => m.Target == new TemplateEventMappingTarget(TemplateEventKind.Note, 0, TemplateEventMappingParameter.Value)));
        var groups = Series(v?.InstrumentChanges, 12, g => new(I(g.BankOrdinal), I(g.LsbOrdinal), I(g.ProgramOrdinal)));
        if (!Writing && groups.Count != 0) ValidateGroups(groups, events, direct: false, static (row, part) =>
        {
            Require(part == MemberPart.Program ? row.Kind == TemplateEventKind.Program
                : row.Kind == TemplateEventKind.Bank && row.HasBankMsb && row.HasBankLsb);
            return row.TickOffset;
        });
        var curves = ArrayOf(v?.Curves, c =>
        {
            var target = Target(c?.Target ?? default);
            var settings = Settings(c?.TargetSettings ?? default);
            return new ValueCurveClipboardSnapshot(target, settings, Points(c?.Points, relative: false,
                MidiParameterRules.IsBendRange(target) ? settings.Rounding : null));
        });
        Require(curves.Select(c => c.Target).Distinct().Count() == curves.Length);
        foreach (var c in curves) ProjectDomainEditCommands.ValidateStructureCurve(c.Target);
        return new(id, new(name, note, state, mappings, events, curves, [], [], []) { InstrumentChanges = groups });
    }

    private SubVoiceEventMappingClipboardSnapshot EventMapping(SubVoiceEventMappingClipboardSnapshot? m)
    {
        var target = new TemplateEventMappingTarget(Code(m?.Target.EventKind ?? default),
            I(m?.Target.EventNumber ?? 0), Code(m?.Target.Parameter ?? default));
        Require(TemplateEventMappingTarget.IsSupported(target));
        if (target.EventKind is TemplateEventKind.ControlChange or TemplateEventKind.RegisteredParameter or TemplateEventKind.NonRegisteredParameter)
            _ = MidiStateValueRules.GetRange(new(target.EventKind switch
            {
                TemplateEventKind.ControlChange => MidiValueKind.ControlChange,
                TemplateEventKind.RegisteredParameter => MidiValueKind.RegisteredParameter,
                _ => MidiValueKind.NonRegisteredParameter
            }, target.EventNumber));
        return new(target, Chain(m?.Steps), Settings(m?.TargetSettings ?? default));
    }

    // Fixed v1 event tag table. No parsing or allocation per event.
    private static readonly TemplateEventKind[] EventKinds =
    [
        TemplateEventKind.Note, TemplateEventKind.ControlChange, TemplateEventKind.Bank,
        TemplateEventKind.Program, TemplateEventKind.PitchBend, TemplateEventKind.RegisteredParameter,
        TemplateEventKind.NonRegisteredParameter, TemplateEventKind.PitchBendRange
    ];

    private TemplateEventClipboardSnapshot Event(TemplateEventClipboardSnapshot v)
    {
        int code = Byte(Writing ? checked((byte)Array.IndexOf(EventKinds, v.Kind)) : (byte)0);
        Require(code < EventKinds.Length);
        var result = new TemplateEventClipboardSnapshot(EventKinds[code], L(v.TickOffset), L(v.LengthTicks),
            I(v.Number), I(v.Value), I(v.SecondaryValue), Flag(v.HasBankMsb), Flag(v.HasBankLsb), Flag(v.FollowPitchDelta));
        ProjectDomainEditCommands.ValidateTemplateEventValue(new(default, result.Kind, result.TickOffset,
            result.LengthTicks, result.Number, result.Value, result.SecondaryValue,
            result.HasBankMsb, result.HasBankLsb, result.FollowPitchDelta));
        _requiredLength = Math.Max(_requiredLength, checked(result.TickOffset
            + (result.Kind == TemplateEventKind.Note ? result.LengthTicks : 1)));
        return result;
    }

    private IReadOnlyList<CurvePointClipboardSnapshot> Points(IReadOnlyList<CurvePointClipboardSnapshot>? values,
        bool relative, MappingRounding? bendRounding = null)
    {
        long previous = -1;
        return Series(values, 17, p =>
        {
            long tick = L(p.Tick);
            Require(tick is >= 0 and < long.MaxValue && (!relative || tick > previous));
            if (!relative) _requiredLength = Math.Max(_requiredLength, tick + 1);
            previous = tick;
            double value = D(p.Value);
            if (bendRounding is { } rounding) Require(MidiParameterRules.HasValidBendRangeComponents(value, rounding));
            Require(!Writing || p.Interpolation is CurveInterpolation.Linear or CurveInterpolation.Step);
            return new(tick, value, Flag(p.Interpolation == CurveInterpolation.Linear)
                ? CurveInterpolation.Linear : CurveInterpolation.Step);
        });
    }

    private enum MemberPart { Bank, Lsb, Program }
    private readonly record struct Member(int Ordinal, int Group, MemberPart Part);
    private readonly record struct MemberTick(int Group, long Tick);

    // External merge by event ordinal and then by wrapper. Even a maliciously
    // sparse list cannot provoke a random disk read per event or a giant map.
    private void ValidateGroups<T>(IReadOnlyList<InstrumentChangeClipboardRecord> groups,
        IReadOnlyList<T> events, bool direct, Func<T, MemberPart, long> validate)
    {
        Require(groups.Count <= events.Count / (direct ? 3 : 2));
        var resources = BulkEditPreparationContext.Current!.Resources;
        using var ordered = BoundedEditSort.Sort(Members(),
            Comparer<Member>.Create(static (a, b) => a.Ordinal.CompareTo(b.Ordinal)), resources, _token);
        using var ticks = BoundedEditSort.Sort(Ticks(),
            Comparer<MemberTick>.Create(static (a, b) => a.Group.CompareTo(b.Group)), resources, _token);
        using var cursor = ticks.GetEnumerator();
        for (int i = 0; i < groups.Count; i++)
        {
            Require(cursor.MoveNext() && cursor.Current.Group == i);
            var first = cursor.Current;
            Require(cursor.MoveNext() && cursor.Current == first);
            if (direct) Require(cursor.MoveNext() && cursor.Current == first);
        }

        IEnumerable<Member> Members()
        {
            int i = 0;
            foreach (var g in groups)
            {
                Require((direct ? (uint)g.LsbOrdinal < events.Count : g.LsbOrdinal == -1) && (uint)g.BankOrdinal < events.Count && (uint)g.ProgramOrdinal < events.Count);
                yield return new(g.BankOrdinal, i, MemberPart.Bank);
                if (direct) yield return new(g.LsbOrdinal, i, MemberPart.Lsb);
                yield return new(g.ProgramOrdinal, i++, MemberPart.Program);
            }
        }

        IEnumerable<MemberTick> Ticks()
        {
            int ordinal = -1;
            using var rows = events.GetEnumerator();
            foreach (var member in ordered)
            {
                Require(member.Ordinal > ordinal);
                while (ordinal < member.Ordinal)
                {
                    if ((++ordinal & 255) == 0) _token.ThrowIfCancellationRequested();
                    Require(rows.MoveNext());
                }
                yield return new(member.Group, validate(rows.Current, member.Part));
            }
        }
    }
}
