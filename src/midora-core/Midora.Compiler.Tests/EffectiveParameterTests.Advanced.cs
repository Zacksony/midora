using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    private static TemplateEvent Parameter(Score f, int number, int value, long tick = 12, bool registered = true) =>
        new(f.Project)
        {
            Kind = registered ? TemplateEventKind.RegisteredParameter : TemplateEventKind.NonRegisteredParameter,
            Number = number, Value = value, Tick = tick
        };

    private static (int, int)[] Wire(IEnumerable<CanonicalMidiEvent> items) =>
        items.Where(e => e.Message.MessageType == MidiMessageType.ControlChange)
            .Select(e => ((int)e.Message.Byte1, (int)e.Message.Byte2)).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdvancedNullAndHandwrittenDataEntryKeepDistinctSelectionContexts(bool earlyRaw)
    {
        using Score f = new();
        if (earlyRaw)
        {
            // Exercise both history entry paths: raw bytes from the start, or
            // a later handwritten selector after a run of advanced writes.
            f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 1, 101, 127));
            f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 2, 100, 127));
        }
        var advanced = Parameter(f, 16383, 257, 10, registered: false);
        f.Voice.Events.Add(advanced);
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 16, 99, 1));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 17, 98, 2));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 19, 6, 33));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 24, 38, 12));

        foreach (int cut in new[] { 11, 16, 18, 19, 20, 24, 25 })
        {
            var result = Output(f.Compiler.CompileFull(f.Project, new() { StartTick = cut, EndTick = 40 }));
            var restored = result.Where(e => e.Role == CanonicalEventRole.RangeRestore).ToArray();
            var origin = Array.FindIndex(restored, e => e.Source.SourceEventId == advanced.Id);
            Assert.True(origin >= 0);
            var group = restored[origin..(origin + 6)];
            Assert.All(group, e => Assert.Equal(advanced.Id, e.Source.SourceEventId));
            Assert.Equal([(99, 127), (98, 127), (6, 2), (38, 1), (101, 127), (100, 127)], Wire(group));
            // Initial bend range may also be restored. The last selector pair
            // must nevertheless be the exact context left by the source.
            List<(int, int)> expected = [(101, 127), (100, 127)];
            if (cut > 16) expected.Add((99, 1));
            if (cut > 17) expected.Add((98, 2));
            if (cut > 19) expected.Add((6, 33));
            if (cut > 24) expected.Add((38, 12));
            var protocol = Wire(restored).Where(x => x.Item1 is 99 or 98 or 6 or 38 or 101 or 100);
            Assert.Equal(expected, protocol.TakeLast(expected.Count));

            var retained = result.Where(e => e.Role != CanonicalEventRole.RangeRestore);
            Assert.Equal(new (int, int)[] { (99, 1), (98, 2), (6, 33), (38, 12) }.Skip(expected.Count - 2),
                Wire(retained));
        }
    }

    [Theory]
    [InlineData(0, 1635, true, true)]
    [InlineData(0, 1636, true, false)]
    [InlineData(0, 1663, true, false)]
    [InlineData(0, 1664, true, true)]
    [InlineData(0, 16355, true, true)]
    [InlineData(0, 16356, true, false)]
    [InlineData(0, 16383, true, false)]
    [InlineData(0, 16383, false, true)]
    [InlineData(1, 16383, true, true)]
    [InlineData(16382, 16383, true, true)]
    [InlineData(16383, 0, true, false)]
    [InlineData(16383, 16383, false, true)]
    public void AdvancedIdentityAndDataAreIndependent(int number, int data, bool registered, bool valid)
    {
        using Score f = new();
        var item = Parameter(f, number, data, registered: registered);
        f.Voice.Events.Add(item);
        f.Check(r =>
        {
            if (!valid)
            {
                var error = Failure(r, "MIDORA1246");
                Assert.Equal(item.Id, error.Source.SourceEventId);
                Assert.Equal(12, error.Source.Tick);
                Assert.Contains(number == 0 ? "RPN 0" : "16383", error.Message);
                return;
            }
            var events = Output(r).Where(e => e.Tick == 12).ToArray();
            Assert.Single(events.Select(e => e.SemanticGroup).Distinct());
            Assert.Equal([(registered ? 101 : 99, number / 128), (registered ? 100 : 98, number % 128),
                (6, data / 128), (38, data % 128), (101, 127), (100, 127)], Wire(events));
        });
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("instrument")]
    [InlineData("template")]
    [InlineData("curve")]
    [InlineData("chain")]
    [InlineData("route")]
    public void OldRecordsAreDiagnosedEvenWithoutATriggerAndRespectDefinitionScope(string origin)
    {
        using Score f = new();
        f.Track.Segments.Clear();
        switch (origin)
        {
            case "initial": f.Voice.InitialState.RegisteredParameters[0] = 1636; break;
            case "instrument": f.Instrument.InitialState.RegisteredParameters[16383] = 5; break;
            case "template": f.Voice.Events.Add(Parameter(f, 16383, 0)); break;
            case "curve":
                ValueCurve curve = new(f.Project) { Target = MidiValueTarget.Rpn(0) };
                curve.Points.Add(new(f.Project, 12, 1663));
                f.Voice.Curves.Add(curve);
                break;
            case "chain":
                f.Voice.GetOrCreateEventMapping(TemplateEventMappingTarget.Create(TemplateEventKind.RegisteredParameter,
                    16383, TemplateEventMappingParameter.Value));
                break;
            case "route": f.Map(MidiValueTarget.Rpn(16383), 60); break;
        }
        var bound = f.Compiler.CompileFull(f.Project);
        Assert.False(bound.IsConsumable);
        Assert.Contains(bound.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Source.EventInstrumentId == f.Instrument.Id && d.Message.Contains("RPN", StringComparison.Ordinal));
        var excluded = f.Compiler.CompileFull(f.Project, new() { IncludedTrackIds = [] });
        Assert.True(excluded.IsConsumable);
        Assert.DoesNotContain(excluded.Diagnostics, d => d.Source.EventInstrumentId == f.Instrument.Id);
        f.Track.EventInstrumentUsageId = null;
        f.Project.EventInstrumentUsages.Clear();
        var unused = f.Compiler.CompileFull(f.Project);
        Assert.True(unused.IsConsumable);
        Assert.Contains(unused.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning
            && d.Source.EventInstrumentId == f.Instrument.Id && d.Message.Contains("RPN", StringComparison.Ordinal));
        f.Project.GlobalResetDefaults.RegisteredParameters[0] = 1663;
        var always = f.Compiler.CompileFull(f.Project, new() { IncludedTrackIds = [] });
        Assert.False(always.IsConsumable);
        Assert.Contains(always.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Reset", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("curve")]
    [InlineData("step")]
    [InlineData("final")]
    [InlineData("intermediate")]
    public void PackedBendRangeValidatedAfterRoundingAtEachCompletedLayer(string mode)
    {
        using Score f = new();
        if (mode == "curve")
        {
            ValueCurve curve = new(f.Project) { Target = MidiValueTarget.Rpn(0) };
            curve.Points.Add(new(f.Project, 0, 1635));
            curve.Points.Add(new(f.Project, 29, 1664));
            curve.TargetSettings.Overflow = MappingOverflow.Clamp;
            f.Voice.Curves.Add(curve);
        }
        if (mode == "step")
        {
            var point = Parameter(f, 0, 1635);
            point.ValueMappings.Add(f.Constant(MappingOperation.Add, 0.5));
            point.ValueTargetSettings.Overflow = MappingOverflow.Clamp;
            f.Voice.Events.Add(point);
        }
        if (mode is "final" or "intermediate")
        {
            var first = f.Map(MidiValueTarget.Rpn(0), 1636, MappingOverflow.Clamp);
            first.Steps.Add(f.Source(first));
        }
        if (mode != "final") f.Map(MidiValueTarget.Rpn(0), 1664, MappingOverflow.Clamp);
        f.Check(r =>
        {
            if (mode == "intermediate")
            {
                Assert.Contains(Cc(r, 6), e => e.Message.Byte2 == 13);
                return;
            }
            var error = Failure(r, mode == "final" ? "MIDORA2102" : "MIDORA2101");
            Assert.Contains("RPN 0", error.Message);
            if (mode == "curve")
            {
                Assert.Equal(f.Voice.Curves[0].Id, error.Source.ValueCurveId);
                Assert.Equal(1, error.Source.Tick);
            }
        });
    }
}
