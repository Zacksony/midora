using Midora.AudioDevice;
using static Sample;
internal sealed record Spec(string Tag, int Ppqn, int Start, int Len, int Wait = 0, bool Change = false, bool Loud = false)
{
    public static readonly Spec[] All = [
        new("tiny",1000,200,1),
        new("sub",1000,200,9),
        new("odd",960,193,317),
        new("silent",1000,200,893,300),
        new("tempo",960,193,3167,0,true),
        new("limit",1000,120,301,0,false,true),
        new("long",1000,200,30173),
        new("one",32767,830,1),new("zero",32767,830,1),new("zeroEmpty",32767,830,1)
    ];
    public bool IsZero => Tag.StartsWith("zero", StringComparison.Ordinal);
    public long End => Start + Len;
    public MidoraProject Build()
    {
        var p = new MidoraProject(Ppqn);
        if (Tag.StartsWith("zero")) p.Conductor.Tempos.Add(new(p, 1, 300m));
        var r = new MidiChannelRoot(p) { Name = "Shared", RoutingMode = MidiChannelRootRoutingMode.Fixed, FixedZeroBasedChannel = 0, ChannelMode = MidiChannelMode.Melodic };
        var events = new PureMidiTrack(p) { Name = "State" }; var notes = new PureMidiTrack(p) { Name = "Notes" };
        ProjectGraphConstruction.AddPureMidiTrack(p, r, events, addRoot: true);
        ProjectGraphConstruction.AddPureMidiTrack(p, r, notes);
        var e = new MidiSegment(p) { LengthTicks = End + 1000 }; var m = new MidiSegment(p) { LengthTicks = End + 1000 };
        if (Tag == "zeroEmpty") e.ProjectStartTick = m.ProjectStartTick = End + 10;
        events.Segments.Add(e); notes.Segments.Add(m);
        e.ChannelEvents.Add(new(p) { Tick = 10, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = Loud ? 127 : 83, Order = 0 });
        int order = 1;
        void Note(long x, int key, long gate) => m.Notes.Add(new(p) { StartTick = x, LengthTicks = gate, Key = key, NoteOnVelocity = Loud ? 127 : 98, NoteOffVelocity = 59, NoteOnOrder = order++, NoteOffOrder = order++ });
        Note(16, 41, End + 1);
        if (Loud) for (int i = 0; i < 104; i++) Note(Start, i + 20, Len + 100);
        else
        {
            for (int i = Wait; i < Len; i += 350)
                Note(Start + i, 63 + (i / 350) % 8, Math.Min(240, Len - i + 12));
            if (Len - Wait > 270 && (Len - Wait) % 350 > 240) Note(End - 13, 75, 50);
        }
        if (Change)
        {
            p.Conductor.Tempos.Add(new(p, Start + 531, 157.68m));
            p.Conductor.Tempos.Add(new(p, Start + 1554, 73.25m));
        }
        return p;
    }
    public long Expected(int hz)
    {
        decimal beats = Tag.StartsWith("zero") ? 1m / 300 : Change ? (531m / 120 + 1023m / 157.68m + (Len - 1554) / 73.25m) : Len / 120m;
        return (long)Math.Round(beats * 60 * hz / Ppqn, MidpointRounding.AwayFromZero);
    }
}
static unsafe class AudioRef
{
    public static BassMidiRenderer Renderer(MidiRenderPlan plan, float db = -0.1f) => new(plan, Fonts(),
        new BassMidiRendererSettings(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount),
        new AudioMasterSettings(db, AudioMasterSettings.LimiterCeilingV2, AudioMasterSettings.LimiterReleaseMillisecondsV2));
    public static float[] Render(MidiRenderPlan plan, int block, float db = -0.1f)
    {
        using var r = Renderer(plan, db);
        var result = new float[plan.TotalFrameCount * 2]; long pos = 0;
        fixed (float* data = result)
            while (pos < plan.TotalFrameCount)
            {
                int req = (int)Math.Min(block, plan.TotalFrameCount - pos);
                AudioPullResult a = r.PullFrames(data + 2 * pos, req);
                if (a.FrameCount != req || a.Status == AudioPullStatus.Fault) throw new Exception("pull " + a + " " + r.Fault);
                pos += a.FrameCount;
            }
        return result;
    }
    public static void Check(Spec x, MidiRenderPlan plan)
    {
        if (x.IsZero)
        {
            if (plan.TotalFrameCount != 0) throw new Exception("zero duration expected");
            Log(new { test = "zero", x.Tag, frames = plan.TotalFrameCount });
            return;
        }
        var events = plan.Ports[0].Events.ToArray();
        var cc = events.Where(e => e.SampleFrame == 0 && e.Message.Byte0 == 176 && e.Message.Byte1 == 11).ToArray();
        var notes = events.Where(e => e.Message.Byte0 == 144).ToArray();
        var offs = events.Where(e => e.Message.Byte0 == 128 && e.SampleFrame == plan.TotalFrameCount).ToArray();
        var resets = events.Count(e => e.Message.Byte0 == 176 && e.Message.Byte1 == 120 && e.SampleFrame == plan.TotalFrameCount);
        Log(new
        {
            test = "plan",
            x.Tag,
            frames = plan.TotalFrameCount,
            expected = x.Expected(plan.SampleRate),
            start = cc.Length > 0 ? (int)cc[^1].Message.Byte2 : -1,
            notes = notes.Length,
            first = notes.FirstOrDefault().SampleFrame,
            oldNote = notes.Any(n => n.Message.Byte1 == 41) && !x.Loud,
            offs = offs.Length,
            resets,
            order = events.Where(e => e.SampleFrame == 0 || e.SampleFrame == plan.TotalFrameCount).Take(8).Select(e => e.Message.PackedValue.ToString("X")).ToArray()
        });
        int expectedNotes = x.Tag switch { "limit" => 104, "tempo" => 10, "long" => 87, "silent" => 3, "odd" => 2, _ => 1 };
        Require(notes.Length == expectedNotes && offs.Length == (x.Loud ? 105 : 2) && notes[0].SampleFrame == (x.Tag == "silent" ? 7200 : 0), "Unexpected sample lifecycle: " + x.Tag);
        if (plan.TotalFrameCount != x.Expected(plan.SampleRate) || cc.Length == 0 || cc[^1].Message.Byte2 != (x.Loud ? 127 : 83) || notes.Any(n => n.Message.Byte1 == 41) && !x.Loud || resets == 0 || offs.Length == 0) throw new Exception("wrong clip " + x.Tag);
    }
}
