using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed class StateAndEditingTests
{
    [Theory]
    [InlineData(null, 64)]
    [InlineData(0, 0)]
    [InlineData(64, 64)]
    [InlineData(127, 127)]
    public void CutoffResetUsesTheBuiltInCenterOnlyForImplicitValues(int? reset, int expected)
    {
        var fixture = CompilerTestProject.Create(segmentLength: 960);
        using var project = fixture.Project;
        fixture.Voice.Events.Add(TemplateEvent.Note(project, 0, 120, 60, 100));
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 240, 240);
        using MidoraCompiler compiler = new();
        static bool Cutoff(CanonicalMidiEvent e) =>
            e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 74;
        Assert.DoesNotContain(compiler.CompileFull(project).Events.ToArray(), Cutoff);
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(project, 60, 74, 0));
        if (reset is int value) project.GlobalResetDefaults.Controllers[74] = value;
        var changes = new ProjectChangeSet();
        changes.EventInstrumentIds.Add(fixture.Instrument.Id);
        var actual = compiler.CompileIncremental(project, changes);
        using MidoraCompiler reference = new();
        Assert.Equal(reference.CompileFull(project).Events.ToArray(), actual.Events.ToArray());
        var events = actual.Events.ToArray().Where(Cutoff).ToArray();
        Assert.Equal(new long[] { 0, 240, 960 }, events.Where(e => e.Role == CanonicalEventRole.Reset).Select(e => e.Tick));
        Assert.All(events.Where(e => e.Role == CanonicalEventRole.Reset), e => Assert.Equal(expected, e.Message.Byte2));
        Assert.Equal(new long[] { 60, 300 }, events.Where(e => e.Role == CanonicalEventRole.ControlChange
            && e.Message.Byte2 == 0).Select(e => e.Tick));
    }

    [Fact]
    public void CutoffMappingTargetDefaultIsNotTheSameAsExplicitZero()
    {
        var fixture = CompilerTestProject.Create();
        using var project = fixture.Project;
        var point = TemplateEvent.ControlChange(project, 0, 74, 0);
        point.ValueMappings.Add(new ValueMappingStep(project)
        {
            Source = MappingSource.CurrentValue,
            Operation = MappingOperation.Remap,
            SourceMinimum = 1,
            SourceMaximum = 1,
            TargetMinimum = 0,
            TargetMaximum = 127,
            DivideByZero = DivideByZeroPolicy.TargetDefault
        });
        fixture.Voice.Events.Add(point);
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 20);
        using MidoraCompiler compiler = new();
        Assert.Contains(compiler.CompileFull(project).Events.ToArray(), e => e.Role == CanonicalEventRole.ControlChange
            && e.Message.Byte1 == 74 && e.Message.Byte2 == 64);
    }

    [Fact]
    public void TickZeroUserEventSuppressesConflictingInitialState()
    {
        var fixture = CompilerTestProject.Create();
        fixture.Voice.InitialState.Controllers[11] = 80;
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 0, 11, 100));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);
        CanonicalMidiEvent[] expressionAtStart = result.Events.ToArray().Where(value => value.Tick == 0
            && value.Message.MessageType == MidiMessageType.ControlChange && value.Message.Byte1 == 11).ToArray();

        Assert.Equal([CanonicalEventRole.Reset, CanonicalEventRole.ControlChange], expressionAtStart.Select(e => e.Role));
        CanonicalMidiEvent value = expressionAtStart[1];
        Assert.Equal((byte)100, value.Message.Byte2);
        Assert.Equal(CanonicalEventRole.ControlChange, value.Role);
    }

    [Fact]
    public void HardBoundaryResetTouchesOnlyUsedTargetsAndUsesProjectDefaults()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        fixture.Project.GlobalResetDefaults.Controllers[11] = 77;
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 0, 11, 100));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);
        CanonicalMidiEvent[] resets = result.Events.ToArray().Where(value => value.Role == CanonicalEventRole.Reset).ToArray();

        CanonicalMidiEvent reset = Assert.Single(resets, value =>
            value.Tick == 480
            && value.Message.MessageType == MidiMessageType.ControlChange
            && value.Message.Byte1 == 11);
        Assert.Equal((byte)11, reset.Message.Byte1);
        Assert.Equal((byte)77, reset.Message.Byte2);
        Assert.Single(resets, value =>
            value.Tick == 480
            && value.Message.MessageType == MidiMessageType.ControlChange
            && value.Message.Byte1 == 120
            && value.Message.Byte2 == 0);
        Assert.DoesNotContain(result.Events.ToArray(), value => value.Message.MessageType == MidiMessageType.ControlChange
            && value.Message.Byte1 is 121 or 123);
        Assert.DoesNotContain(resets, value => value.Tick == 240);
    }

    [Fact]
    public void LaneActivationResetsAUsedTargetBeforeItsFirstLaterEvent()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        fixture.Project.GlobalResetDefaults.Controllers[11] = 77;
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 60, 11, 100));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        LogicalNote note = CompilerTestProject.AddNote(
            fixture.Segment,
            fixture.Instrument,
            0,
            240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);

        CanonicalMidiEvent reset = Assert.Single(result.Events.ToArray(), value =>
            value.Tick == 0
            && value.Role == CanonicalEventRole.Reset
            && value.Message.MessageType == MidiMessageType.ControlChange
            && value.Message.Byte1 == 11);
        Assert.Equal((byte)77, reset.Message.Byte2);
        Assert.Equal(note.Id, reset.Source.LogicalNoteId);
        Assert.Equal(SourceOrigin.ProjectResetDefaults, reset.Source.Origin);
        Assert.Contains(result.Events.ToArray(), value =>
            value.Tick == 60
            && value.Role == CanonicalEventRole.ControlChange
            && value.Message.Byte1 == 11
            && value.Message.Byte2 == 100);
        Assert.DoesNotContain(result.Events.ToArray(), value =>
            value.Tick == 240
            && value.Role == CanonicalEventRole.Reset);
    }

    [Fact]
    public void AdjacentInstancesResetTheLaneAtEachNonoverlappingReuseBoundary()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 960);
        fixture.Project.GlobalResetDefaults.Controllers[11] = 77;
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 60, 11, 100));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        LogicalNote first = CompilerTestProject.AddNote(
            fixture.Segment,
            fixture.Instrument,
            0,
            240);
        LogicalNote second = CompilerTestProject.AddNote(
            fixture.Segment,
            fixture.Instrument,
            240,
            240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);
        CanonicalMidiEvent[] activationResets = result.Events.ToArray()
            .Where(value => value.Tick < 960
                && value.Role == CanonicalEventRole.Reset
                && value.Message.MessageType == MidiMessageType.ControlChange
                && value.Message.Byte1 == 11)
            .ToArray();

        Assert.Equal([0L, 240L], activationResets.Select(value => value.Tick).ToArray());
        Assert.Equal(
            [first.Id, second.Id],
            activationResets.Select(value => value.Source.LogicalNoteId).ToArray());
        Assert.All(activationResets, value =>
            Assert.Equal(SourceOrigin.ProjectResetDefaults, value.Source.Origin));
    }

    [Fact]
    public void OverlappingSharedInstancesDoNotResetTheLaneAtTheSecondGateStart()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 960);
        fixture.Project.GlobalResetDefaults.Controllers[11] = 77;
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 60, 11, 100));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        LogicalNote first = CompilerTestProject.AddNote(
            fixture.Segment,
            fixture.Instrument,
            0,
            240);
        LogicalNote second = CompilerTestProject.AddNote(
            fixture.Segment,
            fixture.Instrument,
            120,
            240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);
        CanonicalMidiEvent reset = Assert.Single(result.Events.ToArray(), value =>
            value.Tick < 960
            && value.Role == CanonicalEventRole.Reset
            && value.Message.MessageType == MidiMessageType.ControlChange
            && value.Message.Byte1 == 11);

        Assert.Equal(0, reset.Tick);
        Assert.Equal(first.Id, reset.Source.LogicalNoteId);
        Assert.DoesNotContain(result.Events.ToArray(), value =>
            value.Tick == 120
            && value.Role is CanonicalEventRole.Reset or CanonicalEventRole.InitialState
            && value.Source.LogicalNoteId == second.Id);
    }

    [Fact]
    public void HoldControllerStatePersistsAfterOrdinaryEndUntilSegmentHardBoundary()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 0, 64, 127));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        _ = CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);

        Assert.Contains(result.Events.ToArray(), value =>
            value.Tick == 0
            && value.Role == CanonicalEventRole.ControlChange
            && value.Message.Byte1 == 64
            && value.Message.Byte2 == 127);
        Assert.DoesNotContain(result.Events.ToArray(), value =>
            value.Tick == 240
            && value.Role == CanonicalEventRole.Reset
            && value.Message.Byte1 == 64);
        Assert.Contains(result.Events.ToArray(), value =>
            value.Tick == 480
            && value.Role == CanonicalEventRole.Reset
            && value.Message.Byte1 == 64
            && value.Message.Byte2 == 0);
    }

    [Fact]
    public void SegmentSplitCutsCrossingNoteAndWritesRightParameterStartState()
    {
        MidoraProject project = new(480);
        Segment source = new(project) { ProjectStartTick = 100, LengthTicks = 400, ContentOffsetTick = 20 };
        source.Notes.Add(new LogicalNote(project) { StartTick = 100, LengthTicks = 200, Note = 60, Velocity = 100 });
        LogicalParameterLane lane = new(project) { ParameterId = project.AllocateStableId() };
        lane.Points.Add(new(project, 20, 0, CurveInterpolation.Step));
        lane.Points.Add(new(project, 420, 1, CurveInterpolation.Step));
        source.ParameterLanes.Add(lane);

        SegmentSplitResult split = SegmentEditing.Split(project, source, 300);

        Assert.Equal(200, split.Left.LengthTicks);
        Assert.Equal(200, split.Right.LengthTicks);
        LogicalNote leftNote = Assert.Single(split.Left.Notes);
        Assert.Equal(120, leftNote.LengthTicks); // content split tick = 220
        Assert.Empty(split.Right.Notes);
        CurvePoint rightStart = Assert.Single(split.Right.ParameterLanes[0].Points, value => value.Tick == 220);
        Assert.Equal(0, rightStart.Value, 12);
        Assert.Equal(CurveInterpolation.Step, rightStart.Interpolation);
    }

    [Fact]
    public void SegmentSplitBeforeFirstParameterPointPreservesImplicitDefault()
    {
        MidoraProject project = new(480);
        Segment source = new(project) { LengthTicks = 400 };
        LogicalParameterLane lane = new(project) { ParameterId = project.AllocateStableId() };
        lane.Points.Add(new(project, 300, 0.8));
        source.ParameterLanes.Add(lane);

        SegmentSplitResult split = SegmentEditing.Split(project, source, 200);

        Assert.Empty(split.Left.ParameterLanes[0].Points);
        CurvePoint point = Assert.Single(split.Right.ParameterLanes[0].Points);
        Assert.Equal(300, point.Tick);
        Assert.Equal(0.8, point.Value);
    }

    [Fact]
    public void CanonicalResultFreezesAllConductorContext()
    {
        var fixture = CompilerTestProject.Create();
        fixture.Project.Conductor.Tempos.Add(new(fixture.Project, 480, 90));
        fixture.Project.Conductor.TimeSignatures.Add(new(fixture.Project, 960, 3, 4));
        fixture.Project.Conductor.KeySignatures.Add(new(fixture.Project, 0, -2, true));
        fixture.Project.Conductor.Markers.Add(new(fixture.Project, 720, "Verse"));

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest { EndTick = 1_200 });

        Assert.Equal(2, result.Conductor.Tempos.Length);
        Assert.Equal(2, result.Conductor.TimeSignatures.Length);
        Assert.Single(result.Conductor.KeySignatures.ToArray());
        Assert.Single(result.Conductor.Markers.ToArray());
    }

    [Fact]
    public void DiscreteTemplatePointWinsOverCurveAtTheSameTick()
    {
        var fixture = CompilerTestProject.Create();
        ValueCurve curve = new(fixture.Project) { Target = MidiValueTarget.ControlChange(1) };
        curve.Points.Add(new(fixture.Project, 0, 20));
        curve.Points.Add(new(fixture.Project, 100, 40));
        fixture.Voice.Curves.Add(curve);
        fixture.Voice.Events.Add(TemplateEvent.ControlChange(fixture.Project, 0, 1, 80));
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(fixture.Project);
        var writes = result.Events.ToArray().Where( value => value.Tick == 0
            && value.Message.MessageType == MidiMessageType.ControlChange && value.Message.Byte1 == 1).ToArray();
        Assert.Equal([CanonicalEventRole.Reset, CanonicalEventRole.ControlChange], writes.Select(e => e.Role));
        CanonicalMidiEvent controller = writes[1];

        Assert.Equal((byte)80, controller.Message.Byte2);
    }
}
