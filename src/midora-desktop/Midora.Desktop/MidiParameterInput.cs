using Midora.Domain;

namespace Midora.Desktop;

internal static class MidiParameterInput
{
    internal const string BendOrderHint =
        "RPN 0 sets the full bend range first. Semitones and cents then adjust their own parts, regardless of list order.";

    internal static bool IsBendTarget(MidiValueKind? kind, string number) =>
        kind is MidiValueKind.PitchBendRangeSemitones or MidiValueKind.PitchBendRangeCents
        || kind == MidiValueKind.RegisteredParameter && int.TryParse(number,
            System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value)
            && value == 0;

    internal static string NumberHint(MidiValueKind kind) =>
        kind == MidiValueKind.RegisteredParameter
            ? "RPN number must be 0–16382. 16383 is reserved for deselection."
            : "NRPN number must be 0–16383.";

    internal static bool IsValid(MidiValueKind kind, int number) =>
        MidiParameterRules.IsAssignable(kind == MidiValueKind.RegisteredParameter, number);
}
