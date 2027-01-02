using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Direct = Midora.Domain.DirectMidiChannelEventKind;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameTickIndependentCopiesRetainIdentityTiesWithoutReorderingStorage(bool shared)
    {
        using Song a = new(), b = new();
        var n = a.Note(4, 62);
        var note = a.Midi.Notes.Single();
        a.Midi.Notes.Remove(note);
        var m = a.Note(4, 61);
        a.Midi.Notes.Add(note);
        var p = a.Event(Direct.ProgramChange, 27, 0, 8);
        var pc = a.Midi.ChannelEvents.Single();
        a.Midi.ChannelEvents.Remove(pc);
        var c = a.Event(Direct.ControlChange, 7, 100, 8);
        a.Midi.ChannelEvents.Add(pc);
        var u = ImportedEvent(a, 12, OpaqueMidiEventKind.Meta, [18], 8);
        var meta = a.Midi.OpaqueEvents.Single();
        a.Midi.OpaqueEvents.Remove(meta);
        var v = ImportedEvent(a, 12, OpaqueMidiEventKind.Meta, [19], 8);
        a.Midi.OpaqueEvents.Add(meta);
        if (shared)
        {
            Share(a, a.DirectNotes, m, n);
            Insert(b, b.DirectNotes, 40);
            Share(a, a.Events, c, p);
            Insert(b, b.Events, 44);
            Share(a, Imported(a), v, u);
            Insert(b, Imported(b), 48);
        }
        else
        {
            using var notes = ProjectObjectClipboard.CopyDirectMidiNotes(a.Doc, a.Midi.Id, [m, n]);
            a.Doc.Execute(ProjectObjectClipboard.CreatePasteNotesCommand(a.Doc, notes, a.Midi.Id, 40, true));
            using var events = ProjectObjectClipboard.CopyDirectMidiEvents(a.Doc, a.Midi.Id, [c, p]);
            a.Doc.Execute(ProjectObjectClipboard.CreatePasteDirectMidiEventsCommand(a.Doc, events, a.Midi.Id, 44));
            using var opaque = ProjectObjectClipboard.CopyOpaqueMidiEvents(a.Doc, a.Midi.Id, [v, u]);
            a.Doc.Execute(ProjectObjectClipboard.CreatePasteOpaqueMidiEventsCommand(a.Doc, opaque, a.Midi.Id, 48));
        }
        var dest = CurrentMidi(shared ? b : a);
        Assert.Equal([62, 61], dest.Notes.Where(x => x.StartTick == 40).OrderBy(x => x.NoteOnOrder).Select(x => x.Key));
        Assert.Equal([Direct.ProgramChange, Direct.ControlChange], dest.ChannelEvents.Where(x => x.Tick == 44)
            .OrderBy(x => x.Order).Select(x => x.Kind));
        Assert.Equal(new byte[] { 18, 19 }, dest.OpaqueEvents.Where(x => x.Tick == 48)
            .OrderBy(x => x.Order).Select(x => x.Payload.Single()));
    }

    [Fact]
    public void SameTickLocalStructureNeverDropsOldDuplicateNotes()
    {
        using Song a = new();
        a.Note(6, 60, order: 8);
        a.Note(6, 60, order: 12);
        using var local = ProjectObjectClipboard.CopyMidiSegments(a.Doc, [a.Midi.Id], a.Midi.Id);
        var track = a.Project.PureMidiTracks.Single();
        a.Doc.Execute(ProjectObjectClipboard.CreatePasteMidiSegmentsCommand(a.Doc, local, track.Id, 120));
        Assert.Equal([8L, 12L], track.Segments.Last().Notes.Select(n => n.NoteOnOrder));
    }

    [Fact]
    public void SameTickLegacyImpossibleTieDoesNotAllocateOrPublishAnything()
    {
        using Song a = new();
        var track = a.Project.PureMidiTracks.Single();
        var command = new MidiSegmentClipboardSnapshot(0, 0, 48, 0,
            [new(0, 24, 60, 80, 0, 1, 1, true)], [new(0, Direct.ProgramChange, 27, 0, 1)], [])
            { PreserveImportedDuplicates = true };
        var before = a.Project.NextStableId;
        var error = Assert.Throws<InvalidOperationException>(() => a.Doc.Execute(
            ProjectDomainEditCommands.PasteMidiSegmentClipboard([command], track.Id, 120)));
        Assert.Contains("copy the source again", error.Message);
        Assert.Equal(before, a.Project.NextStableId);
        Assert.Single(track.Segments);
        Assert.False(a.Doc.CanUndo);
        var good = command with { Events = [new(24, Direct.ProgramChange, 27, 0, 1)] };
        a.Doc.Execute(ProjectDomainEditCommands.PasteMidiSegmentClipboard([good], track.Id, 120));
        var last = track.Segments.Last();
        Assert.Equal((1L, 1L), (last.Notes.Single().NoteOffOrder, last.ChannelEvents.Single().Order));
    }

    [Fact]
    public void SameTickIndependentNoteCopiesRespectOriginalIdentityForReleaseTies()
    {
        using Song a = new(), b = new();
        var first = a.Note(10, 60, order: 50);
        var second = a.Note(0, 61, order: 50);
        a.Midi.Notes.Single(n => n.Id == second).LengthTicks = 31;
        Share(a, a.DirectNotes, second, first);
        using var paste = Request(b, b.DirectNotes, 12).Prepare(_slot);
        paste.Commit(b.Doc);
        var result = CurrentMidi(b).Notes.OrderBy(n => n.Key).ToArray();
        Assert.Equal(2, result.Length);
        Assert.True(result[0].NoteOffOrder < result[1].NoteOffOrder);
    }

    [Fact]
    public void SameTickConvertedSegmentReleasesKeyBeforeNextOnsetRegardlessOfSourceRow()
    {
        using Song a = new(), b = new();
        SourceNote(a, 10, 10);
        SourceNote(a, 0, 10);
        Share(a, Pieces(a.Segment.Id, Kind.Segments), a.Segment.Id);
        using var paste = Request(b, Pieces(b.Project.PureMidiTracks[0].Id), 100).Prepare(_slot);
        paste.Commit(b.Doc);
        var dest = b.Project.PureMidiTracks[0].Segments.Last();
        Assert.True(dest.Notes.Single(n => n.StartTick == 0).NoteOffOrder <
            dest.Notes.Single(n => n.StartTick == 10).NoteOnOrder);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void SameTickStructureRekeyPreservesTheActualOldOrder(bool programFirst, bool whole)
    {
        using Song a = new(), b = new();
        if (programFirst) a.Event(Direct.ProgramChange, 27, 0, 6, 8);
        a.Note(6, 60, order: 8);
        if (!programFirst) a.Event(Direct.ProgramChange, 27, 0, 6, 8);
        a.Event(Direct.ControlChange, 1, 67, 6, 70);
        a.Note(18, 64, order: 8);
        a.Midi.Notes.First().NoteOffOrder = 90;
        var track = a.Project.PureMidiTracks.Single().Id;
        var target = b.Project.PureMidiTracks.Single().Id;
        if (whole) Share(a, Header(true), track);
        else Share(a, Pieces(a.Midi.Id, Kind.MidiSegments), a.Midi.Id);
        using var paste = Request(b, whole ? Header(true) : Pieces(target), 96).Prepare(_slot);
        paste.Commit(b.Doc);
        Check(b.Project.PureMidiTracks.Last().Segments.Last());
        b.Doc.Undo();
        b.Doc.Redo();
        Check(b.Project.PureMidiTracks.Last().Segments.Last());
        Assert.Equal(8, a.Midi.Notes.First().NoteOnOrder);
        Assert.Equal(8, a.Midi.ChannelEvents.First().Order);

        using var local = ProjectObjectClipboard.CopyMidiSegments(a.Doc, [a.Midi.Id], a.Midi.Id);
        a.Doc.Execute(ProjectObjectClipboard.CreatePasteMidiSegmentsCommand(a.Doc, local, track, 120));
        Check(a.Project.PureMidiTracks.Single().Segments.Last());
        a.Doc.Execute(ProjectDomainEditCommands.DuplicateMidiSegments([a.Midi.Id], a.Midi.Id, track, 288));
        Check(a.Project.PureMidiTracks.Single().Segments.Last(), directClone: true);

        void Check(MidiSegment segment, bool directClone = false)
        {
            long start = segment.Notes.Single(n => n.Key == 60).NoteOnOrder;
            long pc = segment.ChannelEvents.Single(e => e.Kind == Direct.ProgramChange).Order;
            if (directClone && !programFirst)
            {
                Assert.Equal((8L, 8L), (pc, start));
                Assert.True(segment.Notes.Single(n => n.Key == 60).Id.Value <
                    segment.ChannelEvents.Single(e => e.Kind == Direct.ProgramChange).Id.Value);
            }
            else Assert.True(programFirst ? pc < start : start < pc);
            Assert.Equal(90, segment.Notes.Single(n => n.Key == 60).NoteOffOrder);
            Assert.Equal(70, segment.ChannelEvents.Single(e => e.Kind == Direct.ControlChange).Order);
            Assert.Equal(8, segment.Notes.Single(n => n.Key == 64).NoteOnOrder);
        }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public void SameTickMixedWholeTracksKeepOldTieAcrossCutRekeyAndTiming(
        bool programFirst, bool cut, bool foreign)
    {
        using Song source = new(), other = new(96);
        if (programFirst) source.Event(Direct.ProgramChange, 27, 0, 10, 8);
        source.Note(10, 60, order: 8);
        if (!programFirst) source.Event(Direct.ProgramChange, 27, 0, 10, 8);
        source.Event(Direct.ControlChange, 1, 67, 11, 2);
        var ids = source.Project.ArrangementTracks.Select(t => t.TrackId).Reverse().ToArray();
        MusicEndpoint endpoint = new(Kind.MixedTracks, ids[0]);
        using var publication = new MusicCopyRequest(source.Doc, endpoint, ids.ToFrozenSet(),
                cut: cut, deletionConfirmed: cut)
            .Publish(_slot);
        Assert.Equal(cut ? MusicOutcome.Cut : MusicOutcome.Copied, publication.Complete(source.Doc).Outcome);
        var target = foreign ? other : source;
        using var paste = Request(target, Header(true)).Prepare(_slot,
            confirmTiming: _ => true, confirmArrangement: _ => true);
        var pasted = paste.ResultIds.ToArray();
        paste.Commit(target.Doc);
        Check();
        target.Doc.Undo();
        Assert.DoesNotContain(target.Project.PureMidiTracks, t => pasted.Contains(t.Id));
        target.Doc.Redo();
        Check();
        target.Doc.Undo();
        if (cut) source.Doc.Undo();
        var original = CurrentMidi(source);
        Assert.Equal(8, original.Notes.Single().NoteOnOrder);
        Assert.Equal(8, original.ChannelEvents.Single(e => e.Kind == Direct.ProgramChange).Order);

        void Check()
        {
            var content = target.Project.PureMidiTracks.Single(t => t.Id == pasted[1]).Segments.Single();
            var note = content.Notes.Single();
            var pc = content.ChannelEvents.Single(e => e.Kind == Direct.ProgramChange);
            var mod = content.ChannelEvents.Single(e => e.Kind == Direct.ControlChange);
            Assert.Equal(foreign ? 2 : 10, note.StartTick);
            Assert.Equal(note.StartTick, pc.Tick);
            Assert.True(programFirst ? pc.Order < note.NoteOnOrder : pc.Order > note.NoteOnOrder);
            Assert.Equal(foreign ? 2 : 11, mod.Tick);
            if (foreign) Assert.True(mod.Order > Math.Max(pc.Order, note.NoteOnOrder));
            else Assert.Equal(2, mod.Order);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void SameTickPointMergeDistinguishesOriginalChainFromNewMeeting(bool together, bool raw)
    {
        using Song a = new(480), b = new(96);
        var pc = a.Event(Direct.ProgramChange, 27, 0, 10, 0);
        var msb = a.Event(Direct.ControlChange, 0, 5, together ? 10 : 11, 1);
        List<MidoraId> ids = [msb, pc];
        if (raw) ids.Add(a.Event(Direct.NoteOff, 60, 42, 20, 40));
        Share(a, a.Events, ids.ToArray());
        using var paste = Request(b, b.Events, 60).Prepare(_slot);
        paste.Commit(b.Doc);
        var rows = CurrentMidi(b).ChannelEvents.Where(x => x.Tick == 60).OrderBy(x => x.Order).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(together ? Direct.ProgramChange : Direct.ControlChange, rows[0].Kind);
        Assert.Equal(together ? Direct.ControlChange : Direct.ProgramChange, rows[1].Kind);
        Assert.True(rows[0].Order < rows[1].Order);
        b.Doc.Undo();
        Assert.Empty(CurrentMidi(b).ChannelEvents);
        b.Doc.Redo();
        Assert.Equal(rows.Select(e => (e.Id, e.Order)), CurrentMidi(b).ChannelEvents
            .Where(e => e.Tick == 60).OrderBy(e => e.Order).Select(e => (e.Id, e.Order)));
    }

    [Fact]
    public void SameTickIndependentEndpointsAndOpaquePreserveEarlierSourceBeforeLowerNumber()
    {
        using Song a = new(480), b = new(96);
        var first = a.Note(10, 60, order: 50);
        var next = a.Note(11, 61, order: 4);
        Share(a, a.DirectNotes, next, first);
        using var paste = Request(b, b.DirectNotes, 60).Prepare(_slot);
        paste.Commit(b.Doc);
        var notes = CurrentMidi(b).Notes.OrderBy(n => n.Key).ToArray();
        Assert.Equal([60L, 60L], notes.Select(n => n.StartTick));
        Assert.Equal([50L, 51L], notes.Select(n => n.NoteOnOrder));
        Assert.Equal([550L, 551L], notes.Select(n => n.NoteOffOrder));
        var meta = ImportedEvent(a, 10, OpaqueMidiEventKind.Meta, [11], 66);
        var sysex = ImportedEvent(a, 11, OpaqueMidiEventKind.SystemExclusive, [22], 6);
        Share(a, Imported(a), sysex, meta);
        Assert.Equal(2, Insert(b, Imported(b), 70).Length);
        var imported = CurrentMidi(b).OpaqueEvents.OrderBy(x => x.Order);
        Assert.Equal([66L, 67L], imported.Select(x => x.Order));
        Assert.Equal(new byte[] { 11, 22 }, imported.Select(x => x.Payload.Single()));
    }

    [Fact]
    public void SameTickWholeTrackRoundingKeepsEarlierChordBeforeLaterReleases()
    {
        using Song a = new(480), b = new(240);
        for (int i = 0; i < 8; i++)
            a.Midi.Notes.Add(new(a.Project)
            {
                StartTick = i / 2, Key = 60 + i % 2, LengthTicks = 2,
                NoteOnOrder = i * 2, NoteOffOrder = i * 2 + 1,
                NoteOnVelocity = 70 + i, NoteOffVelocity = 80 + i
            });
        Share(a, Header(true), a.Project.PureMidiTracks.Single().Id);
        using var paste = Request(b, Header(true), 0).Prepare(_slot,
            confirmTiming: _ => true, confirmArrangement: _ => true);
        paste.Commit(b.Doc);
        Check();
        b.Doc.Undo();
        Assert.Single(b.Project.PureMidiTracks);
        b.Doc.Redo();
        Check();

        void Check()
        {
            var notes = b.Project.PureMidiTracks.Last().Segments.Single().Notes
                .OrderBy(n => n.NoteOnVelocity).ToArray();
            // Source 1 beats source 2; the two releases from 0 follow
            // both attacks from 1. At source 3, releases already come first.
            Assert.Equal([70, 71, 72, 73, 76, 77], notes.Select(n => n.NoteOnVelocity));
            Assert.Equal([80, 81, 82, 83, 86, 87], notes.Select(n => n.NoteOffVelocity));
            Assert.Equal([0L, 0, 1, 1, 2, 2], notes.Select(n => n.StartTick));
            Assert.Equal([0L, 2, 4, 6, 12, 14], notes.Select(n => n.NoteOnOrder));
            Assert.Equal([7L, 8, 5, 7, 13, 15], notes.Select(n => n.NoteOffOrder));
            Assert.All(notes, n => Assert.Equal(1, n.LengthTicks));
        }
    }

    [Fact]
    public void SameTickStructureRoundingUsesSourceTimeForReleaseProgramAndOpaque()
    {
        using Song a = new(480), b = new(96);
        a.Midi.LengthTicks = 960;
        a.Note(766, 60, order: 40);
        a.Event(Direct.ProgramChange, 27, 0, 767, 2);
        a.Note(740, 58, order: 5);
        var earlier = a.Midi.Notes.Single(n => n.Key == 58);
        earlier.LengthTicks = 24;
        earlier.NoteOffOrder = 80;
        ImportedEvent(a, 765, OpaqueMidiEventKind.Meta, [42], 3);
        Share(a, Pieces(a.Midi.Id, Kind.MidiSegments), a.Midi.Id);
        using var paste = Request(b, Pieces(b.Project.PureMidiTracks.Single().Id), 96).Prepare(_slot);
        paste.Commit(b.Doc);
        var dest = b.Project.PureMidiTracks.Single().Segments.Last();
        var n = dest.Notes.Single(n => n.Key == 58);
        var on = dest.Notes.Single(n => n.Key == 60);
        var meta = Assert.Single(dest.OpaqueEvents);
        var program = Assert.Single(dest.ChannelEvents);
        Assert.Equal((153L, 153L, 153L, 153L), (n.StartTick + n.LengthTicks, meta.Tick, on.StartTick, program.Tick));
        Assert.True(n.NoteOffOrder < meta.Order && meta.Order < on.NoteOnOrder && on.NoteOnOrder < program.Order);
        Assert.Equal(540, on.NoteOffOrder);
        Assert.Equal(5, n.NoteOnOrder);
    }
}
