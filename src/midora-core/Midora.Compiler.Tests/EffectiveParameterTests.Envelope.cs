using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    private static SubVoiceEventMapping Gain(Score f, MidiValueTarget target, double gain)
    {
        InstrumentEnvelope envelope = new(f.Project)
        {
            StartValue = gain, PeakValue = gain, SustainValue = gain, EndValue = gain
        };
        f.Instrument.Envelopes.Add(envelope);
        SubVoiceEventMapping mapping = f.Voice.GetOrCreateEventMapping(TemplateEventMidiTargets.ToMappingTarget(target));
        mapping.Steps.Add(new(f.Project)
        {
            Source = MappingSource.Envelope, EnvelopeId = envelope.Id, Operation = MappingOperation.Multiply
        });
        return mapping;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ErrorSourceStopsAtFailingStepEvenIfLaterStepUsesAnEnvelope(bool bend)
    {
        using Score f = new();
        var mapping = Gain(f, bend ? Range : Expression, 0.5);
        var bad = new ValueMappingStep(f.Project)
        {
            Operation = MappingOperation.ValueDivideConstant,
            DivideByZero = DivideByZeroPolicy.Fail
        };
        mapping.Steps.Insert(0, bad);
        f.Check(r =>
        {
            var error = Failure(r, "MIDORA2101");
            Assert.Equal(bad.Id, error.Source.MappingStepId);
            Assert.Equal(default, error.Source.EnvelopeId);
            Assert.Equal(default, error.Source.MappingFunctionId);
            Assert.Equal(f.Voice.Id, error.Source.SubVoiceId);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnvelopeHoldsWinningInputNotTheMappedOutputOrTheOverriddenCurve(bool logical)
    {
        using Score f = new();
        f.Voice.InitialState.Controllers[11] = 100;
        var mapping = Gain(f, Expression, 0.5);
        ValueCurve curve = new(f.Project) { Target = Expression };
        curve.Points.Add(new(f.Project, 8, 70, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 12, 54, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 15, 71, CurveInterpolation.Step));
        curve.Points.Add(new(f.Project, 33, 52, CurveInterpolation.Step));
        f.Voice.Curves.Add(curve);
        var point = TemplateEvent.ControlChange(f.Project, 12, 11, 90);
        f.Voice.Events.Add(point);
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 31, 11, 72));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 38, 11, 52));
        if (logical)
        {
            var scale = f.Map(Expression, 1.5);
            scale.Steps.Add(f.Source(scale, MappingOperation.Multiply));
        }
        var expected = new[] { (0L, 50), (8L, 35), (12L, 45), (15L, 36), (33L, 26) }
            .Select(p => (p.Item1, logical ? (p.Item2 * 3 + 1) / 2 : p.Item2)).ToArray();
        f.Check(r =>
        {
            var rows = Cc(r);
            Assert.Equal(expected, rows.Select(e => (e.Tick, (int)e.Message.Byte2)));
            if (!logical)
            {
                Assert.Equal(curve.Id, rows[1].Source.ValueCurveId);
                Assert.Equal(point.Id, rows[2].Source.SourceEventId);
                Assert.All(rows, e => Assert.Equal(mapping.Steps[0].Id, e.Source.MappingStepId));
            }
        });
        foreach (var cut in new[] { 1, 8, 9, 12, 13, 31, 32, 33, 40 })
        {
            var recovered = Cc(f.Compiler.CompileFull(f.Project, new() { StartTick = cut, EndTick = 60 }));
            Assert.Equal(expected.Last(p => p.Item1 < cut).Item2,
                Assert.Single(recovered, r => r.Role == CanonicalEventRole.RangeRestore).Message.Byte2);
        }
    }
}
