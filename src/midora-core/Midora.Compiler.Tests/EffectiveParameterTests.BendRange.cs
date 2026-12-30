using Midora.Domain;
using Midora.Mapping.Contract.V2;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    private static readonly MidiValueTarget Range = MidiValueTarget.Rpn(0);
    private static readonly MidiValueTarget Semis = MidiValueTarget.PitchBendRangeSemitones;
    private static readonly MidiValueTarget Cents = MidiValueTarget.PitchBendRangeCents;

    private static TemplateEvent Dedicated(Score f, int semis, int cents, long tick = 12) =>
        new(f.Project) { Kind = TemplateEventKind.PitchBendRange, Tick = tick, Value = semis, SecondaryValue = cents };

    private static CanonicalMidiEvent[] BendRows(IEnumerable<CanonicalMidiEvent> events, long tick) =>
        events.Where(e => e.Tick == tick && e.Message.MessageType == MidiMessageType.ControlChange
            && e.Message.Byte1 is 101 or 100 or 6 or 38).ToArray();

    private static CanonicalMidiEvent[] ExpectRange(IEnumerable<CanonicalMidiEvent> events, long tick, int? semi, int? cent)
    {
        var actual = BendRows(events, tick);
        List<(int, int)> expected = [(101, 0), (100, 0)];
        if (semi.HasValue) expected.Add((6, semi.Value));
        if (cent.HasValue) expected.Add((38, cent.Value));
        expected.AddRange([(101, 127), (100, 127)]);
        Assert.Equal(expected, Wire(actual));
        Assert.Single(actual.Select(e => e.SemanticGroup).Distinct());
        Assert.Single(actual.Select(e => e.SemanticTargetKey).Distinct());
        return actual;
    }

    [Fact]
    public void PackedDefaultsAndOverridesMergeAtEachScopeNotAtTheEnd()
    {
        using Score f = new();
        f.Project.GlobalInitialState.PitchBendRangeSemitones = 30;
        f.Project.GlobalInitialState.PitchBendRangeCents = 70;
        f.Instrument.InitialState.RegisteredParameters[0] = 931;
        f.Instrument.InitialState.PitchBendRangeSemitones = 12;
        f.Voice.InitialState.PitchBendRangeCents = 40;
        f.Project.GlobalResetDefaults.RegisteredParameters[0] = 931;
        f.Project.GlobalResetDefaults.PitchBendRangeSemitones = 14;
        f.Check(r =>
        {
            ExpectRange(Output(r), 0, 12, 40);
            ExpectRange(r.Events.ToArray().Where(e => e.Role == CanonicalEventRole.Reset), 0, 14, 35);
            ExpectRange(r.Events.ToArray().Where(e => e.Role == CanonicalEventRole.Reset), r.EndTick, 14, 35);
        });
        f.Voice.InitialState.PitchBendRangeCents = null;
        f.Check(r => ExpectRange(Output(r), 0, 12, 35));
        Assert.Equal(256, MidiValueTargetDefaults.GetDefaultValue(Range));
        Assert.Equal(0, MidiValueTargetDefaults.GetDefaultValue(MidiValueTarget.Nrpn(0)));
    }

    [Theory]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 12)]
    [InlineData(false, true, 12)]
    public void BendCrossEntryBaseIsHeldNotFedBack(bool packed, bool semi, int tick)
    {
        using Score f = new();
        f.Voice.InitialState.RegisteredParameters[0] = 12 * 128 + 35;
        var ev = packed ? Parameter(f, 0, 24 * 128 + 50, tick) : Dedicated(f, 24, 50, tick);
        f.Voice.Events.Add(ev);
        var map = f.Map(semi ? Semis : Cents, 1);
        map.Steps.Add(f.Source(map, MappingOperation.Add));
        f.Check(r =>
        {
            var output = Output(r);
            if (tick != 0) ExpectRange(output, 0, semi ? 13 : 12, semi ? 35 : 36);
            var group = ExpectRange(output, tick, semi ? 25 : 24, semi ? 50 : 51);
            Assert.Equal(ev.Id, group[semi ? 3 : 2].Source.SourceEventId);
            Assert.Equal(map.Id, group[semi ? 2 : 3].Source.LogicalParameterMappingId);
            Assert.DoesNotContain(output, e => e.Tick > tick && e.Message.Byte1 is 6 or 38);
        });
        foreach (long start in new[] { 1, 12, 13, 63 })
        {
            var part = Output(f.Compiler.CompileFull(f.Project, new() { StartTick = start, EndTick = 79 }));
            bool previous = start <= tick;
            ExpectRange(part.Where(e => e.Role == CanonicalEventRole.RangeRestore), start,
                (previous ? 12 : 24) + (semi ? 1 : 0), (previous ? 35 : 50) + (semi ? 0 : 1));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BendWholeThenComponentsRegardlessOfInterGroupOrder(bool reverse)
    {
        using Score f = new();
        var semi = f.Map(Semis, 1);
        semi.Steps.Add(f.Constant(MappingOperation.Add, 3));
        var packed = f.Map(Range, 930.8);
        var extra = f.Map(Semis, 5);
        extra.Steps.Add(f.Function("value + context.TargetOriginalValue - 9", nameof(MappingContextV2.TargetOriginalValue)));
        if (reverse)
        {
            f.Instrument.ParameterMappings.Remove(packed);
            f.Instrument.ParameterMappings.Insert(0, packed);
        }
        f.Lane(packed, (11, 12 * 128 + 39), (23, 1635));
        f.Check(r =>
        {
            var events = Output(r);
            var group = ExpectRange(events, 0, 8, 35);
            Assert.Equal(extra.Id, group[2].Source.LogicalParameterMappingId);
            Assert.Equal(packed.Id, group[3].Source.LogicalParameterMappingId);
            ExpectRange(events, 11, 18, 39);
            ExpectRange(events, 23, 18, 99);
            Assert.Equal(3, Cc(r, 6).Length);
        });
    }

    [Fact]
    public void ContinuousBendComponentsUseTheCompletedWholeWithoutFeedback()
    {
        using Score f = new();
        f.Voice.InitialState.RegisteredParameters[0] = 12 * 128 + 40;
        var point = Parameter(f, 0, 24 * 128 + 50);
        point.ValueMappings.Add(f.Constant(MappingOperation.Add, 1));
        f.Voice.Events.Add(point);
        Gain(f, Semis, 0.5);
        Gain(f, Cents, 0.5);
        var extra = f.Map(Cents, 3);
        extra.Steps.Add(f.Source(extra, MappingOperation.Add));
        f.Check(r =>
        {
            var rows = Output(r);
            ExpectRange(rows, 0, 6, 23);
            ExpectRange(rows, 12, 12, 29);
            Assert.Equal(2, Cc(r, 6).Length);
            Assert.Equal(2, Cc(r, 38).Length);
        });
        ExpectRange(Output(f.Compiler.CompileFull(f.Project, new() { StartTick = 33, EndTick = 60 })),
            33, 12, 29);
    }

    [Fact]
    public void InvalidContinuousWholeMustFailBeforeComponentOrLogicalOverride()
    {
        using Score f = new();
        f.Voice.InitialState.RegisteredParameters[0] = 200; // (1,72), halved to (0,100)
        var invalid = Gain(f, Range, 0.5);
        Gain(f, Cents, 0.5);
        f.Map(Range, 256);
        f.Check(r =>
        {
            var d = Failure(r, "MIDORA2101");
            Assert.Equal(invalid.Steps[0].Id, d.Source.MappingStepId);
            Assert.Equal(invalid.Steps[0].EnvelopeId, d.Source.EnvelopeId);
            Assert.Contains("RPN 0", d.Message);
        });
    }

    [Fact]
    public void BendInvalidWholeGroupCannotBeRepairedByLaterCents()
    {
        using Score f = new();
        f.Map(Cents, 10);
        var bad = f.Map(Range, 1636, MappingOverflow.Clamp);
        f.Check(r => Assert.Equal(bad.Id, Failure(r, "MIDORA2102").Source.LogicalParameterMappingId));
    }

    [Fact]
    public void BendOnlyChangedComponentDoesNotRewriteOtherAndCutRestoresOneCompleteGroup()
    {
        using Score f = new();
        f.Voice.InitialState.PitchBendRangeSemitones = 12;
        f.Voice.InitialState.PitchBendRangeCents = 35;
        var semi = f.Map(Semis, 1);
        semi.Steps.Add(f.Source(semi, MappingOperation.Add));
        f.Lane(semi, (10, 3), (16, 2), (22, 1));
        f.Voice.Events.Add(Parameter(f, 0, 931, 15));
        f.Check(r =>
        {
            ExpectRange(Output(r), 0, 13, 35);
            ExpectRange(Output(r), 10, 15, null);
            ExpectRange(Output(r), 15, 10, 35);
            ExpectRange(Output(r), 16, 9, null);
            ExpectRange(Output(r), 22, 8, null);
        });
        foreach (var (tick, expected) in new[] { (10, 13), (15, 15), (16, 10), (17, 9), (24, 8) })
        {
            var range = f.Compiler.CompileFull(f.Project, new() { StartTick = tick, EndTick = 39 });
            ExpectRange(Output(range).Where(e => e.Role == CanonicalEventRole.RangeRestore), tick, expected, 35);
            ExpectRange(range.Events.ToArray(), 39, 2, 0);
        }
    }
}
