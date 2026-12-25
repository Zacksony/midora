using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Playback.Tests;

public sealed partial class SampleLifecycleTests
{
    private static MidoraProject Score(int ppqn = 32767, decimal tempo = 300)
    {
        var p = new MidoraProject(ppqn);
        p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = tempo };
        return p;
    }

    private static MidiSegment Add(MidoraProject p, long start, long duration, MidiChannelRoot? shared = null)
    {
        var track = new PureMidiTrack(p) { Name = "Test" };
        ProjectGraphConstruction.AddPureMidiTrack(p, shared ?? new MidiChannelRoot(p) { Name = "Root" }, track, addRoot: shared is null);
        var m = new MidiSegment(p) { ProjectStartTick = start, LengthTicks = duration };
        track.Segments.Add(m);
        return m;
    }

    private static void AddNote(MidoraProject p, MidiSegment s, long position, long length, int key = 60, int order = 0)
    {
        s.Notes.Add(new(p)
        {
            StartTick = position,
            LengthTicks = length,
            Key = key,
            NoteOnVelocity = 64,
            NoteOffVelocity = 50,
            NoteOnOrder = order,
            NoteOffOrder = order + 1
        });
    }

    private static void AddExpression(MidoraProject p, MidiSegment s, long position, int value, int order = 0) =>
        s.ChannelEvents.Add(new(p) { Tick = position, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = value, Order = order });

    private static void AddLogic(MidoraProject p)
    {
        EventInstrument instrument = new(p) { Name = "Definition", TemplateLengthTicks = 480 };
        SubVoice voice = new(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 480, 60, 100));
        instrument.SubVoices.Add(voice); p.EventInstruments.Add(instrument);
        LogicalTrack track = new(p) { Name = "Logical" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, track, instrument.Id);
        Segment segment = new(p) { ProjectStartTick = 830, LengthTicks = 1 };
        segment.Notes.Add(new(p) { StartTick = 0, LengthTicks = 1, Note = 60, Velocity = 100 });
        track.Segments.Add(segment);
    }

    private static long Frame(long ticks, int rate, int ppqn = 32767, int tempo = 300)
    {
        long denominator = (long)ppqn * tempo;
        return checked((ticks * 60 * rate + denominator / 2) / denominator);
    }

    private static CanonicalCompiledResult Compile(MidoraProject project, MidoraCompiler compiler,
        long origin = 0, long end = 10000)
    {
        project.Conductor.EndMarker = new(project, Math.Max(11000, end));
        var result = compiler.CompileFull(project, new()
        {
            Purpose = CompilationPurpose.Playback, StartTick = origin, EndTick = end
        });
        Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics.Take(3)));
        Assert.Equal((origin, end), (result.StartTick, result.EndTick));
        return result;
    }

    [Theory]
    [InlineData("midi", 830, 831, 0, 0)]
    [InlineData("empty", 830, 831, 0, 0)]
    [InlineData("logical", 830, 831, 0, 0)]
    [InlineData("other", 830, 831, 0, 1)]
    [InlineData("trimmed", 0, 831, 830, 0)]
    [InlineData("midi", 830, 831, 829, 1)]
    [InlineData("midi", 831, 832, 0, 1)]
    [InlineData("midi", 830, 831, 830, 0)]
    public void LifetimesDoNotRequireDummyPcm(string kind, long start, long end, long origin, int owners)
    {
        using var p = Score();
        if (kind == "logical") AddLogic(p);
        else
        {
            var s = Add(p, start, end - start);
            if (kind != "empty") AddNote(p, s, 0, s.LengthTicks);
            if (kind == "other") AddNote(p, Add(p, 0, 10000), 0, 10000, 64);
        }
        using var compiler = new MidoraCompiler();
        var result = Compile(p, compiler, origin);
        foreach (var plan in new[] { MidiRenderPlanAdapter.Create(result, 48000), MidiRenderPlanAdapter.CreateRealtime(result, 48000) })
        {
            Assert.Equal(Frame(10000 - origin, 48000), plan.TotalFrameCount);
            Assert.Equal(owners, plan.Segments.Length);
            Assert.All(plan.Segments.ToArray(), s => Assert.True(s.EndFrame > s.StartFrame));
            if (kind != "empty") Assert.NotEmpty(plan.UnitFragments.ToArray());
            Assert.Equal(owners, plan.UnitFragments.ToArray().Count(f => f.HasPcmFrames));
            foreach (var fragment in plan.UnitFragments)
            {
                if (!fragment.HasPcmFrames)
                {
                    Assert.Equal(0, fragment.PcmPayloadByteCount);
                    Assert.Throws<ArgumentException>(() => MidiUnitPcmCacheKey.Create(fragment, 48000, new string('a',64), "native", 500));
                }
                else if (kind != "other") Assert.Equal(1, fragment.EndFrame - fragment.StartFrame);
            }
        }
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(831, true, 1)]
    [InlineData(832, false, 2)]
    [InlineData(832, true, 2)]
    public void RootConnectivityUsesTicksNotRoundedFrames(int following, bool fixedRoute, int count)
    {
        using var p = Score();
        var s = Add(p, 830, 1);
        var root = p.MidiChannelRoots[0];
        if (fixedRoute)
        {
            root.RoutingMode = MidiChannelRootRoutingMode.Fixed;
            root.FixedZeroBasedPort = 0;
            root.FixedZeroBasedChannel = 9;
            root.ChannelMode = MidiChannelMode.Percussion;
        }
        AddExpression(p, s, 0, 40);
        var second = Add(p, following, following == 0 ? 10000 : 400, root);
        AddNote(p, second, 0, second.LengthTicks);
        using var compiler = new MidoraCompiler();
        var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler), 48000);
        Assert.Equal(count, plan.UnitFragments.Length);
        Assert.Single(plan.Segments.ToArray());
        Assert.All(plan.UnitFragments.ToArray(), f => Assert.Equal(fixedRoute, f.IsPercussion));
        var controller = plan.Units[0].Events.ToArray().Where(e => e.Message.MessageType == MidiMessageType.ControlChange
            && e.Message.Byte1 == 11).Select(e => (e.SampleFrame, (int)e.Message.Byte2)).ToArray();
        Assert.Contains((243L, 40), controller);
        if (following == 0) Assert.Equal([(0L, 127), (243L, 40), (2930L, 127)], controller);
        if (following == 831) Assert.Equal((243L, 361L), (plan.Segments[0].StartFrame, plan.Segments[0].EndFrame));
    }
}
