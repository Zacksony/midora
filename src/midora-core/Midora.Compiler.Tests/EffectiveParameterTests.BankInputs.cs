using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string BankConflict = "MIDORA1278";

    private static MidiValueTarget BankTarget(int number) =>
        number == 0 ? MidiValueTarget.BankMsb : MidiValueTarget.BankLsb;

    private static void SetBank(MidiInitialState state, int cc, int? value)
    {
        if (cc == 0) state.BankMsb = value;
        else state.BankLsb = value;
    }

    private static TemplateEvent BankPoint(Score f, int cc, long tick, int value) =>
        TemplateEvent.Bank(f.Project, tick, cc == 0 ? value : null, cc == 32 ? value : null);

    [Theory]
    [InlineData("reset", 0, 0)]
    [InlineData("reset", 32, 7)]
    [InlineData("project", 0, 9)]
    [InlineData("project", 32, 7)]
    [InlineData("instrument", 0, 0)]
    [InlineData("instrument", 32, 9)]
    [InlineData("voice", 0, 7)]
    [InlineData("voice", 32, 9)]
    public void ConflictingBankFieldsAreDefinitionErrorsEvenBeforeAnyTrigger(string owner, int cc, int ordinary)
    {
        using Score f = new();
        f.Track.Segments.Clear();
        var state = owner switch
        {
            "reset" => f.Project.GlobalResetDefaults,
            "project" => f.Project.GlobalInitialState,
            "instrument" => f.Instrument.InitialState,
            _ => f.Voice.InitialState
        };
        SetBank(state, cc, ordinary == 0 ? 0 : 7);
        state.Controllers[cc] = ordinary;
        if (owner != "voice") SetBank(f.Voice.InitialState, cc, 11);
        var d = Failure(f.Compiler.CompileFull(f.Project), BankConflict);
        Assert.Contains($"CC{cc}", d.Message);
        Assert.Contains(cc == 0 ? "MSB" : "LSB", d.Message);
        Assert.Equal(owner == "voice" ? f.Voice.Id : default, d.Source.SubVoiceId);
        Assert.Equal(owner is "instrument" or "voice" ? f.Instrument.Id : default, d.Source.EventInstrumentId);
        Assert.Equal(owner == "reset" ? SourceOrigin.ProjectResetDefaults : SourceOrigin.MergedInitialState, d.Source.Origin);
        SetBank(state, cc, null);
        Assert.True(f.Compiler.CompileIncremental(f.Project, new()).IsConsumable);
        Assert.Equal(ordinary, state.Controllers[cc]);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(32, true)]
    [InlineData(0, false)]
    [InlineData(32, false)]
    public void OnlyTheWinnersSurviveAcrossBankSpellingAndLifecycleBoundaries(int cc, bool ccWins)
    {
        using Score f = new();
        var lower = f.Project.GlobalInitialState;
        var upper = f.Voice.InitialState;
        SetBank(ccWins ? lower : upper, cc, 7);
        (ccWins ? upper : lower).Controllers[cc] = 9;
        f.Project.GlobalResetDefaults.Controllers[cc] = 31;
        f.Voice.Events.Add(BankPoint(f, cc, 8, 70));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 11, cc, 73));
        f.Check(result =>
        {
            Assert.Equal([(0L, ccWins ? 9 : 7), (8L, 70), (11L, 73)],
                Cc(result, cc).Select(e => (e.Tick, (int)e.Message.Byte2)));
            var resets = result.Events.ToArray().Where(e => e.Role == CanonicalEventRole.Reset
                && e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == cc).ToArray();
            Assert.Equal([0L, result.EndTick], resets.Select(e => e.Tick));
            Assert.All(resets, e => Assert.Equal(31, e.Message.Byte2));
        });
        Assert.Equal(9, (ccWins ? upper : lower).Controllers[cc]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(32, true)]
    [InlineData(32, false)]
    public void DiscreteBankCollisionReportsBothPointsEvenWhenMappedAway(int cc, bool reverse)
    {
        using Score f = new();
        var point = TemplateEvent.ControlChange(f.Project, 12, cc, 7);
        var bank = TemplateEvent.Bank(f.Project, 12, 7, 7);
        f.Voice.Events.AddRange(reverse ? [point, bank] : [bank, point]);
        f.Map(BankTarget(cc), 5);
        var failed = f.Compiler.CompileFull(f.Project);
        Assert.False(failed.IsConsumable);
        var errors = failed.Diagnostics.Where(d => d.Code == BankConflict).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.All(errors, d =>
        {
            Assert.Equal(12, d.Source.Tick);
            Assert.Equal(f.Voice.Id, d.Source.SubVoiceId);
            Assert.Equal(SourceOrigin.TemplateEvent, d.Source.Origin);
            Assert.Contains($"CC{cc}", d.Message);
        });
        Assert.Equal([point.Id, bank.Id], errors.Select(d => d.Source.SourceEventId));
        f.Voice.Events.Remove(point);
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 13, cc, 7));
        f.Check(r => Assert.Equal(5, Assert.Single(Cc(r, cc)).Message.Byte2));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(32, false)]
    public void LogicalBankAliasesAreNotTwoConsecutiveSteps(int cc, bool reverse)
    {
        using Score f = new();
        var ordinary = MidiValueTarget.ControlChange(cc);
        var dedicated = BankTarget(cc);
        var a = f.Map(reverse ? ordinary : dedicated, 3);
        var b = f.Map(reverse ? dedicated : ordinary, 3);
        var c = f.Map(a.Target, 4);
        c.Steps.Add(f.Source(c, MappingOperation.Add));
        var result = f.Compiler.CompileFull(f.Project);
        Assert.False(result.IsConsumable);
        var conflicts = result.Diagnostics.Where(d => d.Code == BankConflict).ToArray();
        Assert.Contains(conflicts, d => d.Source.LogicalParameterMappingId == b.Id);
        Assert.Contains(conflicts, d => d.Source.LogicalParameterMappingId == c.Id);
        Assert.All(conflicts, d => Assert.Equal(SourceOrigin.LogicalParameterMapping, d.Source.Origin));
        b.Steps.IsEnabled = false;
        f.Check(r => Assert.Equal(7, Assert.Single(Cc(r, cc)).Message.Byte2));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(32, false)]
    public void LogicalBankReadsTheOtherEntrysEffectiveValueNotItsPrivateHistory(int cc, bool mapCc)
    {
        using Score f = new();
        var ordinary = MidiValueTarget.ControlChange(cc);
        var dedicated = BankTarget(cc);
        if (mapCc) SetBank(f.Voice.InitialState, cc, 5);
        else f.Voice.InitialState.Controllers[cc] = 5;
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 30, cc, 8));
        f.Voice.Events.Add(BankPoint(f, cc, 20, 7));
        var chain = f.Voice.GetOrCreateEventMapping(TemplateEventMidiTargets.ToMappingTarget(dedicated));
        chain.Steps.Add(f.Constant(MappingOperation.Add, 1));
        var mapping = f.Map(mapCc ? ordinary : dedicated, 3);
        mapping.Steps.Add(f.Source(mapping, MappingOperation.Add));
        f.Lane(mapping, (40, 5));
        f.Check(r =>
        {
            var events = Cc(r, cc);
            Assert.Equal([(0L, 8), (20L, 11), (40L, 13)], events.Select(e => (e.Tick, (int)e.Message.Byte2)));
            Assert.All(events, e => Assert.Equal(mapping.Id, e.Source.LogicalParameterMappingId));
        });
    }

    [Fact]
    public void AnUnboundBankConflictIsAWarningAndIsExcludedFromATrackSubset()
    {
        using Score f = new();
        var unused = new EventInstrument(f.Project) { Name = "unused" };
        unused.SubVoices.Add(new(f.Project));
        unused.InitialState.Controllers[32] = 0;
        unused.InitialState.BankLsb = 0;
        f.Project.EventInstruments.Add(unused);
        var whole = f.Compiler.CompileFull(f.Project);
        Assert.True(whole.IsConsumable);
        Assert.Contains(whole.Diagnostics, d => d.Code == BankConflict && d.Severity == DiagnosticSeverity.Warning
            && d.Source.EventInstrumentId == unused.Id);
        var subset = f.Compiler.CompileFull(f.Project, new() { IncludedTrackIds = new HashSet<MidoraId> { f.Track.Id } });
        Assert.True(subset.IsConsumable);
        Assert.DoesNotContain(subset.Diagnostics, d => d.Code == BankConflict);
    }

    [Fact]
    public void BankCurveOnlyCompetesOnAnActualControllerWrite()
    {
        using Score f = new();
        ValueCurve curve = new(f.Project) { Target = MidiValueTarget.ControlChange(32) };
        curve.Points.Add(new(f.Project, 6, 9, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 8, 15, CurveInterpolation.Step));
        f.Voice.Curves.Add(curve);
        var bank = BankPoint(f, 32, 8, 15);
        f.Voice.Events.Add(bank);
        f.Voice.Events.Add(BankPoint(f, 32, 7, 11));
        var failed = f.Compiler.CompileFull(f.Project);
        Assert.False(failed.IsConsumable);
        Assert.Contains(failed.Diagnostics, d => d.Code == BankConflict && d.Source.ValueCurveId == curve.Id && d.Source.Tick == 8);
        Assert.Contains(failed.Diagnostics, d => d.Code == BankConflict && d.Source.SourceEventId == bank.Id);
        f.Voice.Events.Remove(bank);
        f.Check(r => Assert.Equal([0L, 6, 7, 8], Cc(r, 32).Select(e => e.Tick)));
    }

    [Fact]
    public void ContinuousSharedBankGroupsConflictButAStaticChainWithoutAPointDoesNot()
    {
        using Score f = new();
        var cc = MidiValueTarget.ControlChange(0);
        f.Voice.InitialState.Controllers[0] = 12;
        var controller = Gain(f, cc, .5);
        var bank = Gain(f, BankTarget(0), .5);
        var failed = f.Compiler.CompileFull(f.Project);
        Assert.False(failed.IsConsumable);
        Assert.Contains(failed.Diagnostics, d => d.Code == BankConflict && d.Source.MappingStepId == controller.Steps[0].Id);
        Assert.Contains(failed.Diagnostics, d => d.Code == BankConflict && d.Source.MappingStepId == bank.Steps[0].Id);
        controller.Steps.Clear();
        controller.Steps.Add(f.Constant(MappingOperation.Override, 45));
        f.Check(r => Assert.Equal(6, Assert.Single(Cc(r, 0)).Message.Byte2));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MixedEntrancesOnDifferentTicksOnlyConflictWhenTheyActuallyOverlap(bool mapped, bool curve)
    {
        using Score f = new(false);
        f.Instrument.OverlapPolicy = OverlapPolicy.Warn;
        var bank = BankPoint(f, 32, 12, 7);
        f.Voice.Events.Add(bank);
        if (curve)
        {
            ValueCurve c = new(f.Project) { Target = MidiValueTarget.ControlChange(32) };
            c.Points.Add(new(f.Project, 4, 7, CurveInterpolation.Step));
            f.Voice.Curves.Add(c);
        }
        else f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 4, 32, 7));
        if (mapped) f.Map(MidiValueTarget.BankLsb, 55);
        var second = CompilerTestProject.AddNote(f.Segment, f.Instrument, 108, 50);
        f.Check(r =>
        {
            Assert.False(r.IsConsumable);
            var errors = r.Diagnostics.Where(e => e.Code == BankConflict).ToArray();
            Assert.Equal(2, errors.Length);
            Assert.All(errors, e => Assert.Equal(12, e.Source.Tick));
            Assert.Contains(errors, e => e.Source.LogicalNoteId == f.Trigger.Id && e.Source.SourceEventId == bank.Id);
            Assert.Contains(errors, e => e.Source.LogicalNoteId == second.Id);
        });
        f.Instrument.OverlapPolicy = OverlapPolicy.CutPrevious;
        f.Check(r => Assert.True(r.IsConsumable));
        f.Instrument.OverlapPolicy = OverlapPolicy.Warn;
        f.Instrument.RequiresChannelIsolation = true;
        f.Check(r => Assert.True(r.IsConsumable));
        f.Instrument.RequiresChannelIsolation = false;
        second.StartTick++;
        f.Check(r => Assert.True(r.IsConsumable));
    }

    [Theory]
    [InlineData(10, 20)]
    [InlineData(20, 21)]
    public void DiscretizedBankCompetitionUsesThePreviousAudibleTickAtLoopSeams(
        int boundary, int projectTick)
    {
        using Score f = new();
        f.Instrument.LoopStartTick = 10;
        f.Instrument.LoopEndTick = 20;
        f.Instrument.ShortLifecycle = ShortNoteLifecycle.Tail;
        f.Trigger.LengthTicks = 21;
        var curve = new ValueCurve(f.Project) { Target = MidiValueTarget.ControlChange(0) };
        curve.Points.Add(new(f.Project, 4, 7, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 14, 11, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 24, 11, CurveInterpolation.Step));
        f.Voice.Curves.Add(curve);
        var bank = BankPoint(f, 0, boundary, 7);
        f.Voice.Events.Add(bank);
        f.Check(r =>
        {
            Assert.False(r.IsConsumable);
            Assert.Contains(r.Diagnostics, d => d.Code == BankConflict && d.Source.SourceEventId == bank.Id
                && d.Source.Tick == projectTick);
            Assert.Contains(r.Diagnostics, d => d.Code == BankConflict && d.Source.ValueCurveId == curve.Id);
        });
        f.Trigger.LengthTicks = 20;
        f.Check(r => Assert.True(r.IsConsumable));
    }

    [Fact]
    public void SharedBankCompetitionIsScopedToIncludedWritesAndRecheckedOnIncrementalReuse()
    {
        using Score f = new(false);
        var p = f.Project;
        var bank = BankPoint(f, 0, 12, 5);
        f.Voice.Events.Add(bank);
        var cc = TemplateEvent.ControlChange(p, 4, 0, 5);
        f.Voice.Events.Add(cc);
        LogicalTrack other = new(p) { Name = "Second", EventInstrumentUsageId = f.Track.EventInstrumentUsageId };
        p.Tracks.Add(other);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, other.Id));
        Segment segment = new(p) { LengthTicks = 100 };
        other.Segments.Add(segment);
        CompilerTestProject.RegisterSegment(p, segment);
        var otherNote = CompilerTestProject.AddNote(segment, f.Instrument, 8, 80);

        void Verify(CanonicalCompiledResult r)
        {
            var errors = r.Diagnostics.Where(d => d.Code == BankConflict).ToArray();
            Assert.Equal(2, errors.Length);
            Assert.All(errors, d => Assert.Equal(12, d.Source.Tick));
            Assert.Contains(errors, d => d.Source.TrackId == other.Id && d.Source.SourceEventId == cc.Id);
            Assert.Contains(errors, d => d.Source.TrackId == f.Track.Id && d.Source.SourceEventId == bank.Id);
        }

        Verify(f.Compiler.CompileFull(p));
        Verify(f.Compiler.CompileIncremental(p, new(), new() { StartTick = 13 }));
        Assert.True(f.Compiler.CompileIncremental(p, new(), new() { EndTick = 12 }).IsConsumable);
        Verify(f.Compiler.CompileIncremental(p, new(), new() { EndTick = 13 }));
        foreach (var track in p.Tracks)
            Assert.True(f.Compiler.CompileFull(p, new() { IncludedTrackIds = [track.Id] }).IsConsumable);

        otherNote.StartTick++;
        Assert.True(f.Compiler.CompileIncremental(p, new()).IsConsumable);
        otherNote.StartTick--;
        Verify(f.Compiler.CompileIncremental(p, new()));
        EventInstrumentUsage separate = new(p) { EventInstrumentId = f.Instrument.Id };
        p.EventInstrumentUsages.Add(separate);
        other.EventInstrumentUsageId = separate.Id;
        Assert.True(f.Compiler.CompileIncremental(p, new()).IsConsumable);
        Assert.True(f.Compiler.CompileFull(p).IsConsumable);
    }

    [Fact]
    public void CrossInstanceBankCompetitionSurvivesExternalSorting()
    {
        using Score f = new(false);
        f.Instrument.TemplateLengthTicks = f.Trigger.LengthTicks = 20000;
        f.Segment.LengthTicks = 20000;
        f.Voice.Events.Add(BankPoint(f, 32, 12000, 7));
        for (int i = 0; i < 5000; i++)
            f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 2 * i, 32, i % 128));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 4100, 16000);
        f.Check(r =>
        {
            var errors = r.Diagnostics.Where(d => d.Code == BankConflict).ToArray();
            Assert.Equal(2, errors.Length);
            Assert.All(errors, d => Assert.Equal(12000, d.Source.Tick));
        });
    }

    [Fact]
    public void RepeatedBankConflictsKeepBothLocationsAndAreNotTruncatedOrTiedToTheExpansion()
    {
        const int repeats = 8200;
        using Score f = new();
        f.Instrument.LoopStartTick = 10;
        f.Instrument.LoopEndTick = 20;
        f.Segment.LengthTicks = f.Trigger.LengthTicks = 20 + repeats * 10;
        var curve = new ValueCurve(f.Project) { Target = MidiValueTarget.ControlChange(0) };
        curve.Points.Add(new(f.Project, 4, 7, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 14, 11, CurveInterpolation.Step));
        f.Voice.Curves.Add(curve);
        var bank = BankPoint(f, 0, 10, 7);
        f.Voice.Events.Add(bank);
        CompilationRequest request = new() { CollectDebugDiagnostics = true };
        var result = f.Compiler.CompileFull(f.Project, request);
        Assert.False(result.IsConsumable);
        var all = Assert.IsType<CompilerDiagnosticList>(result.Diagnostics);
        Assert.Equal(CompilationFailureStage.InstanceExpansion, result.FailureStage);
        Assert.Equal(repeats * 2, all.CountSeverity(DiagnosticSeverity.Error));
        Assert.Equal("MIDORA2901", all[^1].Code);
        var storage = new Midora.Common.RetainedStorageCollector();
        all.CollectRetainedStorage(storage);
        long bytes = storage.ToArray().Sum(p => p.Bytes);
        output.WriteLine($"bank-errors={all.CountSeverity(DiagnosticSeverity.Error)}; ranges={all.RangeCount}; retained={bytes}");
        Assert.True(bytes < repeats * 180L, $"Expected compact source rows; {bytes} retained for {all.Count} diagnostics.");
        var errors = all.Filter(d => d.Code == BankConflict);
        Assert.Equal(2L * repeats, errors.Count);
        var onlyEvents = errors.Filter(d => d.Source.SourceEventId == bank.Id);
        Assert.Equal(repeats, onlyEvents.Count);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => all.Filter(_ => true, cancel.Token));
        var incremental = f.Compiler.CompileIncremental(f.Project, new(), request);
        Assert.Equal(all.Count, incremental.Diagnostics.Count);
        Assert.Equal(all[1023], incremental.Diagnostics[1023]);
        f.Trigger.LengthTicks = 20;
        Assert.True(f.Compiler.CompileIncremental(f.Project, new()).IsConsumable);
        f.Compiler.ClearCache();
        for (int i = 0; i < repeats; i++)
        {
            var control = errors[2 * i];
            var component = errors[2 * i + 1];
            Assert.Equal(curve.Id, control.Source.ValueCurveId);
            Assert.Equal(SourceOrigin.ValueCurve, control.Source.Origin);
            Assert.Equal(bank.Id, component.Source.SourceEventId);
            Assert.Equal(SourceOrigin.TemplateEvent, component.Source.Origin);
            Assert.Equal(20 + i * 10, control.Source.Tick);
            Assert.Equal(control.Source.Tick, component.Source.Tick);
            Assert.Equal(component, onlyEvents[i]);
            Assert.Equal(component.Source.LogicalNoteId, f.Trigger.Id);
            Assert.Equal(component.Source.EventInstrumentUsageId, f.Track.EventInstrumentUsageId);
        }
    }
}
