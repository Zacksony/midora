using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

#if !LOGICAL_MEMORY_PROBE
public sealed class LogicalCompiledMemoryOracleTests
{
    [Fact]
    public void PagedComplexMappingLoopAndContinuousCurvePreserveFrozenWholeAndRangeOutputs()
    {
        using LogicalCompiledMemoryOracle.Fixture fixture = LogicalCompiledMemoryOracle.Create("complex", 64);
        using MidoraCompiler compiler = new();
        CanonicalCompiledResult result = compiler.CompileFull(fixture.Project);
        Assert.True(result.IsConsumable);
        Assert.True(result.HasPagedLogicalEvents);
        Assert.Equal(5766, result.TotalEventCount);
        CheckBoundaryWheels(result);
        Assert.Equal("66b128873dc57c82b055ad59d0185f0629c743097db8d602b0a08fcd99486bd7", LogicalCompiledMemoryOracle.Digest(result));
        CanonicalMidiEvent[] all = result.QueryEventPages(result.StartTick, result.EndTick).SelectMany(page => page.Items).ToArray();
        Assert.Equal(5766, all.Length);
        Assert.Contains(all, item => item.Message.MessageType == MidiMessageType.ControlChange
            && item.Message.Byte1 == 11 && item.Message.Byte2 == 42);
        Assert.Contains(all, item => item.Message.MessageType == MidiMessageType.ControlChange
            && item.Message.Byte1 == 1 && item.Message.Byte2 is > 0 and < 12);
        foreach ((long start, long end) in new[] { (200L, 1500L), (20_000L, 26_000L), (result.EndTick - 512, result.EndTick) })
        {
            CanonicalMidiEvent[] expected = all.Where(item => item.Tick >= start
                && (item.Tick < end || end == result.EndTick && item.Tick == end)).ToArray();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, result.QueryEventPages(start, end).SelectMany(page => page.Items));
        }
        CanonicalCompiledResult range = compiler.CompileFull(fixture.Project, LogicalCompiledMemoryOracle.Request(true));
        Assert.True(range.IsConsumable);
        Assert.Equal(262, range.TotalEventCount);
        CheckRangeBeforeBend(range);
        CheckBoundaryWheels(range);
        Assert.Equal("54043e16ec1945080f573a8c07a0d488343f745228fe3825389e37895a06c511", LogicalCompiledMemoryOracle.Digest(range));
    }

    [Theory]
    [InlineData("shared", 64, false)]
    [InlineData("isolated", 32, false)]
    [InlineData("complex", 8, false)]
    [InlineData("complex", 8, true)]
    [InlineData("invalid", 8, false)]
    [InlineData("mixed", 32, false)]
    [InlineData("mixed", 32, true)]
    public void FrozenPreOptimizationFormalOutputIsPreserved(string scenario, int count, bool range)
    {
        using LogicalCompiledMemoryOracle.Fixture fixture = LogicalCompiledMemoryOracle.Create(scenario, count);
        using MidoraCompiler compiler = new();
        CompilationRequest request = LogicalCompiledMemoryOracle.Request(range);
        CanonicalCompiledResult result = compiler.CompileFull(fixture.Project, request);
        if (range) CheckRangeBeforeBend(result);
        if (result.IsConsumable) CheckBoundaryWheels(result);
        Assert.Equal(LogicalCompiledMemoryOracle.Expected(scenario, range), LogicalCompiledMemoryOracle.Digest(result));
    }

    // GP4 / §8.56.3 and §12.11.3. For these fixtures the logical end
    // transaction used to reset the wheel just before the RPN 0 write.
    // Independently check the exact six bytes, adjacency, group boundary
    // and wheel neutral, including full, range, shared and paged variants.
    private static void CheckBoundaryWheels(CanonicalCompiledResult result)
    {
        var groups = result.QueryEventPages(result.EndTick - 1, result.EndTick)
            .SelectMany(p => p.Items)
            .Where(e => e.Tick == result.EndTick && e.Role == CanonicalEventRole.Reset)
            .GroupBy(e => (e.ZeroBasedPort, e.ZeroBasedChannel)).ToArray();
        Assert.NotEmpty(groups);
        foreach (var unit in groups)
        {
            var rows = unit.ToArray();
            byte c = unit.Key.ZeroBasedChannel;
            Assert.Equal(new[]
            {
                MidiMessage.ControlChange(c, 101, 0), MidiMessage.ControlChange(c, 100, 0),
                MidiMessage.ControlChange(c, 6, 2), MidiMessage.ControlChange(c, 38, 0),
                MidiMessage.ControlChange(c, 101, 127), MidiMessage.ControlChange(c, 100, 127),
                MidiMessage.PitchWheelChange(c, 8192)
            }, rows.TakeLast(7).Select(e => e.Message));
            Assert.Single(rows[^7..^1].Select(e => e.SemanticGroup).Distinct());
            Assert.NotEqual(rows[^2].SemanticGroup, rows[^1].SemanticGroup);
        }
    }

    // GP3 / SRS 12.11.3: these fixtures have exactly four restored logical
    // units. Only rotate bend past its six-message range group. Check the
    // actual bytes and group adjacency, independently of the full digest.
    private static void CheckRangeBeforeBend(CanonicalCompiledResult result)
    {
        var groups = result.QueryEventPages(200, 201).SelectMany(p => p.Items)
            .Where(e => e.Role == CanonicalEventRole.RangeRestore && e.Source.SubVoiceId != default)
            .GroupBy(e => (e.ZeroBasedPort, e.ZeroBasedChannel)).ToArray();
        Assert.Equal(4, groups.Length);
        foreach (var group in groups)
        {
            var messages = group.Select(e => e.Message).ToArray();
            byte c = group.Key.ZeroBasedChannel;
            Assert.Equal(new[]
            {
                MidiMessage.ControlChange(c, 101, 0), MidiMessage.ControlChange(c, 100, 0),
                MidiMessage.ControlChange(c, 6, 2), MidiMessage.ControlChange(c, 38, 0),
                MidiMessage.ControlChange(c, 101, 127), MidiMessage.ControlChange(c, 100, 127)
            }, messages[^7..^1]);
            Assert.Equal(MidiMessageType.PitchWheelChange, messages[^1].MessageType);
        }
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("isolated")]
    [InlineData("complex")]
    public void IncrementalAndOldReadersPreserveCompleteOutput(string scenario)
    {
        using LogicalCompiledMemoryOracle.Fixture fixture = LogicalCompiledMemoryOracle.Create(scenario, 16);
        using MidoraCompiler compiler = new();
        CanonicalCompiledResult old = compiler.CompileFull(fixture.Project);
        Assert.True(old.IsConsumable);
        string oldDigest = LogicalCompiledMemoryOracle.Digest(old);
        fixture.Segment.Notes[0].StartTick++;
        CanonicalCompiledResult edited = compiler.CompileIncremental(fixture.Project,
            new ProjectChangeSet { TrackIds = { fixture.Track.Id } });
        using MidoraCompiler independent = new();
        CanonicalCompiledResult full = independent.CompileFull(fixture.Project);
        Assert.Equal(LogicalCompiledMemoryOracle.Digest(full), LogicalCompiledMemoryOracle.Digest(edited));
        Assert.NotEqual(oldDigest, LogicalCompiledMemoryOracle.Digest(edited));
        compiler.ClearCache();
        Assert.Equal(oldDigest, LogicalCompiledMemoryOracle.Digest(old));
    }

    [Fact]
    public void BoundedWindowReadsEqualTheFrozenWholeEventSequenceAndHonorCancellation()
    {
        using LogicalCompiledMemoryOracle.Fixture fixture = LogicalCompiledMemoryOracle.Create("isolated", 128);
        using MidoraCompiler compiler = new();
        CanonicalCompiledResult result = compiler.CompileFull(fixture.Project);
        CanonicalMidiEvent[] all = result.QueryEventPages(result.StartTick, result.EndTick).SelectMany(page => page.Items).ToArray();
        foreach ((long start, long end) in new[] { (0L, 512L), (1024L, 2048L), (result.EndTick - 512, result.EndTick) })
        {
            var actual = result.QueryEventPages(start, end).SelectMany(page => page.Items);
            Assert.Equal(all.Where(item => item.Tick >= start && (item.Tick < end || end == result.EndTick && item.Tick == end)), actual);
        }
        using CancellationTokenSource cancellation = new(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => result.QueryEventPages(result.StartTick, result.EndTick,
            cancellationToken: cancellation.Token).SelectMany(page => page.Items).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PagedLogicalAndInlinePureConsumersPreserveFrozenOutput(bool range)
    {
        using LogicalCompiledMemoryOracle.Fixture fixture = LogicalCompiledMemoryOracle.Create("mixed", 32);
        using MidoraCompiler compiler = new();
        CanonicalCompiledResult result = compiler.CompileFull(fixture.Project, LogicalCompiledMemoryOracle.Request(range));
        Assert.True(result.IsConsumable);
        if (!range) Assert.True(result.HasPagedLogicalEvents);
        Assert.False(result.HasPagedPureMidiEvents);
        Assert.Contains(result.Events.ToArray(), value => value.Source.PureMidiTrackId != default);
        if (range)
        {
            // GP2: the start Reset (121) is a command, not another polluted
            // target. This Root used CC11 and pitch bend, nothing else.
            Assert.Equal(new[] { MidiMessage.ControlChange(3, 120, 0), MidiMessage.ControlChange(3, 11, 127),
                MidiMessage.PitchWheelChange(3, 8192) }, result.Events.ToArray()
                .Where(e => e.Role == CanonicalEventRole.RootBoundaryCleanup && e.Tick == 1500)
                .Select(e => e.Message));
        }
        Assert.Equal(LogicalCompiledMemoryOracle.ExpectedConsumer(range), LogicalCompiledMemoryOracle.ConsumerDigest(result));
    }
}
#endif

// Also compiled into the standalone probe against frozen pre-change DLLs. A SHA-256 over
// every formal field is an exact full-stream regression oracle, not a sampled comparison.
internal static class LogicalCompiledMemoryOracle
{
    public static string Expected(string scenario, bool range) => (scenario, range) switch
    {
        ("shared", false) => "fc629fc094f0769fba7d9fc3ae8125a47e10d47fb6d8fe73a820c0bdd40e6a62",
        ("isolated", false) => "fb49a21af47ec72ad19020dc4c2b183b1dbdccce3ada6afdf93606dc1f93b3de",
        ("complex", false) => "bf7ee5c652d5cbe05dbcb8a556c1e7cb70129f80d8a8baef557600ba1ed9f87d",
        ("complex", true) => "3ae129e47042d97cffb4b878cd842afd66f80fbe6c6f3db265c957d5ca2b7403",
        ("invalid", false) => "56de5a4705156aeb30e378ada00f59e530305bb007dd5da4a9951a0df5c2fade",
        ("mixed", false) => "d9a133e2bf0ad9f530b89131b84fdfb92f2400afadf854cb0c765b2bc7f1afa7",
        ("mixed", true) => "ed6adc4e7f5e693458c300a9d0afc6f7f08fcd74d6141ef8013493e9d428f726",
        _ => throw new ArgumentOutOfRangeException(nameof(scenario))
    };

    public static string ExpectedConsumer(bool range) => range
        ? "0a27bed49eab8369cb8813e000a25929ecafae3387ca3bb6156c50f6ac80d37f"
        : "8451ac42654e9bee4d2dd8512afd74868616771afae6abd09f435b4169d6c9ad";

    public sealed record Fixture(MidoraProject Project, LogicalTrack Track, Segment Segment) : IDisposable
    {
        public void Dispose() => Project.Dispose();
    }

    public static CompilationRequest Request(bool range) => range
        ? new() { Purpose = CompilationPurpose.Playback, StartTick = 200, EndTick = 1_500 }
        : new();

    public static Fixture Create(string scenario, int count, int templateNotes = 8, int loops = 4, int voices = 4)
    {
        if (count is < 1 or > 100_000 || templateNotes is < 1 or > 4096 || loops is < 1 or > 64 || voices is < 1 or > 8
            || (scenario is "isolated" or "expansion" or "mixed") && (long)count * templateNotes * loops * voices > 4_000_000)
            throw new ArgumentOutOfRangeException(nameof(count), "Probe safety bounds, not product limits.");
        if (scenario is not ("shared" or "isolated" or "complex" or "invalid" or "expansion" or "mixed"))
            throw new ArgumentOutOfRangeException(nameof(scenario));
        MidoraProject project = new(480, new DateTimeOffset(2026, 9, 10, 0, 0, 0, TimeSpan.Zero));
        bool expanded = scenario is "isolated" or "expansion" or "mixed";
        bool complex = scenario == "complex";
        EventInstrument instrument = EventInstrumentLibrary.Create(project);
        instrument.Name = "Logical memory oracle";
        instrument.RequiresChannelIsolation = scenario != "shared" && scenario != "invalid";
        instrument.OverlapPolicy = complex ? OverlapPolicy.Warn : OverlapPolicy.Reject;
        instrument.TemplateLengthTicks = expanded ? Math.Max(480, templateNotes * 4L) : 768;
        instrument.ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff;
        instrument.LongLifecycle = LongNoteLifecycle.HoldLastState;
        if (expanded || complex)
        {
            instrument.LoopStartTick = complex ? 192 : 0;
            instrument.LoopEndTick = complex ? 384 : instrument.TemplateLengthTicks;
        }
        if (complex) instrument.PreRollTicks = 48;
        int voiceCount = expanded ? voices : complex ? 2 : 1;
        for (int i = 1; i < voiceCount; i++) instrument.SubVoices.Add(new SubVoice(project));
        foreach (SubVoice voice in instrument.SubVoices)
        {
            int notes = expanded ? templateNotes : 1;
            for (int i = 0; i < notes; i++)
                voice.Events.Add(TemplateEvent.Note(project, expanded ? i * 4L : 0, expanded ? 2 : 700, 60, 100));
            if (complex)
            {
                voice.Events.Add(TemplateEvent.Program(project, 0, 4));
                TemplateEvent cc = TemplateEvent.ControlChange(project, 192, 11, 40);
                cc.ValueMappings.Add(new ValueMappingStep(project)
                {
                    Source = MappingSource.Constant, Operation = MappingOperation.Add, Constant = 2
                });
                voice.Events.Add(cc);
                voice.Events.Add(TemplateEvent.ControlChange(project, 288, 11, 80));
                voice.Events.Add(new TemplateEvent(project) { Tick = 192, Kind = TemplateEventKind.PitchBend, Value = -7701 });
                voice.Events.Add(new TemplateEvent(project) { Tick = 288, Kind = TemplateEventKind.PitchBend, Value = 8191 });
                ValueCurve curve = new(project) { Target = MidiValueTarget.ControlChange(1) };
                curve.Points.Add(new CurvePoint(project, 0, 0));
                curve.Points.Add(new CurvePoint(project, 64, 12));
                voice.Curves.Add(curve);
            }
        }
        EventInstrumentUsage usage = new(project) { EventInstrumentId = instrument.Id };
        project.EventInstrumentUsages.Add(usage);
        long gate = expanded ? instrument.TemplateLengthTicks * loops : complex ? 960 : 720;
        long spacing = scenario == "invalid" ? 4 : complex ? 1024 : Math.Max(1024, gate + 128);
        LogicalTrack track = new(project) { Name = "Logical A", EventInstrumentUsageId = usage.Id };
        Segment segment = new(project) { LengthTicks = checked(count * spacing + gate + 1) };
        track.Segments.Add(segment);
        project.Tracks.Add(track);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
        for (int i = 0; i < count; i++)
            segment.Notes.Add(new LogicalNote(project)
            {
                StartTick = i * spacing + instrument.PreRollTicks,
                LengthTicks = gate, Note = scenario == "invalid" ? 60 : 48 + i % 24,
                Velocity = 64 + i % 63
            });
        if (scenario == "shared" || complex)
        {
            LogicalTrack sibling = new(project) { Name = "Logical B", EventInstrumentUsageId = usage.Id };
            Segment siblingSegment = new(project) { ProjectStartTick = 128, LengthTicks = segment.LengthTicks };
            siblingSegment.Notes.Add(new LogicalNote(project)
            {
                StartTick = instrument.PreRollTicks, LengthTicks = gate, Note = 72, Velocity = 79
            });
            sibling.Segments.Add(siblingSegment);
            project.Tracks.Add(sibling);
            project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, sibling.Id));
        }
        if (scenario == "mixed")
        {
            MidiChannelRoot root = new(project) { Name = "Inline fixed root", RoutingMode = MidiChannelRootRoutingMode.Fixed,
                FixedZeroBasedPort = 2, FixedZeroBasedChannel = 3, ChannelMode = MidiChannelMode.Melodic };
            project.MidiChannelRoots.Add(root);
            for (int i = 0; i < 2; i++)
            {
                PureMidiTrack pure = new(project) { Name = "Inline Pure " + i, MidiChannelRootId = root.Id };
                MidiSegment direct = new(project) { LengthTicks = i == 0 ? segment.LengthTicks : 600 };
                pure.Segments.Add(direct); project.PureMidiTracks.Add(pure);
                project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, pure.Id));
                direct.Notes.Add(new(project) { StartTick = i * 400, LengthTicks = 2000, Key = 60,
                    NoteOnVelocity = 97 + i, NoteOffVelocity = 37 + i, NoteOnOrder = 3, NoteOffOrder = 9 });
                direct.ChannelEvents.Add(new(project) { Tick = 80 + i * 20, Kind = DirectMidiChannelEventKind.ControlChange,
                    Data1 = 11, Data2 = 40 + i, Order = 2 });
                if (i == 1)
                {
                    direct.ChannelEvents.Add(new(project) { Tick = 120, Kind = DirectMidiChannelEventKind.PitchBend,
                        Data1 = 65, Data2 = 63, Order = 5 });
                    direct.OpaqueEvents.Add(new(project) { Tick = 40, Kind = OpaqueMidiEventKind.SystemExclusive,
                        Payload = [0x43, 0x10, 0x4c, 0x08, 0x03, 0x07, 0x00, 0xf7], Order = 1 });
                    direct.OpaqueEvents.Add(new(project) { Tick = 80, Kind = OpaqueMidiEventKind.Meta,
                        MetaType = 1, Payload = Encoding.UTF8.GetBytes("retained text"), Order = 6 });
                }
            }
        }
        return new(project, track, segment);
    }

    public static string Digest(CanonicalCompiledResult result)
    {
        using HashStream stream = new();
        using BufferedStream buffer = new(stream, 65_536);
        using BinaryWriter writer = new(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write("midora-logical-compiled-oracle-v1");
        writer.Write(result.IsConsumable); writer.Write(result.IsPartial);
        writer.Write((int?)result.FailureStage ?? -1); writer.Write(result.Fingerprint);
        writer.Write(result.TicksPerQuarterNote); writer.Write(result.TotalEventCount); writer.Write(result.TotalNoteOnEventCount);
        CompilationContextSummary context = result.Context;
        writer.Write((int)context.Purpose); writer.Write(context.StartTick);
        writer.Write(context.RequestedEndTick ?? -1); writer.Write(context.EndTick); writer.Write((int)context.EndTickSource);
        writer.Write(context.IncludesAllTracks); writer.Write(context.IncludesAllSubVoices);
        writer.Write(context.TreatWarningsAsErrors); writer.Write(context.CollectDebugDiagnostics);
        foreach (MidoraId id in context.IncludedTrackIds) writer.Write(id.Value);
        writer.Write(-1L);
        foreach (MidoraId id in context.IncludedSubVoiceIds) writer.Write(id.Value);
        writer.Write(-1L);
        CompilationStatistics statistics = result.Statistics;
        writer.Write(statistics.SourceTrackCount); writer.Write(statistics.ExpandedInstanceCount);
        writer.Write(statistics.EventCount); writer.Write(statistics.PeakChannelUnitCount);
        writer.Write(statistics.ExpandedSegmentCount); writer.Write(statistics.ParticipatingEventInstrumentCount);
        writer.Write(statistics.ParticipatingSubVoiceCount); writer.Write(statistics.UsedPortCount);
        writer.Write(statistics.NoteOnEventCount); writer.Write(statistics.ReservedMidiRootUnitCount);
        writer.Write(statistics.AllocatedMidiRootUnitCount); writer.Write(statistics.LogicalPeakChannelUnitCount);
        writer.Write(statistics.ResourceShortage is not null);
        if (statistics.ResourceShortage is { } shortage)
        {
            writer.Write(shortage.Range.StartTick); writer.Write(shortage.Range.EndTick);
            writer.Write(shortage.RequestedChannelUnitCount); writer.Write(shortage.AvailableChannelUnitCount);
            WriteIds(shortage.TrackIds); WriteIds(shortage.SegmentIds); WriteIds(shortage.LogicalNoteIds);
            WriteIds(shortage.EventInstrumentIds); WriteIds(shortage.SubVoiceIds);
        }
        long events = 0;
        if (result.EndTick > result.StartTick)
        {
            foreach (CanonicalMidiEventPage page in result.QueryEventPages(result.StartTick, result.EndTick))
            foreach (CanonicalMidiEvent item in page.Items) { WriteEvent(writer, item); events++; }
        }
        else foreach (CanonicalMidiEvent item in result.Events) { WriteEvent(writer, item); events++; }
        if (events != result.TotalEventCount) throw new InvalidDataException($"Incomplete formal event enumeration: {events}/{result.TotalEventCount}.");
        writer.Write(result.Allocations.Length);
        foreach (ChannelUnitAllocation allocation in result.Allocations) writer.Write(JsonSerializer.Serialize(allocation));
        writer.Write(result.Diagnostics.Count);
        foreach (CompilerDiagnostic diagnostic in result.Diagnostics)
        {
            writer.Write(diagnostic.Code); writer.Write((int)diagnostic.Severity);
            writer.Write(diagnostic.Message); WriteSource(writer, diagnostic.Source);
        }
        writer.Write(result.SmfTracks.Length);
        foreach (CanonicalSmfTrackDescriptor descriptor in result.SmfTracks) writer.Write(JsonSerializer.Serialize(descriptor));
        writer.Write(result.Conductor.Tempos.Length);
        foreach (CanonicalTempo tempo in result.Conductor.Tempos) writer.Write(JsonSerializer.Serialize(tempo));
        writer.Write(result.Conductor.TimeSignatures.Length);
        foreach (var signature in result.Conductor.TimeSignatures) writer.Write(JsonSerializer.Serialize(signature));
        writer.Write(result.Conductor.KeySignatures.Length);
        foreach (var signature in result.Conductor.KeySignatures) writer.Write(JsonSerializer.Serialize(signature));
        writer.Write(result.Conductor.Markers.Length);
        foreach (var marker in result.Conductor.Markers) writer.Write(JsonSerializer.Serialize(marker));
        writer.Write(JsonSerializer.Serialize(result.Conductor.EndMarker));
        writer.Flush(); buffer.Flush();
        return stream.Finish();

        void WriteIds(ReadOnlySpan<MidoraId> ids)
        {
            foreach (MidoraId id in ids) writer.Write(id.Value);
            writer.Write(-1L);
        }
    }

    public static (string Digest, long EventCount) QueryDigest(CanonicalCompiledResult result, long start, long end)
    {
        using HashStream stream = new();
        using BufferedStream buffer = new(stream, 65_536);
        using BinaryWriter writer = new(buffer, Encoding.UTF8, leaveOpen: true);
        long count = 0;
        foreach (CanonicalMidiEventPage page in result.QueryEventPages(start, end))
        foreach (CanonicalMidiEvent item in page.Items) { WriteEvent(writer, item); count++; }
        writer.Flush(); buffer.Flush();
        return (stream.Finish(), count);
    }

    public static string ConsumerDigest(CanonicalCompiledResult result, Action<string>? inspect = null)
    {
        // QueryMidiRenderEventPages is only the deferred backing stream, not a whole
        // result reader. Normalize both physical layouts before freezing this small oracle.
        if (result.TotalEventCount > 100_000) throw new ArgumentOutOfRangeException(nameof(result), "Small consumer oracle only.");
        using HashStream stream = new();
        using BufferedStream buffer = new(stream, 65_536);
        using BinaryWriter writer = new(buffer, Encoding.UTF8, leaveOpen: true);
        Write("midora-logical-mixed-consumers-v1");
        List<CanonicalMidiRenderEvent> render = result.Events.ToArray().Select(item => new CanonicalMidiRenderEvent(
            item.Tick, item.ZeroBasedPort, item.Message, item.Source.TrackId,
            item.Source.Origin == SourceOrigin.MidiChannelRootLifecycle ? item.Source.MidiChannelRootId : item.Source.TrackId,
            item.Role, item.StableOrder, item.SmfTrackOrder, item.SmfEventOrder, item.Source.DirectMidiObjectId)).ToList();
        foreach (CanonicalMidiRenderEventPage page in result.QueryMidiRenderEventPages(result.StartTick, result.EndTick, true)) render.AddRange(page.Items);
        render.Sort(CompareRender);
        foreach (CanonicalMidiRenderEvent item in render) Write(JsonSerializer.Serialize(item));
        Write("smf");
        foreach (CanonicalSmfTrackDescriptor descriptor in result.SmfTracks)
        {
            Write(JsonSerializer.Serialize(descriptor));
            foreach (var page in result.QuerySmfTrackChannelEventPages(descriptor.ExportTrackId))
            foreach (var item in page.Items) Write(JsonSerializer.Serialize(item));
            Write("opaque");
            foreach (var page in result.QuerySmfTrackOpaqueEventPages(descriptor.ExportTrackId))
            foreach (var item in page.Items) Write(JsonSerializer.Serialize(item));
        }
        Write("audio-metadata");
        foreach (var fragment in result.PureMidiAudioFragments) Write(JsonSerializer.Serialize(fragment));
        foreach (var preset in result.PureMidiPresetReferences) Write(JsonSerializer.Serialize(preset));
        foreach (var mode in result.ChannelModeSystemExclusiveEvents) Write(JsonSerializer.Serialize(mode));
        writer.Flush(); buffer.Flush();
        return stream.Finish();

        void Write(string item) { writer.Write(item); inspect?.Invoke(item); }
    }

    private static int CompareRender(CanonicalMidiRenderEvent x, CanonicalMidiRenderEvent y)
    {
        int c = x.Tick.CompareTo(y.Tick); if (c != 0) return c;
        // This probe is also compiled against frozen assemblies. Use an independent
        // integer ranking for the pre-cut context and prepared wheel (12.11.3/5).
        static int WirePosition(CanonicalMidiRenderEvent e)
        {
            if (e.Role == CanonicalEventRole.RangeRestore) return -1;
            if (e.Message.MessageType == MidiMessageType.PitchWheelChange
                && e.Role is CanonicalEventRole.InitialState or CanonicalEventRole.PitchBend or CanonicalEventRole.LogicalParameter)
                return 90 + (int)e.Role;
            return (int)e.Role * 10 - (e.Role == CanonicalEventRole.LogicalParameter ? 1 : 0);
        }
        c = WirePosition(x).CompareTo(WirePosition(y)); if (c != 0) return c;
        c = x.ZeroBasedPort.CompareTo(y.ZeroBasedPort); if (c != 0) return c;
        c = x.Message.ChannelNumber.CompareTo(y.Message.ChannelNumber); if (c != 0) return c;
        c = x.SmfTrackOrder.CompareTo(y.SmfTrackOrder); if (c != 0) return c;
        if (x.Role == CanonicalEventRole.DirectMidi && y.Role == CanonicalEventRole.DirectMidi)
        { c = x.SmfEventOrder.CompareTo(y.SmfEventOrder); if (c != 0) return c; }
        c = x.StableOrder.CompareTo(y.StableOrder); if (c != 0) return c;
        c = x.TrackId.CompareTo(y.TrackId); if (c != 0) return c;
        c = x.StableObjectId.CompareTo(y.StableObjectId); if (c != 0) return c;
        return x.Message.PackedValue.CompareTo(y.Message.PackedValue);
    }

    private static void WriteEvent(BinaryWriter writer, CanonicalMidiEvent item)
    {
        writer.Write(item.Tick); writer.Write(item.ZeroBasedPort); writer.Write(item.ZeroBasedChannel);
        writer.Write(item.Message.Byte0); writer.Write(item.Message.Byte1); writer.Write(item.Message.Byte2);
        writer.Write(item.Message.Length);
        writer.Write((int)item.Role); writer.Write(item.StableOrder); writer.Write(item.SemanticTargetKey);
        writer.Write(item.SemanticGroup); WriteSource(writer, item.Source);
        writer.Write(item.ExportTrackId.Value); writer.Write(item.SmfTrackOrder); writer.Write(item.SmfEventOrder);
    }

    private static void WriteSource(BinaryWriter writer, SourceReference s)
    {
        writer.Write(s.TrackId.Value); writer.Write(s.SegmentId.Value); writer.Write(s.LogicalNoteId.Value);
        writer.Write(s.EventInstrumentId.Value); writer.Write(s.SubVoiceId.Value); writer.Write(s.SourceEventId.Value);
        writer.Write(s.Tick); writer.Write(s.LogicalParameterId.Value); writer.Write(s.LogicalParameterMappingId.Value);
        writer.Write(s.MappingStepId.Value); writer.Write(s.MappingFunctionId.Value); writer.Write(s.ValueCurveId.Value);
        writer.Write(s.EnvelopeId.Value); writer.Write((int)s.Origin); writer.Write(s.MidiChannelRootId.Value);
        writer.Write(s.PureMidiTrackId.Value); writer.Write(s.MidiSegmentId.Value); writer.Write(s.DirectMidiObjectId.Value);
        writer.Write(s.ExportTrackId.Value); writer.Write(s.EventInstrumentUsageId.Value);
    }

    private sealed class HashStream : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset());
        public override void Write(byte[] buffer, int offset, int count) => _hash.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _hash.AppendData(buffer);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
    }
}
