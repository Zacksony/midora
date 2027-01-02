using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PositiveStableIdDoesNotConsumeTwoOrderNumbersPerId(bool paged)
    {
        using var song = new Song();
        Pad(song, paged);
        song.Event(768, Kind.ProgramChange, 27, long.MaxValue);
        song.Project.AdvanceNextStableId(long.MaxValue - 6);
        song.Execute(CreateDirectMidiNote(song.Segment.Id, 768, 12, 71, 127));
        Assert.Equal(["pc27", "on71"], Sequence(song.Segment));
        song.Check("768:71=0.0/27");
        song.Document.Undo();
        Assert.Empty(song.Segment.Notes);
        Assert.Equal(long.MaxValue, song.Segment.ChannelEvents.First(x => x.Tick == 768).Order);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateResolvesOldIdentityTiesBeforeRekey(bool paged)
    {
        using var song = new Song();
        Pad(song, paged);
        var p = song.Event(48, Kind.ProgramChange, 27, 8);
        var b = song.Event(48, Kind.ControlChange, 0, 8, 4);
        song.Execute(AdjustDirectMidiEventPoints(song.Segment.Id, [b, p], 720, 0, 0, duplicate: true));
        Assert.Equal(["pc27", "cc0"], Sequence(song.Segment));
        var a = song.Note(180, 61, 12);
        var c = song.Note(180, 60, 12);
        song.Execute(DuplicateDirectMidiNotes(song.Segment.Id, [c, a], 684, 0));
        Assert.Equal(["on61", "on60"], Sequence(song.Segment, 864));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReverseGenerationReleasesBeforeNewAttackRegardlessOfUnrelatedMaximum(bool ceiling)
    {
        using var song = new Song();
        long existing = ceiling ? long.MaxValue : 95;
        song.Event(990, Kind.ControlChange, 7, existing, 32);
        song.Execute(GenerateDirectMidiNotes(song.Segment.Id, new()
        {
            MaximumCandidates = 2, BaseTick = 767, InitialGate = 1, TickExpression = "=1-i",
            InitialKey = 65, InitialVelocity = 60
        }));
        Assert.Equal(["off65", "on65"], Sequence(song.Segment));
        var notes = song.Segment.Notes.OrderBy(n => n.StartTick).ToArray();
        Assert.True(notes[0].NoteOffOrder < notes[1].NoteOnOrder);
        song.Execute(GenerateDirectMidiEventPoints(song.Segment.Id, Kind.ProgramChange, 0, new()
        {
            MaximumCandidates = 1, BaseTick = 768, InitialValue = 27
        }));
        Assert.Equal(["off65", "pc27", "on65"], Sequence(song.Segment));
        song.Check("767:65=0.0/0", "768:65=0.0/27");
        Assert.Equal(existing, song.Segment.ChannelEvents.Single(e => e.Tick == 990).Order);
        song.Document.Undo();
        song.Document.Undo();
        Assert.Empty(song.Segment.Notes);
        Assert.Equal(existing, Assert.Single(song.Segment.ChannelEvents).Order);
    }
}
