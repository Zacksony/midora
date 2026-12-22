using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Numerics;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Direct = Midora.Domain.DirectMidiChannelEventKind;
using Voice = Midora.Domain.TemplateEventKind;

namespace Midora.Desktop;

internal enum ObjectListType
{
    Note, Controller, PolyPressure, ChannelPressure, Bend, Program, Parameter, Inst, Bank,
    RegisteredParameter, NonRegisteredParameter, BendRange, NoteOn, NoteOff, Meta, SysEx, SysExContinuation
}

// Ranges refer to local start positions, not playback intervals. Keep Int64
// ticks as integers, including above 2^53. Terms within a field are ORed.
internal sealed class ListIntervals<T> where T : struct, INumber<T>, IMinMaxValue<T>
{
    private readonly (T Low, T High)[] _ranges;
    public string Text { get; }
    internal long SessionBytes => 128 + 2L * Text.Length + 16L * _ranges.Length;
    private ListIntervals(string text, (T, T)[] ranges) => (Text, _ranges) = (text, ranges);

    internal static ListIntervals<T>? Parse(string? text, string label, T minimum, T maximum)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length > 4096) throw new FormatException($"{label}: enter at most 4096 characters.");
        var terms = text.Split(',', StringSplitOptions.TrimEntries);
        if (terms.Length > 128) throw new FormatException($"{label}: enter at most 128 ranges.");
        List<(T, T)> ranges = [];
        foreach (string term in terms)
        {
            string[] pair = term.Split("..", StringSplitOptions.TrimEntries);
            if (pair.Length > 2 || pair.All(string.IsNullOrWhiteSpace)) throw Invalid();
            T first = pair[0].Length == 0 ? minimum : Number(pair[0]);
            T last = pair.Length == 1 ? first : pair[1].Length == 0 ? maximum : Number(pair[1]);
            if (first > last) throw new FormatException($"{label}: lower limit exceeds upper limit.");
            ranges.Add((first, last));
        }
        return new(text.Trim(), ranges.ToArray());

        T Number(string input)
        {
            if (!T.TryParse(input, typeof(T) == typeof(double) ? NumberStyles.Float : NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var value) || !T.IsFinite(value) || value < minimum || value > maximum)
                throw Invalid();
            return value;
        }

        FormatException Invalid() => new($"{label}: enter a value or range within {minimum}…{maximum}, e.g. 2, 5..10.");
    }

    internal bool Has(T value)
    {
        foreach (var (lo, hi) in _ranges)
            if (value >= lo && value <= hi) return true;
        return false;
    }
}

internal sealed record ObjectListFilter
{
    internal ImmutableHashSet<ObjectListType> Types { get; init; } = [];
    internal ImmutableHashSet<MidoraId> Parameters { get; init; } = [];
    internal ImmutableHashSet<(MidoraId Parameter, int Value)> EnumValues { get; init; } = [];
    internal ListIntervals<long>? Tick { get; init; }
    internal ListIntervals<long>? Gate { get; init; }
    internal ListIntervals<int>? Key { get; init; }
    internal ListIntervals<int>? Velocity { get; init; }
    internal ListIntervals<int>? NoteOff { get; init; }
    internal ListIntervals<int>? Controller { get; init; }
    internal ListIntervals<int>? ParameterNumber { get; init; }
    internal ListIntervals<double>? Value { get; init; }
    internal ListIntervals<int>? Program { get; init; }
    internal ListIntervals<int>? BankMsb { get; init; }
    internal ListIntervals<int>? BankLsb { get; init; }
    internal ListIntervals<int>? Semitones { get; init; }
    internal ListIntervals<int>? Cents { get; init; }

    internal long SessionBytes => 1024 + 128L * (Types.Count + Parameters.Count + EnumValues.Count)
        + (Tick?.SessionBytes ?? 0) + (Gate?.SessionBytes ?? 0) + (Key?.SessionBytes ?? 0)
        + (Velocity?.SessionBytes ?? 0) + (NoteOff?.SessionBytes ?? 0) + (Controller?.SessionBytes ?? 0)
        + (ParameterNumber?.SessionBytes ?? 0) + (Value?.SessionBytes ?? 0) + (Program?.SessionBytes ?? 0)
        + (BankMsb?.SessionBytes ?? 0) + (BankLsb?.SessionBytes ?? 0)
        + (Semitones?.SessionBytes ?? 0) + (Cents?.SessionBytes ?? 0);

    internal bool IsEmpty => Types.IsEmpty && Parameters.IsEmpty && EnumValues.IsEmpty &&
        Tick == null && Gate == null && Key == null && Velocity == null && NoteOff == null &&
        Controller == null && ParameterNumber == null && Value == null && Program == null &&
        BankMsb == null && BankLsb == null && Semitones == null && Cents == null;

