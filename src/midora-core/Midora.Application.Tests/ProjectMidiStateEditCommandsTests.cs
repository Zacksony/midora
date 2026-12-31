using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.Playback;

namespace Midora.Application.Tests;

public sealed class ProjectMidiStateEditCommandsTests
{
    public static TheoryData<MidiValueTarget, int> ValidTargets => new()
    {
        { MidiValueTarget.ControlChange(11), 127 },
        { MidiValueTarget.BankMsb, 127 },
        { MidiValueTarget.BankLsb, 0 },
        { MidiValueTarget.Program, 64 },
        { MidiValueTarget.PitchBend, -8192 },
        { MidiValueTarget.Rpn(16_382), 16_383 },
        { MidiValueTarget.Nrpn(16_383), 16_383 },
        { MidiValueTarget.Rpn(0), 1635 },
        { MidiValueTarget.Rpn(0), 1664 },
        { MidiValueTarget.Rpn(0), 16355 },
        { MidiValueTarget.Nrpn(0), 0 },
        { MidiValueTarget.PitchBendRangeSemitones, 127 },
        { MidiValueTarget.PitchBendRangeCents, 99 }
    };

    public static TheoryData<MidiValueTarget, int?> InvalidTargets => new()
    {
        { MidiValueTarget.ControlChange(91), 64 },
        { MidiValueTarget.ControlChange(120), 64 },
        { new MidiValueTarget(MidiValueKind.Program, 1), 10 },
        { MidiValueTarget.PitchBend, 8_192 },
        { MidiValueTarget.Rpn(16_384), 0 },
        { MidiValueTarget.Rpn(16_383), 0 },
        { MidiValueTarget.Rpn(0), 1636 },
        { MidiValueTarget.Rpn(0), 1663 },
        { MidiValueTarget.Rpn(0), 16356 },
        { MidiValueTarget.Rpn(0), 16383 },
        { MidiValueTarget.Nrpn(0), 16_384 },
        { MidiValueTarget.PitchBendRangeCents, 100 },
        { new MidiValueTarget((MidiValueKind)999), 0 }
    };

