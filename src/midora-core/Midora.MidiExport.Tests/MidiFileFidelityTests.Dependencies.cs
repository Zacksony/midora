using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests
{
    [Theory]
    [InlineData(9, true, 22, 1, false, 1)]
    [InlineData(9, true, 22, 0, false, 0)]
    [InlineData(9, true, 22, 3, false, 0)] // unknown mode
    [InlineData(9, true, 22, 1, true, 0)]  // not F0
    [InlineData(9, true, 24, 1, false, 0)]
    [InlineData(9, true, 21, 1, false, 0)] // pre-range, only used for audio
    [InlineData(9, false, 22, 1, false, 0)]
    [InlineData(2, true, 22, 1, false, 0)]
    public void OnlyRecognizedPartMessagesConflictWithActualInitialization(
        byte channel, bool melodic, long tick, byte mode, bool continuation, int count)
    {
        using MidoraProject p = new(480);
        var r = Root(p, 0, channel, melodic ? MidiChannelMode.Melodic : MidiChannelMode.Percussion);
        var a = Span(p, Member(p, r, "A"));
        Member(p, r, "B");
        a.OpaqueEvents.Add(new OpaqueMidiEvent(p)
        {
            Tick = tick, Order = 1,
            Kind = continuation ? OpaqueMidiEventKind.SystemExclusiveContinuation : OpaqueMidiEventKind.SystemExclusive,
            Payload = [0x43, 0x10, 0x4c, 0x08, 9, 7, mode, 0xf7]
        });
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        var strict = Plan(compiler, p, strict: true);
        var file = StandardMidiFile.ParseType0Or1(Whole(c));
        int prefix = melodic && channel == 9 ? 2 : 0;
        int Count(int track) => file.Tracks[track].Events.Count(e =>
            e.Kind == StandardMidiFileEventKind.SystemExclusive);
        Assert.Equal(prefix + (tick >= 22 ? 1 : 0), Count(1));
        Assert.Equal(prefix, Count(2));
        CheckRisk(c.CompiledResult.Diagnostics, r, 0, -1);
        CheckRisk(c.Diagnostics, r, count, 22);
        CheckRisk(strict.Diagnostics, r, count, 22);
        Assert.Equal(count == 0, strict.Succeeded);
    }

    [Theory]
    [InlineData("CC-7-on-carrier", false)]
    [InlineData("CC-7-on-sibling", true)]
    [InlineData("selectors", true)]
    [InlineData("selection-and-data", true)]
    [InlineData("increment", true)]
    [InlineData("reset-before-bend", true)]
    [InlineData("note-on-and-reset", true)]
    [InlineData("note-on-and-mode", true)]
    [InlineData("note-on-and-silence", true)]
    [InlineData("same-key", true)]
    [InlineData("different-key", false)]
    [InlineData("different-targets", false)]
    [InlineData("same-values", false)]
    [InlineData("one-track", false)]
    public void OnlyCrossTrackDependenciesCount(string example, bool expected)
    {
        using MidoraProject p = new(480);
        var r = Root(p, 0, 9);
        var a = Span(p, Member(p, r, "A"));
        var b = Span(p, Member(p, r, "B"));
        int t = example.StartsWith("CC-7") ? 22 : 50;
        switch (example)
        {
            case "CC-7-on-carrier": Channel(p, a, t, 7, 120); break;
            case "CC-7-on-sibling": Channel(p, b, t, 7, 120); break;
            case "selectors": Channel(p, a, t, 98, 10); Channel(p, b, t, 101, 5); break;
            case "selection-and-data": Channel(p, a, t, 6, 6); Channel(p, b, t, 100, 10); break;
            case "increment": Channel(p, a, t, 96, 0); Channel(p, b, t, 6, 2); break;
            case "reset-before-bend":
                Channel(p, a, t, 121, 0); Channel(p, b, t, 32, 30, DirectMidiChannelEventKind.PitchBend);
                break;
            case "note-on-and-reset": Note(p, a, t); Channel(p, b, t, 121, 0); break;
            case "note-on-and-mode":
                a.OpaqueEvents.Add(new OpaqueMidiEvent(p) { Kind = OpaqueMidiEventKind.SystemExclusive,
                    Tick = t, Order = 1, Payload = [0x43, 0x10, 0x4c, 0x08, 9, 7, 1, 0xf7] });
                Note(p, b, t);
                break;
            case "note-on-and-silence": Channel(p, a, t, 123, 0); Note(p, b, t); break;
            case "same-key": Note(p, a, t - 10, 10, 127); Note(p, b, t, 10, 127); break;
            case "different-key": Note(p, a, t - 10, 10, 127); Note(p, b, t, 10, 0); break;
            case "different-targets": Channel(p, a, t, 5, 19); Channel(p, b, t, 7, 35); break;
            case "same-values": Channel(p, a, t, 11, 16); Channel(p, b, t, 11, 16); break;
            case "one-track": Channel(p, a, t, 0, 5); Program(p, a, t); Note(p, a, t); break;
            default: throw new ArgumentException(example);
        }
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var file = StandardMidiFile.ParseType0Or1(Whole(c));
        if (example.StartsWith("CC-7"))
            Assert.Equal(expected ? new byte[] { 100 } : new byte[] { 100, 120 }, Changes(file, 1, 0, 7));
        CheckRisk(c.Diagnostics, r, expected ? 1 : 0, t);
    }

    [Fact]
    public void InterleavedRootsKeepOneGlobalModeTimelineAndIndependentFileWarnings()
    {
        using MidoraProject p = new(480);
        var r0 = Root(p, 0, 0);
        var r1 = Root(p, 0, 1);
        var r2 = Root(p, 0, 2);
        var r3 = Root(p, 0, 3);
        var a = Span(p, Member(p, r0, "A"));
        var b = Span(p, Member(p, r1, "B"));
        var c = Span(p, Member(p, r2, "C"));
        var d = Span(p, Member(p, r3, "D"));
        var e = Span(p, Member(p, r0, "E"));
        var f = Span(p, Member(p, r2, "F"));
        Member(p, r3, "G");
        void Mode(MidiSegment segment, byte channel, long tick, byte value = 1) =>
            segment.OpaqueEvents.Add(new OpaqueMidiEvent(p)
            {
                Kind = OpaqueMidiEventKind.SystemExclusive, Tick = tick, Order = tick,
                Payload = [0x43, 0x10, 0x4c, 0x08, channel, 7, value, 0xf7]
            });
        Mode(a, 0, 21);
        Mode(a, 0, 40);
        Mode(b, 1, 29); // One-member Root in the middle.
        Mode(c, 2, 30);
        Mode(c, 2, 40);
        Mode(d, 3, 10);
        Mode(d, 3, 21, 0); // Restore only, and only the final value.
        Mode(e, 0, 25);
        Mode(f, 2, 96); // Exclusive end.
        Note(p, e, 40);
        Note(p, a, 25);
        Note(p, f, 30);
        using MidoraCompiler compiler = new();
        var plan = Plan(compiler, p);
        Assert.True(plan.Succeeded, string.Join("\n", plan.Diagnostics));
        CheckRisk(plan.Diagnostics, r0, 2, 25);
        CheckRisk(plan.Diagnostics, r1, 0, -1);
        CheckRisk(plan.Diagnostics, r2, 1, 30);
        CheckRisk(plan.Diagnostics, r3, 0, -1);
        var modes = plan.CompiledResult.ChannelModeSystemExclusiveEvents.ToArray();
        Assert.Equal([(22L, 0), (22L, 3), (25L, 0), (29L, 1), (30L, 2), (40L, 0), (40L, 2)],
            modes.Select(m => (m.Tick, (int)m.ZeroBasedChannel)));
        Assert.All(modes.Take(2), m => Assert.Equal(CanonicalEventRole.RangeRestore, m.Role));
        Assert.Equal(0, modes[1].Value.ModeValue);
        var file = StandardMidiFile.ParseType0Or1(Whole(plan));
        Assert.Equal([1, 1, 2, 0, 1, 0, 0], file.Tracks.Skip(1).Select(track =>
            track.Events.Count(ev => ev.Kind == StandardMidiFileEventKind.SystemExclusive)));
        var playback = compiler.CompileFull(p, new CompilationRequest
        {
            Purpose = CompilationPurpose.Playback, StartTick = 22, EndTick = 96
        });
        Assert.Equal(modes, playback.ChannelModeSystemExclusiveEvents.ToArray());
    }
}
