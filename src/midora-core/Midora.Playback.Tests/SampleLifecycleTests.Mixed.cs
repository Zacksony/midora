using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Playback.Tests;

public sealed partial class SampleLifecycleTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LogicalAndMidiWindowsRetainIndependentOrderingAndSharedUsage(bool pageMidi, bool pageLogical)
    {
        const long end = 10001;
        using var p = Score();
        var s = Add(p, 0, end);
        AddNote(p, s, 0, end);
        AddNote(p, s, 829, 2, 62, 4);
        s.OpaqueEvents.Add(new(p) { Tick = 830, Kind = OpaqueMidiEventKind.SystemExclusive,
            Payload = [0x43, 0x10, 0x4c, 0x08, 0, 0x07, 0x01, 0xf7], Order = 6 });
        EventInstrument instrument = new(p) { Name = "Shared", TemplateLengthTicks = 480, PreRollTicks = 1 };
        SubVoice voice = new(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 480, 60, 100));
        voice.Events.Add(new(p) { Tick = 1, Kind = TemplateEventKind.PitchBend, Value = -500 });
        instrument.SubVoices.Add(voice);
        p.EventInstruments.Add(instrument);
        LogicalTrack primary = new(p) { Name = "Primary" };
        LogicalTrack sibling = new(p) { Name = "Sibling" };
        var usage = ProjectGraphConstruction.AddIndependentLogicalTrack(p, primary, instrument.Id);
        ProjectGraphConstruction.AddLogicalTrack(p, sibling, usage);

        void Place(LogicalTrack t, long start, long length, int key)
        {
            Segment segment = new(p) { ProjectStartTick = start, LengthTicks = length };
            segment.Notes.Add(new(p) { StartTick = 1, LengthTicks = length - 1, Note = key, Velocity = 100 });
            t.Segments.Add(segment);
        }
        Place(primary, 0, 828, 60);
        Place(primary, 829, 2, 64);
        Place(sibling, 831, end - 831, 62);
        Place(primary, 850, end - 850, 63);
        using var compiler = new MidoraCompiler();
        var full = Compile(p, compiler, 0, end);
        var reference = MidiRenderPlanAdapter.CreateRealtime(full, 48000);
        static ScheduledPortMidiMessage[] PerSlot(IEnumerable<ScheduledPortMidiMessage> values) =>
            values.OrderBy(e => e.ZeroBasedPortNumber * 16 + e.Scheduled.Message.ChannelNumber).ToArray();
        var expected = PerSlot(Inline(reference));
        Assert.Single(expected, e => e.Scheduled.IsChannelModeSystemExclusive);
        Assert.Contains(expected, e => e.IsTerminal && e.Scheduled.Message.ChannelNumber != 0);
        Assert.Contains(expected, e => e.Scheduled.SampleFrame == 243 && e.Scheduled.Message.ChannelNumber != 0);
        string path = Path.Combine(Path.GetTempPath(), $"mixed-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = pageMidi ? Page(p, path) : null;
            using var second = new MidoraCompiler();
            var current = Compile(p, second, 0, end);
            if (pageLogical) current = LogicalPagedConsumerTests.PageLogical(current);
            var plan = MidiRenderPlanAdapter.CreateRealtime(current, 48000);
            Assert.Equal(pageMidi, current.HasPagedPureMidiEvents);
            Assert.Equal(pageLogical, current.HasPagedLogicalEvents);
            List<ScheduledPortMidiMessage> actual = [..Inline(plan)];
            if (pageLogical || pageMidi)
                actual.AddRange(Slice(plan, [1, 242, 243, 244, 2929], new MidiRenderEventDemandState(plan).Capture()));
            Assert.Equal(expected, PerSlot(actual));
        }
        finally { File.Delete(path); }
    }
}
