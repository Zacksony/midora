using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Fact]
    public void SplitTerminalTiePreservesReleasePositionNotNewFragmentIdentity()
    {
        using var f = new Song();
        var original = f.Note(700, 60, 0, 68, off: 5);
        f.Note(700, 62, 1, 68, off: 5);
        var command = SplitDirectMidiNotes(f.Segment.Id, [original],
            new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 34 });
        f.Execute(command);
        Assert.Equal(["off60", "on60"], Sequence(f.Segment, 734));
        var last = f.Segment.Notes.Single(n => n.StartTick == 734);
        var other = f.Segment.Notes.Single(n => n.Key == 62);
        Assert.True(last.Id.Value > other.Id.Value);
        Assert.True(last.NoteOffOrder < other.NoteOffOrder);
        Assert.Equal([original, last.Id], command.ResultSelectionIds);
        f.Document.Undo();
        Assert.All(f.Segment.Notes, n => Assert.Equal(5, n.NoteOffOrder));
        f.Document.Redo();
        Assert.Equal(["off60", "off62"], Sequence(f.Segment));
    }

    [Fact]
    public void JoinUsesLongestEndPositionAndLastNoteReleaseVelocity()
    {
        using var f = new Song();
        var first = f.Note(700, 60, 10, 68, off: 3);
        var nested = f.Note(720, 60, 21, 12, off: 900);
        f.Segment.Notes[1].NoteOffVelocity = 48;
        f.Event(768, Kind.ControlChange, 64, 4, 127);
        f.Execute(JoinDirectMidiNotes(f.Segment.Id, [nested, first], new()));
        var joined = Assert.Single(f.Segment.Notes);
        Assert.Equal((first, 68L, 3L, 48), (joined.Id, joined.LengthTicks, joined.NoteOffOrder, joined.NoteOffVelocity));
        Assert.Equal(["off60", "cc64"], Sequence(f.Segment));
        f.Document.Undo();
        Assert.Equal([first, nested], f.Segment.Notes.Select(n => n.Id));
        f.Document.Redo();
        Assert.Equal(["off60", "cc64"], Sequence(f.Segment));
    }

    [Fact]
    public void JoinPreservesRelativeOrderOfTransferredReleaseDespiteTie()
    {
        using var f = new Song();
        var first = f.Note(700, 60, 1, 20);
        var other = f.Note(718, 63, 10, 50, off: 11);
        var last = f.Note(720, 60, 12, 48, off: 11);
        f.Execute(JoinDirectMidiNotes(f.Segment.Id, [first, last], new()));
        Assert.Equal(2, f.Segment.Notes.Count);
        Assert.True(f.Segment.Notes.Single(n => n.Id == first).NoteOffOrder >
            f.Segment.Notes.Single(n => n.Id == other).NoteOffOrder);
        f.Document.Undo();
        Assert.Equal(11, f.Segment.Notes.Single(n => n.Id == last).NoteOffOrder);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(21)]
    public void UnoccupiedSplitFastPathMatchesOrdinaryPathIncludingOrders(int step)
    {
        static string[] Run(bool general, int step)
        {
            using var f = new Song();
            var a = f.Note(0, 60, 97, 11, 3);
            var b = f.Note(20, 61, 112, 30, 7);
            var c = f.Note(54, 62, 113, 4, 8);
            if (general) f.Event(600, Kind.ControlChange, 1, 12);
            var cmd = SplitDirectMidiNotes(f.Segment.Id, [b, a, c],
                new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = step });
            f.Execute(cmd);
            var result = f.Segment.Notes.OrderBy(n => n.StartTick)
                .Select(n => $"{n.Key}:{n.StartTick}:{n.LengthTicks}:{n.NoteOnOrder}:{n.NoteOffOrder}:{n.NoteOffVelocity}").ToArray();
            Assert.Equal(f.Segment.Notes.OrderBy(n => n.StartTick).Select(n => n.Id), cmd.ResultSelectionIds);
            f.Document.Undo();
            Assert.Equal(3, f.Segment.Notes.Count);
            f.Document.Redo();
            Assert.Equal(result.Length, f.Segment.Notes.Count);
            return result;
        }
        Assert.Equal(Run(true, step), Run(false, step));
    }
}
