using System.Numerics;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Direct = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Fact]
    public void TimingMatchesIndependentBigIntegerAtSignedTiesAndExtremeOrigins()
    {
        var random = new Random(707177);
        for (int i = 0; i < 20000; i++)
        {
            int source = i % 5 == 0 ? 32767 : i % 5 == 1 ? 1 : random.Next(1, 32768);
            int target = i % 5 == 0 ? 1 : i % 5 == 1 ? 32767 : random.Next(1, 32768);
            Int128 value = (i % 7) switch
            {
                0 => (Int128)long.MaxValue * 2,
                1 => -long.MaxValue,
                2 => source / 2,
                3 => -(source / 2),
                _ => random.NextInt64(long.MinValue, long.MaxValue)
            };
            var n = (BigInteger)value * target;
            var q = BigInteger.DivRem(BigInteger.Abs(n), source, out var remainder);
            if (2 * remainder >= source) q++;
            Assert.Equal((Int128)(q * n.Sign), new MusicTimeScale(source, target, MusicTimingMode.PreserveBeats).Map(value));
            Assert.Equal(value, new MusicTimeScale(source, target, MusicTimingMode.KeepTicks).Map(value));
        }
        Assert.Equal((Int128)(-1), new MusicTimeScale(960, 480, MusicTimingMode.PreserveBeats).Map(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MusicTimeScale(0, 480, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MusicTimeScale(1, 32768, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MusicTimeScale(1, 2, (MusicTimingMode)99));
    }

    private static MidoraId SourceNote(Song song, long start, long length, int key = 60, int velocity = 81)
    {
        var note = new LogicalNote(song.Project) { StartTick = start, LengthTicks = length, Note = key, Velocity = velocity };
        song.Segment.Notes.Add(note);
        return note.Id;
    }

    [Fact]
    public void TimingUsesSourceAnchorEveryTimeAndRedoDoesNotReRead()
    {
        using Song a = new(), b = new(960);
        var seen = Share(a, a.LogicalNotes, SourceNote(a, 177, 120), SourceNote(a, 417, 60));
        foreach (var mode in new[] { MusicTimingMode.PreserveBeats, MusicTimingMode.KeepTicks, MusicTimingMode.PreserveBeats })
        {
            int factor = mode == MusicTimingMode.KeepTicks ? 1 : 2;
            using var prepared = new MusicPasteRequest(b.Doc, b.DirectNotes, seen, 1000, mode: mode)
                .Prepare(_slot, confirmTiming: _ => throw new Exception("No confirmation for timing alone."));
            Assert.Equal(new MusicTimeScale(480, 960, mode), prepared.Timing!.Scale);
            Assert.Equal(1000, prepared.Timing.Landing);
            Assert.True(prepared.Commit(b.Doc).Changed);
            Assert.Equal([(1000L, 120L * factor), (1000L + 240 * factor, 60L * factor)],
                CurrentMidi(b).Notes.Select(n => (n.StartTick, n.LengthTicks)));
            b.Doc.Undo();
            Assert.Empty(CurrentMidi(b).Notes);
        }
        Assert.True(_slot.Clear(seen));
        b.Doc.Redo();
        Assert.Equal([1000L, 1480L], CurrentMidi(b).Notes.Select(n => n.StartTick));
    }

    [Fact]
    public void TimingChecksRealMinimumGateAtTheEndAndDoesNotRoundDurations()
    {
        using Song a = new(960), b = new();
        Share(a, a.LogicalNotes, SourceNote(a, 31, 1), SourceNote(a, 32, 3, 61), SourceNote(a, 32, 1, 62));
        using (var prepared = Request(b, b.LogicalNotes, 12).Prepare(_slot))
        {
            Assert.Equal(1, prepared.Timing!.MinimumGates);
            prepared.Commit(b.Doc);
        }
        Assert.Equal([(12L, 1L), (13L, 1L), (13L, 1L)], CurrentLogical(b).Notes.Select(n => (n.StartTick, n.LengthTicks)));
        b.Doc.Undo();
        using Song c = new(960);
        var seen = Share(c, c.LogicalNotes, SourceNote(c, 0, 1), SourceNote(c, 1, 1, 61));
        long next = b.Project.NextStableId;
        Assert.True(MusicTimelinePolicy.Paste(b.Doc, b.DirectNotes, seen, long.MaxValue - 1,
            mode: MusicTimingMode.PreserveBeats).Allowed);
        Assert.Throws<InvalidOperationException>(() => Request(b, b.DirectNotes, long.MaxValue - 1).Prepare(_slot));
        Assert.Equal(next, b.Project.NextStableId);
        Assert.Empty(CurrentMidi(b).Notes);
        Assert.False(b.Doc.CanUndo);
        Assert.True(b.Doc.CanRedo);
    }

    [Fact]
    public void TimingSourceSpanIsNotDestinationSpanEvenForMaximumMarker()
    {
        using Song a = new(32767), b = new(1);
        var seen = Share(a, Markers, AddMarker(a, "1", 0), AddMarker(a, "2", long.MaxValue));
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, Markers, seen, 100, mode: MusicTimingMode.KeepTicks));
        Insert(b, Markers, 100);
        Assert.Equal(100 + (long)(((BigInteger)long.MaxValue + 16383) / 32767), b.Project.Conductor.Markers.Last().Tick);
        Share(b, Markers, b.Project.Conductor.Markers.Select(m => m.Id).ToArray());
        Assert.Throws<InvalidOperationException>(() => Request(a, Markers, 100000));
        using var original = new MusicPasteRequest(a.Doc, Markers, _slot.Query(), 100000, mode: MusicTimingMode.KeepTicks).Prepare(_slot);
        Assert.Equal(2, original.ResultIds.Count);
    }

    [Fact]
    public void TimingBareNotesFirstWinsAndEventsLastWinAcrossPagesAndTargets()
    {
        using Song a = new(960), b = new();
        var ids = Enumerable.Range(0, 4098).Select(i => a.Note(i, 60, 1 + i % 127, 6000 - i)).ToArray();
        b.Note(10, 60, 110);
        Share(a, a.DirectNotes, ids.Reverse().ToArray());
        using (var paste = Request(b, b.DirectNotes, 10).Prepare(_slot))
        {
            Assert.Equal(2049, paste.ResultIds.Count);
            Assert.Equal(2049, paste.Timing!.DroppedNotes);
            var selected = paste.ResultIds;
            paste.Commit(b.Doc);
            Assert.Equal(CurrentMidi(b).Notes.Skip(1).Select(note => note.Id), selected);
        }
        var notes = CurrentMidi(b).Notes.OrderBy(n => n.StartTick).ToArray();
        Assert.Equal(2050, notes.Length);
        Assert.Equal(110, notes[0].NoteOnVelocity);
        for (int i = 1; i < notes.Length; i++)
        {
            Assert.Equal(10 + i, notes[i].StartTick);
            int source = 2 * i - 1;
            // Source starts at 1,3,...; release 22 and start 21 first
            // meet at offset 11. Different ticks: release before attack.
            long attack = i <= 10 ? 6000 - source : 6500 - (source - 20) + 1;
            Assert.Equal(attack, notes[i].NoteOnOrder);
            Assert.Equal(6500 - source, notes[i].NoteOffOrder);
            Assert.Equal(1 + source % 127, notes[i].NoteOnVelocity);
            Assert.Equal(10, notes[i].LengthTicks);
            Assert.Equal(97, notes[i].NoteOffVelocity);
        }
        b.Doc.Undo();
        using Song channels = new(960);
        var events = Enumerable.Range(0, 4098).Select(i => channels.Event(Direct.ControlChange, 7, i % 128, i, 5000 - i)).ToList();
        events.Add(channels.Event(Direct.ControlChange, 10, 72, 1));
        Share(channels, channels.Events, events.ToArray());
        using var prepared = Request(b, b.Events, 17).Prepare(_slot);
        Assert.Equal(2048, prepared.Timing!.DroppedEvents);
        prepared.Commit(b.Doc);
        var cc = CurrentMidi(b).ChannelEvents;
        Assert.Equal(2051, cc.Count);
        Assert.Equal(72, cc.Single(e => e.Data1 == 10).Data2);
        Assert.Equal(2, cc.Single(e => e.Data1 == 7 && e.Tick == 18).Data2);
        Assert.Equal(0, cc.Single(e => e.Data1 == 7 && e.Tick == 17 + 2048).Data2);
    }

    [Fact]
    public void TimingConductorRetainsMetadataAndLastTempoButNotOnlyOneMarker()
    {
        using Song a = new(960), b = new();
        var one = new TempoChange(a.Project, 1, 134.5m);
        var two = new TempoChange(a.Project, 2, 166.75m);
        var key = new KeySignatureChange(a.Project, 2, 3, true);
        var meter = new TimeSignatureChange(a.Project, 2, 9, 8);
        a.Project.Conductor.Tempos.Add(one);
        a.Project.Conductor.Tempos.Add(two);
        a.Project.Conductor.TimeSignatures.Add(meter);
        a.Project.Conductor.KeySignatures.Add(key);
        var ids = new[] { one.Id, two.Id, key.Id, meter.Id, AddMarker(a, "start", 0), AddMarker(a, "A", 1), AddMarker(a, "B", 2) };
        Share(a, Markers, ids);
        b.Project.Conductor.Tempos.Add(new(b.Project, 9, 222m));
        Assert.Equal(6, Insert(b, Markers, 8).Length);
        Assert.Equal(166.75m, b.Project.Conductor.Tempos.Last().BeatsPerMinute);
        Assert.Equal((9L, 9, 8), b.Project.Conductor.TimeSignatures.Select(t => (t.Tick, t.Numerator, t.Denominator)).Last());
        Assert.Equal(3, b.Project.Conductor.KeySignatures.Last().SharpsFlats);
        Assert.Equal([(8L, "start"), (9L, "A"), (9L, "B")], b.Project.Conductor.Markers.Select(t => (t.Tick, t.Name)));
        using Song incompatible = new(1);
        Assert.ThrowsAny<ArgumentException>(() => Request(incompatible, Markers, 10).Prepare(_slot));
        Assert.False(incompatible.Doc.CanUndo);
    }

    [Fact]
    public void TimingOnlyMovesOpaqueTicksAndNeverCoalescesUnpairedMessages()
    {
        using Song a = new(960), b = new();
        var bytes = Enumerable.Range(0, 4111).Select(i => (byte)i).ToArray();
        Share(a, Imported(a), ImportedEvent(a, 0, OpaqueMidiEventKind.Meta, [], 1),
            ImportedEvent(a, 1, OpaqueMidiEventKind.SystemExclusive, bytes, 13),
            ImportedEvent(a, 2, OpaqueMidiEventKind.SystemExclusive, bytes, 14));
        Assert.Equal(3, Insert(b, Imported(b), 21).Length);
        var opaque = CurrentMidi(b).OpaqueEvents.OrderBy(x => x.Order).ToArray();
        Assert.Equal([21L, 22L, 22L], opaque.Select(x => x.Tick));
        Assert.Equal(bytes, opaque[2].Payload);
        using Song raw = new(960);
        Share(raw, raw.Events, raw.Event(Direct.ControlChange, 7, 42, 0), raw.Event(Direct.NoteOn, 9, 42, 1),
            raw.Event(Direct.NoteOn, 9, 25, 2), raw.Event(Direct.NoteOff, 3, 57, 1), raw.Event(Direct.NoteOff, 3, 55, 2));
        Assert.Equal(5, Insert(b, b.Events, 7).Length);
        Assert.Equal(4, CurrentMidi(b).ChannelEvents.Count(e => e.Tick == 8));
        Assert.Empty(CurrentMidi(b).Notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TimingLogicalPointsRequirePairingAndCoalesceAfterProjection(bool entire)
    {
        using Song a = new(960), b = new(48);
        var src = AddLane(a, Define(a), 21, 22, 23);
        var dest = Define(b);
        var existing = entire ? null : AddLane(b, dest);
        var endpoint = entire ? Lane(b) : Points(b, existing!);
        if (entire) Share(a, Lane(a, src), src.Id);
        else Share(a, Points(a, src), src.Points.Select(p => p.Id).ToArray());
        Assert.Throws<InvalidOperationException>(() => Request(b, endpoint, 3).Prepare(_slot));
        using var paste = Request(b, endpoint, 3).Prepare(_slot, chooseParameter: _ => dest.Id);
        Assert.Equal(1, paste.Timing!.DroppedEvents);
        paste.Commit(b.Doc);
        var lane = Assert.Single(CurrentLogical(b).ParameterLanes);
        Assert.Equal([(3L, 22d), (4L, 23d)], lane.Points.Select(p => (p.Tick, p.Value)));
    }

    [Fact]
    public void TimingTemplateMinimumGateChecksActualEndAndSinglePointsDoNotStretch()
    {
        using Song a = new(960), b = new();
        var n = TemplateEvent.Note(a.Project, 30, 1, 17, 84);
        var m = TemplateEvent.Note(a.Project, 31, 1, 18, 30);
        a.Voice.Events.Add(n);
        a.Voice.Events.Add(m);
        Share(a, a.TemplateEvents, m.Id, n.Id);
        long end = b.Instrument.TemplateLengthTicks;
        Assert.Throws<InvalidOperationException>(() => Request(b, b.TemplateEvents, end - 1).Prepare(_slot));
        Assert.Equal(2, Insert(b, b.TemplateEvents, end - 2).Length);
        using Song small = new(240), large = new(960);
        var cc = TemplateEvent.ControlChange(small.Project, 0, 11, 64);
        small.Voice.Events.Add(cc);
        Share(small, small.TemplateEvents, cc.Id);
        Assert.Single(Insert(large, large.TemplateEvents, large.Instrument.TemplateLengthTicks - 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TimingCompleteInstrumentChangesHaveOneLandingAndLaterSourceWins(bool template)
    {
        using Song a = new(960), b = new();
        List<MidoraId> ids = [];
        foreach (int i in new[] { 0, 1, 2 })
        {
            var high = a.Event(Direct.ControlChange, 0, i + 1, i, 20 - 4 * i);
            var low = a.Event(Direct.ControlChange, 32, i + 3, i, 21 - 4 * i);
            var program = a.Event(Direct.ProgramChange, i + 10, 0, i, 22 - 4 * i);
            a.Midi.InstrumentChanges = a.Midi.InstrumentChanges.Add(new(a.Project.AllocateStableId(), high, low, program), true);
            ids.AddRange([program, high, low]);
        }
        Share(a, Groups(a), ids.ToArray());
        var target = Groups(b, template);
        using var paste = Request(b, target, 21).Prepare(_slot);
        Assert.Equal(1, paste.Timing!.DroppedEvents);
        paste.Commit(b.Doc);
        var groups = InstrumentChangeSelectionQuery.Capture(b.Project, target.GroupOwner).Groups;
        Assert.Equal(2, groups.Count);
        foreach (var group in groups.Values)
        {
            InstrumentChangeValue item;
            Assert.True(template ? InstrumentChangeResolver.TryRead(Live(b).SubVoices[0], group, out item)
                : InstrumentChangeResolver.TryRead(CurrentMidi(b), group, out item));
            Assert.Equal(item.Tick == 21 ? 10 : 12, item.Program);
            Assert.Equal(item.Program - 9, item.BankMsb);
            Assert.Equal(item.Program - 7, item.BankLsb);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TimingLogicalRootsUseTheirActualTypeAndReviewCrossTypeLosses(bool keep)
    {
        using Song a = new(), b = new(240);
        var mode = keep ? MusicTimingMode.KeepTicks : MusicTimingMode.PreserveBeats;
        var empty = AddLane(a, Define(a));
        var target = Pieces(b.Project.PureMidiTracks.Single().Id);
        void Eligible(MusicEndpoint where, MusicCurrent seen)
        {
            Assert.True(MusicTimelinePolicy.Paste(b.Doc, where, seen, 100, mode: mode).Allowed);
            Assert.False(MusicTimelinePolicy.Paste(b.Doc, where, seen, 100, mode: null).Allowed);
        }
        var mixed = Share(a, Pieces(a.Midi.Id), a.Midi.Id, a.Segment.Id);
        Assert.Equal(MusicType.ArrangementSegmentsWithLanes, mixed.Objects!.Value.Type);
        Assert.Throws<InvalidDataException>(() => CopyRequest(a,
            Pieces(a.Segment.Id, Kind.MidiSegments), a.Segment.Id).Publish(_slot));
        Assert.Equal(mixed, _slot.Query());
        Eligible(target, mixed);
        var single = Share(a, Pieces(a.Segment.Id, Kind.Segments), a.Segment.Id);
        Eligible(target, single);
        Assert.ThrowsAny<OperationCanceledException>(() => new MusicPasteRequest(b.Doc, target, single, 100, mode: mode)
            .Prepare(_slot, confirmTiming: review =>
            {
                Assert.Equal(1, review.Losses.LogicalParameterLanes);
                return false;
            }));
        SourceNote(a, 5, 14);
        var track = Share(a, Header(false), a.Project.Tracks[0].Id);
        Eligible(Header(false), track);
        using (var whole = new MusicPasteRequest(b.Doc, Header(false), track, long.MaxValue, mode: mode).Prepare(_slot))
        {
            Assert.Equal(0, whole.Timing!.Landing);
            whole.Commit(b.Doc);
            var copied = b.Project.Tracks.Last().Segments.Single();
            Assert.Equal(keep ? 96 : 48, copied.LengthTicks);
            Assert.Equal(keep ? 5 : 3, copied.Notes.Single().StartTick);
            Assert.Equal(keep ? 14 : 7, copied.Notes.Single().LengthTicks);
            Assert.Equal(b.Project.EventInstruments.Last().LogicalParameters.Single().Id, copied.ParameterLanes.Single().ParameterId);
            b.Doc.Undo();
        }
        Eligible(Structure(b, Kind.EventInstrument), Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id));
        var shell = new LogicalTrack(a.Project) { Name = "Shell" };
        a.Project.Tracks.Add(shell);
        a.Project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, shell.Id));
        var unbound = Share(a, Header(false), shell.Id);
        Eligible(Header(false), unbound);
        using (var pasteShell = new MusicPasteRequest(b.Doc, Header(false), unbound, 0, mode: mode).Prepare(_slot))
        {
            pasteShell.Commit(b.Doc);
            Assert.Null(b.Project.Tracks.Last().EventInstrumentUsageId);
            b.Doc.Undo();
        }
        var dest = Define(b);
        var seen = Share(a, Lane(a, empty), empty.Id);
        using var paste = new MusicPasteRequest(b.Doc, Lane(b), seen, 0, mode: mode)
            .Prepare(_slot, chooseParameter: _ => dest.Id);
        Assert.False(b.Doc.CanUndo);
        paste.Commit(b.Doc);
        Assert.Empty(Assert.Single(CurrentLogical(b).ParameterLanes).Points);
    }

    [Fact]
    public void TimingMixedRowsShareNegativeOriginAndAnchorAtEarliestNotPrimary()
    {
        using Song a = new(960), b = new();
        a.Segment.ProjectStartTick = 104;
        a.Segment.LengthTicks = 8;
        a.Midi.ProjectStartTick = 105;
        a.Midi.ContentOffsetTick = 2;
        a.Midi.LengthTicks = 6;
        a.Event(Direct.ControlChange, 10, 22, 2);
        SourceNote(a, 1, 3);
        Share(a, Pieces(a.Midi.Id), a.Segment.Id, a.Midi.Id);
        var target = Pieces(b.Project.PureMidiTracks.Single().Id);
        using var paste = Request(b, target, 100).Prepare(_slot);
        Assert.False(paste.Timing!.NeedsConfirmation);
        paste.Commit(b.Doc);
        var s = b.Project.Tracks.Single().Segments.Last();
        var m = b.Project.PureMidiTracks.Single().Segments.Last();
        Assert.Equal((100L, 4L), (s.ProjectStartTick, s.LengthTicks));
        Assert.Equal((1L, 1L), s.Notes.Select(n => (n.StartTick, n.LengthTicks)).Single());
        Assert.Equal((101L, 3L, 2L), (m.ProjectStartTick, m.LengthTicks, m.ContentOffsetTick));
        Assert.Equal(2, m.ChannelEvents.Single().Tick);
        b.Doc.Undo();
        Assert.Single(b.Project.Tracks.Single().Segments);
        Assert.Single(b.Project.PureMidiTracks.Single().Segments);
    }

    [Fact]
    public void TimingZeroLengthSegmentNeverPushesAnotherOrExtendsPastEnd()
    {
        using Song a = new(960), b = new();
        a.Midi.LengthTicks = 1;
        var shortOne = new MidiSegment(a.Project) { ProjectStartTick = 1, LengthTicks = 1 };
        var neighbor = new MidiSegment(a.Project) { ProjectStartTick = 2, LengthTicks = 4 };
        var src = a.Project.PureMidiTracks[0];
        src.Segments.AddRange([shortOne, neighbor]);
        var dest = Pieces(b.Project.PureMidiTracks[0].Id);
        var p = Pieces(a.Midi.Id);
        var seen = Share(a, p, a.Midi.Id, shortOne.Id, neighbor.Id);
        long next = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => Request(b, dest, 100).Prepare(_slot,
            confirmTiming: _ => throw new Exception("Cannot approve overlap.")));
        using (var valid = new MusicPasteRequest(b.Doc, dest, seen, 100, mode: MusicTimingMode.KeepTicks).Prepare(_slot))
            Assert.False(valid.Timing!.NeedsConfirmation);
        Share(a, p, a.Midi.Id, shortOne.Id);
        Assert.Throws<InvalidOperationException>(() => Request(b, dest, long.MaxValue - 1).Prepare(_slot));
        Assert.Throws<InvalidOperationException>(() => Request(b, dest, 100).Prepare(_slot));
        Assert.Throws<OperationCanceledException>(() => Request(b, dest, 100).Prepare(_slot, confirmTiming: _ => false));
        Assert.Equal(next, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
        MusicTimingReview? seenReview = null;
        using var paste = Request(b, dest, 100).Prepare(_slot, confirmTiming: review =>
        {
            Assert.Equal(1, review.ExtendedSegments);
            Assert.Equal(101, Assert.Single(review.Examples).SegmentTick);
            seenReview = review;
            return true;
        });
        Assert.Same(seenReview, paste.Timing);
        paste.Commit(b.Doc);
        Assert.Equal([(100L, 1L), (101L, 1L)], b.Project.PureMidiTracks.Single().Segments.Skip(1)
            .Select(s => (s.ProjectStartTick, s.LengthTicks)));
    }

    [Fact]
    public void TimingVisibilityAndTruncationSummarizedOnceAndStaleAnswerRejected()
    {
        using Song a = new(960), b = new(320);
        a.Midi.ContentOffsetTick = 1;
        a.Midi.LengthTicks = 6;
        for (int i = 0; i < 30; i++) a.Event(Direct.ControlChange, i, 64, 6);
        a.Midi.Notes.Add(new(a.Project) { StartTick = 2, Key = 9, LengthTicks = 6, NoteOnVelocity = 42 });
        var seen = Share(a, Pieces(a.Midi.Id), a.Midi.Id);
        var dest = Pieces(b.Project.PureMidiTracks[0].Id);
        long next = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => Request(b, dest, 103).Prepare(_slot, confirmTiming: _ =>
        {
            b.Edit();
            return true;
        }));
        Assert.Equal(next, b.Project.NextStableId);
        Assert.Same(b.Midi, CurrentMidi(b));
        int reviews = 0;
        using var paste = Request(b, dest, 103).Prepare(_slot, confirmTiming: r =>
        {
            reviews++;
            Assert.Equal(30, r.BecameHidden);
            Assert.Equal(1, r.ClippingChanged);
            Assert.Equal(8, r.Examples.Count);
            Assert.True(_slot.Clear(seen));
            return true;
        });
        paste.Commit(b.Doc);
        b.Doc.Undo();
        b.Doc.Redo();
        Assert.Equal(1, reviews);
        var copy = b.Project.PureMidiTracks[0].Segments.Last();
        Assert.Equal(30, copy.ChannelEvents.Count);
        Assert.All(copy.ChannelEvents, e => Assert.Equal(copy.ContentOffsetTick + copy.LengthTicks, e.Tick));
    }

    [Fact]
    public void TimingVisibilityIncludesPreviouslyHiddenEventsAndWholeTrackUsesZero()
    {
        using Song a = new(960), b = new();
        a.Midi.ProjectStartTick = 2;
        a.Midi.ContentOffsetTick = 1;
        a.Event(Direct.ControlChange, 7, 29, 0);
        ImportedEvent(a, 0, OpaqueMidiEventKind.Meta, [0, 255], 66);
        Share(a, Header(true), a.Project.PureMidiTracks[0].Id);
        using var paste = Request(b, Header(true), long.MaxValue).Prepare(_slot, confirmTiming: review =>
        {
            Assert.Equal(0, review.Landing);
            Assert.Equal(2, review.BecameVisible);
            return true;
        });
        paste.Commit(b.Doc);
        var segment = b.Project.PureMidiTracks.Last().Segments.Single();
        Assert.Equal((1L, 0L, 48L), (segment.ProjectStartTick, segment.ContentOffsetTick, segment.LengthTicks));
        Assert.Equal(0, segment.ChannelEvents.Single().Tick);
        Assert.Equal(0, segment.OpaqueEvents.Single().Tick);
    }

    [Fact]
    public async Task TimingSegmentResolvesOnlyNewGroupsAndPreservesImportedOrdersAndMembers()
    {
        using Song a = new(960), b = new();
        a.Note(2, order: 1);
        a.Note(1, order: 23);
        a.Note(1, order: 19);
        a.Note(2, 62, order: 12);
        a.Event(Direct.ControlChange, 0, 127, 41, 100);
        a.Event(Direct.ControlChange, 11, 80, 1, 8);
        a.Event(Direct.ControlChange, 11, 55, 2, 1);
        a.Event(Direct.ControlChange, 11, 22, 2, 2);
        a.Event(Direct.NoteOn, 65, 100, 1, 6);
        a.Event(Direct.NoteOn, 65, 80, 2, 7);
        WrapMidi(a);
        ImportedEvent(a, 1, OpaqueMidiEventKind.Meta, [1], 46);
        ImportedEvent(a, 2, OpaqueMidiEventKind.Meta, [2], 47);
        Share(a, Pieces(a.Midi.Id, Kind.MidiSegments), a.Midi.Id);
        using var paste = Request(b, Pieces(b.Project.PureMidiTracks[0].Id), 100).Prepare(_slot);
        Assert.Equal(1, paste.Timing!.DroppedNotes);
        Assert.Equal(2, paste.Timing.DroppedEvents);
        Assert.False(paste.Timing.NeedsConfirmation);
        paste.Commit(b.Doc);
        void Check(MidoraProject project)
        {
            var segment = project.PureMidiTracks.Single().Segments.Last();
            // ORD09: source time 1 precedes source time 2 even though both
            // now start at 1. Keep both old attacks, then Meta46, CC11 x2,
            // the raw attack and the later note. No release ticks coalesce.
            Assert.Equal([19L, 23L, 50L], segment.Notes.Select(n => n.NoteOnOrder).Order());
            Assert.Equal([46L, 51L], segment.OpaqueEvents.Select(e => e.Order).Order());
            Assert.Equal([6L, 47L, 48L, 49L], segment.ChannelEvents.Where(e => e.Tick == 1).Select(e => e.Order).Order());
            Assert.All(segment.Notes, n =>
            {
                Assert.Equal(1, n.StartTick);
                Assert.Equal(97, n.NoteOffVelocity);
                Assert.Equal(n.Key == 62 ? 512L : n.NoteOnOrder + 500, n.NoteOffOrder);
            });
            Assert.Equal([22, 55], segment.ChannelEvents.Where(e => e.Data1 == 11).Select(e => e.Data2).Order());
            Assert.Equal(2, segment.ChannelEvents.Count(e => e.Kind == Direct.NoteOn));
            Assert.Equal(2, segment.OpaqueEvents.Count);
            Assert.True(InstrumentChangeResolver.TryRead(segment, Assert.Single(segment.InstrumentChanges.Values), out var group));
            Assert.Equal(21, group.Tick);
            Assert.Equal(1, group.BankMsb);
        }
        Check(b.Project);
        b.Doc.Undo();
        b.Doc.Redo();
        Check(b.Project);
        var packages = new Midora.Persistence.MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "timing.midora");
        await new ProjectPersistenceCoordinator(b.Doc, packages).SaveProjectAsync(path);
        await using var opened = await packages.OpenAsync(path);
        Check(opened.Project);
    }

    [Fact]
    public void TimingCrossTypeReviewIncludesAllLossesAndUsesSourceTimeBeforeOrder()
    {
        using Song a = new(960), b = new();
        a.Midi.LengthTicks = 5;
        a.Note(2, velocity: 23, order: 1);
        a.Note(1, velocity: 45, order: 30);
        a.Note(1, velocity: 67, order: 15);
        a.Note(4, velocity: 11);
        WrapMidi(a);
        ImportedEvent(a, 0, OpaqueMidiEventKind.Meta, [1, 2], 76);
        Share(a, Pieces(a.Midi.Id), a.Midi.Id);
        var dest = Pieces(b.Project.Tracks[0].Id);
        int reviews = 0;
        using var paste = Request(b, dest, 100).Prepare(_slot, confirmTiming: r =>
        {
            reviews++;
            Assert.Equal(3, r.Losses.MidiChannelEvents);
            Assert.Equal(1, r.Losses.InstrumentChanges);
            Assert.Equal(1, r.Losses.OpaqueEvents);
            Assert.Equal(4, r.Losses.NonZeroNoteOffVelocities);
            Assert.Equal(2, r.Losses.DuplicateNotes);
            Assert.Contains(r.Examples, e => e.Reason == MusicAdjustment.Conversion && e.SegmentTick == 100);
            return true;
        }, confirmArrangement: _ => throw new Exception("Double review"));
        paste.Commit(b.Doc);
        Assert.Equal(1, reviews);
        var notes = b.Project.Tracks[0].Segments.Last().Notes;
        Assert.Equal(2, notes.Count);
        Assert.Equal(67, notes.Single(n => n.StartTick == 1).Velocity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TimingLogicalSegmentStartsBeatSourceListOrder(bool direct)
    {
        using Song a = new(960), b = new();
        SourceNote(a, 2, 6, velocity: 34);
        SourceNote(a, 1, 6, velocity: 61);
        Share(a, Pieces(a.Segment.Id, Kind.Segments), a.Segment.Id);
        var dest = Pieces(direct ? b.Project.PureMidiTracks[0].Id : b.Project.Tracks[0].Id);
        using var paste = Request(b, dest, 100).Prepare(_slot, confirmTiming: r => direct && r.Losses.DuplicateNotes == 1);
        Assert.Equal(direct, paste.Timing!.NeedsConfirmation);
        paste.Commit(b.Doc);
        if (direct) Assert.Equal(61, Assert.Single(b.Project.PureMidiTracks[0].Segments.Last().Notes).NoteOnVelocity);
        else Assert.Equal(61, Assert.Single(b.Project.Tracks[0].Segments.Last().Notes).Velocity);
    }

    [Fact]
    public void TimingOnlyDissolvesPartialWrappersAfterFinalScalarResolution()
    {
        using Song a = new(960), b = new();
        WrapMidi(a);
        // Tick 41 and 42 round to 21. Move the existing wrapper to 41.
        foreach (var e in a.Midi.ChannelEvents) e.Tick = 41;
        a.Event(Direct.ControlChange, 0, 73, 42);
        Share(a, Header(true), a.Project.PureMidiTracks[0].Id);
        using var paste = Request(b, Header(true)).Prepare(_slot, confirmTiming: r => r.LostWrappers == 1);
        Assert.Equal(1, paste.Timing!.DroppedEvents);
        paste.Commit(b.Doc);
        var segment = b.Project.PureMidiTracks.Last().Segments.Single();
        Assert.Empty(segment.InstrumentChanges.Values);
        Assert.Equal(3, segment.ChannelEvents.Count);
        Assert.Equal(73, segment.ChannelEvents.Single(e => e.Kind == Direct.ControlChange && e.Data1 == 0).Data2);
        Assert.All(segment.ChannelEvents, e => Assert.Equal(21, e.Tick));
    }

    [Fact]
    public void TimingOriginalTickVariantStillRequiresLossReviewAndRejectsCancelledAnswer()
    {
        using Song a = new(960), b = new();
        var seen = Share(a, a.DirectNotes, a.Note());
        var dest = b.LogicalNotes;
        using var stop = new CancellationTokenSource();
        var request = new MusicPasteRequest(b.Doc, dest, seen, 37, mode: MusicTimingMode.KeepTicks);
        var next = b.Project.NextStableId;
        Assert.ThrowsAny<OperationCanceledException>(() => request.Prepare(_slot, stop.Token, confirmTiming: r =>
        {
            Assert.Equal(1, r.Losses.NonZeroNoteOffVelocities);
            Assert.Equal(37, Assert.Single(r.Examples).SegmentTick);
            stop.Cancel();
            return true;
        }));
        Assert.False(b.Doc.CanUndo);
        Assert.Equal(next, b.Project.NextStableId);
        using var paste = new MusicPasteRequest(b.Doc, dest, seen, 37, mode: MusicTimingMode.KeepTicks)
            .Prepare(_slot, confirmTiming: _ => true);
        paste.Commit(b.Doc);
        Assert.Equal(21, Assert.Single(CurrentLogical(b).Notes).LengthTicks);
    }

    private sealed class CancelProjected(CancellationTokenSource cancel) : IProgress<TimelineEditPreparationProgress>
    {
        public void Report(TimelineEditPreparationProgress value)
        {
            if (value.Detail == "Converting clipboard timing" && value.Completed == value.Total) cancel.Cancel();
        }
    }

    [Fact]
    public void TimingCancelAfterReprojectionReleasesAllSpilledPagesAndPreservesSlot()
    {
        using Song a = new(960), b = new();
        for (int i = 0; i < 4097; i++) a.Note(i, order: 2 * i);
        a.Midi.LengthTicks = 5000;
        var seen = Share(a, Header(true), a.Project.PureMidiTracks.Single().Id);
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0, pageRecordCount: 64),
            _paths.CompilerRunsDirectory);
        long next = b.Project.NextStableId;
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, Header(true)).Prepare(_slot, cancel.Token,
            new CancelProjected(cancel)));
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.ResidentBytes);
        Assert.Equal(seen, _slot.Query());
        Assert.Equal(next, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
    }

    [Fact]
    public void TimingLegacySummaryWithoutLaneTagCannotBypassTheDecodedContentGate()
    {
        using Song a = new(), b = new(960);
        var lane = AddLane(a, Define(a));
        var current = Share(a, Pieces(a.Segment.Id), a.Segment.Id);
        using var context = BulkEditPreparationContext.Enter(project: a.Project);
        using var lease = _slot.Acquire(current);
        using var staged = lease.StageStructure(a.Doc, Pieces(a.Project.Tracks[0].Id), 100, default);
        var legacy = staged.Arrangement! with { Type = MusicType.ArrangementSegments };
        Assert.Empty(lane.Points);
        using var frozen = MusicStructureCodec.EncodeArrangement(legacy, a.Doc.MusicSessionId, a.Doc.PublicationRevision,
            480, context);
        lease.Dispose();
        Assert.Equal(MusicOutcome.Copied, _slot.Publish(frozen, a.Doc).Outcome);
        var target = Pieces(b.Project.PureMidiTracks.Single().Id);
        foreach (var mode in Enum.GetValues<MusicTimingMode>())
        {
            var request = new MusicPasteRequest(b.Doc, target, _slot.Query(), 99, mode: mode);
            Assert.ThrowsAny<OperationCanceledException>(() => request.Prepare(_slot, confirmTiming: review =>
            {
                Assert.Equal(1, review.Losses.LogicalParameterLanes);
                return false;
            }));
        }
        Assert.False(b.Doc.CanUndo);
    }
}
