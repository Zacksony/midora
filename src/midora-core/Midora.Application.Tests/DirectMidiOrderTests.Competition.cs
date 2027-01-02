using Midora.Compiler;
using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Fact]
    public void DirectCompetitionKeepsLaneTotalsThroughRetargetAndSameLaneCorrection()
    {
        using var song = new Song();
        for (int i = 0; i < 4097; ++i)
            song.Event(1200 + i, Kind.ControlChange, 74, i, 17);
        var moving = song.Event(5, Kind.ControlChange, 11, 0, 77);
        song.Event(10, Kind.ControlChange, 74, 0, 88);
        song.Note(10, 70, 1);
        var owner = song.Segment.Id;
        Check(4098, 1);
        song.Execute(SetDirectMidiEventValues(owner, [moving], data1: 74));
        Check(4099, 0);
        song.Execute(AdjustDirectMidiEventPointValues(owner, [moving], 5, -2, false));
        Check(4098, 0);
        song.Execute(SetDirectMidiEventValues(owner, [moving], data2: 89));
        Check(4098, 0);
        song.Document.Undo();
        song.Document.Undo();
        Check(4099, 0);
        song.Document.Undo();
        Check(4098, 1);
        for (int i = 0; i < 3; i++) song.Document.Redo();
        Check(4098, 0);

        void Check(int filter, int expression)
        {
            var counts = song.Segment.ChannelEvents.CreateQuerySnapshot().GetTargetCounts();
            Assert.Equal(filter, counts[new(Kind.ControlChange, 74)]);
            Assert.Equal(expression, counts.GetValueOrDefault(new(Kind.ControlChange, 11)));
            Assert.Equal(expression > 0 ? 2 : 1, counts.Count);
            Assert.Equal(filter + expression, song.Segment.ChannelEvents.Count);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DirectCompetitionDoesNotDependOnOtherKindsOfPadding(int mask)
    {
        using var song = new Song();
        if ((mask & 1) != 0)
            for (int i = 0; i < 4097; i++) song.Note(1200, 30, i, length: 4);
        Pad(song, (mask & 2) != 0);
        var a = song.Note(384, 60, 9, length: 24, velocity: 111);
        var b = song.Note(384, 60, 1, length: 36, velocity: 22);
        var last = song.Event(480, Kind.ProgramChange, 12, 9);
        var first = song.Event(480, Kind.ProgramChange, 27, 1);
        var incumbent = song.Note(768, 62, 1, velocity: 91);
        var pc = song.Event(768, Kind.ProgramChange, 68, 4);
        var segment = song.Segment.Id;
        song.Execute(MoveDirectMidiNotes(segment, [a, b], 384, 0));
        song.Execute(AdjustDirectMidiEventPointValues(segment, [first, last], 288, 0, false));
        Check();
        song.Document.Undo();
        Assert.Equal(pc, Assert.Single(song.Segment.ChannelEvents, v => v.Tick == 768).Id);
        song.Document.Undo();
        Assert.Equal(2, song.Segment.Notes.Count(n => n.StartTick == 384));
        song.Document.Redo();
        song.Document.Redo();
        Check();
        song.Execute(MoveDirectMidiNotes(segment, [b], 0, 2));
        Assert.Equal(incumbent, Assert.Single(song.Segment.Notes, n => n.StartTick == 768).Id);
        song.Document.Undo();
        Check();

        void Check()
        {
            Assert.Equal(b, Assert.Single(song.Segment.Notes, n => n.StartTick == 768 && n.Key == 60).Id);
            Assert.Equal(last, Assert.Single(song.Segment.ChannelEvents, e => e.Tick == 768).Id);
            Assert.Equal(["pc12", "on62", "on60"], Sequence(song.Segment));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DirectCompetitionUsesOriginalClockBeforeExplicitOrder(bool paged, bool stationary)
    {
        using var song = new Song();
        Pad(song, paged);
        var latest = song.Event(576, Kind.ProgramChange, 12, 0);
        var earliest = song.Event(384, Kind.ProgramChange, 27, 4);
        var middle = song.Event(480, Kind.ProgramChange, 19, 8);
        var second = song.Note(480, 60, 0);
        var first = song.Note(384, 60, 5);
        var old = stationary ? song.Note(768, 60, 6) : default;
        var segment = song.Segment.Id;
        using var program = BatchEditExpressionProgram.Compile(new Dictionary<BatchEditField, string?>
            { [BatchEditField.Tick] = "768", [BatchEditField.Velocity] = null,
              [BatchEditField.KeyNumber] = null, [BatchEditField.Gate] = null });
        song.Execute(BatchEditDirectMidiNotes(segment, stationary ? [second, first, old] : [second, first], program));
        song.Execute(SetDirectMidiEventValues(segment, [middle, latest, earliest], tick: 768));
        Assert.Equal(stationary ? old : first, Assert.Single(song.Segment.Notes).Id);
        Assert.Equal(latest, Assert.Single(song.Segment.ChannelEvents, e => e.Tick == 768).Id);
        Assert.Equal(["pc12", "on60"], Sequence(song.Segment));
        song.Document.Undo();
        song.Document.Undo();
        Assert.Equal(stationary ? 3 : 2, song.Segment.Notes.Count);
        Assert.Equal(3, song.Segment.ChannelEvents.Count(e => e.Kind == Kind.ProgramChange));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectCompetitionUsesOriginalRawOffTieNotNewVelocity(bool paged)
    {
        using var song = new Song();
        Pad(song, paged);
        var attack = song.Event(384, Kind.NoteOn, 60, 7, 40);
        var release = song.Event(384, Kind.NoteOn, 60, 7, 0);
        foreach (bool duplicate in new[] { false, true })
        {
            song.Execute(AdjustDirectMidiEventPointValues(song.Segment.Id, [release, attack], 384, 1, duplicate));
            var winner = Assert.Single(song.Segment.ChannelEvents, v => v.Tick == 768);
            Assert.Equal((60, 41), (winner.Data1, winner.Data2));
            song.Document.Undo();
            Assert.Equal(2, song.Segment.ChannelEvents.Count(e => e.Tick == 384));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectCompetitionUsesSourceIdentityAtTheOrderLimitAcrossRuns(bool duplicate)
    {
        // Neither the ID of the newly allocated copy nor the reversed input
        // enumerator is the final tie-breaker of the *original* messages.
        using var scope = BulkEditPreparationContext.Enter(resources:
            new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        using var song = new Song();
        List<MidoraId> controls = [], notes = [];
        for (int i = 0; i < 4097; ++i)
        {
            notes.Add(song.Note(10, 127, long.MaxValue, velocity: i == 0 ? 11 : 33));
            controls.Add(song.Event(20, Kind.ControlChange, 74, long.MaxValue, i == 4096 ? 88 : 44));
        }
        controls.Reverse();
        notes.Reverse();
        var segment = song.Segment.Id;
        song.Execute(duplicate ? DuplicateDirectMidiNotes(segment, notes, 758, 0)
            : MoveDirectMidiNotes(segment, notes, 758, 0));
        song.Execute(AdjustDirectMidiEventPointValues(segment, controls, 748, 0, duplicate));
        Check();
        song.Document.Undo();
        song.Document.Undo();
        Assert.Equal(4097, song.Segment.Notes.Count(n => n.StartTick == 10));
        Assert.Equal(4097, song.Segment.ChannelEvents.Count(e => e.Tick == 20));
        song.Document.Redo();
        song.Document.Redo();
        Check();
        Assert.True(scope.Resources.PeakSpillBytes > 0);

        void Check()
        {
            var n = Assert.Single(song.Segment.Notes, n => n.StartTick == 768);
            var c = Assert.Single(song.Segment.ChannelEvents, e => e.Tick == 768);
            Assert.Equal(11, n.NoteOnVelocity);
            Assert.Equal(88, c.Data2);
            Assert.True(c.Order < n.NoteOnOrder);
            if (!duplicate)
            {
                Assert.Equal(notes[^1], n.Id);
                Assert.Equal(controls[0], c.Id);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectCompetitionDenseBitmapAndSpillAgreeOnFirstAttack(bool duplicate)
    {
        using var scope = BulkEditPreparationContext.Enter(resources:
            new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        using var song = new Song();
        var ids = new List<MidoraId>();
        for (int i = 0; i < 4097; i++)
            ids.Add(song.Note(80, 60, 5000 - i, length: 24, velocity: i == 4096 ? 77 : 22));
        song.Note(80, 61, 0);
        var segment = song.Segment.Id;
        song.Execute(duplicate ? DuplicateDirectMidiNotes(segment, ids, 1024, 0)
            : MoveDirectMidiNotes(segment, ids, 1024, 0));
        Assert.Equal(77, Assert.Single(song.Segment.Notes, n => n.StartTick == 1104).NoteOnVelocity);
        Assert.True(scope.Resources.PeakSpillBytes > 0);
        Assert.Equal(0, scope.Resources.PeakResidentBytes);
        Assert.Equal(duplicate ? 4098 : 1, song.Segment.Notes.Count(n => n.StartTick == 80));
        song.Document.Undo();
        Assert.Equal(4098, song.Segment.Notes.Count);
        song.Document.Redo();
        Assert.Equal(77, Assert.Single(song.Segment.Notes, n => n.StartTick == 1104).NoteOnVelocity);
    }
}
