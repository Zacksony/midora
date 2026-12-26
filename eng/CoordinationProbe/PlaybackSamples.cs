using System.Reflection;
using Midora.Application;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.Persistence;
using Midora.Playback;

namespace Midora.CoordinationProbe;

// UAT-EP-09. Technical single-key impulses only; no device, settings or user project.
internal static class PlaybackSamples
{
    public static async Task<int> WriteAsync(string folder)
    {
        var directory = Path.GetFullPath(folder);
        if (Path.Exists(directory)) throw new IOException("Choose a new destination for the test projects.");
        Directory.CreateDirectory(directory);
        var packages = new MidoraProjectPackageV1(typeof(PlaybackSamples).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);
        foreach (var (name, seconds) in new[] { ("09a-Long", 610), ("09b-OneTick", 0), ("09c-Short", 45) })
        {
            bool longRun = seconds > 60;
            int tpqn = longRun ? 480 : 32767;
            int bpm = longRun ? 120 : 1200;
            int ticks = tpqn * (bpm / 60);
            int end = Math.Max(1, ticks * seconds);
            using var p = new MidoraProject(tpqn);
            p.Metadata.ProjectName = name;
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = bpm };
            p.Conductor.EndMarker = new(p, end);

            if (!longRun)
            {
                var instrument = EventInstrumentLibrary.Create(p, "One tick");
                instrument.SubVoices.Single().Events.Add(TemplateEvent.Note(p, 0, 1, 60, 32));
                var track = new LogicalTrack(p) { Name = "One tick" };
                ProjectGraphConstruction.AddIndependentLogicalTrack(p, track, instrument.Id);
                var tiny = new Segment(p) { LengthTicks = 1 };
                tiny.Notes.Add(new(p) { Note = 60, Velocity = 32, LengthTicks = 1 });
                track.Segments.Add(tiny);
            }

            if (seconds != 0)
            {
                var track = new PureMidiTrack(p) { Name = "1 s pulses + end pair" };
                var root = new MidiChannelRoot(p) { Name = "Pulse", ChannelMode = MidiChannelMode.Melodic };
                ProjectGraphConstruction.AddPureMidiTrack(p, root, track, addRoot: true);
                var segment = new MidiSegment(p) { LengthTicks = end };
                track.Segments.Add(segment);
                int order = 0;
                void Pulse(int tick) => segment.Notes.Add(new(p)
                {
                    Key = 60, StartTick = tick, LengthTicks = ticks / 10, NoteOnVelocity = 44,
                    NoteOnOrder = order++, NoteOffOrder = order++
                });
                for (int i = 0; i < seconds; i++) Pulse(i * ticks);
                Pulse(end - ticks / 2);
                Pulse(end - ticks / 6);
            }

            string path = Path.Combine(directory, name + ".midora");
            await packages.SaveCopyAsync(p, ProjectPresentationStateV3.Empty, path);
            await using var opened = await packages.OpenAsync(path);
            using var compiler = new Midora.Compiler.MidoraCompiler();
            var result = compiler.CompileFull(opened.Project);
            if (!result.IsConsumable || result.EndTick != end)
                throw new InvalidDataException(name + ": " + string.Join("; ", result.Diagnostics.Take(5)));
            var map = new TempoSampleMap(tpqn, result.Tempos);
            foreach (int rate in new[] { 8000, 44100, 48000, 96000, 192000 })
                if (TempoSampleMap.ProjectFrameCount(result, rate) != seconds * rate ||
                    !longRun && map.TickToSampleFrame(1, 0, rate) != 0)
                    throw new InvalidDataException(name + ": unexpected sample mapping.");
            Console.WriteLine($"Verified {name}: {seconds} s / {end} ticks");
        }
        return 0;
    }

    // D0: separate from the sub-frame samples; no SoundFont or output device required.
    public static async Task<int> WriteAuditionAsync(string folder)
    {
        const string name = "09gh-Audition";
        const int tpqn = 480, end = 8 * tpqn;
        using var p = new MidoraProject(tpqn);
        p.Metadata.ProjectName = name;
        p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 120 };
        p.Conductor.EndMarker = new(p, end);

        var direct = new PureMidiTrack(p) { Name = "MIDI - pulse at 0 s" };
        var root = new MidiChannelRoot(p) { Name = "Direct", ChannelMode = MidiChannelMode.Melodic };
        ProjectGraphConstruction.AddPureMidiTrack(p, root, direct, addRoot: true);
        var midi = new MidiSegment(p) { LengthTicks = end };
        midi.Notes.Add(new(p) { Key = 60, StartTick = 0, LengthTicks = tpqn,
            NoteOnVelocity = 40, NoteOnOrder = 0, NoteOffOrder = 1 });
        direct.Segments.Add(midi);

        var instrument = EventInstrumentLibrary.Create(p, "Keyboard - change template key");
        instrument.TemplateLengthTicks = 2 * tpqn;
        instrument.RequiresChannelIsolation = true;
        instrument.SubVoices.Single().Events.Add(TemplateEvent.Note(p, 0, 2 * tpqn, 60, 40));
        var logical = new LogicalTrack(p) { Name = "Logical - pulse at 2 s" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, logical, instrument.Id);
        var segment = new Segment(p) { LengthTicks = end };
        segment.Notes.Add(new(p) { Note = 60, Velocity = 40, StartTick = 4 * tpqn, LengthTicks = 2 * tpqn });
        logical.Segments.Add(segment);

        string directory = Path.GetFullPath(folder);
        if (Path.Exists(directory)) throw new IOException("Choose a new destination for the test project.");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name + ".midora");
        var packages = new MidoraProjectPackageV1(typeof(PlaybackSamples).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);
        await packages.SaveCopyAsync(p, ProjectPresentationStateV3.Empty, path);
        await using var opened = await packages.OpenAsync(path);
        using var compiler = new Midora.Compiler.MidoraCompiler();
        var result = compiler.CompileFull(opened.Project);
        VerifyNotes(result, 60, [0, 4 * tpqn], [tpqn, 6 * tpqn]);
        if (result.EndTick != end || TempoSampleMap.ProjectFrameCount(result, 48_000) != 192_000)
            throw new InvalidDataException("Unexpected audition sample duration.");
        var definition = opened.Project.EventInstruments.Single();
        var preview = new PreviewCompiler();
        foreach (bool sub in new[] { false, true })
        {
            var key = new EventInstrumentPreviewRequest(definition.Id, sub ? definition.SubVoices.Single().Id : null,
                60, 40, Tempo: 120m);
            VerifyNotes(preview.CompileHeldEventInstrumentGateOpen(opened.Project, key, end), 60, [0]);
            // A 48-tick key press can have 96 ticks of audio already rendered.
            // Close at the causal frontier, not the frozen mapping length.
            VerifyNotes(preview.CompileHeldEventInstrumentGateEnd(opened.Project, key, 48, 96), 60, [0], [96]);
        }

        // Recheck after an edit, without changing the saved sample.
        definition.SubVoices.Single().Events.Single().Number = 72;
        var edited = new EventInstrumentPreviewRequest(definition.Id, null, 60, 40, Tempo: 120m);
        VerifyNotes(preview.CompileHeldEventInstrumentGateOpen(opened.Project, edited, end), 72, [0]);
        Console.WriteLine($"Verified {name}: MIDI and logical onsets, held and released previews.");
        return 0;
    }

    private static void VerifyNotes(CanonicalCompiledResult result, int key, long[] starts, long[]? stops = null)
    {
        if (!result.IsConsumable)
            throw new InvalidDataException(string.Join("; ", result.Diagnostics.Take(5)));
        // Pure MIDI note-on and note-off both carry the DirectMidi role.
        var notes = result.QueryEventPages(result.StartTick, result.EndTick, true)
            .SelectMany(page => page.Items)
            .Where(item => item.Message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff)
            .ToArray();
        var attacks = notes.Where(item => item.Message.MessageType == MidiMessageType.NoteOn && item.Message.Byte2 > 0);
        var releases = notes.Where(item => item.Message.MessageType == MidiMessageType.NoteOff || item.Message.Byte2 == 0);
        if (!attacks.Select(item => item.Tick).SequenceEqual(starts)
            || stops is not null && !releases.Select(item => item.Tick).SequenceEqual(stops)
            || notes.Any(item => item.Message.Byte1 != key) || attacks.Any(item => item.Message.Byte2 != 40))
            throw new InvalidDataException("Unexpected audition onset, release, pitch or velocity: "
                + string.Join(", ", notes.Select(item => $"{item.Tick}:{item.Message}:{item.Message.Byte1}:{item.Message.Byte2}")));
    }
}
