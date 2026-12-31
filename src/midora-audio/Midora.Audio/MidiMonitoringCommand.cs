using Midora.Midi;

namespace Midora.Audio;

public enum MidiMonitoringCommandKind : byte
{
    SetSourceEnabled,
    SendMessage
}

public readonly record struct MidiMonitoringCommand(
    MidiMonitoringCommandKind Kind,
    int SourceIndex,
    byte ZeroBasedPortNumber,
    MidiMessage Message,
    bool SourceEnabled)
{
    // A no-op may neither replace the audible future nor preempt the
    // recovery that still owns it. Unknown sources require normal handling.
    internal bool RequiresReplacement(ReadOnlySpan<bool> noteFreeSources) =>
        Kind != MidiMonitoringCommandKind.SetSourceEnabled
        || (uint)SourceIndex >= (uint)noteFreeSources.Length || !noteFreeSources[SourceIndex];

    public static MidiMonitoringCommand EnableSource(int sourceIndex) =>
        new(MidiMonitoringCommandKind.SetSourceEnabled, sourceIndex, 0, default, true);

    public static MidiMonitoringCommand DisableSource(int sourceIndex) =>
        new(MidiMonitoringCommandKind.SetSourceEnabled, sourceIndex, 0, default, false);

    public static MidiMonitoringCommand Send(byte zeroBasedPortNumber, MidiMessage message) =>
        new(MidiMonitoringCommandKind.SendMessage, -1, zeroBasedPortNumber, message, false);
}
