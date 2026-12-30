using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    [Fact]
    public void BendWholeAndComponentsAreCombinedAcrossPreRollLoopAndRelease()
    {
        using Score f = new();
        f.Instrument.PreRollTicks = 5;
        f.Trigger.StartTick = 105;
        f.Instrument.LoopStartTick = 10;
        f.Instrument.LoopEndTick = 20;
        f.Voice.InitialState.RegisteredParameters[0] = 931; // 7:35
        f.Voice.Events.Add(Parameter(f, 0, 12 * 128 + 50, 10));
        f.Voice.Events.Add(Dedicated(f, 15, 60, 15));
        Gain(f, Cents, 0.5);
        f.Instrument.Envelopes[0].ReleaseTicks = 5;
        f.Instrument.Envelopes[0].EndValue = 0;
        var semi = f.Map(Semis, 1);
        semi.Steps.Add(f.Source(semi, MappingOperation.Add));
        f.Lane(semi, (87, 4), (23, 2), (12, 3), (90, 99));
        var cent = f.Map(Cents, 5);
        cent.Steps.Add(f.Source(cent, MappingOperation.Add));
        f.Lane(cent, (65, 7), (87, 8));

        f.Check(r =>
        {
            var events = Output(r);
            int h = 7, l = 35;
            int oldH = -1, oldL = -1;
            for (int tick = 0; tick < 90; tick++)
            {
                // Gate closes at 85. Do not repeat the template event at 15 there.
                bool pair = tick is >= 10 and < 85 && tick % 5 == 0;
                if (pair) (h, l) = tick % 10 == 0 ? (12, 50) : (15, 60);
                int high = h + (tick < 12 ? 1 : tick < 23 ? 3 : tick < 87 ? 2 : 4);
                int low = (int)Math.Round(l * 0.5 * (tick < 85 ? 1 : (89 - tick) / 4d),
                    MidpointRounding.AwayFromZero) + (tick < 65 ? 5 : tick < 87 ? 7 : 8);
                if (oldH == high && oldL == low)
                    Assert.Empty(BendRows(events, tick));
                else
                    ExpectRange(events, tick, pair || high != oldH ? high : null, pair || low != oldL ? low : null);
                (oldH, oldL) = (high, low);
            }
            Assert.Empty(BendRows(events, 90));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DenseCrossPageMappingsHaveOneValuePerTickAndSurviveNewPublications(bool reverse)
    {
        const int n = 4101;
        using Score f = new();
        f.Segment.LengthTicks = f.Trigger.LengthTicks = f.Instrument.TemplateLengthTicks = n;
        var m = f.Map(Semis, 1);
        m.Steps.Add(f.Source(m, MappingOperation.Add));
        f.Map(Expression, 88);
        LogicalParameterLane lane = new(f.Project) { ParameterId = m.ParameterId };
        ValueCurve cc = new(f.Project) { Target = MidiValueTarget.ControlChange(16) };
        f.Segment.ParameterLanes.Add(lane);
        f.Voice.Curves.Add(cc);
        for (int i = 0; i < n; i++)
        {
            int j = reverse ? n - 1 - i : i;
            lane.Points.Add(new(f.Project, j + 100L, j % 10, CurveInterpolation.Step));
            cc.Points.Add(new(f.Project, j, j % 127, CurveInterpolation.Step));
            f.Voice.Events.Add(Parameter(f, 0, 1280 + j % 99, j));
            f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, j, 11, j % 128));
        }
        void Verify(CanonicalCompiledResult r, int edited)
        {
            Assert.True(r.IsConsumable);
            Assert.True(r.HasPagedLogicalEvents);
            var full = r.QueryEventPages(0, n).SelectMany(p => p.Items).ToArray();
            Assert.Equal(full.Select(e => (e.Tick, e.Role, e.Message)), r.QueryMidiRenderEventPages(0, n)
                .SelectMany(p => p.Items).Select(e => (e.Tick, e.Role, e.Message)));
            var notes = full.Where(e => e.Role != CanonicalEventRole.Reset).ToLookup(e => e.Tick);
            Assert.Equal(n, notes.Count);
            for (int j = 0; j < n; j++)
            {
                var tick = notes[j];
                var rows = ExpectRange(tick, j, 10 + (j == 4096 ? edited : j % 10), j % 99);
                Assert.Equal(m.Id, rows[2].Source.LogicalParameterMappingId);
                Assert.Equal(j % 127, Assert.Single(tick, e => e.Source.ValueCurveId == cc.Id).Message.Byte2);
                if (j != 0) Assert.DoesNotContain(tick, e => e.Message.MessageType == MidiMessageType.ControlChange
                    && e.Message.Byte1 == 11);
            }
        }
        var original = f.Compiler.CompileFull(f.Project);
        Verify(original, 6);
        int index = reverse ? n - 1 - 4096 : 4096;
        var point = lane.Points[index];
        ProjectChangeSet changes = new();
        changes.TrackIds.Add(f.Track.Id);
        lane.Points[index] = point with { Value = 2 };
        var changed = f.Compiler.CompileIncremental(f.Project, changes);
        Verify(changed, 2);
        using var fresh = new MidoraCompiler();
        Assert.Equal(fresh.CompileFull(f.Project).Fingerprint, changed.Fingerprint);
        lane.Points[index] = point;
        Assert.Equal(original.Fingerprint, f.Compiler.CompileIncremental(f.Project, changes).Fingerprint);
    }
}
