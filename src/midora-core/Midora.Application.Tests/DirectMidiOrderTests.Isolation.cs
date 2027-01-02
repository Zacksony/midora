using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(65568, false)] // Same bit as a different tick: fail closed.
    public void WholeDuplicateSkipsRankingOnlyWithUniqueOriginalAndCopiedEndpoints(long delta, bool safe)
    {
        var budget = new BoundedEditResources();
        using (var proof = new DirectMidiPlacement.Isolation(budget, 4096, delta))
        {
            for (int i = 0; i < 4096; i++)
            {
                var copy = new DirectMidiNoteValue(new(i + 1), 4L * i + delta, 2, 60, 90, 0, i, i);
                proof.Observe(default, copy);
            }
            Assert.Equal(safe, proof.CanSkip(8192, false));
            Assert.False(proof.CanSkip(8192, true));
            Assert.False(proof.CanSkip(8191, false));
        }
        Assert.Equal(0, budget.WorkingBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameTickNeighbourPreventsWholeCopyFastPath(bool notes)
    {
        using var song = new Song();
        List<MidoraId> ids = [];
        for (int i = 0; i < 4097; i++)
        {
            long at = i * 4L;
            ids.Add(notes ? song.Note(at, i % 2 + 60, i * 2L, 1, i * 2L + 1)
                : song.Event(at, Kind.ControlChange, i % 2 + 1, i, 60));
        }
        ids.Reverse();
        var segment = song.Segment;
        song.Execute(notes ? DuplicateDirectMidiNotes(segment.Id, ids, 4, 0)
            : AdjustDirectMidiEventPoints(segment.Id, ids, 4, 0, 0, duplicate: true));
        if (notes)
            Assert.Equal(["on61", "on60"], Sequence(song.Segment, 4));
        else
            Assert.Equal(["cc2", "cc1"], Sequence(song.Segment, 4));
        song.Document.Undo();
        Assert.Equal(4097, song.Segment.Notes.Count + song.Segment.ChannelEvents.Count);
        song.Document.Redo();
        Assert.Equal(8194, song.Segment.Notes.Count + song.Segment.ChannelEvents.Count);
    }
}
