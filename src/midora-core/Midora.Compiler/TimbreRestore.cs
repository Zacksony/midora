namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private const long BankMsbTargetKey = ControlTargetKeyBase;
    private const long BankLsbTargetKey = ControlTargetKeyBase + 32;

    private static bool IsTimbreTarget(long key) =>
        key is BankMsbTargetKey or BankLsbTargetKey or ProgramTargetKey;

    // A Bank field can have two live versions at a cut: the one used
    // by the last PC, and the one the next PC would use. Never synthesize
    // a PC for a lane that has not established one.
    private static IEnumerable<CanonicalMidiEvent> RestoreTimbre(
        CanonicalMidiEvent? program,
        CanonicalMidiEvent? adoptedMsb, CanonicalMidiEvent? adoptedLsb,
        CanonicalMidiEvent? latestMsb, CanonicalMidiEvent? latestLsb)
    {
        if (program is not { } pc)
        {
            if (latestMsb is { } high) yield return high;
            if (latestLsb is { } low) yield return low;
            yield break;
        }
        if (adoptedMsb is { } msb) yield return msb;
        if (adoptedLsb is { } lsb) yield return lsb;
        yield return pc;
        if (latestMsb is { } nextHigh && nextHigh.Message.Byte2 != adoptedMsb?.Message.Byte2)
            yield return nextHigh with { IsPendingBankRestore = true };
        if (latestLsb is { } nextLow && nextLow.Message.Byte2 != adoptedLsb?.Message.Byte2)
            yield return nextLow with { IsPendingBankRestore = true };
    }
}
