using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryCreationPermutationsAgreeAtFirstAttackNotJustEndOfTick(bool draw)
    {
        // Five different positions in the order of authoring. Exercise
        // one object at a time; a sort of one producer batch is not enough.
        int count = 0;
        int[] operations = [0, 1, 2, 3, 4];
        Visit(0);
        Assert.Equal(120, count);

        void Visit(int start)
        {
            if (start == operations.Length) { CheckPermutation(); return; }
            for (int index = start; index < operations.Length; ++index)
            {
                (operations[index], operations[start]) = (operations[start], operations[index]);
                Visit(start + 1);
                (operations[index], operations[start]) = (operations[start], operations[index]);
            }
        }

        void CheckPermutation()
        {
            using var song = new Song();
            var segment = song.Segment.Id;
            string? warning = null;
            song.Document.ContentChanged += (_, args) => warning ??= args.MidiPlacementWarning;
            foreach (int operation in operations)
            {
                switch (operation)
                {
                    case 0: Write(Kind.ControlChange, 0, 5); break;
                    case 1: Write(Kind.ControlChange, 32, 9); break;
                    case 2: Write(Kind.ProgramChange, 27); break;
                    case 3: Write(Kind.ControlChange, 1, 100); break;
                    case 4: song.Execute(CreateDirectMidiNote(segment, 768, 192, 60, 100)); break;
                }
            }
            Assert.Equal(["cc0", "cc32", "pc27", "cc1", "on60"], Sequence(song.Segment));
            song.Check("768:60=5.9/27");
            // Key and controller number do not define order within a class.
            Write(Kind.ControlChange, 11, 70);
            Write(Kind.ControlChange, 7, 80);
            song.Execute(CreateDirectMidiNote(segment, 768, 192, 58, 100));
            Assert.Equal(["cc0", "cc32", "pc27", "cc1", "cc11", "cc7", "on60", "on58"], Sequence(song.Segment));
            song.Check("768:60=5.9/27", "768:58=5.9/27");
            Assert.Null(warning);
            count++;

            void Write(Kind kind, int number, int value = 0)
            {
                if (draw) song.Draw(768, kind, number, value);
                else song.Execute(CreateDirectMidiChannelEvent(segment, 768, kind, number, value));
            }
        }
    }

    private static void Pad(Song f, bool paged)
    {
        if (!paged) return;
        for (int i = 0; i < 4097; i++)
            f.Event(1200, Kind.ControlChange, 11, i, i % 128);
    }

    private static string[] Sequence(MidiSegment segment, long tick = 768) =>
        segment.Notes.Where(n => n.StartTick == tick).Select(n => (n.NoteOnOrder, 1, n.Id.Value, $"on{n.Key}"))
            .Concat(segment.Notes.Where(n => n.StartTick + n.LengthTicks == tick).Select(n => (n.NoteOffOrder, 0, n.Id.Value, $"off{n.Key}")))
            .Concat(segment.ChannelEvents.Where(e => e.Tick == tick).Select(e => (e.Order,
                e.Kind == Kind.NoteOff || e.Kind == Kind.NoteOn && e.Data2 == 0 ? 0 : 1, e.Id.Value, e.Kind switch
            {
                Kind.ProgramChange => $"pc{e.Data1}",
                Kind.ControlChange => $"cc{e.Data1}",
                _ => e.Kind.ToString()
            })))
            .OrderBy(p => p.Item1).ThenBy(p => p.Item2).ThenBy(p => p.Item3)
            .Select(p => p.Item4).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewBankAndProgramPrecedeModAndNotesButNeverReorderOldControl(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        f.Event(768, Kind.ControlChange, 1, 0, 127);
        f.Event(768, Kind.ControlChange, 0, 1, 5);
        f.Note(768, 60, 2);
        ProjectContentChangedEventArgs? published = null;
        f.Document.ContentChanged += (_, e) => published = e;
        f.Draw(768, Kind.ProgramChange, 27);
        Assert.Null(published!.MidiPlacementWarning);
        Assert.Equal(["cc1", "cc0", "pc27", "on60"], Sequence(f.Segment));
        f.Check("768:60=5.0/27");
        f.Document.Undo();
        Assert.Equal(2, f.Segment.Notes.Single().NoteOnOrder);
        f.Document.Redo();
        Assert.Equal(3, f.Segment.Notes.Single().NoteOnOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterleavedProgramAdoptsOnlyBankBeforeFirstOnset(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        f.Note(768, 60, 10);
        f.Event(768, Kind.ControlChange, 0, 11, 5);
        f.Note(768, 62, 12);
        f.Event(960, Kind.ProgramChange, 10, 50);
        f.Note(960, 64, 51);
        f.Execute(CreateDirectMidiChannelEvent(f.Segment.Id, 768, Kind.ProgramChange, 27));
        Assert.Equal(["pc27", "on60", "cc0", "on62"], Sequence(f.Segment));
        f.Check("768:60=0.0/27", "768:62=0.0/27", "960:64=5.0/10");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddressedValueKeepsBothImportedIdentitiesAndPositions(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        var second = f.Event(768, Kind.ProgramChange, 27, 7);
        f.Note(768, 61, 8);
        var first = f.Event(768, Kind.ProgramChange, 12, 1);
        f.Note(768, 60, 2);
        f.Execute(SetDirectMidiEventValues(f.Segment.Id, [second], data1: 40));
        Assert.Equal([second, first], f.Segment.ChannelEvents.Where(p => p.Tick == 768).Select(p => p.Id));
        f.Check("768:60=0.0/12", "768:61=0.0/40");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyRetimedTailMovesBeforePedalAndAttack(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        var old = f.Note(567, 60, 300, 221, 400);
        f.Event(567, Kind.ProgramChange, 12, 301);
        f.Event(768, Kind.ControlChange, 64, 0, 127);
        f.Note(768, 60, 1);
        f.Execute(SetDirectMidiNoteValues(f.Segment.Id, [old], lengthTicks: 201));
        Assert.Equal(["off60", "cc64", "on60"], Sequence(f.Segment));
        Assert.Equal(300, f.Segment.Notes.Single(n => n.Id == old).NoteOnOrder);
        f.Check("567:60=0.0/0", "768:60=0.0/12");
        f.Document.Undo();
        Assert.Equal(400, f.Segment.Notes.Single(n => n.Id == old).NoteOffOrder);
        Assert.Equal([0L], f.Segment.ChannelEvents.Where(p => p.Tick == 768).Select(p => p.Order));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PedalAfterEarlyAttackAndLateReleaseIsAppendedWithOneNotice(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        f.Note(768, 60, 1);
        f.Note(576, 62, 0, 192, 2);
        ProjectContentChangedEventArgs? published = null;
        f.Document.ContentChanged += (_, e) => published = e;
        f.Draw(768, Kind.ControlChange, 64, 127);
        Assert.Contains("tick 768", published!.MidiPlacementWarning);
        Assert.Equal(["on60", "off62", "cc64"], Sequence(f.Segment));
        f.Document.Undo();
        Assert.Null(published!.MidiPlacementWarning);
        Assert.Equal(["on60", "off62"], Sequence(f.Segment));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CannotCutAcrossOlderReleaseOfSameKey(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        f.Note(768, 60, 1);
        f.Note(576, 60, 0, 192, 2);
        var old = f.Note(567, 60, 300, 221, 400);
        var next = f.Project.NextStableId;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            f.Execute(SetDirectMidiNoteValues(f.Segment.Id, [old], lengthTicks: 201)));
        Assert.Contains("768", ex.Message);
        Assert.Equal(["on60", "off60"], Sequence(f.Segment));
        Assert.Equal(221, f.Segment.Notes.Single(n => n.Id == old).LengthTicks);
        Assert.Equal(next, f.Project.NextStableId);
        Assert.Empty(f.Document.History);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InsertBetweenTiedBankAndOnsetMakesOldTieExplicit(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        f.Event(768, Kind.ControlChange, 0, long.MaxValue, 4);
        f.Note(768, 60, long.MaxValue);
        f.Draw(768, Kind.ProgramChange, 12);
        var values = f.Segment.ChannelEvents.Where(p => p.Tick == 768).ToArray();
        Assert.Equal([long.MaxValue - 2, long.MaxValue - 1], values.Select(p => p.Order));
        Assert.Equal(long.MaxValue, f.Segment.Notes.Single().NoteOnOrder);
        f.Check("768:60=4.0/12");
        f.Document.Undo();
        Assert.Equal(long.MaxValue, f.Segment.ChannelEvents.Single(p => p.Tick == 768).Order);
    }
}
