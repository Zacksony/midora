using Midora.Compiler;
using Midora.Domain;
using Midora.Persistence;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    // Always exercise real package round-trips. Publishing these disposable
    // projects for manual checks requires an explicit new outputs subdirectory.
    [Fact]
    public async Task AcceptanceFixturesCompileAndPreserveSourceOrderAcrossPackageLoad()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, ".tmp", "ord-uat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using (var song = new Song())
            {
                OriginalInterleave(song);
                await Save(song, "F1a-original", "768:60=0.0/0", "960:63=0.0/27");
            }
            using (var song = new Song())
            {
                OriginalInterleave(song, rebuilt: true);
                await Save(song, "F1b-rebuilt", "768:60=0.0/27", "960:63=0.0/27");
            }
            using (var song = new Song())
            {
                song.Project.PureMidiTracks[0].Segments.Add(new(song.Project) { ProjectStartTick = 3072, LengthTicks = 3072 });
                await Save(song, "F1c-draw");
            }
            using (var song = new Song())
            {
                song.Note(768, 60, 12);
                song.Event(768, Kind.ProgramChange, 12, 73);
                song.Event(1536, Kind.ProgramChange, 27, 81);
                song.Note(1920, 64, 82);
                AddInstrument(song, 2304, false);
                await Save(song, "F2a-replace", "768:60=0.0/0", "1920:64=0.0/27");
            }
            using (var song = new Song())
            {
                song.Event(768, Kind.ProgramChange, 12, 1);
                song.Note(768, 48, 2);
                song.Event(768, Kind.ProgramChange, 27, 3);
                song.Note(768, 72, 4);
                await Save(song, "F2b-interleaved", "768:48=0.0/12", "768:72=0.0/27");
            }
            using (var song = new Song())
            {
                AddLists(song);
                await Save(song, "F3-lists");
            }
            using (var song = new Song())
            {
                AddCrossTrackProgram(song, false);
                await Save(song, "F4-shared", "768:60=0.0/0", "960:63=0.0/27");
            }
            string? destination = Environment.GetEnvironmentVariable("MIDORA_ORD_UAT_NAME");
            if (!string.IsNullOrWhiteSpace(destination))
            {
                Assert.Matches(@"^ORD-[0-9A-Za-z-]+$", destination);
                DirectoryInfo? top = new(AppContext.BaseDirectory);
                while (top != null && !File.Exists(Path.Combine(top.FullName, "eng", "Testing", "Test-EditCorrectness.ps1")))
                    top = top.Parent;
                string target = Path.Combine(Assert.IsType<DirectoryInfo>(top).FullName, "outputs", destination);
                Assert.False(Directory.Exists(target));
                Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(directory, "*.midora"))
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), false);
            }
        }
        finally { Directory.Delete(directory, true); }

        async Task Save(Song song, string name, params string[] onsets)
        {
            var project = song.Project;
            project.Metadata.ProjectName = name;
            var packages = new MidoraProjectPackageV1("1.0.0-dev",
                instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
            using var compiler = new MidoraCompiler();
            var before = compiler.CompileFull(project);
            Assert.True(before.IsConsumable, string.Join("; ", before.Diagnostics));
            string path = Path.Combine(directory, name + ".midora");
            await packages.SaveCopyAsync(project, path);
            var open = await packages.OpenAsync(path);
            using var restored = open.Project;
            Assert.Empty(open.Diagnostics);
            using var fresh = new MidoraCompiler();
            var after = fresh.CompileFull(restored);
            Assert.True(after.IsConsumable, string.Join("; ", after.Diagnostics));
            Assert.Equal(before.TotalEventCount, after.TotalEventCount);
            if (onsets.Length != 0)
            {
                Assert.Equal(onsets, Song.Onsets(before));
                Assert.Equal(onsets, Song.Onsets(after));
            }
            Assert.Equal(project.PureMidiTracks[0].Segments[0].InstrumentChanges.Count,
                restored.PureMidiTracks[0].Segments[0].InstrumentChanges.Count);
        }
    }

    private static void AddInstrument(Song song, long tick, bool interleaved)
    {
        var msb = song.Event(tick, Kind.ControlChange, 0, 4);
        if (interleaved) song.Note(tick, 62, 5);
        var lsb = song.Event(tick, Kind.ControlChange, 32, 7);
        var pc = song.Event(tick, Kind.ProgramChange, 12, 9);
        var group = new InstrumentChange(song.Project.AllocateStableId(), msb, lsb, pc);
        song.Segment.InstrumentChanges = song.Segment.InstrumentChanges.Add(group, true);
    }

    private static void AddLists(Song song)
    {
        var project = song.Project;
        project.PureMidiTracks[0].Name = "MIDI - Inst. + CC1";
        song.Event(384, Kind.ProgramChange, 12, 1);
        AddInstrument(song, 768, true);
        AddInstrument(song, 960, false);
        for (int i = 0; i < 8200; i++)
            song.Event(1536 + i * 2, Kind.ControlChange, 1, 20 + i, i % 128);
        song.Segment.LengthTicks = 18432;
        var instrument = EventInstrumentLibrary.Create(project, "List source");
        instrument.TemplateLengthTicks = 1536;
        var voice = instrument.SubVoices[0];
        voice.Events.Clear();
        voice.Events.Add(TemplateEvent.Note(project, 192, 240, 67, 90));
        voice.Events.Add(TemplateEvent.Note(project, 192, 240, 60, 90));
        voice.Events.Add(new(project) { Tick = 192, Kind = TemplateEventKind.PitchBend, Value = 64 });
        voice.Events.Add(TemplateEvent.ControlChange(project, 192, 11, 96));
        voice.Events.Add(TemplateEvent.ControlChange(project, 192, 1, 32));
        voice.Events.Add(TemplateEvent.Program(project, 192, 27));
        voice.Events.Add(TemplateEvent.Bank(project, 192, 0, 0));
        CreateLogicalTrack("Logical - B before A", instrument.Id).Prepare(project).Apply(project);
        Segment logical = new(project) { LengthTicks = 3072 };
        project.Tracks[0].Segments.Add(logical);
        logical.Notes.Add(new(project) { StartTick = 768, Note = 60, LengthTicks = 768, Velocity = 100 });
        foreach (string name in new[] { "A", "B" })
        {
            var parameter = new LogicalParameterDefinition(project)
                { Name = name, Type = LogicalParameterType.Double, Maximum = 127, DisplayMaximum = 127 };
            instrument.LogicalParameters.Add(parameter);
        }
        foreach (var parameter in instrument.LogicalParameters.AsEnumerable().Reverse())
        {
            var lane = new LogicalParameterLane(project) { ParameterId = parameter.Id };
            lane.Points.Add(new CurvePoint(project, 768, parameter.Name == "B" ? 80 : 40, CurveInterpolation.Step));
            logical.ParameterLanes.Add(lane);
        }
    }
}
