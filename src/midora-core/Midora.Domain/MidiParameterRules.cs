namespace Midora.Domain;

/// <summary>
/// Assignment rules for advanced MIDI parameters, never for raw CC data,
/// file decoding, or undo. Target identity and data are different domains.
/// </summary>
public static class MidiParameterRules
{
    public const int MaximumData = 16_383;
    public const int MaximumRpn = MaximumData - 1;
    public const int MaximumCents = 99;
    public const int DefaultBendRange = 2 << 7;
    public const string ReservedNumberMessage =
        "RPN 16383 is reserved for deselection. Use an RPN number from 0 to 16382.";
    public const string InvalidBendRangeMessage =
        "RPN 0 (Pitch Bend Range) requires 0–99 cents in the low 7 bits. Use 128 × semitones + cents.";

    public static bool IsAssignable(bool registered, int number) =>
        number >= 0 && number <= (registered ? MaximumRpn : MaximumData);

    public static bool IsBendRange(MidiValueTarget target) =>
        target is { Kind: MidiValueKind.RegisteredParameter, Number: 0 };

    public static bool IsValidBendRange(int data) =>
        data is >= 0 and <= MaximumData && (data & 127) <= MaximumCents;

    // A definition duplicate creates new source objects, unlike a save, an undo
    // snapshot, or a compiler mirror. Reject before allocating the first ID.
    internal static void ValidateCopy(EventInstrument instrument, CancellationToken token)
    {
        CheckInitial(instrument.InitialState);
        foreach (var mapping in instrument.ParameterMappings) CheckTarget(mapping.Target);
        foreach (var voice in instrument.SubVoices) ValidateCopy(voice, token);
    }

    internal static void ValidateCopy(SubVoice voice, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckInitial(voice.InitialState);
        foreach (var mapping in voice.EventMappings)
            if (TemplateEventMidiTargets.TryFromMappingTarget(mapping.Target, out var target)) CheckTarget(target);

        var events = voice.Events.CreateQuerySnapshot();
        if (events.DiscoveryCounts.ContainsKey(TemplateEventMidiTargets.EncodeDiscoveryKey(MidiValueTarget.Rpn(MaximumData))))
            throw new InvalidOperationException(ReservedNumberMessage);
        if (events.DiscoveryCounts.ContainsKey(TemplateEventMidiTargets.EncodeDiscoveryKey(MidiValueTarget.Rpn(0))))
        {
            foreach (var item in events.QuerySignalCandidates(0, long.MaxValue))
            {
                token.ThrowIfCancellationRequested();
                if (item.Kind == TemplateEventKind.RegisteredParameter && item.Number == 0 && !IsValidBendRange(item.Value))
                    throw new InvalidOperationException(InvalidBendRangeMessage);
            }
        }
        foreach (var curve in voice.Curves)
        {
            CheckTarget(curve.Target);
            if (!IsBendRange(curve.Target)) continue;
            foreach (var point in curve.Points.CreateQuerySnapshot().EnumerateAll())
            {
                token.ThrowIfCancellationRequested();
                if (!HasValidBendRangeComponents(point.Value, curve.TargetSettings.Rounding))
                    throw new InvalidOperationException(InvalidBendRangeMessage);
            }
        }
    }

    private static void CheckInitial(MidiInitialState state)
    {
        if (state.RegisteredParameters.ContainsKey(MaximumData)) throw new InvalidOperationException(ReservedNumberMessage);
        if (state.RegisteredParameters.TryGetValue(0, out int value) && !IsValidBendRange(value))
            throw new InvalidOperationException(InvalidBendRangeMessage);
    }

    private static void CheckTarget(MidiValueTarget target)
    {
        if (target == MidiValueTarget.Rpn(MaximumData)) throw new InvalidOperationException(ReservedNumberMessage);
    }

    // Curves store fractional inputs. Reject invalid endpoints using their own
    // integer policy. Intermediate samples are checked during compilation too.
    public static bool HasValidBendRangeComponents(double value, MappingRounding rounding)
    {
        if (!double.IsFinite(value)) return false;
        value = Math.Clamp(value, 0, MaximumData);
        return rounding switch
        {
            MappingRounding.Floor => IsValidBendRange((int)Math.Floor(value)),
            MappingRounding.Ceiling => IsValidBendRange((int)Math.Ceiling(value)),
            MappingRounding.Round => IsValidBendRange((int)Math.Round(value, MidpointRounding.AwayFromZero)),
            _ => false
        };
    }
}
