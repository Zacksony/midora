using static Sample;
using Midora.Application;
using Midora.Midi;
static class Source
{
    public static string WriteMidi(int seconds, int tracks, int count, int channels = 16, string kind = "active", string tail = "normal")
    {
        string path = Path.Combine(Root, $"case-{seconds}-{tracks}-{channels}-{count}-{kind}-{tail}.mid");
        var list = new List<StandardMidiFileTrack> { new(seconds * 2000L, [StandardMidiFileEvent.Meta(0, StandardMidiFile.SetTempoMetaType, [0x07, 0xa1, 0x20])]) };
        for (int ch = 0; ch < channels; ch++)
        {
            int width = (tracks + channels - 1 - ch) / channels;
            int live = kind == "active" ? width : 1;
            for (int j = 0; j < live; j++)
            {
                List<StandardMidiFileEvent> es = [StandardMidiFileEvent.Text(0, StandardMidiFile.TrackNameMetaType, "M" + (ch + j * channels))];
                for (int i = j; i < count; i += live)
                {
                    long t = i * 2000L * seconds / count;
                    if (tail == "quiet" && t >= seconds * 2000 - 8000) continue;
                    long gate = Math.Clamp(2000L * seconds / count - 1, 1, 92);
                    es.Add(StandardMidiFileEvent.ChannelVoice(t, MidiMessage.NoteOn((byte)ch, (byte)(58 + i % 19), 64)));
                    es.Add(StandardMidiFileEvent.ChannelVoice(t + gate, MidiMessage.NoteOff((byte)ch, (byte)(58 + i % 19), 50)));
                }
                list.Add(new(seconds * 2000L, es));
            }
        }
        File.WriteAllBytes(path, StandardMidiFile.EncodeType1(1000, list));
        return path;
    }
    public static MidoraProject Midi(int seconds, int tracks, int count, int channels = 16, string kind = "active", string tail = "normal")
    {
        string path = WriteMidi(seconds, tracks, count, channels, kind, tail);
        var p = MidiProjectImportService.ImportFile(path, "EP VI").Project;
        foreach (var root in p.MidiChannelRoots) root.ChannelMode = MidiChannelMode.Melodic;
        if (kind != "active") for (int j = channels; j < tracks; j++)
        {
            var root = p.MidiChannelRoots.Single(x => x.FixedZeroBasedChannel == j % channels);
            var tr = new PureMidiTrack(p) { Name = "Extra" + j }; ProjectGraphConstruction.AddPureMidiTrack(p, root, tr);
            if (kind == "segments") tr.Segments.Add(new(p) { LengthTicks = 2000L * seconds });
        }
        if (p.PureMidiTracks.Count != tracks || p.MidiChannelRoots.Count != channels) throw new Exception("invalid topology");
        return p;
    }

    public static IEnumerable<ScheduledMidiMessage> Events(MidiRenderPlan plan)
    {
        foreach (var port in plan.Ports.ToArray())
        {
            Require(port.ZeroBasedPortNumber == 0, "Unexpected port");
            foreach (var message in port.Events.ToArray()) yield return message;
        }
        if (plan.EventPageProvider is { } provider)
            foreach (var row in provider.Query(0, plan.TotalFrameCount))
            {
                Require(row.ZeroBasedPortNumber == 0, "Unexpected paged port");
                yield return row.Scheduled;
            }
    }

    // The channel digest deliberately ignores track layout. The exact digest must not.
    public static (string Musical, string Exact) Check(MidiRenderPlan plan, int seconds, int rate, int tracks, string kind)
    {
        Require(plan.SampleRate == 48000 && plan.TotalFrameCount == seconds * 48000L &&
            plan.UnitDescriptors.Length == 16 && plan.Segments.Length == 16 &&
            plan.InitiallyDisabledSourceIndices.IsEmpty, "Unexpected topology / length");
        var all = new List<ScheduledMidiMessage>[16];
        for (int i = 0; i < all.Length; i++) all[i] = [];
        using var sequence = new MemoryStream();
        using var exact = new BinaryWriter(sequence);
        foreach (long source in plan.SourceIds) exact.Write(source);
        foreach (var msg in Events(plan))
        {
            Require(!msg.IsChannelModeSystemExclusive, "Unexpected SysEx");
            all[msg.Message.ChannelNumber].Add(msg);
            exact.Write(msg.SampleFrame);
            exact.Write(msg.Message.PackedValue);
            exact.Write(msg.SourceIndex);
        }
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        int count = seconds * rate / 16;
        int interval = 32000 / rate;
        for (int ch = 0; ch < 16; ch++)
        {
            int index = 0;
            foreach (var item in all[ch].OrderBy(x => x.SampleFrame))
            {
                int note = (index - 1) / 2;
                bool off = (index & 1) == 0;
                bool reset = index == 0;
                long tick = reset ? 0L : (long)note * interval + (off ? interval - 1 : 0);
                byte key = (byte)(58 + note % 19);
                var msg = item.Message;
                if (!(item.SampleFrame == tick * 24 && msg.ChannelNumber == ch &&
                    (reset ? msg.Byte0 == 176 + ch && msg.Byte1 == 121 && msg.Byte2 == 0 :
                    msg.Byte0 == (off ? 128 : 144) + ch && msg.Byte1 == key && msg.Byte2 == (off ? 50 : 64))))
                    throw new InvalidDataException($"MIDI channel={ch} index={index} tick={tick} sample={item.SampleFrame} bytes={msg.Byte0}/{msg.Byte1}/{msg.Byte2} source={item.SourceIndex}");
                writer.Write(msg.PackedValue);
                writer.Write(item.SampleFrame);
                index++;
            }
            Require(index == 2 * count + 1, "Missing or extra event");
        }
        string musical = Digest(bytes.ToArray());
        if (seconds == 18)
            Require(musical.StartsWith(rate == 1600 ? "867878A131439989" : "3658193AD2B5C335", StringComparison.Ordinal), "Historical projection mismatch");
        return (musical, Digest(sequence.ToArray()));
    }
}
