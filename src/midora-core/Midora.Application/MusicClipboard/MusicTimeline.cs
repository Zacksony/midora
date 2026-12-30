using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.MusicClipboard;

// Assigned wire constants, independent of the domain enum ordinals. Multiple is a
// manifest summary, never a row type and never permission to change a point's lane.
internal enum MusicShape : ushort
{
    Logical = 0x101, Direct = 0x102,
    Controller = 0x201, PolyPressure = 0x202, Pressure = 0x203, Program = 0x204, Bend = 0x205,
    TemplateNote = 0x301, TemplateController = 0x302, TemplateProgram = 0x303, TemplateBend = 0x304,
    Bank = 0x305, Rpn = 0x306, Nrpn = 0x307, BendRange = 0x308,
    Multiple = 0x401
}

internal readonly record struct MusicLane(MusicShape Shape, int Number = 0)
{
    // Invalid keys must not turn into a null (= unconstrained) lane.
    internal static MusicLane From(DirectMidiLaneKey key) => new(key.Kind switch
    {
        DirectMidiChannelEventKind.ControlChange => MusicShape.Controller,
        DirectMidiChannelEventKind.PolyphonicKeyPressure => MusicShape.PolyPressure,
        DirectMidiChannelEventKind.ChannelPressure => MusicShape.Pressure,
        DirectMidiChannelEventKind.ProgramChange => MusicShape.Program,
        DirectMidiChannelEventKind.PitchBend => MusicShape.Bend,
        _ => default
    }, key.Number);

    internal static MusicLane From(MidiValueTarget key) => key.Kind switch
    {
        MidiValueKind.ControlChange => new(MusicShape.TemplateController, key.Number),
        MidiValueKind.RegisteredParameter => new(MusicShape.Rpn, key.Number),
        MidiValueKind.NonRegisteredParameter => new(MusicShape.Nrpn, key.Number),
        MidiValueKind.BankMsb when key.Number == 0 => new(MusicShape.Bank, 1),
        MidiValueKind.BankLsb when key.Number == 0 => new(MusicShape.Bank, 2),
        MidiValueKind.Program => new(MusicShape.TemplateProgram, key.Number),
        MidiValueKind.PitchBend => new(MusicShape.TemplateBend, key.Number),
        MidiValueKind.PitchBendRangeSemitones or MidiValueKind.PitchBendRangeCents => new(MusicShape.BendRange, key.Number),
        _ => default
    };

    internal bool Matches(MusicLane requested) => this == requested ||
        (Shape == MusicShape.Bank && requested.Shape == MusicShape.Bank && (Number & requested.Number) == requested.Number);

    internal bool ValidFor(Kind kind) => Shape switch
    {
        MusicShape.Logical => kind == Kind.LogicalNotes && Number == 0,
        MusicShape.Direct => kind == Kind.DirectMidiNotes && Number == 0,
        MusicShape.Controller or MusicShape.PolyPressure => kind == Kind.DirectMidiEvents && Number is >= 0 and <= 127,
        MusicShape.Pressure or MusicShape.Program or MusicShape.Bend => kind == Kind.DirectMidiEvents && Number == 0,
        MusicShape.TemplateController => kind == Kind.SubVoiceTimelineEvents && Number is >= 0 and <= 119 and not (91 or 93),
        MusicShape.Rpn or MusicShape.Nrpn => kind == Kind.SubVoiceTimelineEvents
            && MidiParameterRules.IsAssignable(Shape == MusicShape.Rpn, Number),
        MusicShape.Bank => kind == Kind.SubVoiceTimelineEvents && Number is >= 1 and <= 3, // MSB, LSB, both
        MusicShape.TemplateNote or MusicShape.TemplateProgram or MusicShape.TemplateBend or MusicShape.BendRange =>
            kind == Kind.SubVoiceTimelineEvents && Number == 0,
        MusicShape.Multiple => kind is Kind.DirectMidiEvents or Kind.SubVoiceTimelineEvents && Number == 0,
        _ => false
    };

    internal MusicLane Include(MusicLane other)
    {
        if (Shape == 0 || other == this) return other;
        // Advertise only components present in every Bank row. The wire rows
        // still contain both source bytes and their individual presence bits.
        if (Shape == MusicShape.Bank && other.Shape == Shape && (Number & other.Number) != 0)
            return new(MusicShape.Bank, Number & other.Number);
        if (Shape == MusicShape.TemplateNote || other.Shape == MusicShape.TemplateNote)
            throw new InvalidDataException("Copy template notes and event points separately.");
        return new(MusicShape.Multiple);
    }
}

internal enum MusicComponent { None, Msb, Lsb, Semitones, Cents }

