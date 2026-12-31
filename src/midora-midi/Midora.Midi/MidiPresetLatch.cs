namespace Midora.Midi;

/// <summary>
/// Per-channel Bank MSB / Program pair used for sample preloading. Feed real
/// channel messages in wire order. Bank LSB remains part of MIDI routing;
/// it is not a dimension of a SoundFont source preset key.
/// </summary>
public struct MidiPresetLatch
{
    private byte _pendingBank;
    public int PresetKey { get; private set; }

    /// <returns>True only for an onset using the current <see cref="PresetKey"/>.</returns>
    public bool Observe(MidiMessage message)
    {
        switch (message.MessageType)
        {
            case MidiMessageType.ControlChange when message.Byte1 == 0:
                _pendingBank = message.Byte2;
                break;
            case MidiMessageType.ProgramChange:
                // Repeating the same program can still adopt a new bank.
                PresetKey = (_pendingBank << 7) | message.Byte1;
                break;
            case MidiMessageType.NoteOn:
                return message.Byte2 != 0;
        }
        return false;
    }
}
