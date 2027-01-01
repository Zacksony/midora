using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests
{
    [Fact]
    public void EndExcludesSourceAttacksButChildBoundaryRetainsCrossTrackNoteOff()
    {
        using MidoraProject p = new(480);
        var r = Root(p, 0, 1);
        var a = Span(p, Member(p, r, "A"), 0, 38);
        var b = Span(p, Member(p, r, "B"));
        Note(p, a, 34, 10, 127);
        a.Notes[0].NoteOffVelocity = 51;
        Note(p, b, 38, 12, 127);
        Channel(p, b, 38, 11, 37);
        using MidoraCompiler compiler = new();
        foreach (int end in new[] { 38, 39, 38 })
        {
            var c = Plan(compiler, p, end: end);
            var file = StandardMidiFile.ParseType0Or1(Whole(c));
            Assert.Equal(16, file.Tracks[1].EndTick);
            var release = Assert.Single(file.Tracks[1].Events, e =>
                e.Tick == 16 && e.Kind == StandardMidiFileEventKind.ChannelVoice &&
                e.Message is { MessageType: MidiMessageType.NoteOff, Byte1: 127 });
            Assert.Equal(51, release.Message.Byte2);
            Assert.Equal(end == 39, file.Tracks[2].Events.Any(e =>
                e.Tick == 16 && e.Kind == StandardMidiFileEventKind.ChannelVoice &&
                e.Message.MessageType == MidiMessageType.NoteOn));
            Assert.Equal(end == 39, Changes(file, 2, 16, 11).Contains((byte)37));
            CheckRisk(c.Diagnostics, r, end == 39 ? 1 : 0, 38);
        }
    }

    [Fact]
    public void ManyConflictsAcrossRunsAndPagesAreCountedByTickNotTrackOrPair()
    {
        using MidoraProject p = new(480);
        var r = Root(p, 0, 0);
        const int positions = 2048, dense = 131_075;
        var a = Span(p, Member(p, r, "A"), 0, positions + 100);
        var b = Span(p, Member(p, r, "B"), 0, positions + 100);
        var c = Span(p, Member(p, r, "C"), 0, positions + 100);
        for (int i = 0; i < dense; i++) Channel(p, a, 50, 11, i % 100);
        Channel(p, c, 50, 11, 120);
        for (int i = 0; i < positions; i++)
        {
            Channel(p, a, 51 + i, 11, 17);
            Channel(p, b, 51 + i, 11, 22);
            Channel(p, c, 51 + i, 11, 24);
        }
        using MidoraCompiler compiler = new();
        var result = Plan(compiler, p, end: positions + 51);
        CheckRisk(result.CompiledResult.Diagnostics, r, positions + 1, 50);
        CheckRisk(result.Diagnostics, r, positions + 1, 50);
        var smf = StandardMidiFile.ParseType0Or1(Whole(result));
        var actual = Changes(smf, 1, 28, 11);
        Assert.Equal(dense, actual.Length);
        for (int i = 0; i < actual.Length; i++) Assert.Equal(i % 100, actual[i]);
        Assert.Equal(new byte[] { 120 }, Changes(smf, 3, 28, 11));
    }
}
