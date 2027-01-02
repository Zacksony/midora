using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DuplicateWinnersPrecedePlacementAndIgnoreSelectionEnumeration(bool paged, bool reverse)
    {
        using var song = new Song();
        Pad(song, paged);
        var first = song.Note(384, 60, 9, length: 24, velocity: 111);
        var second = song.Note(384, 60, 1, length: 36, velocity: 22);
        var earlierId = song.Event(480, Kind.ProgramChange, 12, 9);
        var laterId = song.Event(480, Kind.ProgramChange, 27, 1);
        var segment = song.Segment.Id;
        // Even when ID and traversal disagree, the first attack (22)
        // and last control (12) must win before placement.
        song.Execute(DuplicateDirectMidiNotes(segment, reverse ? [second, first] : [first, second], 384, 0));
        song.Execute(AdjustDirectMidiEventPointValues(segment,
            reverse ? [laterId, earlierId] : [earlierId, laterId], 288, 0, duplicate: true));
        Check();
        song.Document.Undo();
        Assert.Equal(["on60"], Sequence(song.Segment));
        song.Document.Undo();
        Assert.Empty(Sequence(song.Segment));
        song.Document.Redo();
        song.Document.Redo();
        Check();

        void Check()
        {
            Assert.Equal(["pc12", "on60"], Sequence(song.Segment));
            var copy = Assert.Single(song.Segment.Notes, n => n.StartTick == 768);
            Assert.Equal((22, 36L), (copy.NoteOnVelocity, copy.LengthTicks));
            Assert.Equal([second, first], song.Segment.Notes.Where(n => n.StartTick == 384)
                .OrderBy(n => n.NoteOnOrder).Select(n => n.Id));
            Assert.Equal(["pc27", "pc12"], Sequence(song.Segment, 480));
        }
    }

    public static IEnumerable<object[]> LineCases =>
        from count in new[] { 4095, 4096, 4097 }
        from longStroke in new[] { false, true }
        from controller in new[] { false, true }
        select new object[] { count, longStroke, controller };

    [Theory]
    [MemberData(nameof(LineCases))]
    public void BackwardsLineKeepsFirstExecutedMessageAndIsReversible(int count, bool longStroke, bool controller)
    {
        using var f = new Song();
        f.Segment.LengthTicks = 6200;
        var kind = controller ? Kind.ControlChange : Kind.ProgramChange;
        int lane = controller ? 1 : 0;
        MidoraId Pc(int value, int order) => f.Event(768, kind,
            controller ? lane : value, order, controller ? value : 0);
        var last = Pc(27, 14);
        f.Note(768, 61, 15);
        var first = Pc(controller ? 40 : 12, 12);
        f.Note(768, 60, 13);
        int events = longStroke ? 2 : count;
        for (int i = 2; i < events; i++) f.Event(6000, Kind.ControlChange, 11, i, 1);
        var stroke = Enumerable.Range(768, longStroke ? count : 2).Reverse()
            .Select(t => new DirectMidiEventPointEdit(t, controller ? lane : 40, controller ? 40 : 0)).ToArray();
        f.Execute(UpsertDirectMidiEventPoints(f.Segment.Id, kind, lane, stroke));
        AssertEdited();
        f.Document.Undo();
        Assert.Equal(events, f.Segment.ChannelEvents.Count);
        Assert.Equal([last, first], f.Segment.ChannelEvents.Where(v => v.Tick == 768).Select(v => v.Id));
        f.Document.Redo();
        AssertEdited();

        void AssertEdited()
        {
            Assert.Equal(events - 2 + stroke.Length, f.Segment.ChannelEvents.Count);
            var survivor = Assert.Single(f.Segment.ChannelEvents, v => v.Tick == 768);
            Assert.Equal((first, 12L, 40), (survivor.Id, survivor.Order, controller ? survivor.Data2 : survivor.Data1));
            Assert.Equal([15L, 13L], f.Segment.Notes.Select(n => n.NoteOnOrder));
        }
    }

    [Fact]
    public void DegradationIsPublishedOnceAndCountsTicksNotMessages()
    {
        using var f = new Song();
        for (int i = 1; i <= 12; i++)
        {
            f.Note(10 * i, 61, 1);
            f.Note(10 * i - 1, 62, 0, length: 1, off: 2);
        }
        List<string> warnings = [];
        f.Document.ContentChanged += (_, e) =>
        {
            if (e.MidiPlacementWarning is { } warning) warnings.Add(warning);
        };
        f.Execute(UpsertDirectMidiEventPoints(f.Segment.Id, Kind.ControlChange, 64,
            Enumerable.Range(1, 12).Select(i => new DirectMidiEventPointEdit(10 * i, 64, 127)).ToArray()));
        var text = Assert.Single(warnings);
        Assert.Contains("12 position", text);
        Assert.Contains("tick 80", text);
        Assert.DoesNotContain("tick 90", text);
        Assert.Contains("4 more", text);
        Assert.All(f.Segment.ChannelEvents, e => Assert.True(e.Order > 2));
        f.Document.Undo();
        Assert.Single(warnings);
        Assert.Empty(f.Segment.ChannelEvents);
    }
}
