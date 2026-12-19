using System.Reflection;
using Midora.Application;
using Midora.Midi;
using Midora.Persistence;

namespace Midora.CoordinationProbe;

internal static class OpenSamples
{
    internal static async Task<int> WriteAsync()
    {
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
            "UAT-OPEN-" + Guid.NewGuid().ToString("N")[..12])).FullName;
        string At(string file) => Path.Combine(directory, file);
        Console.WriteLine(directory);
        var version = typeof(OpenSamples).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var packages = new MidoraProjectPackageV1(version);
        var regular = Song("Short melody", 60);
        File.WriteAllBytes(At("测试 短曲.mid"), regular);
        File.WriteAllBytes(At("测试 短曲.MIDI"), regular);
        File.WriteAllBytes(At("带 提示.MIDI"), Song("No tempo", 55, tempo: false));
        File.WriteAllBytes(At("复审.mid"), Song("Port 47", 62, port: 47));
        File.WriteAllBytes(At("broken.mid"), "MThd"u8.ToArray());
        File.WriteAllBytes(At("broken.midora"), "PK"u8.ToArray());
        File.WriteAllText(At("text.txt"), "Not a MIDI or project file.");
        File.WriteAllBytes(At("MIDI-data.dat"), regular);
        Directory.CreateDirectory(At("folder.mid"));

        foreach (var name in new[] { "P", "Q" })
        {
            string source = At(name + ".mid");
            File.WriteAllBytes(source, Song(name + " melody", name == "P" ? 48 : 72));
            var imported = MidiProjectImportService.ImportFile(source, "OPEN " + name);
            using var project = imported.Project;
            string path = At(name + ".midora");
            await packages.SaveCopyAsync(project, ProjectPresentationStateV3.Empty, path);
            await using var opened = await packages.OpenAsync(path);
            if (opened.Project.PureMidiTracks.Single().Segments.Single().Notes.Count != 48)
                throw new InvalidDataException("Sample note count changed.");
        }
        File.Copy(At("Q.midora"), At("Q 副本.zip"));
        await using var zip = await packages.OpenAsync(At("Q 副本.zip"));
        var warning = MidiProjectImportService.ImportFile(At("带 提示.MIDI"), "Warning");
        using var check = warning.Project;
        if (warning.Diagnostics.Count == 0) throw new InvalidDataException("Expected import diagnostics.");
        try
        {
            using var missingReview = MidiProjectImportService.ImportFile(At("复审.mid"), "Review").Project;
            throw new InvalidDataException("Expected a port review.");
        }
        catch (MidiImportPortMappingRequiredException ex) when (ex.SourcePorts.Contains((byte)47)) { }
        Console.WriteLine($"Verified P, Q, ZIP, {warning.Diagnostics.Count} notice(s) and port review.");
        return 0;
    }

    private static byte[] Song(string title, int root, byte port = 0, bool tempo = true)
    {
        const int end = 48 * 480;
        List<StandardMidiFileEvent> conductor =
        [
            StandardMidiFileEvent.Text(0, StandardMidiFile.TrackNameMetaType, "Conductor"),
            StandardMidiFileEvent.Meta(0, StandardMidiFile.TimeSignatureMetaType, [4, 2, 24, 8]),
            StandardMidiFileEvent.Meta(0, StandardMidiFile.KeySignatureMetaType, [0, 0])
        ];
        if (tempo) conductor.Add(StandardMidiFileEvent.Meta(0, StandardMidiFile.SetTempoMetaType, [7, 161, 32]));
        List<StandardMidiFileEvent> notes =
        [
            StandardMidiFileEvent.Text(0, StandardMidiFile.TrackNameMetaType, title),
            StandardMidiFileEvent.Meta(0, StandardMidiFile.MidiPortMetaType, [port])
        ];
        int[] intervals = [0, 4, 7, 11, 12, 9, 7, 4];
        for (int i = 0; i < 48; i++)
        {
            var key = (byte)(root + intervals[i % intervals.Length]);
            notes.Add(StandardMidiFileEvent.ChannelVoice(480 * i, MidiMessage.NoteOn(0, key, 72)));
            notes.Add(StandardMidiFileEvent.ChannelVoice(480 * i + 420, MidiMessage.NoteOff(0, key, 32)));
        }
        return StandardMidiFile.EncodeType1(480,
            [new StandardMidiFileTrack(end, conductor), new StandardMidiFileTrack(end, notes)]);
    }
}
