using Midora.Application.MusicClipboard;
using Midora.Domain;
using Midora.Compiler;
using Midora.MidiExport;
using Midora.Persistence;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LogicalTimingMappingsAreInspectedOncePerDependencyWithoutRewriting(bool keep)
    {
        using Song a = new(960), b = new();
        var src = Populate(a);
        src.Function.Body = "value + context.TemplateTick / 120";
        src.Function.DeclaredContextFields.Clear();
        src.Function.DeclaredContextFields.Add("TemplateTick");
        src.Chain.IsEnabled = true;
        src.Chain.Add(new(a.Project) { Source = MappingSource.GateLength, Operation = MappingOperation.Add });
        src.Chain.Add(new(a.Project) { Source = MappingSource.ProjectTick, IsEnabled = false });
        var unused = new CSharpMappingFunction(a.Project) { Name = "Later", Body = "value + context.SegmentLocalTick" };
        unused.DeclaredContextFields.Add("SegmentLocalTick");
        a.Instrument.MappingFunctions.Add(unused);
        var sibling = AddShared(a, "Shared", 1);
        var seen = Share(a, Header(false, sibling.Id), a.Project.Tracks[0].Id, sibling.Id);
        MusicPasteRequest Start() => new(b.Doc, Header(false), seen, 0,
            mode: keep ? MusicTimingMode.KeepTicks : MusicTimingMode.PreserveBeats);
        long next = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => Start().Prepare(_slot));
        Assert.ThrowsAny<OperationCanceledException>(() => Start().Prepare(_slot, confirmTiming: _ => false));
        Assert.False(b.Doc.CanUndo);
        Assert.Equal(next, b.Project.NextStableId);
        int calls = 0;
        using var edit = Start().Prepare(_slot, confirmTiming: r =>
        {
            calls++;
            var risks = r.Structure!;
            Assert.Equal(2, risks.ActiveTimeSources);
            Assert.Equal(2, risks.PotentialTimeSources);
            Assert.Contains(risks.Examples, e => e.Contains("Later"));
            Assert.True(_slot.Clear(seen));
            return true;
        });
        edit.Commit(b.Doc);
        Assert.Equal(1, calls);
        Assert.Equal(3, b.Project.EventInstruments.Count);
        var copy = b.Project.EventInstruments.Last();
        Assert.Equal(src.Function.Body, copy.MappingFunctions.First().Body);
        Assert.Equal(keep ? 192 : 96, copy.LoopEndTick);
        Assert.Equal(copy.MappingFunctions.First().Id, copy.ParameterMappings.Single().Steps.Single().MappingFunctionId);
        b.Doc.Undo();
        b.Doc.Redo();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void LogicalTimingStageBoundariesReleaseAndLoopMembershipAreReviewedTogether()
    {
        using Song a = new(960), b = new();
        var src = Populate(a);
        a.Instrument.LoopStartTick = 0;
        a.Instrument.LoopEndTick = 2;
        a.Instrument.PreRollTicks = 1;
        src.Envelope.AttackTicks = 1;
        src.Envelope.DecayTicks = 2;
        src.Envelope.ReleaseTicks = 1;
        Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id);
        using var paste = Request(b, Structure(b, Kind.EventInstrument)).Prepare(_slot, confirmTiming: r =>
        {
            Assert.Equal(1, r.Structure!.InstantStages);
            Assert.Equal(0, r.Structure.LostPreRolls);
            Assert.Equal(1, r.Structure.LoopChanges);
            return true;
        });
        paste.Commit(b.Doc);
        var copy = b.Project.EventInstruments.Last();
        var e = copy.Envelopes.Single();
        Assert.Equal((1L, 0L, 2L, 1L, 1L), (e.DelayTicks, e.AttackTicks, e.HoldTicks, e.DecayTicks, e.ReleaseTicks));
        Assert.Equal(1, copy.PreRollTicks);
        Assert.Equal(1, copy.LoopEndTick);
        Assert.Equal(1, copy.SubVoices.Single().Events.Single().Tick);
        Assert.Equal(5, copy.SubVoices.Single().Events.Single().LengthTicks);
    }

    [Theory]
    [InlineData(0, 480)]
    [InlineData(1, 480)]
    [InlineData(2, 480)]
    [InlineData(3, 480)]
    [InlineData(4, 480)]
    [InlineData(5, 240)]
    public void LogicalTimingRefusesAmbiguousOrCollapsedTemplatesAndCanRetryUntouched(int reason, int target)
    {
        using Song a = new(960), b = new(target);
        a.Instrument.RequiresChannelIsolation = true;
        a.Instrument.TemplateLengthTicks = 10;
        switch (reason)
        {
            case 0:
                a.Instrument.LoopStartTick = 1;
                a.Instrument.LoopEndTick = 2;
                break;
            case 1:
                a.Voice.Events.Add(TemplateEvent.Note(a.Project, 9, 1, 60, 100));
                break;
            case 2:
                var curve = new ValueCurve(a.Project) { Target = MidiValueTarget.PitchBend };
                curve.Points.Add(new(a.Project, 2, 20, CurveInterpolation.Linear));
                curve.Points.Add(new(a.Project, 1, 40, CurveInterpolation.Step));
                a.Voice.Curves.Add(curve);
                break;
            case 3:
                AddGroup(a, true);
                a.Voice.Events.Add(TemplateEvent.Program(a.Project, 4, 9));
                break;
            case 4:
                AddGroup(a, true);
                a.Voice.Events.Add(TemplateEvent.Bank(a.Project, 4, null, 9));
                break;
            default:
                a.Instrument.TemplateLengthTicks = 1;
                break;
        }
        var seen = Share(a, Header(false), a.Project.Tracks[0].Id);
        b.Edit();
        b.Doc.Undo();
        long next = b.Project.NextStableId;
        var ex = Assert.Throws<InvalidOperationException>(() => Request(b, Header(false))
            .Prepare(_slot, confirmTiming: _ => throw new Exception("Must fail before confirmation.")));
        Assert.Contains("Keep Original Ticks", ex.Message);
        Assert.True(b.Doc.CanRedo);
        Assert.Equal(next, b.Project.NextStableId);
        Assert.Single(b.Project.Tracks);
        Assert.Equal(2, b.Project.EventInstruments.Count);
        Assert.Equal(seen, _slot.Query());
        using var paste = new MusicPasteRequest(b.Doc, Header(false), seen, 0, mode: MusicTimingMode.KeepTicks).Prepare(_slot);
        paste.Commit(b.Doc);
        Assert.Equal(a.Instrument.LoopStartTick, b.Project.EventInstruments.Last().LoopStartTick);
        Assert.Equal(a.Voice.Events.Count, b.Project.EventInstruments.Last().SubVoices[0].Events.Count);
    }

    [Theory]
    [InlineData(240, 0, true)]
    [InlineData(480, 1, false)]
    public void LogicalTimingPreservesUnpairedDraftLoopAndReviewsPreRoll(int tpqn, int expectedPreRoll, bool warn)
    {
        using Song a = new(960), b = new(tpqn);
        a.Instrument.RequiresChannelIsolation = true;
        a.Instrument.LoopStartTick = 16;
        a.Instrument.PreRollTicks = 1;
        Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id);
        using var paste = Request(b, Structure(b, Kind.EventInstrument)).Prepare(_slot, confirmTiming: r =>
        {
            Assert.Equal(1, r.Structure!.LostPreRolls);
            return true;
        });
        Assert.Equal(warn, paste.Timing!.NeedsConfirmation);
        paste.Commit(b.Doc);
        var copy = b.Project.EventInstruments.Last();
        Assert.Equal(expectedPreRoll, copy.PreRollTicks);
        Assert.Equal(16 * tpqn / 960, copy.LoopStartTick);
        Assert.Null(copy.LoopEndTick);
    }

    [Fact]
    public void LogicalTimingNewTemplateCollisionsPreserveSourceGroupsAndReindexWrappers()
    {
        using Song a = new(960), b = new();
        a.Voice.Events.Add(TemplateEvent.Note(a.Project, 2, 6, 60, 90));
        a.Voice.Events.Add(TemplateEvent.ControlChange(a.Project, 2, 11, 22));
        a.Voice.Events.Add(TemplateEvent.Note(a.Project, 1, 8, 60, 80));
        a.Voice.Events.Add(TemplateEvent.Note(a.Project, 1, 6, 60, 81));
        a.Voice.Events.Add(TemplateEvent.ControlChange(a.Project, 1, 11, 11));
        AddGroup(a, true);
        Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        using var paste = Request(b, Structure(b, Kind.SubVoice)).Prepare(_slot, confirmTiming: r =>
        {
            Assert.Equal(1, r.Structure!.TemplateNotes);
            Assert.Equal(1, r.Structure.TemplateEvents);
            Assert.Equal(0, r.LostWrappers);
            return true;
        });
        paste.Commit(b.Doc);
        var voice = Live(b).SubVoices.Last();
        Assert.Equal([22, 80, 81], voice.Events.Where(e => e.Tick == 1).Select(e => e.Value));
        Assert.True(InstrumentChangeResolver.TryRead(voice, voice.InstrumentChanges.Values.Single(), out _));
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void LogicalTimingVoiceExpansionMinimalAndAtomicWithOmittedRoute(int length, bool extend)
    {
        using Song a = new(), b = new(960);
        Populate(a);
        a.Voice.Events.Clear();
        a.Voice.Events.Add(TemplateEvent.ControlChange(a.Project, 10, 11, 17));
        b.Instrument.RequiresChannelIsolation = true;
        b.Instrument.TemplateLengthTicks = length;
        b.Instrument.LoopStartTick = 0;
        b.Instrument.LoopEndTick = 16;
        AddShared(b, "Second track", 1);
        Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        var target = Structure(b, Kind.SubVoice);
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, target).Prepare(_slot, confirmTiming: _ => false));
        Assert.Same(b.Instrument, Live(b));
        Assert.False(b.Doc.CanUndo);
        int calls = 0;
        using var paste = Request(b, target).Prepare(_slot, confirmTiming: r =>
        {
            calls++;
            Assert.Equal(1, r.Structure!.Dependencies!.OmittedRoutes);
            Assert.Equal(extend ? new MusicTemplateExpansion("First", 20, 21, 1, 2) : null, r.Structure.Expansion);
            return true;
        });
        Assert.Equal(1, calls);
        Assert.Same(b.Instrument, Live(b));
        paste.Commit(b.Doc);
        Assert.Equal(21, Live(b).TemplateLengthTicks);
        Assert.Equal(16, Live(b).LoopEndTick);
        Assert.Equal(20, Live(b).SubVoices.Last().Events.Single().Tick);
        b.Doc.Undo();
        Assert.Same(b.Instrument, Live(b));
        Assert.Equal(length, Live(b).TemplateLengthTicks);
        Assert.Single(Live(b).SubVoices);
        b.Doc.Redo();
        Assert.Equal(21, Live(b).TemplateLengthTicks);
    }

    [Theory]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    public void LogicalTimingLanePagesUseSourceOrderCropPhaseAndNoInferredBinding(int count)
    {
        using Song a = new(960), b = new();
        a.Segment.ContentOffsetTick = 3;
        a.Segment.ProjectStartTick = 99;
        a.Segment.LengthTicks = count + 10;
        var lane = AddLane(a, Define(a));
        // Reverse storage order. At o=-3, Q(-3)=-2; u=0,1,2 -> 0,1,1.
        for (int i = count - 1; i >= 0; --i)
            lane.Points.Add(new(a.Project, i, i % 128, CurveInterpolation.Step));
        var dest = Define(b);
        var seen = Share(a, Pieces(a.Segment.Id), a.Segment.Id);
        int pairs = 0;
        using var paste = new MusicPasteRequest(b.Doc, Pieces(b.Project.Tracks[0].Id), seen, 100)
            .Prepare(_slot, chooseParameter: _ => { pairs++; return dest.Id; }, confirmTiming: _ => true);
        paste.Commit(b.Doc);
        Assert.Equal(1, pairs);
        var copy = b.Project.Tracks[0].Segments.Last();
        Assert.Equal(100, copy.ProjectStartTick);
        Assert.Equal(2, copy.ContentOffsetTick);
        var actual = Assert.Single(copy.ParameterLanes);
        Assert.Equal(dest.Id, actual.ParameterId);
        var expected = Enumerable.Range(0, count)
            .GroupBy(i => (long)Math.Round((i - 3) / 2m, MidpointRounding.AwayFromZero) + 2)
            .ToDictionary(g => g.Key, g => (double)(g.Max() % 128));
        Assert.Equal(count - expected.Count, paste.Timing!.DroppedEvents);
        Assert.Equal(expected.Count, actual.Points.Count);
        foreach (var p in actual.Points)
        {
            Assert.True(expected.Remove(p.Tick, out var value));
            Assert.Equal(value, p.Value);
            Assert.Equal(CurveInterpolation.Step, p.Interpolation);
        }
        Assert.Empty(expected);
    }

    [Fact]
    public void LogicalTimingCancellationStorageFailureAndStaleSelectionAreAtomic()
    {
        using Song a = new(960), b = new();
        var p = Define(a);
        var lane = AddLane(a, p);
        a.Instrument.TemplateLengthTicks = a.Segment.LengthTicks = 4200;
        for (int i = 0; i < 4097; ++i)
        {
            lane.Points.Add(new(a.Project, i, i % 128, CurveInterpolation.Step));
            a.Voice.Events.Add(TemplateEvent.ControlChange(a.Project, i, 11, i % 128));
        }
        var seen = Share(a, Header(false), a.Project.Tracks[0].Id);
        long next = b.Project.NextStableId;
        void Pristine(BoundedEditResources r)
        {
            Assert.Equal(0, r.WorkingBytes + r.ResidentBytes + r.SpillBytes);
            Assert.Equal(seen, _slot.Query());
            Assert.Equal(next, b.Project.NextStableId);
            Assert.Single(b.Project.Tracks);
            Assert.Equal(2, b.Project.EventInstruments.Count);
            Assert.False(b.Doc.CanUndo);
        }
        var tiny = new BoundedEditResources(new(maximumResidentBytes: 0, maximumSpillBytes: 1), _paths.CompilerRunsDirectory);
        using (BulkEditPreparationContext.Enter(resources: tiny))
        {
            Assert.Contains("budget", Assert.Throws<InvalidOperationException>(() =>
                Request(b, Header(false)).Prepare(_slot)).Message);
            Pristine(tiny);
        }
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0, pageRecordCount: 64), _paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, Header(false)).Prepare(_slot, cancel.Token,
            new CancelProjected(cancel)));
        Assert.True(resources.PeakSpillBytes > 0);
        Pristine(resources);
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, Header(false)).Prepare(_slot, confirmTiming: r =>
        {
            Assert.Equal(2048, r.Structure!.TemplateEvents);
            Assert.Equal(4096, r.DroppedEvents);
            Assert.Equal(5, r.Structure.Examples.Count);
            return false;
        }));
        Pristine(resources);
        var stale = Request(b, Header(false));
        Assert.True(_slot.Clear(seen));
        Assert.Throws<InvalidOperationException>(() => stale.Prepare(_slot));
        Assert.False(b.Doc.CanUndo);
    }

    [Fact]
    public async Task LogicalTimingMatchesIndependentTargetSourceCanonicalAndMidiAfterRedoAndReopen()
    {
        using Song b = new(960), expected = new(960);
        static void Fill(MidoraProject project, EventInstrument host, Segment segment, bool target)
        {
            host.RequiresChannelIsolation = true;
            host.TemplateLengthTicks = target ? 960 : 480;
            host.PreRollTicks = target ? 16 : 8;
            host.LoopStartTick = target ? 240 : 120;
            host.LoopEndTick = target ? 720 : 360;
            var voice = host.SubVoices.Single();
            voice.Events.Add(TemplateEvent.Note(project, 0, target ? 720 : 360, 60, 100));
            voice.Events.Add(TemplateEvent.ControlChange(project, target ? 360 : 180, 10, 70));
            var parameter = new LogicalParameterDefinition(project)
                { Name = "Expression", Type = LogicalParameterType.Integer, Maximum = 127 };
            host.LogicalParameters.Add(parameter);
            host.ParameterMappings.Add(new(project) { ParameterId = parameter.Id,
                SubVoiceId = voice.Id, Target = MidiValueTarget.ControlChange(11) });
            segment.LengthTicks = target ? 3840 : 1920;
            segment.Notes.Add(new LogicalNote(project) { Note = 60, Velocity = 90,
                StartTick = target ? 96 : 48, LengthTicks = target ? 1440 : 720 });
            var lane = new LogicalParameterLane(project) { ParameterId = parameter.Id };
            lane.Points.Add(new(project, target ? 96 : 48, 100, CurveInterpolation.Step));
            segment.ParameterLanes.Add(lane);
        }
        using (Song a = new())
        {
            Fill(a.Project, a.Instrument, a.Segment, false);
            Share(a, Header(false), a.Project.Tracks[0].Id);
        }
        var definition = EventInstrumentLibrary.Create(expected.Project, "First Copy 1");
        var logical = new LogicalTrack(expected.Project) { Name = "Track" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(expected.Project, logical, definition.Id);
        logical.Segments.Add(new(expected.Project));
        Fill(expected.Project, definition, logical.Segments.Single(), true);
        using var compiler = new MidoraCompiler();
        var reference = compiler.CompileFull(expected.Project);
        Assert.True(reference.IsConsumable);
        byte[] smf = Encode(expected.Project);
        byte[] Encode(MidoraProject project)
        {
            var compiled = compiler.CompileFull(project, new CompilationRequest { Purpose = CompilationPurpose.MidiExport });
            Assert.True(compiled.IsConsumable);
            var layouts = compiled.Allocations.ToArray().Where(a => a.MidiChannelRootId == default)
                .GroupBy(a => a.TrackId).Select(g => new MidiExportLogicalTrackLayout(g.Key, g
                    .Select(a => new MidiExportChannelUnit(a.ZeroBasedPort, a.ZeroBasedChannel))
                    .Distinct().ToDictionary(unit => unit, unit => $"Port {unit.ZeroBasedPort + 1} / Channel {unit.ZeroBasedChannel + 1}")));
            var result = CanonicalMidiFileExporter.EncodeWholeProject(new()
            { CompiledResult = compiled, ConductorTrackName = project.Metadata.ProjectName, LogicalTracks = layouts.ToArray() });
            Assert.True(result.Succeeded);
            return result.FileBytes;
        }
        static CanonicalMidiEvent[] Events(CanonicalCompiledResult result) =>
            result.QueryEventPages(result.StartTick, result.EndTick).SelectMany(p => p.Items).ToArray();
        void Check(MidoraProject project)
        {
            var actual = compiler.CompileFull(project);
            Assert.True(actual.IsConsumable);
            Assert.Equal(Events(reference).Select(e => (e.Tick, e.Message, e.Role)), Events(actual).Select(e => (e.Tick, e.Message, e.Role)));
            Assert.Contains(Events(actual), e => e.Source.TrackId == project.Tracks.Last().Id &&
                e.Source.SegmentId == project.Tracks.Last().Segments.Single().Id);
            Assert.Equal(Events(b.Doc.Compilation.LastAttempt), Events(actual));
            Assert.Equal(smf, Encode(project));
        }
        Insert(b, Header(false), 999);
        Check(b.Project);
        b.Doc.Undo();
        b.Doc.Redo();
        Check(b.Project);
        var packages = new MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "logical-converted.midora");
        await new ProjectPersistenceCoordinator(b.Doc, packages).SaveProjectAsync(path);
        await using var reopened = await packages.OpenAsync(path);
        Check(reopened.Project);
    }
}
