using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Persistence;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    private static MidoraId OriginalInterleave(Song f, bool rebuilt = false)
    {
        f.Event(768, Kind.ControlChange, 1, 8, 127);
        var first = f.Note(768, 60, rebuilt ? 152 : 12);
        f.Event(768, Kind.ControlChange, 0, 72);
        f.Event(768, Kind.ProgramChange, 27, 73);
        f.Note(960, 63, 79);
        return first;
    }

    [Fact]
    public async Task SameIdentityAndValuesNewOrderInvalidatesRangeAudioAndExportButNotOldLeases()
    {
        using var f = new Song();
        var id = OriginalInterleave(f);
        var audible = new HashSet<MidoraId> { f.Project.PureMidiTracks[0].Id };
        var old = Inspect(false);
        await RoundTripAsync(Export(f.Project), false);
        var retained = Frames(old.First);
        f.Execute(MoveDirectMidiNotes(f.Segment.Id, [id], 480, 0));
        f.Execute(MoveDirectMidiNotes(f.Segment.Id, [id], -480, 0));
        var now = Inspect(true);
        var first = f.Segment.Notes.Single(n => n.Id == id);
        Assert.Equal((768L, 192L, 60, 100, 38),
            (first.StartTick, first.LengthTicks, first.Key, first.NoteOnVelocity, first.NoteOffVelocity));
        Assert.NotEqual(old.Keys[0], now.Keys[0]);
        Assert.NotEqual(old.Keys[2], now.Keys[2]);
        Assert.Equal(retained, Frames(old.First));
        await RoundTripAsync(Export(f.Project), true);
        f.Document.Undo();
        f.Document.Undo();
        Assert.Equal(old.Keys, Inspect(false).Keys);
        f.Document.Redo();
        f.Document.Redo();
        Assert.Equal(now.Keys, Inspect(true).Keys);

        (MidiRenderPlan First, string[] Keys) Inspect(bool rebuilt)
        {
            f.Check($"768:60=0.0/{(rebuilt ? 27 : 0)}", "960:63=0.0/27");
            List<string> keys = [];
            MidiRenderPlan? firstPlan = null;
            foreach (long tick in new long[] { 0, 767, 768, 769, 960 })
            {
                var range = f.Compiler.CompileForPlayback(tick, 3072);
                var plan = f.Compiler.GetOrCreateRealtimeRenderPlan(range, 48000, audible);
                firstPlan ??= plan;
                Assert.Same(plan, f.Compiler.GetOrCreateRealtimeRenderPlan(range, 48000, audible));
                var frames = Frames(plan);
                Assert.Equal(frames, Frames(MidiRenderPlanAdapter.Create(range, 48000)));
                Assert.Equal(frames, Frames(f.Compiler.GetOrCreateRealtimeRenderPlan(range, 48000, new HashSet<MidoraId>())));
                var attacks = frames.Where(m => m.Message.MessageType == MidiMessageType.NoteOn && m.Message.Byte2 > 0);
                Assert.Equal(tick <= 768 ? new[] { 60, 63 } : [63], attacks.Select(m => (int)m.Message.Byte1));
                AssertProgramOrder(frames.Select(m => m.Message), tick, rebuilt);
                keys.Add(MidiSegmentPcmCacheKey.Create(Assert.Single(plan.Segments.ToArray()), 48000,
                    new('a', 64), "native", 500));
            }
            return (firstPlan!, keys.ToArray());
        }
    }

    private static ScheduledMidiMessage[] Frames(MidiRenderPlan plan)
    {
        // Single Port. Query in one piece and with cuts exactly on starts,
        // including a one-sample read of each side, without sorting ties.
        var provider = plan.EventPageProvider;
        if (provider is null) return Assert.Single(plan.Ports.ToArray()).Events.ToArray();
        var all = provider.Query(0, plan.TotalFrameCount).Select(m => m.Scheduled).ToArray();
        var cuts = all.SelectMany(m => new[] { m.SampleFrame, m.SampleFrame + 1 })
            .Append(0).Append(plan.TotalFrameCount).Distinct().Order().ToArray();
        Assert.Equal(all, cuts.Zip(cuts.Skip(1), (a, b) => provider.Query(a, b))
            .SelectMany(v => v).Select(m => m.Scheduled));
        return all;
    }

    private static void AssertProgramOrder(IEnumerable<MidiMessage> messages, long from, bool rebuilt)
    {
        int program = 0;
        List<(int Key, int Program)> heard = [];
        foreach (var m in messages)
        {
            if (m.MessageType == MidiMessageType.ProgramChange) program = m.Byte1;
            if (m.MessageType == MidiMessageType.NoteOn && m.Byte2 != 0) heard.Add((m.Byte1, program));
        }
        Assert.Equal(from > 768 ? new[] { (63, 27) } : [(60, rebuilt ? 27 : 0), (63, 27)], heard);
    }

    private static byte[] Export(MidoraProject project)
    {
        using MidoraCompiler encoder = new();
        var result = CanonicalMidiFileExporter.EncodeWholeProject(new()
        {
            CompiledResult = encoder.CompileFull(project, new() { Purpose = CompilationPurpose.MidiExport }),
            ConductorTrackName = "Control", LogicalTracks = []
        });
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        return result.FileBytes;
    }

    private static async Task RoundTripAsync(byte[] bytes, bool rebuilt)
    {
        var smf = StandardMidiFile.ParseType0Or1(bytes);
        Assert.Equal(2, smf.Tracks.Count);
        AssertProgramOrder(smf.Tracks[1].Events.Where(e => e.Kind == StandardMidiFileEventKind.ChannelVoice)
            .Select(e => e.Message), 0, rebuilt);
        string directory = Path.Combine(AppContext.BaseDirectory, ".tmp", "ord-consume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "roundtrip.mid");
            await File.WriteAllBytesAsync(path, bytes);
            var packages = new MidoraProjectPackageV1("1.0.0-test");
            foreach (bool paged in new[] { false, true })
            {
                using var project = (paged ? MidiProjectImportService.ImportFile(path, "ORD")
                    : MidiProjectImportService.Import(bytes, "ORD")).Project;
                string saved = Path.Combine(directory, $"packed-{paged}.midora");
                await packages.SaveProjectAsync(project, saved);
                using var reopened = (await packages.OpenAsync(saved)).Project;
                foreach (var version in new[] { project, reopened })
                {
                    using var compiler = new ProjectCompilationSession(version);
                    foreach (long tick in new long[] { 0, 767, 768, 769, 960 })
                    {
                        var result = compiler.CompileForPlayback(tick, null);
                        Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics));
                        var frames = Frames(MidiRenderPlanAdapter.CreateRealtime(result, 48000));
                        AssertProgramOrder(frames.Select(m => m.Message), tick, rebuilt);
                    }
                }
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void PresetIndexLosesOnlySupersededOnsetsAndKeepsPendingBankAcrossRanges()
    {
        using var f = new Song();
        f.Event(768, Kind.ProgramChange, 12, 1);
        f.Event(768, Kind.ControlChange, 0, 2, 5);
        var id = f.Note(768, 60, 3);
        f.Event(768, Kind.ProgramChange, 27, 4);
        f.Note(768, 61, 5);
        f.Note(960, 63, 8);
        f.Check("768:60=0.0/12", "768:61=5.0/27", "960:63=5.0/27");
        Check(true);
        f.Execute(MoveDirectMidiNotes(f.Segment.Id, [id], 480, 0));
        f.Execute(MoveDirectMidiNotes(f.Segment.Id, [id], -480, 0));
        f.Check("768:61=5.0/27", "768:60=5.0/27", "960:63=5.0/27");
        Check(false);
        f.Document.Undo();
        f.Document.Undo();
        Check(true);

        void Check(bool hasFirst)
        {
            foreach (long tick in new long[] { 0, 767, 768, 769, 960, 961 })
            {
                var range = f.Compiler.CompileForPlayback(tick, 3072);
                int[] expected = tick > 960 ? [0] : hasFirst && tick <= 768 ? [0, 12, 667] : [0, 667];
                Assert.Equal(expected, MidiRenderPlanAdapter.CreateRealtime(range, 48000).ReferencedPresetKeys.ToArray());
                Assert.Equal(expected, MidiRenderPlanAdapter.Create(range, 48000).ReferencedPresetKeys.ToArray());
            }
        }
    }

    private static void AddCrossTrackProgram(Song f, bool programFirst)
    {
        f.Note(768, 60, 900);
        f.Note(960, 63, 950);
        PureMidiTrack control = new(f.Project) { Name = "PC 27" };
        ProjectGraphConstruction.AddPureMidiTrack(f.Project, f.Project.MidiChannelRoots.Single(),
            control, arrangementIndex: programFirst ? 0 : 1);
        var segment = new MidiSegment(f.Project) { LengthTicks = 3072 };
        segment.ChannelEvents.Add(new(f.Project) { Kind = Kind.ProgramChange, Tick = 768, Order = 1, Data1 = 27 });
        control.Segments.Add(segment);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlobalTrackOrderBeatsLocalOrderAcrossEveryConsumer(bool programFirst)
    {
        using var f = new Song();
        AddCrossTrackProgram(f, programFirst);
        f.Check($"768:60=0.0/{(programFirst ? 27 : 0)}", "960:63=0.0/27");
        var audible = new HashSet<MidoraId> { f.Project.PureMidiTracks[0].Id };
        foreach (long tick in new long[] { 0, 767, 768, 769, 960 })
        {
            var range = f.Compiler.CompileForPlayback(tick, 3072);
            var plan = f.Compiler.GetOrCreateRealtimeRenderPlan(range, 48000, audible);
            AssertProgramOrder(Frames(plan).Select(m => m.Message), tick, programFirst);
        }
        var smf = StandardMidiFile.ParseType0Or1(Export(f.Project));
        Assert.Equal(3, smf.Tracks.Count);
        var events = smf.Tracks.Skip(1).SelectMany(t => t.Events)
            .Where(e => e.Kind == StandardMidiFileEventKind.ChannelVoice);
        AssertProgramOrder(events.OrderBy(e => e.Tick).Select(e => e.Message), 0, programFirst);
    }
}
