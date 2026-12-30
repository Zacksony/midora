using Midora.Domain;
using Midora.Mapping.Contract.V2;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    private static readonly MidiValueTarget Expression = MidiValueTarget.ControlChange(11);

    // Small independent source fixture: event ticks are template-relative, but lane
    // points start at content tick 100. The compiler must not confuse the clocks.
    private sealed class Score : IDisposable
    {
        public MidoraProject Project { get; }
        public LogicalTrack Track { get; }
        public Segment Segment { get; }
        public EventInstrument Instrument { get; }
        public SubVoice Voice { get; }
        public LogicalNote Trigger { get; }
        public MidoraCompiler Compiler { get; } = new();

        public Score(bool isolated = true)
        {
            (Project, Track, Segment, Instrument, Voice) = CompilerTestProject.Create(segmentLength: 100);
            Segment.ContentOffsetTick = 100;
            Instrument.RequiresChannelIsolation = isolated;
            Instrument.ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff;
            Voice.Events.Add(TemplateEvent.Note(Project, 0, 50, 60, 100));
            Trigger = CompilerTestProject.AddNote(Segment, Instrument, 100, 80);
        }

        public LogicalParameterMapping Map(MidiValueTarget target, double input,
            MappingOverflow overflow = MappingOverflow.Fail, MappingRounding rounding = MappingRounding.Round)
        {
            LogicalParameterDefinition definition = new(Project)
            {
                Name = "source " + Instrument.LogicalParameters.Count,
                Type = LogicalParameterType.Double,
                Minimum = -8192,
                Maximum = 16383,
                DefaultValue = input
            };
            Instrument.LogicalParameters.Add(definition);
            LogicalParameterMapping mapping = new(Project)
            {
                ParameterId = definition.Id, SubVoiceId = Voice.Id, Target = target
            };
            mapping.TargetSettings.Overflow = overflow;
            mapping.TargetSettings.Rounding = rounding;
            Instrument.ParameterMappings.Add(mapping);
            return mapping;
        }

        public void Lane(LogicalParameterMapping mapping, params (long Offset, double Value)[] changes)
        {
            LogicalParameterLane lane = new(Project) { ParameterId = mapping.ParameterId };
            foreach (var point in changes)
                lane.Points.Add(new(Project, 100 + point.Offset, point.Value, CurveInterpolation.Step));
            Segment.ParameterLanes.Add(lane);
        }

        public ValueMappingStep Constant(MappingOperation op, double value) =>
            new(Project) { Operation = op, Source = MappingSource.Constant, Constant = value };

        public ValueMappingStep Source(LogicalParameterMapping mapping, MappingOperation operation = MappingOperation.Override) =>
            new(Project) { Operation = operation, Source = MappingSource.LogicalParameter, LogicalParameterId = mapping.ParameterId };

        public ValueMappingStep Function(string body, params string[] fields)
        {
            CSharpMappingFunction function = new(Project)
            {
                Name = "expression " + Instrument.MappingFunctions.Count, Body = body
            };
            foreach (string field in fields) function.DeclaredContextFields.Add(field);
            Instrument.MappingFunctions.Add(function);
            return new(Project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = function.Id };
        }

        public void Check(Action<CanonicalCompiledResult> check)
        {
            CanonicalCompiledResult full = Compiler.CompileFull(Project);
            check(full);
            CanonicalCompiledResult cached = Compiler.CompileIncremental(Project, new());
            Assert.Equal(full.Fingerprint, cached.Fingerprint);
            Assert.Equal(full.Diagnostics.ToArray(), cached.Diagnostics.ToArray());
            Assert.Equal(full.Events.ToArray(), cached.Events.ToArray());
            check(cached);
            check(new PreviewCompiler().CompileSegment(Project, Track.Id, Segment.Id));
        }

        public void Dispose()
        {
            Compiler.Dispose();
            Project.Dispose();
        }
    }

    private static CanonicalMidiEvent[] Output(CanonicalCompiledResult result)
    {
        Assert.True(result.IsConsumable, string.Join("\n", result.Diagnostics.Select(x => x.Code + ": " + x.Message)));
        return result.Events.ToArray().Where(item => item.Role != CanonicalEventRole.Reset).ToArray();
    }

    private static CanonicalMidiEvent[] Cc(CanonicalCompiledResult result, int number = 11) =>
        Output(result).Where(e => e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == number).ToArray();

    private static CompilerDiagnostic Failure(CanonicalCompiledResult result, string code)
    {
        Assert.False(result.IsConsumable);
        return Assert.Single(result.Diagnostics, d => d.Code == code && d.Severity == DiagnosticSeverity.Error);
    }

    public static TheoryData<double, MappingOverflow, MappingRounding, bool> Matrix
    {
        get
        {
            TheoryData<double, MappingOverflow, MappingRounding, bool> data = new();
            foreach (double input in new[] { 0, 1, 120.6, 127, 127.01, 201, 254.02 })
            foreach (MappingOverflow overflow in new[] { MappingOverflow.Clamp, MappingOverflow.Fail })
            foreach (MappingRounding rounding in new[] { MappingRounding.Round, MappingRounding.Floor, MappingRounding.Ceiling })
            foreach (bool explicitStep in new[] { true, false })
                data.Add(input, overflow, rounding, explicitStep);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void OnlyFinalScalarIsCheckedThenRounded(double input, MappingOverflow overflow, MappingRounding rounding, bool explicitStep)
    {
        using Score f = new();
        var first = f.Map(Expression, input, overflow, rounding);
        var second = f.Map(Expression, 42, overflow, rounding);
        var source = f.Source(first);
        source.IsEnabled = explicitStep;
        first.Steps.Add(source);
        var scale = f.Constant(MappingOperation.Multiply, 0.5);
        second.Steps.Add(scale);
        f.Check(result =>
        {
            if (input == 254.02 && overflow == MappingOverflow.Fail)
            {
                var error = Failure(result, "MIDORA2102");
                Assert.Equal(f.Trigger.Id, error.Source.LogicalNoteId);
                Assert.Equal(f.Voice.Id, error.Source.SubVoiceId);
                Assert.Equal(second.ParameterId, error.Source.LogicalParameterId);
                Assert.Equal(second.Id, error.Source.LogicalParameterMappingId);
                Assert.Equal(scale.Id, error.Source.MappingStepId);
                return;
            }
            int expected = (input, rounding) switch
            {
                (0, _) or (1, MappingRounding.Floor) => 0,
                (1, _) => 1,
                (120.6, MappingRounding.Ceiling) => 61,
                (120.6, _) => 60,
                (127 or 127.01, MappingRounding.Floor) => 63,
                (127 or 127.01, _) => 64,
                (201, MappingRounding.Floor) => 100,
                (201, _) => 101,
                _ => 127
            };
            var item = Assert.Single(Cc(result));
            Assert.Equal(expected, item.Message.Byte2);
            Assert.Equal(second.Id, item.Source.LogicalParameterMappingId);
            Assert.Equal(scale.Id, item.Source.MappingStepId);
        });
    }

    [Theory]
    [InlineData(true, true, 64)]
    [InlineData(true, false, 64)]
    [InlineData(false, true, 100)]
    [InlineData(false, false, 100)]
    public void OnlyExplicitClampCanLimitAnIntermediateValue(bool clamp, bool split, int expected)
    {
        using Score f = new();
        var first = f.Map(Expression, 200);
        first.Steps.Add(f.Source(first));
        if (clamp)
            first.Steps.Add(new(f.Project) { Operation = MappingOperation.Clamp, TargetMinimum = 0, TargetMaximum = 127 });
        (split ? f.Map(Expression, 5) : first).Steps.Add(f.Constant(MappingOperation.Multiply, 0.5));
        f.Check(r => Assert.Equal(expected, Assert.Single(Cc(r)).Message.Byte2));
    }

    [Theory]
    [InlineData("empty", 60)]
    [InlineData("allOff", 60)]
    [InlineData("ignore", 90)]
    [InlineData("disabled", 90)]
    [InlineData("expression", 54)]
    public void AccumulatorIsSeparateFromTheFixedOriginalAndEachRouteInput(string route, int expected)
    {
        using Score f = new();
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 0, 11, 80));
        var first = f.Map(Expression, 10);
        first.Steps.Add(f.Source(first, MappingOperation.Add));
        var second = f.Map(Expression, 60);
        if (route == "allOff") second.Steps.Add(new(f.Project) { IsEnabled = false });
        if (route == "ignore") second.Steps.Add(new(f.Project) { Operation = MappingOperation.Ignore });
        if (route == "disabled") second.Steps.IsEnabled = false;
        if (route == "expression")
        {
            second.Steps.Add(f.Constant(MappingOperation.Add, 7));
            second.Steps.Add(f.Function("value + context.CurrentValue - context.TargetOriginalValue - context.LogicalParameterValue",
                nameof(MappingContextV2.CurrentValue), nameof(MappingContextV2.TargetOriginalValue),
                nameof(MappingContextV2.LogicalParameterValue)));
        }

        var last = route == "disabled" ? first : second;
        f.Check(r =>
        {
            var item = Assert.Single(Cc(r));
            Assert.Equal(expected, item.Message.Byte2);
            Assert.Equal(last.Id, item.Source.LogicalParameterMappingId);
            Assert.Equal(last.ParameterId, item.Source.LogicalParameterId);
            Assert.Equal(last.Steps.LastOrDefault(s => s.IsEnabled)?.Id ?? default, item.Source.MappingStepId);
        });
    }

    [Theory]
    [InlineData("infinity")]
    [InlineData("divide")]
    [InlineData("remap")]
    [InlineData("overflow")]
    public void LaterAssignmentCannotHideStepErrors(string mode)
    {
        using Score f = new();
        var first = f.Map(Expression, 60);
        first.Steps.Add(f.Source(first));
        ValueMappingStep bad = mode switch
        {
            "infinity" => f.Function("value / (context.LogicalParameterValue - 60)", nameof(MappingContextV2.LogicalParameterValue)),
            "divide" => new(f.Project) { Operation = MappingOperation.ValueDivideConstant, DivideByZero = DivideByZeroPolicy.Fail },
            "remap" => new(f.Project) { Operation = MappingOperation.Remap, InputOverflow = MappingInputOverflow.Fail },
            _ => f.Constant(MappingOperation.Multiply, double.MaxValue)
        };
        first.Steps.Add(bad);
        f.Map(Expression, 42);
        f.Check(r =>
        {
            var d = Failure(r, "MIDORA2102");
            Assert.Equal(first.Id, d.Source.LogicalParameterMappingId);
            Assert.Equal(bad.Id, d.Source.MappingStepId);
            Assert.Equal(bad.MappingFunctionId ?? default, d.Source.MappingFunctionId);
        });
    }

    [Theory]
    [InlineData(0.50625, MappingOverflow.Fail, 1.5, 62)]
    [InlineData(2, MappingOverflow.Clamp, 0.5, 64)]
    [InlineData(2, MappingOverflow.Fail, 0.5, -1)]
    public void VoiceBoundaryPrecedesLogicalCalculation(double factor, MappingOverflow policy, double logicalFactor, int expected)
    {
        using Score f = new();
        var template = TemplateEvent.ControlChange(f.Project, 0, 11, 80);
        template.ValueTargetSettings.Overflow = policy;
        template.ValueMappings.Add(f.Constant(MappingOperation.Multiply, factor));
        f.Voice.Events.Add(template);
        f.Map(Expression, 42).Steps.Add(f.Constant(MappingOperation.Multiply, logicalFactor));
        f.Check(r =>
        {
            if (expected < 0) Assert.Equal(template.Id, Failure(r, "MIDORA2101").Source.SourceEventId);
            else Assert.Equal(expected, Assert.Single(Cc(r)).Message.Byte2);
        });
    }
}
