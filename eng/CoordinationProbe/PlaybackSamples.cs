using System.Reflection;
using Midora.Application;
using Midora.Domain;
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
}
