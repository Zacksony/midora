using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public void OnlyTheFinalHeldValueReachesPlaybackAndRangeRestore(bool isolated, bool pitch, bool change)
    {
        using Score f = new(isolated);
        foreach ((int tick, int value) in new[] { (0, 80), (20, 20), (25, 30), (31, 40) })
            f.Voice.Events.Add(pitch
                ? new(f.Project) { Kind = TemplateEventKind.PitchBend, Tick = tick, Value = tick == 0 ? value : -value }
                : TemplateEvent.ControlChange(f.Project, tick, 11, value));
        var mapping = f.Map(pitch ? MidiValueTarget.PitchBend : Expression, 60);
        mapping.Steps.Add(f.Source(mapping));
        if (change) f.Lane(mapping, (25, 35));

        static int Read(CanonicalMidiEvent e) => e.Message.MessageType == MidiMessageType.PitchWheelChange
            ? (e.Message.Byte1 | e.Message.Byte2 << 7) - 8192 : e.Message.Byte2;
        CanonicalMidiEvent[] Values(CanonicalCompiledResult result) => pitch
            ? Output(result).Where(e => e.Message.MessageType == MidiMessageType.PitchWheelChange).ToArray() : Cc(result);
        f.Check(result =>
        {
            var items = Values(result);
            (long, int)[] expected = change ? [(0, 60), (25, 35)] : [(0, 60)];
            Assert.Equal(expected, items.Select(e => (e.Tick, Read(e))));
            Assert.All(items, e => Assert.Equal(mapping.Id, e.Source.LogicalParameterMappingId));
        });
        var range = f.Compiler.CompileFull(f.Project, new() { StartTick = 21, EndTick = 48 });
        var restored = Assert.Single(Values(range), e => e.Role == CanonicalEventRole.RangeRestore);
        Assert.Equal(60, Read(restored));
        Assert.Equal(mapping.Id, restored.Source.LogicalParameterMappingId);
        Assert.Contains(range.Events.ToArray(), e => e.Tick == 48 && e.Role == CanonicalEventRole.Reset);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void RepeatedProgramRequiresAnExplicitTemplatePc(bool explicitPc, bool mapped)
    {
        using Score f = new();
        f.Voice.InitialState.BankMsb = 5;
        f.Voice.InitialState.BankLsb = 7;
        f.Voice.InitialState.Program = 12;
        f.Voice.Events.Add(TemplateEvent.Bank(f.Project, 12, null, 9));
        if (explicitPc) f.Voice.Events.Add(TemplateEvent.Program(f.Project, 36, 14));
        var mapping = f.Map(MidiValueTarget.Program, 12);
        f.Lane(mapping, (36, 12));
        mapping.Steps.IsEnabled = mapped;
        f.Check(r =>
        {
            var pcs = Output(r).Where(e => e.Message.MessageType == MidiMessageType.ProgramChange);
            (long, int)[] expected = explicitPc ? [(0, 12), (36, mapped ? 12 : 14)] : [(0, 12)];
            Assert.Equal(expected, pcs.Select(e => (e.Tick, (int)e.Message.Byte1)));
            Assert.Equal(9, Assert.Single(Cc(r, 32), e => e.Tick == 12).Message.Byte2);
        });
    }

    [Fact]
    public void ResetIsNotAMappingInputAndTheTemplateIsNotRewritten()
    {
        using Score f = new();
        f.Project.GlobalResetDefaults.Controllers[1] = 76;
        var template = TemplateEvent.ControlChange(f.Project, 17, 1, 44);
        f.Voice.Events.Add(template);
        var mapping = f.Map(MidiValueTarget.ControlChange(1), 1);
        mapping.Steps.Add(f.Source(mapping, MappingOperation.Add));
        f.Check(r =>
        {
            Assert.Equal([(0L, 1), (17L, 45)], Cc(r, 1).Select(e => (e.Tick, (int)e.Message.Byte2)));
            Assert.Contains(r.Events.ToArray(), e => e.Role == CanonicalEventRole.Reset && e.Tick == r.EndTick
                && e.Message.Byte1 == 1 && e.Message.Byte2 == 76);
        });
        Assert.Equal(44, template.Value);
    }

    [Fact]
    public void DisabledRoutesAndSaturatedValuesDoNotShareThePreviousRevision()
    {
        using Score f = new();
        f.Voice.Events.AddRange([TemplateEvent.ControlChange(f.Project, 0, 11, 80),
            TemplateEvent.ControlChange(f.Project, 20, 11, 20), TemplateEvent.ControlChange(f.Project, 25, 11, 30)]);
        var mapping = f.Map(Expression, 127, MappingOverflow.Clamp);
        mapping.Steps.Add(f.Source(mapping, MappingOperation.Add));
        var before = f.Compiler.CompileFull(f.Project);
        Assert.Equal(127, Assert.Single(Cc(before)).Message.Byte2);
        mapping.Steps.IsEnabled = false;
        var after = f.Compiler.CompileIncremental(f.Project, new() { EventInstrumentIds = { f.Instrument.Id } });
        Assert.Equal([80, 20, 30], Cc(after).Select(e => (int)e.Message.Byte2));
        using MidoraCompiler independent = new();
        Assert.Equal(independent.CompileFull(f.Project).Fingerprint, after.Fingerprint);
        Assert.Equal(127, Assert.Single(Cc(before)).Message.Byte2);
    }

    [Theory]
    [InlineData(79)]
    [InlineData(80)]
    [InlineData(81)]
    public void AdjacentTriggersUseTheirOwnHalfOpenWindows(int change)
    {
        using Score f = new(false);
        var next = CompilerTestProject.AddNote(f.Segment, f.Instrument, 180, 8);
        var mapping = f.Map(Expression, 70);
        f.Lane(mapping, (change, 60));
        f.Check(r =>
        {
            var points = Cc(r);
            var first = points.Where(p => p.Source.LogicalNoteId == f.Trigger.Id);
            Assert.Equal(change == 79 ? new long[] { 0, 79 } : [0], first.Select(p => p.Tick));
            var second = points.Where(p => p.Source.LogicalNoteId == next.Id);
            Assert.Equal(change == 81 ? new[] { (80L, 70), (81L, 60) } : [(80L, 60)],
                second.Select(p => (p.Tick, (int)p.Message.Byte2)));
        });
    }

    [Fact]
    public void LoopAndReleaseHoldTheUnmappedSourceUntilTheLastActiveTick()
    {
        using Score f = new();
        f.Instrument.LoopStartTick = 10;
        f.Instrument.LoopEndTick = 20;
        f.Voice.Events.AddRange([TemplateEvent.ControlChange(f.Project, 0, 11, 100),
            TemplateEvent.ControlChange(f.Project, 10, 11, 80), TemplateEvent.ControlChange(f.Project, 15, 11, 70)]);
        InstrumentEnvelope envelope = new(f.Project) { ReleaseTicks = 5, EndValue = 0 };
        f.Instrument.Envelopes.Add(envelope);
        var mapping = f.Map(Expression, 60, MappingOverflow.Clamp);
        mapping.Steps.Add(f.Source(mapping, MappingOperation.Add));
        mapping.Steps.Add(new(f.Project)
        {
            Source = MappingSource.Envelope, Operation = MappingOperation.Multiply, EnvelopeId = envelope.Id
        });
        f.Lane(mapping, (59, 5), (83, 10), (85, 100));
        var reference = new List<(long, int)>();
        for (int tick = 0; tick < 85; tick++)
        {
            int held = tick < 10 ? 100 : tick < 80 && tick % 10 < 5 ? 80 : 70;
            int add = tick < 59 ? 60 : tick < 83 ? 5 : 10;
            double gain = tick < 80 ? 1 : (84 - tick) / 4d;
            int expected = Math.Min(127, (int)Math.Round((held + add) * gain, MidpointRounding.AwayFromZero));
            if (tick == 0 || expected != reference[^1].Item2) reference.Add((tick, expected));
        }
        f.Check(r => Assert.Equal(reference, Cc(r).Select(e => (e.Tick, (int)e.Message.Byte2))));
    }

    [Fact]
    public void OverrideDoesNotLeakAcrossTheRawPageBoundaryOrSwallowOtherTargets()
    {
        using Score f = new();
        f.Instrument.TemplateLengthTicks = f.Trigger.LengthTicks = f.Segment.LengthTicks = 5010;
        for (int i = 0; i < 5000; i++)
            f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, i, 11, i % 128));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 4521, 7, 44));
        var mapping = f.Map(Expression, 61);
        f.Lane(mapping, (4500, 62));
        f.Check(r =>
        {
            Assert.Equal([(0L, 61), (4500L, 62)], Cc(r).Select(e => (e.Tick, (int)e.Message.Byte2)));
            Assert.Contains(Cc(r, 7), e => e.Tick == 4521 && e.Message.Byte2 == 44);
        });
    }
}