    internal static ObjectListType TypeOf(in TimelineObjectListRow row)
    {
        if (row.IsNote) return ObjectListType.Note;
        if (row.IsInstrumentChange) return ObjectListType.Inst;
        if (row.IsOpaque) return row.OpaqueKind switch
        {
            OpaqueMidiEventKind.Meta => ObjectListType.Meta,
            OpaqueMidiEventKind.SystemExclusive => ObjectListType.SysEx,
            _ => ObjectListType.SysExContinuation
        };
        if (row.Kind == TimelineItemKind.LogicalParameterPoint) return ObjectListType.Parameter;
        if (row.Kind == TimelineItemKind.TemplateEvent) return row.TemplateKind switch
        {
            Voice.ControlChange => ObjectListType.Controller,
            Voice.PitchBend => ObjectListType.Bend,
            Voice.Bank => ObjectListType.Bank,
            Voice.Program => ObjectListType.Program,
            Voice.RegisteredParameter => ObjectListType.RegisteredParameter,
            Voice.NonRegisteredParameter => ObjectListType.NonRegisteredParameter,
            Voice.PitchBendRange => ObjectListType.BendRange,
            _ => throw new InvalidDataException("Unknown template event.")
        };
        return row.DirectKind switch
        {
            Direct.ControlChange => ObjectListType.Controller,
            Direct.PitchBend => ObjectListType.Bend,
            Direct.ChannelPressure => ObjectListType.ChannelPressure,
            Direct.PolyphonicKeyPressure => ObjectListType.PolyPressure,
            Direct.ProgramChange => ObjectListType.Program,
            Direct.NoteOn => ObjectListType.NoteOn,
            Direct.NoteOff => ObjectListType.NoteOff,
            _ => throw new InvalidDataException("Unknown MIDI event.")
        };
    }

    internal bool Matches(in TimelineObjectListRow row)
    {
        if (Tick != null && !Tick.Has(row.Tick)) return false;
        ObjectListType type = TypeOf(row);
        if (!Types.IsEmpty && !Types.Contains(type)) return false;
        if (Key != null && !(row.IsNote ? Key.Has(row.Key) :
            type is ObjectListType.PolyPressure or ObjectListType.NoteOn or ObjectListType.NoteOff && Key.Has(row.Number)))
            return false;
        if (Gate != null && (!row.IsNote || !Gate.Has(row.LengthTicks))) return false;
        if (Velocity != null && !(row.IsNote ? Velocity.Has(row.Velocity) :
            type == ObjectListType.NoteOn && Velocity.Has((int)row.Value))) return false;
        if (NoteOff != null && !(row.Kind == TimelineItemKind.DirectMidiNote ? NoteOff.Has(row.NoteOffVelocity) :
            type == ObjectListType.NoteOff && NoteOff.Has((int)row.Value))) return false;
        if (Controller != null && (type != ObjectListType.Controller || !Controller.Has(row.Number))) return false;
        if (ParameterNumber != null && (type is not (ObjectListType.RegisteredParameter or ObjectListType.NonRegisteredParameter)
            || !ParameterNumber.Has(row.Number))) return false;
        if (!Parameters.IsEmpty && (type != ObjectListType.Parameter || !Parameters.Contains(row.ParameterId))) return false;
        if (Value != null || !EnumValues.IsEmpty)
        {
            bool numbers = Value != null && !row.IsEnum && !row.IsNote && !row.IsOpaque &&
                type is not (ObjectListType.Bank or ObjectListType.Inst or ObjectListType.BendRange) &&
                Value.Has(row.DisplayValue);
            if (!numbers && (!row.IsEnum || !EnumValues.Contains((row.ParameterId, (int)row.Value)))) return false;
        }
        if (Program != null && !(row.IsInstrumentChange ? Program.Has(row.InstrumentChange.Program) :
            type == ObjectListType.Program && Program.Has((int)row.Value))) return false;
        if (BankMsb != null && !(row.IsInstrumentChange ? BankMsb.Has(row.InstrumentChange.BankMsb) :
            type == ObjectListType.Bank && row.HasBankMsb ? BankMsb.Has((int)row.Value) :
            type == ObjectListType.Controller && row.Number == 0 && BankMsb.Has((int)row.Value))) return false;
        if (BankLsb != null && !(row.IsInstrumentChange ? BankLsb.Has(row.InstrumentChange.BankLsb) :
            type == ObjectListType.Bank && row.HasBankLsb ? BankLsb.Has(row.SecondaryValue) :
            type == ObjectListType.Controller && row.Number == 32 && BankLsb.Has((int)row.Value))) return false;
        if (Semitones != null && (type != ObjectListType.BendRange || !Semitones.Has((int)row.Value))) return false;
        if (Cents != null && (type != ObjectListType.BendRange || !Cents.Has(row.SecondaryValue))) return false;
        return true;
    }
}
