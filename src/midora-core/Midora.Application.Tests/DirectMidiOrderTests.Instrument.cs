using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData("create", false)]
    [InlineData("move", false)]
    [InlineData("copy", false)]
    [InlineData("create", true)]
    [InlineData("move", true)]
    [InlineData("copy", true)]
    public void UnsafeInstrumentLandingIsAtomicEvenAfterOverwritingProgram(string action, bool protectedGap)
    {
        using var song = new Song();
        Pad(song, protectedGap);
        var msb = song.Event(700, Kind.ControlChange, 0, 1, 5);
        var lsb = song.Event(700, Kind.ControlChange, 32, 2, 4);
        var pc = song.Event(700, Kind.ProgramChange, 27, 3);
        var group = new InstrumentChange(song.Project.AllocateStableId(), msb, lsb, pc);
        song.Segment.InstrumentChanges = song.Segment.InstrumentChanges.Add(group, true);
        // Either the normal release comes too late, or the sole slot
        // between release and attack is inside a protected sequence.
        song.Note(576, 60, 1, off: protectedGap ? 2 : 4);
        song.Note(768, 64, 3);
        if (protectedGap)
        {
            song.Event(768, Kind.ControlChange, 101, 1);
            song.Event(768, Kind.ControlChange, 6, 4, 2);
        }
        var oldPc = song.Event(768, Kind.ProgramChange, 12, 5);
        var id = song.Segment.Id;
        var owner = song.Segment;
        var next = song.Project.NextStableId;
        var revision = song.Document.PublicationRevision;
        int published = 0;
        song.Document.ContentChanged += (_, _) => published++;
        var members = group.MemberIds.ToHashSet();
        IProjectEditCommand command = action switch
        {
            "create" => SetMidiInstrumentChange(id, 768, new(5, 4, 27)),
            "move" => EditInstrumentChanges(new(id), members, new(InstrumentChangeOperation.Move, 68)),
            _ => DuplicateInstrumentChanges(new(id), members, 68)
        };
        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (!protectedGap) song.Execute(command);
            else
            {
                using var edit = song.Document.PrepareEdit(command);
                song.Document.ExecutePrepared(edit);
            }
        });
        Assert.Contains("tick 768", error.Message);
        Assert.Equal(0, published);
        Assert.Empty(song.Document.History);
        Assert.Equal(revision, song.Document.PublicationRevision);
        Assert.Equal(next, song.Project.NextStableId);
        Assert.Same(owner, song.Segment);
        Assert.Equal(group, Assert.Single(owner.InstrumentChanges.Values));
        Assert.Equal(["cc0", "cc32", "pc27"], Sequence(owner, 700));
        var surviving = Assert.Single(owner.ChannelEvents.EnumerateValues(), e =>
            e.Tick == 768 && e.Kind == Kind.ProgramChange);
        Assert.Equal((oldPc, 12, 5L), (surviving.Id, surviving.Data1, surviving.Order));
        Assert.DoesNotContain(owner.ChannelEvents.EnumerateValues(), e => e.Tick == 768 &&
            e.Kind == Kind.ControlChange && e.Data1 is 0 or 32);
    }

    [Fact]
    public void ScalingAnInterleavedInstrumentAndAReversedRawChainKeepsTheInstrumentAtomic()
    {
        using var song = new Song();
        // One original tick has a protected raw inversion, an attack and
        // an explicitly associated, but non-canonical old instrument.
        var pc = song.Event(1536, Kind.ProgramChange, 27, 4);
        song.Note(1536, 60, 7, 40);
        var lsb = song.Event(1536, Kind.ControlChange, 32, 8, 4);
        song.Event(1536, Kind.ControlChange, 1, 9, 35);
        var msb = song.Event(1536, Kind.ControlChange, 0, 10, 5);
        var group = new InstrumentChange(song.Project.AllocateStableId(), msb, lsb, pc);
        song.Segment.InstrumentChanges = song.Segment.InstrumentChanges.Add(group, true);
        song.Execute(ScaleMidiSegments([song.Segment.Id], 0.25, SegmentSelectionTransformScope.ExposedContentOnly));
        Assert.Equal(group, Assert.Single(song.Segment.InstrumentChanges.Values));
        Assert.Equal(["cc0", "cc32", "pc27", "on60", "cc1"], Sequence(song.Segment, 384));
        song.Check("384:60=5.4/27");
        song.Document.Undo();
        Assert.Equal(["pc27", "on60", "cc32", "cc1", "cc0"], Sequence(song.Segment, 1536));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstrumentRelocationRetainsIdsButRepairsInterleavedMembers(bool changeByProperties)
    {
        using var song = new Song();
        var msb = song.Event(700, Kind.ControlChange, 0, 90, 5);
        var lsb = song.Event(700, Kind.ControlChange, 32, 76, 4);
        var pc = song.Event(700, Kind.ProgramChange, 27, 45);
        song.Event(700, Kind.ControlChange, 1, 60, 30);
        var group = new InstrumentChange(song.Project.AllocateStableId(), msb, lsb, pc);
        song.Segment.InstrumentChanges = song.Segment.InstrumentChanges.Add(group, true);
        song.Note(768, 60, 0);
        song.Event(768, Kind.ControlChange, 11, 8, 101);
        var id = song.Segment.Id;
        song.Execute(SetMidiInstrumentChange(id, 700, new(5, 4, 28), group.Id));
        Assert.Equal(new long[] { 45, 60, 76, 90 }, At(700).Select(v => v.Order));
        song.Check("768:60=0.0/28");
        song.Execute(changeByProperties ? SetMidiInstrumentChange(id, 768, new(5, 4, 28), group.Id)
            : EditInstrumentChanges(new(id), group.MemberIds.ToHashSet(), new(InstrumentChangeOperation.Move, 68)));
        Assert.Equal(group, Assert.Single(song.Segment.InstrumentChanges.Values));
        Assert.Equal([msb, lsb, pc], At(768).Take(3).Select(v => v.Id));
        Assert.Equal(new long[] { 0, 1, 2, 8 }, At(768).Select(v => v.Order));
        song.Check("768:60=5.4/28");
        song.Document.Undo();
        song.Check("768:60=0.0/28");
        Assert.Equal(new long[] { 45, 60, 76, 90 }, At(700).Select(v => v.Order));
        song.Document.Redo();
        song.Check("768:60=5.4/28");
        IEnumerable<DirectMidiChannelEventValue> At(long tick) =>
            song.Segment.ChannelEvents.EnumerateValues().Where(e => e.Tick == tick).OrderBy(e => e.Order);
    }

    [Fact]
    public void CreateInstOverTwoProgramsTargetsBothAttacksButNeverCutsInFrontOfAnOldRelease()
    {
        using var song = new Song();
        song.Note(576, 60, 0, off: 12);
        song.Event(768, Kind.ProgramChange, 27, 51);
        song.Note(768, 60, 45);
        song.Event(768, Kind.ProgramChange, 12, 41);
        song.Note(768, 62, 60);
        song.Execute(SetMidiInstrumentChange(song.Segment.Id, 768, new(5, 4, 40)));
        var at = song.Segment.ChannelEvents.EnumerateValues().OrderBy(e => e.Order).ToArray();
        Assert.Equal(new long[] { 13, 14, 15 }, at.Select(e => e.Order));
        Assert.Single(song.Segment.InstrumentChanges.Values);
        song.Check("576:60=0.0/0", "768:60=5.4/40", "768:62=5.4/40");
        song.Document.Undo();
        song.Check("576:60=0.0/0", "768:60=0.0/12", "768:62=0.0/27");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScaleAllExposedContentChoosesOrderOnceAfterAllKindsHaveMoved(bool paged)
    {
        using var song = new Song();
        // 1536, 1537 -> 384. The control must precede the earlier note.
        // A second pair already authored together in reverse order stays that way.
        song.Note(1536, 60, 0, 40);
        song.Event(1537, Kind.ProgramChange, 27, 15);
        song.Note(1600, 61, 1, 40);
        song.Event(1600, Kind.ProgramChange, 9, 17);
        song.Note(1664, 62, 1, 40);
        if (paged)
            for (int i = 0; i < 4097; i++) song.Event(4000 + i, Kind.ControlChange, 1, 100);
        song.Execute(ScaleMidiSegments([song.Segment.Id], 0.25, SegmentSelectionTransformScope.ExposedContentOnly));
        song.Check("384:60=0.0/27", "400:61=0.0/27", "416:62=0.0/9");
        song.Document.Undo();
        song.Check("1536:60=0.0/0", "1600:61=0.0/27", "1664:62=0.0/9");
    }
}
