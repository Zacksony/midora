using Midora.Domain;

namespace Midora.Application;

/// <summary>
/// Defines the single authoritative numeric range used by editable MIDI
/// initial-state values. UI drafts may use this rule to clamp a syntactically
/// valid integer before submitting the formal Project command; the command
/// still validates the final value independently.
/// </summary>
public static class MidiStateValueRules
{
    public static (int Minimum, int Maximum) GetRange(MidiValueTarget target) =>
        target.Kind switch
        {
            MidiValueKind.ControlChange when target.Number is >= 0 and <= 119
                && target.Number is not 91 and not 93 => (0, 127),
            MidiValueKind.BankMsb or MidiValueKind.BankLsb or MidiValueKind.Program
                when target.Number == 0 => (0, 127),
            MidiValueKind.PitchBend when target.Number == 0 => (-8192, 8191),
            MidiValueKind.RegisteredParameter when target.Number == MidiParameterRules.MaximumData =>
                throw new ArgumentOutOfRangeException(nameof(target), MidiParameterRules.ReservedNumberMessage),
            MidiValueKind.RegisteredParameter or MidiValueKind.NonRegisteredParameter
                when MidiParameterRules.IsAssignable(target.Kind == MidiValueKind.RegisteredParameter, target.Number)
                => (0, MidiParameterRules.MaximumData),
            MidiValueKind.PitchBendRangeSemitones when target.Number == 0 => (0, 127),
            MidiValueKind.PitchBendRangeCents when target.Number == 0 => (0, 99),
            _ => throw new ArgumentOutOfRangeException(
                nameof(target),
                "The MIDI State target is unsupported or invalid.")
        };

    public static int Clamp(MidiValueTarget target, int value)
    {
        (int minimum, int maximum) = GetRange(target);
        int result = Math.Clamp(value, minimum, maximum);
        ValidateBendRange(target, result);
        return result;
    }

    public static void Validate(MidiValueTarget target, int? value)
    {
        (int minimum, int maximum) = GetRange(target);
        if (value is not null && (value < minimum || value > maximum))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
        if (value is int data) ValidateBendRange(target, data);
    }

    private static void ValidateBendRange(MidiValueTarget target, int data)
    {
        if (MidiParameterRules.IsBendRange(target) && !MidiParameterRules.IsValidBendRange(data))
            throw new ArgumentOutOfRangeException(nameof(data), MidiParameterRules.InvalidBendRangeMessage);
    }
}