internal static class MusicComponents
{
    internal static MusicComponent From(MidiValueTarget target) => target.Kind switch
    {
        MidiValueKind.BankMsb => MusicComponent.Msb,
        MidiValueKind.BankLsb => MusicComponent.Lsb,
        MidiValueKind.PitchBendRangeSemitones => MusicComponent.Semitones,
        MidiValueKind.PitchBendRangeCents => MusicComponent.Cents,
        _ => MusicComponent.None
    };

    internal static bool AppliesTo(this MusicComponent field, MusicLane lane) => field switch
    {
        MusicComponent.Msb => lane is { Shape: MusicShape.Bank, Number: 1 or 3 },
        MusicComponent.Lsb => lane is { Shape: MusicShape.Bank, Number: 2 or 3 },
        MusicComponent.Semitones or MusicComponent.Cents => lane.Shape == MusicShape.BendRange,
        _ => false
    };
}

internal readonly record struct MusicDescriptor(Kind Family, MusicLane Lane, Guid Session, long Revision,
    int Tpqn, long Anchor, long Span, int Count, long Instrument = 0, long TemplateLength = 0)
{
    internal MusicComponent Component { get; init; }
    internal MusicLayout Layout => new(Session, Tpqn, Anchor, Anchor, checked(Anchor + Span), 0, Timeline: this);

    internal void Validate()
    {
        MusicLimits.Records(Count, Count);
        if (Count == 0 || Session == Guid.Empty || Revision < 0 || !Lane.ValidFor(Family)
            || Component != MusicComponent.None && !Component.AppliesTo(Lane)
            || Tpqn is < MidoraProject.MinimumTicksPerQuarterNote or > MidoraProject.MaximumTicksPerQuarterNote
            || Anchor < 0 || Span <= 0 || Span > long.MaxValue - Anchor
            || (Family == Kind.SubVoiceTimelineEvents
                ? Instrument <= 0 || TemplateLength < Anchor + Span
                : Instrument != 0 || TemplateLength != 0))
            throw new InvalidDataException("Invalid music timeline descriptor.");
    }
}

// Absolute tick while freezing; relative tick on the wire and in detached staging.
// The two direct order fields are music data, not tie breakers for edit collisions.
internal readonly record struct MusicRow(long Tick, long Gate, long Order, long EndOrder,
    MusicShape Shape, int Number, int Value, int Secondary = 0, int Flags = 0)
{
    internal MusicLane Lane => Shape switch
    {
        MusicShape.Logical or MusicShape.Direct or MusicShape.TemplateNote => new(Shape),
        MusicShape.Bank => new(Shape, Flags & 3),
        _ => new(Shape, Number)
    };

    internal long Duration => Gate == 0 ? 1 : Gate;

    internal void Validate(Kind family)
    {
        bool template = family == Kind.SubVoiceTimelineEvents;
        bool note = Shape is MusicShape.Direct or MusicShape.Logical or MusicShape.TemplateNote;
        if (Tick < 0 || Duration > long.MaxValue - Tick || (note ? Gate <= 0 || Number is < 0 or > 127 : Gate != 0)
            || Order < 0 || EndOrder < 0 || (template ? Flags is < 0 or > 7 : Flags != 0)
            || (family is Kind.LogicalNotes or Kind.SubVoiceTimelineEvents && Order != 0)
            || (Shape != MusicShape.Direct && EndOrder != 0) || !Lane.ValidFor(family) || !ValuesValid())
            throw new InvalidDataException("Invalid music timeline value or target.");
    }

    private bool ValuesValid() => Shape switch
    {
        MusicShape.Direct => Value is > 0 and <= 127 && Seven(Secondary),
        MusicShape.Logical or MusicShape.TemplateNote => Value is > 0 and <= 127 && Secondary == 0,
        MusicShape.Controller or MusicShape.PolyPressure or MusicShape.Pressure or MusicShape.Program
            or MusicShape.TemplateController or MusicShape.TemplateProgram => Seven(Value) && Secondary == 0,
        MusicShape.Bend => Seven(Value) && Seven(Secondary),
        MusicShape.TemplateBend => Value is >= -8192 and <= 8191 && Secondary == 0,
        MusicShape.Bank => Number == 0 && Seven(Value) && Seven(Secondary),
        MusicShape.Rpn when Number == 0 => MidiParameterRules.IsValidBendRange(Value) && Secondary == 0,
        MusicShape.Rpn or MusicShape.Nrpn => Value is >= 0 and <= MidiParameterRules.MaximumData && Secondary == 0,
        MusicShape.BendRange => Seven(Value) && Secondary is >= 0 and <= 99,
        _ => false
    };

    private static bool Seven(int value) => value is >= 0 and <= 127;
}
