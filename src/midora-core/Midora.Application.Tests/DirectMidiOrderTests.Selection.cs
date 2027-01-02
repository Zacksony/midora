using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void OnlyContractAnActualCycleOfSourceAndControlConstraints(bool paged, bool cycle, bool reverse)
    {
        using var f = new Song();
        Pad(f, paged);
        var pc = f.Event(766, Kind.ProgramChange, 27, 7);
        var msb = f.Event(cycle ? 766 : 767, Kind.ControlChange, 0, 8, 5);
        var mod = f.Event(765, Kind.ControlChange, 1, 0, 124);
        List<MidoraId> ids = [pc, msb, mod];
        if (cycle) ids.Add(f.Event(767, Kind.ControlChange, 32, 2, 9));
        if (reverse) ids.Reverse();
        f.Note(768, 60, 0);
        f.Event(959, Kind.ProgramChange, 7, 1);
        f.Note(960, 64, 0);
        f.Execute(QuantizeDirectMidiEvents(f.Segment.Id, ids, TimelineQuantizeGrid.FromCustomTicks(8)));
        string[] merged = cycle ? ["pc27", "cc0", "cc32", "cc1", "on60"] : ["cc0", "pc27", "cc1", "on60"];
        Assert.Equal(merged, Sequence(f.Segment));
        f.Check(cycle ? "768:60=0.0/27" : "768:60=5.0/27", cycle ? "960:64=5.9/7" : "960:64=5.0/7");
        f.Document.Undo();
        Assert.Equal(["on60"], Sequence(f.Segment));
        f.Document.Redo();
        Assert.Equal(merged, Sequence(f.Segment));
    }

    [Theory]
    [InlineData(0, false, 40)]
    [InlineData(0, true, 100)]
    [InlineData(80, true, 40)]
    public void QuantizationWinnerUsesPublishedOrderNotNewOrOriginalOrder(int order, bool makeRoom, int velocity)
    {
        using var f = new Song();
        var a = f.Note(768, 60, order, 2, velocity: 40);
        var b = f.Note(769, 60, order + 1, 2, velocity: 100);
        if (makeRoom)
        {
            f.Draw(768, Kind.ControlChange, 1, 120);
            f.Draw(768, Kind.ControlChange, 11, 70);
        }
        var before = f.Segment.Notes.Single(n => n.Id == a).NoteOnOrder;
        Assert.Equal(makeRoom && order == 0 ? 2 : order, before);
        f.Execute(QuantizeDirectMidiNotes(f.Segment.Id, [b, a], new(TimelineQuantizeGrid.FromCustomTicks(4))));
        Assert.Equal(velocity, f.Segment.Notes.Single().NoteOnVelocity);
        f.Document.Undo();
        Assert.Equal(before, f.Segment.Notes.Single(n => n.Id == a).NoteOnOrder);
        if (makeRoom)
        {
            f.Document.Undo();
            f.Document.Undo();
            Assert.Equal(order, f.Segment.Notes.Single(n => n.Id == a).NoteOnOrder);
            f.Document.Redo();
            f.Document.Redo();
        }
        f.Document.Redo();
        Assert.Equal(velocity == 40 ? a : b, f.Segment.Notes.Single().Id);
    }
}
