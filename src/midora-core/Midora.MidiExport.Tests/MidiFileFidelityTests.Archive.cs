using System.Text;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(
        AppContext.BaseDirectory, ".tmp", "export-fidelity-" + Guid.NewGuid().ToString("N"))).FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private MidiExportFrozenOutputPlan Freeze(MidiExportCompilationResult c, string folder, bool readme = true) =>
        MidiExportOutputPlanner.PlanCompilation(c, Path.Combine(_dir, folder), "Test", null, readme);

    private static async Task Publish(MidoraProject p, MidiExportCompilationResult c,
        MidiExportFrozenOutputPlan plan)
    {
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        Assert.True(plan.Succeeded, string.Join("\n", plan.Diagnostics));
        var readme = MidiExportReadmeFactory.Create(p, c, plan, MidiExportRangeSource.Manual,
            "1", "1", "1", DateTimeOffset.UnixEpoch);
        var task = await new MidiExportTaskRunner().ExecuteAsync(new()
        {
            Compilation = c, OutputPlan = plan, Readme = readme
        });
        Assert.Equal(c.Diagnostics.ToArray(), task.CompilerDiagnostics.ToArray());
        Assert.Equal(MidiExportTaskStatus.Succeeded, task.Status);
        Assert.Equal(plan.Targets.Select(t => t.FullPath).Order(), Directory.GetFiles(plan.OutputDirectory).Order());
    }

    private static ParsedStandardMidiFile FileAt(MidiExportFrozenOutputPlan plan, string name) =>
        StandardMidiFile.ParseType0Or1(File.ReadAllBytes(Path.Combine(plan.OutputDirectory, name)));

    private static IEnumerable<string> Names(ParsedStandardMidiFile file) => file.Tracks.Skip(1).Select(t =>
        Encoding.UTF8.GetString(t.Events.Single(e => e.Type == StandardMidiFile.TrackNameMetaType).Data.Span));

    private static void AddressFree(ParsedStandardMidiFileTrack track)
    {
        Assert.Equal(0, track.EndTick);
        Assert.All(track.Events, e =>
        {
            Assert.Equal(0, e.Tick);
            Assert.Equal(StandardMidiFileEventKind.Meta, e.Kind);
        });
        Assert.Equal(new byte[] { 3, 0x7f }, track.Events.Where(e => e.Type != 0x2f).Select(e => e.Type));
        var payload = track.Events[1].Data.Span;
        Assert.True(payload.StartsWith("MIDORA\x03"u8));
        Assert.Equal(1, payload[33]);
    }

    [Theory]
    [InlineData(MidiExportRoutingStrategy.Compact)]
    [InlineData(MidiExportRoutingStrategy.Preserve)]
    public async Task OriginalLowestPortArchivesOnlySelectedMembersInPlace(MidiExportRoutingStrategy routing)
    {
        using MidoraProject p = new(480);
        var a = Member(p, Root(p), "甲");
        var b = Member(p, Root(p, 5), "乙");
        _ = Member(p, Root(p, 2), "丙");
        var d = Member(p, Root(p), "丁");
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p, routing: routing);
        Assert.Equal(new byte[] { 2, 5 }, c.UsedZeroBasedPorts);
        Assert.Equal("port:03", c.UnassignedArchiveSourceKey);
        var all = Freeze(c, "all");
        Assert.Equal(["Port 03.mid", "Port 06.mid", "README.md"], all.Targets.Select(t => t.FileName));
        await Publish(p, c, all);
        var first = FileAt(all, "Port 03.mid");
        Assert.Equal(["甲", "丙", "丁"], Names(first));
        Assert.Equal(["乙"], Names(FileAt(all, "Port 06.mid")));
        AddressFree(first.Tracks[1]);
        AddressFree(first.Tracks[3]);
        Assert.Equal(new byte[] { 0 }, first.Tracks[2].Events.Single(e => e.Type == 0x21).Data.ToArray());
        Assert.Contains(first.Tracks[2].Events, e => e.Kind == StandardMidiFileEventKind.ChannelVoice);
        string report = File.ReadAllText(Path.Combine(all.OutputDirectory, "README.md"));
        Assert.Equal(2, report.Split("archived in Port 03.mid only").Length - 1);

        var fewer = Plan(compiler, p, ids: [b.Id, d.Id], routing: routing);
        var subset = Freeze(fewer, "subset");
        Assert.Equal("port:06", fewer.UnassignedArchiveSourceKey);
        await Publish(p, fewer, subset);
        Assert.Equal(["乙", "丁"], Names(FileAt(subset, "Port 06.mid")));

        var noUnit = Plan(compiler, p, ids: [a.Id, d.Id], routing: routing);
        Assert.Empty(noUnit.UsedZeroBasedPorts);
        var archive = Freeze(noUnit, "none");
        Assert.Equal(["Unassigned.mid", "README.md"], archive.Targets.Select(t => t.FileName));
        await Publish(p, noUnit, archive);
        var none = FileAt(archive, "Unassigned.mid");
        Assert.Equal(["甲", "丁"], Names(none));
        Assert.Equal(74, none.Tracks[0].EndTick);
        Assert.All(none.Tracks.Skip(1), AddressFree);
        var text = File.ReadAllText(Path.Combine(archive.OutputDirectory, "README.md"));
        Assert.Contains("No canonical MIDI Port", text);
        Assert.DoesNotContain("Port 01", text);
        Assert.Equal(2, text.Split("archived in Unassigned.mid only").Length - 1);
        var whole = Plan(compiler, p, mode: MidiExportMode.WholeProject, routing: routing);
        var single = Freeze(whole, "single");
        await Publish(p, whole, single);
        Assert.Equal(["甲", "乙", "丙", "丁"], Names(FileAt(single, "Test.mid")));
    }

    [Fact]
    public async Task StrictWarningReviewRetainsActualPortPlanButCannotPublishOrExposeMusic()
    {
        using MidoraProject p = new(192);
        var empty = Member(p, Root(p), "Empty");
        var group = Root(p, 5, 0);
        var a = Span(p, Member(p, group, "A"));
        var b = Span(p, Member(p, group, "B"));
        Channel(p, a, 24, 11, 120);
        Channel(p, b, 24, 11, 20);
        EventInstrument instrument = new(p)
        {
            Name = "Instrument",
            RootNote = 60,
            TemplateLengthTicks = 192,
            OverlapPolicy = OverlapPolicy.Warn
        };
        SubVoice voice = new(p) { Name = "Voice" };
        voice.Events.Add(TemplateEvent.Note(p, 0, 96, 60, 100));
        instrument.SubVoices.Add(voice);
        p.EventInstruments.Add(instrument);
        var logical = new LogicalTrack(p) { Name = "Logical" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, logical, instrument.Id);
        var segment = new Segment(p) { LengthTicks = 192 };
        segment.Notes.Add(new(p) { LengthTicks = 192, Note = 60, Velocity = 100 });
        logical.Segments.Add(segment);
        using MidoraCompiler compiler = new();
        foreach (long end in new long[] { 96, 300 })
        {
            var ok = Plan(compiler, p, 0, end);
            var blocked = Plan(compiler, p, 0, end, strict: true);
            Assert.True(ok.Succeeded);
            Assert.True(blocked.BlockedByWarnings);
            Assert.True(blocked.CompiledResult.IsPartial);
            Assert.False(blocked.CompiledResult.IsConsumable);
            Assert.Empty(blocked.CompiledResult.Events.ToArray());
            Assert.Empty(blocked.CompiledResult.SmfTracks.ToArray());
            var preview = Freeze(blocked, "blocked");
            Assert.Equal(Freeze(ok, "blocked").Targets.ToArray(), preview.Targets.ToArray());
            Assert.Equal(new byte[] { 0, 5 }, blocked.UsedZeroBasedPorts);
            Assert.Equal("port:01", blocked.UnassignedArchiveSourceKey);
            Assert.Equal(empty.Id, Assert.Single(blocked.Tracks, t => t.IsUnassigned).TrackId);
            var rejected = await new MidiExportTaskRunner().ExecuteAsync(new()
            {
                Compilation = blocked, OutputPlan = preview, OverwriteAuthorized = true
            });
            Assert.Equal(MidiExportTaskStatus.Failed, rejected.Status);
            Assert.False(Directory.Exists(preview.OutputDirectory));
        }
    }

    [Fact]
    public async Task LowestPortMayHaveOnlyLogicalMusicAndPlanDoesNotFollowLaterEdits()
    {
        using MidoraProject p = new(192);
        var a = Member(p, Root(p), "Empty A");
        EventInstrument instrument = new(p)
        {
            Name = "Instrument",
            RootNote = 60,
            TemplateLengthTicks = 192,
            OverlapPolicy = OverlapPolicy.Warn
        };
        SubVoice voice = new(p) { Name = "Voice" };
        voice.Events.Add(TemplateEvent.Note(p, 0, 96, 60, 100));
        instrument.SubVoices.Add(voice);
        p.EventInstruments.Add(instrument);
        var logical = new LogicalTrack(p) { Name = "Logical" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, logical, instrument.Id);
        var segment = new Segment(p) { LengthTicks = 192 };
        segment.Notes.Add(new(p) { LengthTicks = 192, Note = 60, Velocity = 100 });
        logical.Segments.Add(segment);
        _ = Member(p, Root(p, 5), "Fixed");
        _ = Member(p, Root(p), "Empty B");
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p, start: 0);
        Assert.Equal(new byte[] { 0, 5 }, c.UsedZeroBasedPorts);
        Assert.Equal(["Empty A", "Logical", "Fixed", "Empty B"], c.Tracks.Select(t => t.DisplayName));
        var plan = Freeze(c, "logical");
        Assert.Equal("port:01", c.UnassignedArchiveSourceKey);
        a.Name = "Modified";
        Span(p, a);
        await Publish(p, c, plan);
        var first = FileAt(plan, "Port 01.mid");
        Assert.Equal(["Empty A", "Empty B", "Port 1 / Channel 1"], Names(first));
        AddressFree(first.Tracks[1]);
        AddressFree(first.Tracks[2]);
        Assert.Equal(["Fixed"], Names(FileAt(plan, "Port 06.mid")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AssignedSparseMembersUseSmallBuffersButKeepAllTrackInitializations(bool paged)
    {
        using MidoraProject p = new(480);
        var root = Root(p, 0, 0);
        var first = Span(p, Member(p, root, "Owner"));
        for (int i = 1; i < 256; i++)
            Member(p, root, "Empty " + i);
        using var writer = new PureMidiContentPackWriter(Path.Combine(_dir, "track.mpk"));
        writer.AddNote(first.Id, new(p.AllocateStableId(), 0, 4, 40, 64, 0, 1, 2));
        using var pack = writer.Complete();
        if (paged) first.AttachPagedContent(pack.GetSegmentSource(first.Id));
        using MidoraCompiler compiler = new();
        var result = Plan(compiler, p, 0, 100, mode: MidiExportMode.WholeProject);
        Assert.True(result.Succeeded);
        Assert.Equal(paged, result.CompiledResult.HasPagedPureMidiEvents);
        long baseline = GC.GetAllocatedBytesForCurrentThread();
        var bytes = Whole(result);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - baseline;
        // Even a single eagerly allocated 16,384-element buffer per empty
        // member is hundreds of MiB. Measure encoding, not the parser or setup.
        Assert.InRange(allocated, 0, 32L * 1024 * 1024);
        var parsed = StandardMidiFile.ParseType0Or1(bytes);
        Assert.Equal(257, parsed.Tracks.Count);
        for (int i = 2; i < parsed.Tracks.Count; i++)
        {
            Assert.Equal(0, parsed.Tracks[i].EndTick);
            Assert.Equal([0], Changes(parsed, i, 0, 91));
            Assert.Equal([0], Changes(parsed, i, 0, 93));
        }
    }

    [Fact]
    public async Task PreflightRejectsBlockedAncestorsAndHonorsDirectorySeparatorsWithoutCreatingFiles()
    {
        using MidoraProject p = new(480);
        _ = Member(p, Root(p), "Empty");
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        File.WriteAllText(Path.Combine(_dir, "file"), "original");
        foreach (var name in new[] { "file", "NUL", "bad.", "bad ", "a?b", new string('A', 256) })
        {
            var invalid = Freeze(c, Path.Combine(name, "export"), false);
            Assert.False(invalid.Succeeded, name);
            var failed = await new MidiExportTaskRunner().ExecuteAsync(new() { Compilation = c, OutputPlan = invalid });
            Assert.Equal(MidiExportTaskStatus.Failed, failed.Status);
            Assert.Equal("MIDORA-MIDI-EXPORT-OUTPUT-PATH", Assert.Single(failed.ArtifactDiagnostics).Diagnostic.Code);
        }
        Assert.Equal("original", File.ReadAllText(Assert.Single(Directory.GetFileSystemEntries(_dir))));
        var target = Freeze(c, "new" + Path.DirectorySeparatorChar, false);
        Assert.False(Directory.Exists(target.OutputDirectory));
        Assert.Equal(Path.Combine(_dir, "new"), target.OutputDirectory);
        var success = await new MidiExportTaskRunner().ExecuteAsync(new() { Compilation = c, OutputPlan = target });
        Assert.Equal(MidiExportTaskStatus.Succeeded, success.Status);
        Assert.Equal(2, FileAt(target, "Unassigned.mid").Tracks.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinalPortFailureAndCancellationProtectTheArchiveAndBothFiles(bool cancel)
    {
        using MidoraProject p = new(480);
        _ = Member(p, Root(p), "Archive");
        _ = Member(p, Root(p, 2), "First");
        _ = Member(p, Root(p, 5), "Second");
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "ports")).FullName;
        foreach (string name in new[] { "Port 03.mid", "Port 06.mid" })
            File.WriteAllText(Path.Combine(folder, name), name);
        var plan = Freeze(c, "ports", false);
        Assert.True(plan.RequiresOverwriteAuthorization);
        using CancellationTokenSource stop = new();
        var injection = new LastPortFault(cancel ? stop : null);
        var result = await new MidiExportTaskRunner(new(injection)).ExecuteAsync(new()
        {
            Compilation = c, OutputPlan = plan, OverwriteAuthorized = true
        }, stop.Token);
        Assert.True(injection.Reached);
        Assert.Equal(cancel ? MidiExportTaskStatus.Cancelled : MidiExportTaskStatus.Failed, result.Status);
        Assert.Equal(2, Directory.GetFileSystemEntries(folder).Length);
        Assert.Single(Directory.GetFileSystemEntries(_dir));
        foreach (var file in plan.Targets)
            Assert.Equal(file.FileName, File.ReadAllText(file.FullPath));
    }

    private sealed class LastPortFault(CancellationTokenSource? stop) : IMidiExportOutputFaultInjector
    {
        public bool Reached { get; private set; }
        private int _index;

        public void ThrowIfRequested(MidiExportOutputFaultPoint point, string path)
        {
            if (point != (stop is null ? MidiExportOutputFaultPoint.BeforePublish : MidiExportOutputFaultPoint.BeforeArtifactWrite)
                || ++_index != 2)
                return;
            Reached = true;
            if (stop is null)
                throw new IOException("Second Port publish failed.");
            stop.Cancel();
        }
    }

    [Fact]
    public async Task NoUnitArchiveHonorsConflictsCancellationAndEmptyPlan()
    {
        using MidoraProject p = new(480);
        _ = Member(p, Root(p), "Empty");
        using MidoraCompiler compiler = new();
        var empty = Plan(compiler, p, ids: []);
        Assert.Null(empty.UnassignedArchiveSourceKey);
        Assert.False(Freeze(empty, "empty").Succeeded);
        var c = Plan(compiler, p);
        Directory.CreateDirectory(Path.Combine(_dir, "blocked", "Unassigned.mid"));
        Assert.False(Freeze(c, "blocked").Succeeded);
        string folder = Directory.CreateDirectory(Path.Combine(_dir, "cancel")).FullName;
        string old = Path.Combine(folder, "Unassigned.mid");
        File.WriteAllText(old, "original");
        var plan = Freeze(c, "cancel", false);
        Assert.True(plan.RequiresOverwriteAuthorization);
        foreach (var cancel in new[] { false, true })
        {
            var result = await new MidiExportTaskRunner().ExecuteAsync(new()
            {
                Compilation = c, OutputPlan = plan, OverwriteAuthorized = cancel
            }, new CancellationToken(cancel));
            Assert.NotEqual(MidiExportTaskStatus.Succeeded, result.Status);
            Assert.Equal("original", File.ReadAllText(old));
            Assert.Equal([old], Directory.GetFileSystemEntries(folder));
        }
    }

    [Fact]
    public async Task SingleFileLimitIncludesConductorAndArchivesButNotOtherPorts()
    {
        using MidoraProject p = new(480);
        var empty = Root(p);
        for (int i = 0; i < ushort.MaxValue - 2; i++)
            Member(p, empty, "Track");
        _ = Member(p, Root(p, 2), "First port");
        var other = Member(p, Root(p, 5), "Other port");
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var ok = Freeze(c, "boundary", false);
        Assert.True(ok.Succeeded);
        var run = await new MidiExportTaskRunner().ExecuteAsync(new() { Compilation = c, OutputPlan = ok });
        Assert.Equal(MidiExportTaskStatus.Succeeded, run.Status);
        Assert.Equal(ushort.MaxValue, FileAt(ok, "Port 03.mid").Tracks.Count);
        Assert.Equal(2, FileAt(ok, "Port 06.mid").Tracks.Count);

        var tooMany = Plan(compiler, p, mode: MidiExportMode.WholeProject);
        var blocked = Freeze(tooMany, "combined", false);
        Assert.True(tooMany.Succeeded);
        Assert.Equal("MIDORA-MIDI-EXPORT-TRACK-COUNT", Assert.Single(blocked.Diagnostics).Code);
        var refused = await new MidiExportTaskRunner().ExecuteAsync(new() { Compilation = tooMany, OutputPlan = blocked });
        Assert.Equal(MidiExportTaskStatus.Failed, refused.Status);
        Assert.Equal("MIDORA-MIDI-EXPORT-TRACK-COUNT", Assert.Single(refused.ArtifactDiagnostics).Diagnostic.Code);
        Assert.False(Directory.Exists(blocked.OutputDirectory));

        _ = Member(p, Root(p), "One more");
        var exceeded = Plan(compiler, p);
        var perPort = Freeze(exceeded, "first");
        var error = Assert.Single(perPort.Diagnostics);
        Assert.Equal("port:03", error.SourceKey);
        Assert.Contains("65536", error.Message);
        Assert.False(Directory.Exists(perPort.OutputDirectory));
        Assert.True(Freeze(Plan(compiler, p, ids: [other.Id]), "other").Succeeded);
    }
}