    [Theory]
    [InlineData(MidiValueKind.ControlChange, 11, -20, 0)]
    [InlineData(MidiValueKind.ControlChange, 11, 300, 127)]
    [InlineData(MidiValueKind.PitchBend, 0, -9_000, -8_192)]
    [InlineData(MidiValueKind.PitchBend, 0, 9_000, 8_191)]
    [InlineData(MidiValueKind.PitchBendRangeCents, 0, 120, 99)]
    public void InitialStateUiAndCommandsShareOneAuthoritativeClampRange(
        MidiValueKind kind,
        int number,
        int entered,
        int expected)
    {
        MidiValueTarget target = new(kind, number);

        Assert.Equal(expected, MidiStateValueRules.Clamp(target, entered));
        MidiStateValueRules.Validate(target, expected);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MidiStateValueRules.Validate(target, entered));
    }

    [Theory]
    [InlineData(91)]
    [InlineData(93)]
    [InlineData(120)]
    public void InitialStateClampDoesNotTurnUnsupportedControllersIntoEditableValues(
        int controller) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MidiStateValueRules.Clamp(MidiValueTarget.ControlChange(controller), 64));

    [Theory]
    [InlineData(16383, 16383)]
    [InlineData(0, 1636)]
    public void LegacyInvalidStateCanBeRemovedAndRestoredWithoutRevalidation(int number, int data)
    {
        Fixture fixture = CreateFixture();
        var state = fixture.Voice.InitialState.RegisteredParameters;
        state[number] = data;
        using ProjectCompilationSession compilation = new(fixture.Project);
        ProjectDocumentSession document = PersistedDocument(compilation);
        Assert.False(compilation.LastAttempt.IsConsumable);
        document.Execute(ProjectDomainEditCommands.UpdateSubVoiceInitialStateValue(
            fixture.Instrument.Id, fixture.Voice.Id, MidiValueTarget.Rpn(number), null));
        Assert.True(compilation.LastAttempt.IsConsumable);
        Assert.Empty(state);
        document.Undo();
        Assert.Equal(data, state[number]);
        Assert.False(compilation.LastAttempt.IsConsumable);
        document.Redo();
        Assert.True(compilation.LastAttempt.IsConsumable);
        AssertCurrentCompilationMatchesFull(compilation);
    }

    [Theory]
    [InlineData(16383, 1)]
    [InlineData(0, 1636)]
    public void RejectInvalidTemplateAndWholeStrokeAtomically(int number, int bad)
    {
        Fixture f = CreateFixture();
        using ProjectCompilationSession compilation = new(f.Project);
        var document = PersistedDocument(compilation);
        var target = MidiValueTarget.Rpn(number);
        long first = f.Project.NextStableId;
        Assert.Throws<ArgumentOutOfRangeException>(() => MidiStateValueRules.Clamp(target, bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Execute(
            ProjectDomainEditCommands.CreateTemplateRegisteredParameter(f.Instrument.Id, f.Voice.Id, 96, number, bad)));
        foreach (int size in new[] { 2, 4097 })
        {
            var edits = Enumerable.Range(1, size).Select(t =>
                new TemplateEventPointEdit(t, t == size ? bad : 256)).ToArray();
            Assert.Throws<ArgumentOutOfRangeException>(() => document.Execute(
                ProjectDomainEditCommands.UpsertTemplateEventPoints(f.Instrument.Id, f.Voice.Id, target, edits)));
        }
        Assert.False(document.CanUndo);
        Assert.False(document.IsModified);
        Assert.Single(f.Voice.Events);
        Assert.Equal(first, f.Project.NextStableId);
        Assert.Equal(480, f.Instrument.TemplateLengthTicks);
    }

    [Fact]
    public void PackedRangeCurveChecksItsOwnRoundingBeforePublishing()
    {
        Fixture f = CreateFixture();
        using ProjectCompilationSession compilation = new(f.Project);
        var document = PersistedDocument(compilation);
        var instrument = f.Instrument.Id;
        var voice = f.Voice.Id;
        Assert.ThrowsAny<ArgumentException>(() => document.Execute(
            ProjectDomainEditCommands.CreateValueCurve(instrument, voice, MidiValueTarget.Rpn(16383))));
        Assert.Empty(f.Voice.Curves);
        document.Execute(ProjectDomainEditCommands.CreateValueCurve(
            instrument, voice, MidiValueTarget.Rpn(0), MappingRounding.Floor, MappingOverflow.Clamp));
        var curve = Assert.Single(f.Voice.Curves);
        document.Execute(ProjectDomainEditCommands.CreateValueCurvePoint(
            instrument, voice, curve.Id, 0, 1635.8, CurveInterpolation.Step));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Execute(
            ProjectDomainEditCommands.CreateValueCurvePoint(instrument, voice, curve.Id, 70, 1636)));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Execute(
            ProjectDomainEditCommands.UpdateValueCurveTargetSettings(
                instrument, voice, curve.Id, MappingRounding.Round, MappingOverflow.Clamp)));
        Assert.Equal(MappingRounding.Floor, curve.TargetSettings.Rounding);
        Assert.Single(curve.Points);
        AssertCurrentCompilationMatchesFull(compilation);
    }

    [Fact]
    public void InitialStateScopesUseProjectInstrumentVoicePrecedenceAndUndoExactly()
    {
        Fixture fixture = CreateFixture();
        MidiInitialState projectState = fixture.Project.GlobalInitialState;
        MidiInitialState instrumentState = fixture.Instrument.InitialState;
        MidiInitialState voiceState = fixture.Voice.InitialState;
        long nextStableId = fixture.Project.NextStableId;
        using ProjectCompilationSession compilation = new(fixture.Project);
        ProjectDocumentSession document = PersistedDocument(compilation);

        document.Execute(ProjectDomainEditCommands.UpdateProjectInitialStateValue(
            MidiValueTarget.ControlChange(11),
            10));
        AssertInitialController(compilation.LastAttempt, 11, 10);
        document.Execute(ProjectDomainEditCommands.UpdateEventInstrumentInitialStateValue(
            fixture.Instrument.Id,
            MidiValueTarget.ControlChange(11),
            20));
        AssertInitialController(compilation.LastAttempt, 11, 20);
        document.Execute(ProjectDomainEditCommands.UpdateSubVoiceInitialStateValue(
            fixture.Instrument.Id,
            fixture.Voice.Id,
            MidiValueTarget.ControlChange(11),
            30));
        AssertInitialController(compilation.LastAttempt, 11, 30);

        Assert.Same(projectState, fixture.Project.GlobalInitialState);
        Assert.Same(instrumentState, fixture.Instrument.InitialState);
        Assert.Same(voiceState, fixture.Voice.InitialState);
        Assert.Equal(480, fixture.Instrument.TemplateLengthTicks);
        Assert.Equal(nextStableId, fixture.Project.NextStableId);
        AssertCurrentCompilationMatchesFull(compilation);

        document.Undo();
        AssertInitialController(compilation.LastAttempt, 11, 20);
        document.Undo();
        AssertInitialController(compilation.LastAttempt, 11, 10);
        document.Undo();
        Assert.DoesNotContain(compilation.LastAttempt.Events.ToArray(), value =>
            value.Role == CanonicalEventRole.InitialState
            && value.Message.MessageType == MidiMessageType.ControlChange
            && value.Message.Byte1 == 11);
        Assert.False(document.IsModified);
        AssertCurrentCompilationMatchesFull(compilation);
    }

    [Theory]
    [MemberData(nameof(ValidTargets))]
    public void ProjectInitialStateSupportsEverySpecifiedTarget(
        MidiValueTarget target,
        int value)
    {
        Fixture fixture = CreateFixture();
        using ProjectCompilationSession compilation = new(fixture.Project);
        ProjectDocumentSession document = PersistedDocument(compilation);

        document.Execute(ProjectDomainEditCommands.UpdateProjectInitialStateValue(target, value));

        Assert.Equal(value, ReadValue(fixture.Project.GlobalInitialState, target));
        AssertCurrentCompilationMatchesFull(compilation);
        document.Undo();
        Assert.Null(ReadValue(fixture.Project.GlobalInitialState, target));
        Assert.False(document.IsModified);
    }

    [Theory]
    [MemberData(nameof(InvalidTargets))]
    public void MidiStateEditRejectsInvalidTargetsAndValues(
        MidiValueTarget target,
        int? value)
    {
        Fixture fixture = CreateFixture();
        using ProjectCompilationSession compilation = new(fixture.Project);
        ProjectDocumentSession document = PersistedDocument(compilation);

        Assert.Throws<ArgumentOutOfRangeException>(() => document.Execute(
            ProjectDomainEditCommands.UpdateProjectInitialStateValue(target, value)));

        Assert.False(document.CanUndo);
        Assert.False(document.IsModified);
        AssertCurrentCompilationMatchesFull(compilation);
    }

    [Fact]
    public void RemovingOverrideAndAbsentNullHaveDistinctHistoryBehavior()
    {
        Fixture fixture = CreateFixture();
        fixture.Voice.InitialState.Program = 10;
        MidiInitialState state = fixture.Voice.InitialState;
        using ProjectCompilationSession compilation = new(fixture.Project);
        ProjectDocumentSession document = PersistedDocument(compilation);

        document.Execute(ProjectDomainEditCommands.UpdateProjectInitialStateValue(
            MidiValueTarget.ControlChange(11),
            null));
        Assert.False(document.CanUndo);

        document.Execute(ProjectDomainEditCommands.UpdateSubVoiceInitialStateValue(
            fixture.Instrument.Id,
            fixture.Voice.Id,
            MidiValueTarget.Program,
            null));

        Assert.Same(state, fixture.Voice.InitialState);
        Assert.Null(state.Program);
        Assert.True(document.IsModified);
        AssertCurrentCompilationMatchesFull(compilation);

        document.Undo();
        Assert.Equal(10, state.Program);
        Assert.False(document.IsModified);
    }

    [Fact]
    public void ProjectResetDefaultControlsCanonicalResetAndUndoRemovesOverride()
    {
        Fixture fixture = CreateFixture();
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(
            fixture.Project,
            tick: 0,
            controller: 11,
            value: 100));
        MidiInitialState resetDefaults = fixture.Project.GlobalResetDefaults;
        using ProjectCompilationSession compilation = new(fixture.Project);
        ProjectDocumentSession document = PersistedDocument(compilation);

        document.Execute(ProjectDomainEditCommands.UpdateProjectResetDefaultValue(
            MidiValueTarget.ControlChange(11),
            77));

        Assert.Same(resetDefaults, fixture.Project.GlobalResetDefaults);
        AssertExpression(77);
        AssertCurrentCompilationMatchesFull(compilation);

        document.Undo();
        Assert.False(resetDefaults.Controllers.ContainsKey(11));
        Assert.False(document.IsModified);
        AssertExpression(127);
        AssertCurrentCompilationMatchesFull(compilation);

        void AssertExpression(byte baseline)
        {
            var writes = compilation.LastAttempt.Events.ToArray().Where(e =>
                e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 11).ToArray();
            Assert.Equal(new byte[] { baseline, 100, baseline }, writes.Select(e => e.Message.Byte2));
            Assert.Equal(CanonicalEventRole.Reset, writes[0].Role);
            Assert.Equal(0, writes[0].Tick);
            Assert.Equal(0, writes[1].Tick);
            Assert.Equal(SourceOrigin.TemplateEvent, writes[1].Source.Origin);
            Assert.Equal(CanonicalEventRole.Reset, writes[2].Role);
            Assert.Equal(compilation.LastAttempt.EndTick, writes[2].Tick);
        }
    }

    private static int? ReadValue(MidiInitialState state, MidiValueTarget target) =>
        target.Kind switch
        {
            MidiValueKind.ControlChange => ReadDictionary(state.Controllers, target.Number),
            MidiValueKind.BankMsb => state.BankMsb,
            MidiValueKind.BankLsb => state.BankLsb,
            MidiValueKind.Program => state.Program,
            MidiValueKind.PitchBend => state.PitchBend,
            MidiValueKind.RegisteredParameter =>
                ReadDictionary(state.RegisteredParameters, target.Number),
            MidiValueKind.NonRegisteredParameter =>
                ReadDictionary(state.NonRegisteredParameters, target.Number),
            MidiValueKind.PitchBendRangeSemitones => state.PitchBendRangeSemitones,
            MidiValueKind.PitchBendRangeCents => state.PitchBendRangeCents,
            _ => throw new InvalidOperationException()
        };

    private static int? ReadDictionary(Dictionary<int, int> values, int key) =>
        values.TryGetValue(key, out int value) ? value : null;

    private static void AssertInitialController(
        CanonicalCompiledResult result,
        int controller,
        int expectedValue)
    {
        CanonicalMidiEvent value = Assert.Single(result.Events.ToArray(), item =>
            item.Role == CanonicalEventRole.InitialState
            && item.Message.MessageType == MidiMessageType.ControlChange
            && item.Message.Byte1 == controller);
        Assert.Equal((byte)expectedValue, value.Message.Byte2);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 4096)]
    [InlineData(true, 4096)]
    public void PackedComponentHoleRejectsAnEntireMoveOrCopy(bool duplicate, int count)
    {
        var f = CreateFixture();
        var target = MidiValueTarget.Rpn(0);
        var events = Enumerable.Range(0, count).Select(i => new TemplateEvent(f.Project)
        {
            Kind = TemplateEventKind.RegisteredParameter, Tick = i, Value = i + 1 == count ? 1635 : 256
        }).ToArray();
        f.Voice.Events.AddRange(events);
        f.Instrument.TemplateLengthTicks = count + 480;
        var ids = events.Select(e => e.Id).ToArray();
        long next = f.Project.NextStableId;
        var command = ProjectDomainEditCommands.AdjustSubVoiceEventPoints(
            f.Instrument.Id, f.Voice.Id, ids, target, 200, 1, duplicate);
        Assert.Throws<ArgumentOutOfRangeException>(() => command.Prepare(f.Project));
        Assert.Equal(count + 1, f.Voice.Events.Count);
        Assert.Equal(next, f.Project.NextStableId);
        Assert.Equal(0, events[0].Tick);
        Assert.Equal(1635, events[^1].Value);
    }

    [Fact]
    public async Task LegacyAdvancedStateSurvivesRealSaveReopenThenEditableRepair()
    {
        var f = CreateFixture();
        using var original = f.Project;
        original.GlobalInitialState.RegisteredParameters.Add(16383, 16383);
        original.GlobalResetDefaults.RegisteredParameters.Add(0, 1663);
        f.Instrument.InitialState.RegisteredParameters.Add(0, 1636);
        f.Voice.InitialState.RegisteredParameters.Add(0, 16356);
        f.Voice.Events.Add(new(original)
            { Kind = TemplateEventKind.RegisteredParameter, Number = 16383, Tick = 5, Value = 257 });
        var bad = new TemplateEvent(original)
            { Kind = TemplateEventKind.RegisteredParameter, Number = 0, Tick = 6, Value = 1636 };
        f.Voice.Events.Add(bad);
        var curve = new ValueCurve(original) { Target = MidiValueTarget.Rpn(0) };
        var point = new CurvePoint(original, 10, 16383, CurveInterpolation.Step);
        curve.Points.Add(point);
        f.Voice.Curves.Add(curve);
        var dir = Directory.CreateTempSubdirectory("midora-legacy-rpn-");
        try
        {
            var package = new Persistence.MidoraProjectPackageV1("1.0.0-dev");
            string first = Path.Combine(dir.FullName, "legacy.midora");
            string second = Path.Combine(dir.FullName, "again.midora");
            await package.SaveCopyAsync(original, first);
            using var opened = (await package.OpenAsync(first)).Project;
            await package.SaveCopyAsync(opened, second);
            using var project = (await package.OpenAsync(second)).Project;
            var instrument = Assert.Single(project.EventInstruments);
            var voice = Assert.Single(instrument.SubVoices);
            Assert.Equal(original.NextStableId, project.NextStableId);
            Assert.Equal(16383, project.GlobalInitialState.RegisteredParameters[16383]);
            Assert.Equal(1663, project.GlobalResetDefaults.RegisteredParameters[0]);
            Assert.Equal(1636, instrument.InitialState.RegisteredParameters[0]);
            Assert.Equal(16356, voice.InitialState.RegisteredParameters[0]);
            Assert.Equal(1636, voice.Events.Single(e => e.Id == bad.Id).Value);
            Assert.Equal(257, voice.Events.Single(e => e.Number == 16383).Value);
            Assert.Equal(point.Id, Assert.Single(Assert.Single(voice.Curves).Points).Id);
            Assert.Equal(16383, voice.Curves[0].Points[0].Value);
            using var compilation = new ProjectCompilationSession(project);
            var doc = PersistedDocument(compilation);
            Assert.False(compilation.LastAttempt.IsConsumable);
            doc.Execute(ProjectDomainEditCommands.UpdateProjectInitialStateValue(MidiValueTarget.Rpn(16383), null));
            doc.Execute(ProjectDomainEditCommands.UpdateProjectResetDefaultValue(MidiValueTarget.Rpn(0), 256));
            doc.Execute(ProjectDomainEditCommands.UpdateEventInstrumentInitialStateValue(
                instrument.Id, MidiValueTarget.Rpn(0), 931));
            doc.Execute(ProjectDomainEditCommands.UpdateSubVoiceInitialStateValue(
                instrument.Id, voice.Id, MidiValueTarget.Rpn(0), null));
            doc.Execute(ProjectDomainEditCommands.DeleteSubVoiceEventLane(
                instrument.Id, voice.Id, MidiValueTarget.Rpn(16383), true));
            doc.Execute(ProjectDomainEditCommands.UpdateTemplateRegisteredParameter(
                instrument.Id, voice.Id, bad.Id, bad.Tick, 0, 1635));
            doc.Execute(ProjectDomainEditCommands.DeleteValueCurve(
                instrument.Id, voice.Id, curve.Id));
            Assert.True(compilation.LastAttempt.IsConsumable, string.Join("\n", compilation.LastAttempt.Diagnostics));
            AssertCurrentCompilationMatchesFull(compilation);
            while (doc.CanUndo) doc.Undo();
            Assert.False(doc.IsModified);
            Assert.Equal(16383, project.GlobalInitialState.RegisteredParameters[16383]);
            Assert.Equal(1636, voice.Events.Single(e => e.Id == bad.Id).Value);
            Assert.False(compilation.LastAttempt.IsConsumable);
            while (doc.CanRedo) doc.Redo();
            Assert.True(compilation.LastAttempt.IsConsumable);
            AssertCurrentCompilationMatchesFull(compilation);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("chain")]
    [InlineData("template")]
    [InlineData("curve")]
    public void CreatingAnotherLegacyViolationByDefinitionCopyIsRejectedBeforeIdAllocation(string kind)
    {
        var f = CreateFixture();
        var voice = f.Voice;
        switch (kind)
        {
            case "initial": voice.InitialState.RegisteredParameters[0] = 1636; break;
            case "chain": voice.GetOrCreateEventMapping(TemplateEventMidiTargets.ToMappingTarget(MidiValueTarget.Rpn(16383))); break;
            case "template": voice.Events.Add(new(f.Project) { Kind = TemplateEventKind.RegisteredParameter, Value = 1636 }); break;
            case "curve":
                var curve = new ValueCurve(f.Project) { Target = MidiValueTarget.Rpn(0) };
                curve.Points.Add(new(f.Project, 0, 1636));
                voice.Curves.Add(curve);
                break;
        }
        using var compilation = new ProjectCompilationSession(f.Project);
        var doc = PersistedDocument(compilation);
        long next = f.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => ProjectObjectClipboard.CopySubVoice(doc, f.Instrument.Id, voice.Id));
        Assert.Throws<InvalidOperationException>(() => ProjectObjectClipboard.CopyEventInstrument(doc, f.Instrument.Id));
        Assert.Throws<InvalidOperationException>(() => doc.Execute(
            ProjectDomainEditCommands.DuplicateSubVoice(f.Instrument.Id, voice.Id)));
        Assert.Throws<InvalidOperationException>(() => doc.Execute(
            ProjectDomainEditCommands.DuplicateEventInstrument(f.Instrument.Id)));
        Assert.False(doc.CanUndo);
        Assert.False(doc.IsModified);
        Assert.Equal(next, f.Project.NextStableId);
    }

    [Fact]
    public void LegacyRpnLaneDeletionAndUndoWorkAcrossStoragePages()
    {
        var f = CreateFixture();
        using var project = f.Project;
        f.Instrument.TemplateLengthTicks = 8192;
        var target = MidiValueTarget.Rpn(16383);
        var owner = f.Voice.GetOrCreateEventMapping(TemplateEventMidiTargets.ToMappingTarget(target));
        var bad = Enumerable.Range(0, 4100).Select(i => new TemplateEvent(project)
        {
            Kind = TemplateEventKind.RegisteredParameter, Tick = i, Number = 16383, Value = i
        }).ToArray();
        f.Voice.Events.AddRange(bad);
        var keep = new TemplateEvent(project)
        {
            Kind = TemplateEventKind.NonRegisteredParameter, Tick = 8, Number = 16383, Value = 257
        };
        f.Voice.Events.Add(keep);
        using var compilation = new ProjectCompilationSession(project);
        var doc = PersistedDocument(compilation);
        Assert.False(compilation.LastAttempt.IsConsumable);
        doc.Execute(ProjectDomainEditCommands.DeleteSubVoiceEventLane(f.Instrument.Id, f.Voice.Id, target, true));
        var after = Assert.Single(f.Instrument.SubVoices);
        Assert.Equal(2, after.Events.Count);
        Assert.Equal(257, after.Events.Single(e => e.Id == keep.Id).Value);
        Assert.True(compilation.LastAttempt.IsConsumable);
        AssertCurrentCompilationMatchesFull(compilation);
        doc.Undo();
        var restored = Assert.Single(f.Instrument.SubVoices);
        Assert.Contains(restored.EventMappings, m => m.Steps.Id == owner.Steps.Id);
        Assert.Equal(bad.Select(e => (e.Id, e.Value)),
            restored.Events.Where(e => e.Kind == TemplateEventKind.RegisteredParameter).Select(e => (e.Id, e.Value)));
        Assert.False(compilation.LastAttempt.IsConsumable);
        Assert.False(doc.IsModified);
        doc.Redo();
        Assert.True(compilation.LastAttempt.IsConsumable);
        AssertCurrentCompilationMatchesFull(compilation);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task BankConflictsAreRepairableWithoutLosingInstrumentChangeMembership(int cc)
    {
        var f = CreateFixture();
        using var original = f.Project;
        var control = MidiValueTarget.ControlChange(cc);
        original.GlobalInitialState.BankMsb = 5;
        original.GlobalInitialState.Controllers[0] = 5;
        original.GlobalResetDefaults.BankLsb = 7;
        original.GlobalResetDefaults.Controllers[32] = 7;
        var bank = TemplateEvent.Bank(original, 12, 5, 7);
        var pc = TemplateEvent.Program(original, 12, 12);
        var competing = TemplateEvent.ControlChange(original, 12, cc, 9);
        f.Voice.Events.AddRange([bank, pc, competing]);
        var changes = InstrumentChangeSet.Empty.Add(new(original.AllocateStableId(), bank.Id, null, pc.Id), false);
        f.Voice.InstrumentChanges = changes;
        var dir = Directory.CreateTempSubdirectory("midora-bank-repair-");
        try
        {
            var package = new Persistence.MidoraProjectPackageV1("1.0.0-dev");
            string first = Path.Combine(dir.FullName, "source.midora");
            await package.SaveCopyAsync(original, first);
            using var project = (await package.OpenAsync(first)).Project;
            using var compilation = new ProjectCompilationSession(project);
            var doc = PersistedDocument(compilation);
            Assert.Equal(original.NextStableId, project.NextStableId);
            Assert.Equal(4, compilation.LastAttempt.Diagnostics.Count(d => d.Code == "MIDORA1278"));
            Check(false);
            doc.Execute(ProjectDomainEditCommands.UpdateProjectInitialStateValue(MidiValueTarget.BankMsb, null));
            doc.Execute(ProjectDomainEditCommands.UpdateProjectResetDefaultValue(MidiValueTarget.ControlChange(32), null));
            Check(false);
            doc.Execute(ProjectDomainEditCommands.DeleteSubVoiceEventLane(f.Instrument.Id, f.Voice.Id, control, true));
            Check(true);
            while (doc.CanUndo) doc.Undo();
            Assert.False(doc.IsModified);
            Check(false);
            Assert.Contains(project.EventInstruments[0].SubVoices[0].Events, e => e.Id == competing.Id);
            while (doc.CanRedo) doc.Redo();
            Check(true);
            var fixedPath = Path.Combine(dir.FullName, "fixed.midora");
            await package.SaveCopyAsync(project, fixedPath);
            using var reopened = (await package.OpenAsync(fixedPath)).Project;
            using var again = new ProjectCompilationSession(reopened);
            Assert.Equal(compilation.LastAttempt.Events.ToArray(), again.LastAttempt.Events.ToArray());
            Assert.Equal(changes.Values, reopened.EventInstruments[0].SubVoices[0].InstrumentChanges.Values);

            void Check(bool valid)
            {
                Assert.Equal(changes.Values, project.EventInstruments[0].SubVoices[0].InstrumentChanges.Values);
                Assert.Equal(valid, compilation.LastAttempt.IsConsumable);
                AssertCurrentCompilationMatchesFull(compilation);
            }
        }
        finally { dir.Delete(true); }
    }

    private static Fixture CreateFixture()
    {
        MidoraProject project = new(480);
        EventInstrument instrument = new(project)
        {
            Name = "Piano",
            TemplateLengthTicks = 480,
            OverlapPolicy = OverlapPolicy.Warn
        };
        SubVoice voice = new(project);
        voice.Events.Add(TemplateEvent.Note(project, 0, 480, 60, 100));
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) {
            Name = "Track",
        };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { LengthTicks = 960 };
        segment.Notes.Add(new LogicalNote(project)
        {
            LengthTicks = 240,
            Note = 60,
            Velocity = 100
        });
        track.Segments.Add(segment);
        return new(project, instrument, voice);
    }

    private static ProjectDocumentSession PersistedDocument(ProjectCompilationSession compilation) =>
        new(compilation, ProjectDocumentOrigin.Persisted);

    private static void AssertCurrentCompilationMatchesFull(ProjectCompilationSession compilation)
    {
        using MidoraCompiler fullCompiler = new();
        CanonicalCompiledResult expected = fullCompiler.CompileFull(compilation.Project);
        CanonicalCompiledResult actual = compilation.LastAttempt;
        Assert.Equal(expected.IsConsumable, actual.IsConsumable);
        Assert.Equal(expected.IsPartial, actual.IsPartial);
        Assert.Equal(expected.FailureStage, actual.FailureStage);
        Assert.Equal(expected.StartTick, actual.StartTick);
        Assert.Equal(expected.EndTick, actual.EndTick);
        Assert.Equal(expected.Fingerprint, actual.Fingerprint);
        Assert.Equal(expected.Statistics, actual.Statistics);
        Assert.Equal(expected.Events.ToArray(), actual.Events.ToArray());
        Assert.Equal(expected.Allocations.ToArray(), actual.Allocations.ToArray());
        Assert.Equal(expected.Diagnostics, actual.Diagnostics);
    }

    private sealed record Fixture(
        MidoraProject Project,
        EventInstrument Instrument,
        SubVoice Voice);
}
