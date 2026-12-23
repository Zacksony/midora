using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Midora.Persistence;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArrangementInvalidSourceValueCannotReplaceTheSlotOrCutTheSource(bool whole)
    {
        using Song a = new();
        var parameter = Define(a, LogicalParameterType.Enum, 8);
        parameter.UsesExplicitEnumValues = true;
        parameter.EnumItems.Add(new(a.Project) { Name = "Off", Value = 0 });
        parameter.EnumItems.Add(new(a.Project) { Name = "On", Value = 8 });
        AddLane(a, parameter, 0, 4, 8); // extrema are legal, the middle value is not
        var previous = Share(a, a.DirectNotes, a.Note());
        var id = whole ? a.Project.Tracks.Single().Id : a.Segment.Id;
        var source = whole ? Header(false) : Pieces(id);
        var request = new MusicCopyRequest(a.Doc, source, new[] { id }.ToFrozenSet(), cut: true, deletionConfirmed: true);
        Assert.Contains("legal values", Assert.Throws<InvalidDataException>(() => request.Publish(_slot)).Message);
        Assert.Equal(previous, _slot.Query());
        Assert.False(a.Doc.CanUndo);
        Assert.Same(a.Segment, CurrentLogical(a));
    }

    [Fact]
    public void ArrangementRepeatedCopiesOfSameNamedDefinitionsUseSourceTrackOrderAndIndependentResources()
    {
        using Song a = new(), b = new();
        a.Other.Name = a.Instrument.Name;
        a.Other.RootNote = 76;
        a.Instrument.RootNote = 49;
        var other = new LogicalTrack(a.Project) { Name = "Second" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(a.Project, other, a.Other.Id);
        a.Project.ArrangementTracks.Reverse(); // opposite of the library order
        var first = a.Project.Tracks[0].Id;
        Share(a, Header(false, first), first, other.Id);
        Insert(b, Header(false), 0);
        Insert(b, Header(false), 0);
        Assert.Equal(6, b.Project.EventInstruments.Count);
        var copies = b.Project.EventInstruments.Skip(2).ToArray();
        Assert.Equal([76, 49, 76, 49], copies.Select(i => (int)i.RootNote));
        Assert.Equal(copies.Select(i => (MidoraId?)i.Id),
            b.Project.Tracks.Skip(1).Select(t => b.Project.ResolveEventInstrumentDefinitionId(t)));
        Assert.Equal(4, copies.Select(i => i.SubVoices.Single().Id).Distinct().Count());
        b.Doc.Undo();
        Assert.Equal(4, b.Project.EventInstruments.Count);
        b.Doc.Redo();
        Assert.Equal(copies.Select(i => i.Id), b.Project.EventInstruments.Skip(2).Select(i => i.Id));
    }

    private static MusicEndpoint Pieces(MidoraId id, Kind kind = Kind.ArrangementSegments) => new(kind, id);
    private static MusicEndpoint Header(bool midi, MidoraId id = default) =>
        new(midi ? Kind.PureMidiTrack : Kind.LogicalTrack, id);

    private static void FillMidi(Song a)
    {
        a.Note(6, 127, order: 20);
        a.Note(6, 127, velocity: 58, order: 10);
        a.Note(7, 127, order: 30);
        AddGroup(a, false);
        a.Event(DirectMidiChannelEventKind.NoteOff, 36, 57, 145, 123);
        ImportedEvent(a, 6, OpaqueMidiEventKind.SystemExclusive, [], 3);
        ImportedEvent(a, 175, OpaqueMidiEventKind.Meta, Enumerable.Range(0, 8193).Select(x => (byte)x).ToArray(), 4, 1);
    }

    private static void CheckMidi(MidiSegment segment)
    {
        var notes = segment.Notes.OrderBy(n => n.NoteOnOrder).ToArray();
        Assert.Equal([10L, 20L, 30L], notes.Select(n => n.NoteOnOrder));
        Assert.Equal([510L, 520L, 530L], notes.Select(n => n.NoteOffOrder));
        Assert.All(notes, n => Assert.Equal(97, n.NoteOffVelocity));
        Assert.Equal(4, segment.ChannelEvents.Count);
        Assert.Equal(123, segment.ChannelEvents.Single(e => e.Kind == DirectMidiChannelEventKind.NoteOff).Order);
        Assert.True(InstrumentChangeResolver.TryRead(segment, Assert.Single(segment.InstrumentChanges.Values), out _));
        Assert.Empty(segment.OpaqueEvents.Single(e => e.Tick == 6).Payload);
        Assert.Equal(Enumerable.Range(0, 8193).Select(x => (byte)x), segment.OpaqueEvents.Single(e => e.Tick == 175).Payload);
    }

    [Fact]
    public async Task ArrangementMixedNegativeTrackOffsetEarliestAnchorAndHiddenContent()
    {
        using Song b = new();
        using (Song a = new())
        {
            a.Segment.ProjectStartTick = 22;
            a.Segment.ContentOffsetTick = 64;
            a.Midi.ProjectStartTick = 52;
            a.Midi.ContentOffsetTick = 32;
            a.Segment.Notes.Add(new LogicalNote(a.Project) { StartTick = 1, LengthTicks = 2, Note = 1, Velocity = 1 });
            FillMidi(a);
            Share(a, Pieces(a.Midi.Id), a.Midi.Id, a.Segment.Id);
        }
        var target = Pieces(b.Project.PureMidiTracks.Single().Id);
        long next = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => Request(b, Pieces(b.Project.Tracks.Single().Id), 456).Prepare(_slot));
        Assert.Throws<InvalidOperationException>(() => Request(b, target, 95).Prepare(_slot));
        Assert.Throws<InvalidOperationException>(() => Request(b, target, long.MaxValue - 125));
        Assert.Equal(next, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
        using var paste = Request(b, target, 96).Prepare(_slot);
        Assert.Equal(MusicPasteEffect.Survivors, paste.Effect);
        var ids = paste.ResultIds.ToArray();
        Assert.Equal(2, ids.Length);
        Assert.True(_slot.Clear(_slot.Query()));
        paste.Commit(b.Doc);
        void Check(MidoraProject project)
        {
            var s = project.Tracks.Single().Segments.Last();
            var m = project.PureMidiTracks.Single().Segments.Last();
            Assert.Equal((96L, 64L, 96L), (s.ProjectStartTick, s.ContentOffsetTick, s.LengthTicks));
            Assert.Equal((126L, 32L, 96L), (m.ProjectStartTick, m.ContentOffsetTick, m.LengthTicks));
            Assert.Equal(ids, new[] { s.Id, m.Id });
            Assert.Equal(1, Assert.Single(s.Notes).StartTick);
            CheckMidi(m);
        }
        Check(b.Project);
        b.Doc.Undo();
        Assert.Same(b.Midi, CurrentMidi(b));
        Assert.Same(b.Segment, CurrentLogical(b));
        b.Doc.Redo();
        Check(b.Project);
        var packages = new MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "arrangement.midora");
        await new ProjectPersistenceCoordinator(b.Doc, packages).SaveProjectAsync(path);
        await using var opened = await packages.OpenAsync(path);
        Check(opened.Project);
    }

    [Fact]
    public void ArrangementConversionReviewsCombinedLossOnceAndRejectsStaleAnswers()
    {
        using Song a = new(), b = new();
        b.Project.ArrangementTracks.Reverse();
        AddLane(a, Define(a), 10, 20);
        AddLane(a, Define(a, name: "Empty"));
        FillMidi(a);
        a.Segment.Notes.Add(new LogicalNote(a.Project) { StartTick = 190, LengthTicks = 1, Note = 10, Velocity = 25 });
        Share(a, Pieces(a.Midi.Id), a.Midi.Id, a.Segment.Id);
        var target = Pieces(b.Project.Tracks.Single().Id);
        long next = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => Request(b, target, 96).Prepare(_slot));
        Assert.Throws<OperationCanceledException>(() => Request(b, target, 96).Prepare(_slot, confirmArrangement: _ => false));
        Assert.False(b.Doc.CanUndo);
        Assert.Equal(next, b.Project.NextStableId);
        Assert.Throws<InvalidOperationException>(() => Request(b, target, 96).Prepare(_slot, confirmArrangement: _ =>
        {
            b.Edit();
            return true;
        }));
        int count = 0;
        using var paste = Request(b, target, 96).Prepare(_slot, confirmArrangement: q =>
        {
            count++;
            Assert.Equal(new SegmentConversionLossSummary(2, 4, 2, 3, 1, 2) { InstrumentChanges = 1 }, q.Losses);
            return true;
        });
        paste.Commit(b.Doc);
        Assert.Equal(1, count);
        var notes = b.Project.Tracks.Single().Segments.Last().Notes;
        Assert.Equal(2, notes.Count);
        Assert.Equal(58, notes.Single(n => n.StartTick == 6).Velocity);
        Assert.Equal(190, Assert.Single(b.Project.PureMidiTracks.Single().Segments.Last().Notes).StartTick);
    }

    [Fact]
    public void ArrangementLegacySegmentPairingAggregatesAcrossEmptyAndHiddenLanes()
    {
        using Song a = new(), b = new();
        var p = Define(a);
        AddLane(a, p);
        var s = new Segment(a.Project) { ProjectStartTick = 288, LengthTicks = 48 };
        var lane = new LogicalParameterLane(a.Project) { ParameterId = p.Id };
        lane.Points.Add(new(a.Project, 987, 75, CurveInterpolation.Step));
        s.ParameterLanes.Add(lane);
        a.Project.Tracks[0].Segments.Add(s);
        Define(b, max: 60);
        var good = Define(b, max: 75, name: "Different");
        Share(a, Pieces(s.Id, Kind.Segments), a.Segment.Id, s.Id);
        var target = Pieces(b.Project.Tracks.Single().Id);
        Assert.Throws<InvalidOperationException>(() => Request(b, target, 96).Prepare(_slot));
        Assert.Throws<OperationCanceledException>(() => Request(b, target, 96).Prepare(_slot, chooseParameter: _ => null));
        int prompts = 0;
        using var paste = Request(b, target, 96).Prepare(_slot, chooseParameter: q =>
        {
            prompts++;
            Assert.Equal(75, q.ActualMaximum);
            return Assert.Single(q.Options).Id;
        });
        paste.Commit(b.Doc);
        Assert.Equal(1, prompts);
        var lanes = b.Project.Tracks.Single().Segments.SelectMany(s => s.ParameterLanes).ToArray();
        Assert.Equal(2, lanes.Length);
        Assert.All(lanes, l => Assert.Equal(good.Id, l.ParameterId));
        Assert.Empty(lanes[0].Points);
        Assert.Equal(987, Assert.Single(lanes[1].Points).Tick);
    }
    private static PureMidiTrack AddMidiTrack(Song song, MidiChannelRoot root, string name)
    {
        var track = new PureMidiTrack(song.Project) { Name = name, MidiChannelRootId = root.Id };
        song.Project.PureMidiTracks.Add(track);
        song.Project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        return track;
    }

    private static LogicalTrack AddShared(Song song, string name, int index)
    {
        var track = new LogicalTrack(song.Project)
            { Name = name, EventInstrumentUsageId = song.Project.Tracks[0].EventInstrumentUsageId };
        song.Project.Tracks.Add(track);
        song.Project.ArrangementTracks.Insert(index, new(ArrangementTrackKind.LogicalTrack, track.Id));
        return track;
    }

    [Theory]
    [InlineData(480)]
    [InlineData(960)]
    public async Task ArrangementLogicalSubsetSharesOnlyTheOriginalUsageAndDefinition(int tpqn)
    {
        using Song b = new(tpqn);
        var after = AddShared(b, "Target group", 1);
        using (Song a = new())
        {
            var p = Populate(a).Parameter;
            AddLane(a, p, 20, 2);
            a.Segment.ProjectStartTick = 760;
            a.Project.Tracks[0].ColorOverride = new(4, 56, 78);
            AddShared(a, "Excluded", 1);
            var sibling = AddShared(a, "B", 2);
            var other = new LogicalTrack(a.Project) { Name = "C" };
            ProjectGraphConstruction.AddIndependentLogicalTrack(a.Project, other, a.Instrument.Id);
            Share(a, Header(false), sibling.Id);
            Insert(b, Header(false, b.Project.Tracks[0].Id), 9);
            Assert.Equal(3, b.Project.Tracks.Count);
            b.Doc.Undo();
            Share(a, Header(false, sibling.Id), sibling.Id, other.Id, a.Project.Tracks[0].Id);
        }
        var result = Insert(b, Header(false, b.Project.Tracks[0].Id), 1234);
        Assert.Equal(3, result.Length);
        void Check(MidoraProject project)
        {
            Assert.Equal(after.Id, project.ArrangementTracks[1].TrackId);
            Assert.Equal(result, project.ArrangementTracks.Skip(2).Take(3).Select(r => r.TrackId));
            var created = project.Tracks.Skip(2).ToArray();
            Assert.Equal(["Track", "B", "C"], created.Select(t => t.Name));
            Assert.Equal(new MidoraColor(4, 56, 78), created[0].ColorOverride);
            Assert.Equal(created[0].EventInstrumentUsageId, created[1].EventInstrumentUsageId);
            Assert.NotEqual(created[0].EventInstrumentUsageId, created[2].EventInstrumentUsageId);
            Assert.Equal(3, project.EventInstrumentUsages.Count);
            var host = project.EventInstruments[2];
            Assert.NotEqual(project.EventInstruments[0].Id, host.Id);
            Assert.All(created, t => Assert.Equal(host.Id, project.ResolveEventInstrumentDefinitionId(t)));
            var segment = Assert.Single(created[0].Segments);
            int factor = tpqn / 480;
            Assert.Equal(760 * factor, segment.ProjectStartTick);
            Assert.Equal(192 * factor, host.LoopEndTick);
            Assert.Equal(8 * factor, host.PreRollTicks);
            Assert.Equal(5 * factor, host.Envelopes.Single().ReleaseTicks);
            Assert.Equal(10 * factor, host.SubVoices.Single().Events.Single().LengthTicks);
            Assert.Equal([17L * factor, 24L * factor], segment.ParameterLanes.Single().Points.Select(p => p.Tick));
            var parameterId = Assert.Single(host.LogicalParameters).Id;
            Assert.Equal(parameterId, Assert.Single(segment.ParameterLanes).ParameterId);
            Assert.Equal(parameterId, Assert.Single(host.ParameterMappings).ParameterId);
            Assert.Equal(host.MappingFunctions[0].Id, host.ParameterMappings[0].Steps[0].MappingFunctionId);
        }
        Check(b.Project);
        b.Doc.Undo();
        Assert.Equal(2, b.Project.Tracks.Count);
        Assert.Single(b.Project.EventInstrumentUsages);
        Assert.Equal(2, b.Project.EventInstruments.Count);
        b.Doc.Redo();
        Check(b.Project);
        var packages = new MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "logical.midora");
        await new ProjectPersistenceCoordinator(b.Doc, packages).SaveProjectAsync(path);
        await using var reopened = await packages.OpenAsync(path);
        Check(reopened.Project);
    }

    [Fact]
    public void ArrangementFixedSubsetConvertsOnceAndNeverMergesByPortOrName()
    {
        using Song a = new(), b = new();
        var fixedRoot = a.Project.MidiChannelRoots[0];
        fixedRoot.RoutingMode = b.Project.MidiChannelRoots[0].RoutingMode = MidiChannelRootRoutingMode.Fixed;
        fixedRoot.ChannelMode = MidiChannelMode.Percussion;
        var track = a.Project.PureMidiTracks[0];
        track.Color = new(10, 20, 30);
        a.Midi.ProjectStartTick = 600;
        FillMidi(a);
        AddMidiTrack(a, fixedRoot, "Excluded");
        var second = new MidiChannelRoot(a.Project) { Name = fixedRoot.Name };
        a.Project.MidiChannelRoots.Add(second);
        var separate = AddMidiTrack(a, second, "Other");
        var selected = AddMidiTrack(a, fixedRoot, "In");
        Share(a, Header(true, selected.Id), selected.Id, track.Id, separate.Id);
        Assert.Throws<InvalidOperationException>(() => Request(b, Header(true)).Prepare(_slot));
        Assert.Single(b.Project.MidiChannelRoots);
        Assert.False(b.Doc.CanUndo);
        Assert.Throws<OperationCanceledException>(() => Request(b, Header(true)).Prepare(_slot,
            confirmArrangement: q => q.Regrouping == null));
        using (var approved = Request(b, Header(true)).Prepare(_slot,
            confirmArrangement: q => q.Regrouping!.Contains("#3 In → #2 Other", StringComparison.Ordinal)))
        {
            approved.Commit(b.Doc);
            Assert.Equal(["In", "Other"], b.Project.PureMidiTracks.Skip(2).Select(t => t.Name));
            Assert.Equal(b.Project.PureMidiTracks[1].MidiChannelRootId, b.Project.PureMidiTracks[2].MidiChannelRootId);
            b.Doc.Undo();
        }
        Share(a, Header(true, selected.Id), selected.Id, track.Id);
        var endpoint = Header(false, b.Project.Tracks[0].Id);
        var first = Insert(b, endpoint, long.MaxValue);
        var firstCopy = b.Project.PureMidiTracks[1];
        Assert.Equal(first, b.Project.ArrangementTracks.Skip(1).Take(2).Select(r => r.TrackId));
        Assert.Equal(2, b.Project.MidiChannelRoots.Count);
        Assert.Equal(MidiChannelRootRoutingMode.Auto, b.Project.MidiChannelRoots.Last().RoutingMode);
        Assert.Equal(MidiChannelMode.Percussion, b.Project.MidiChannelRoots.Last().ChannelMode);
        Assert.Equal(track.Color, firstCopy.Color);
        Assert.Equal("In", b.Project.PureMidiTracks[2].Name);
        Assert.Equal(firstCopy.MidiChannelRootId, b.Project.PureMidiTracks[2].MidiChannelRootId);
        Assert.Equal(600, Assert.Single(firstCopy.Segments).ProjectStartTick);
        CheckMidi(firstCopy.Segments[0]);
        Insert(b, Header(true, firstCopy.Id), 0);
        Assert.Equal(3, b.Project.MidiChannelRoots.Count);
        Assert.NotEqual(firstCopy.MidiChannelRootId, b.Project.PureMidiTracks.Last().MidiChannelRootId);
        Assert.Equal(first, b.Project.ArrangementTracks.Skip(1).Take(2).Select(r => r.TrackId));
        b.Doc.Undo();
        b.Doc.Undo();
        Assert.Single(b.Project.MidiChannelRoots);
        b.Doc.Redo();
        CheckMidi(b.Project.PureMidiTracks[1].Segments[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArrangementDanglingLanesStayMissingWithOneIdentityAndNoAutomaticMatch(bool whole)
    {
        using Song a = new(), b = new();
        var missing = Define(a);
        AddLane(a, missing, 21, 18);
        a.Instrument.LogicalParameters.Clear();
        var s = new Segment(a.Project) { ProjectStartTick = 500, LengthTicks = 1 };
        s.ParameterLanes.Add(new(a.Project) { ParameterId = missing.Id });
        a.Project.Tracks[0].Segments.Add(s);
        var collision = Define(b);
        Assert.Equal(missing.Id, collision.Id);
        if (whole) Share(a, Header(false), a.Project.Tracks[0].Id);
        else Share(a, Pieces(a.Segment.Id), a.Segment.Id, s.Id);
        var target = whole ? Header(false) : Pieces(b.Project.Tracks[0].Id);
        Assert.Throws<OperationCanceledException>(() => Request(b, target, 96).Prepare(_slot, confirmArrangement: _ => false));
        using var paste = Request(b, target, 96).Prepare(_slot, confirmArrangement: q => q.MissingReferences == 1);
        paste.Commit(b.Doc);
        var lanes = b.Project.Tracks.Last().Segments.SelectMany(t => t.ParameterLanes).ToArray();
        Assert.Equal(2, lanes.Length);
        Assert.Equal(lanes[0].ParameterId, lanes[1].ParameterId);
        Assert.NotEqual(collision.Id, lanes[0].ParameterId);
        Assert.True(lanes[0].ParameterId.Value < b.Project.NextStableId);
        Assert.Equal([21d, 18d], lanes[0].Points.Select(v => v.Value));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArrangementSameSessionExplicitVsBlankTrackPaste(bool midi)
    {
        using Song a = new();
        var track = midi ? a.Project.PureMidiTracks.Single().Id : a.Project.Tracks.Single().Id;
        MidoraId Binding(int index) => midi ? a.Project.PureMidiTracks[index].MidiChannelRootId
            : a.Project.Tracks[index].EventInstrumentUsageId!.Value;
        var first = Binding(0);
        Share(a, Header(midi), track);
        Insert(a, Header(midi, track), 1);
        Assert.Equal(first, Binding(1));
        Insert(a, Header(midi), 1);
        Assert.NotEqual(first, Binding(2));
        if (!midi) Assert.Equal(a.Instrument.Id, a.Project.ResolveEventInstrumentDefinitionId(a.Project.Tracks[2]));
        a.Doc.Undo();
        a.Doc.Undo();
        Assert.Equal(2, a.Project.ArrangementTracks.Count);
    }

    [Fact]
    public void ArrangementLocalFixedMatchingAndConflictNeverCreateDuplicateRoutes()
    {
        using Song a = new();
        var route = a.Project.MidiChannelRoots.Single();
        route.RoutingMode = MidiChannelRootRoutingMode.Fixed;
        Share(a, Header(true), a.Project.PureMidiTracks[0].Id);
        Insert(a, Header(true), 0);
        Assert.Single(a.Project.MidiChannelRoots);
        Assert.All(a.Project.PureMidiTracks, t => Assert.Equal(route.Id, t.MidiChannelRootId));
        a.Doc.Undo();
        route.ChannelMode = MidiChannelMode.Percussion;
        Assert.Throws<InvalidOperationException>(() => Request(a, Header(true)).Prepare(_slot));
        Assert.Single(a.Project.PureMidiTracks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArrangementCutOnlyOwnerRequiresConfirmationAndRestoresOriginalGraph(bool midi)
    {
        using Song a = new(), b = new();
        var track = midi ? a.Project.PureMidiTracks.Single().Id : a.Project.Tracks.Single().Id;
        var endpoint = Header(midi);
        var before = Share(b, b.DirectNotes, b.Note());
        Assert.Throws<InvalidOperationException>(() => CutRequest(a, endpoint, track).Publish(_slot));
        Assert.Equal(before, _slot.Query());
        using var cut = new MusicCopyRequest(a.Doc, endpoint, new[] { track }.ToFrozenSet(), cut: true,
            deletionConfirmed: true).Publish(_slot);
        Assert.Equal(2, a.Project.ArrangementTracks.Count);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Single(a.Project.ArrangementTracks);
        Assert.Equal(2, a.Project.EventInstruments.Count);
        Assert.Equal(0, midi ? a.Project.MidiChannelRoots.Count : a.Project.EventInstrumentUsages.Count);
        Insert(b, endpoint, 200);
        a.Doc.Undo();
        Assert.Contains(a.Project.ArrangementTracks, t => t.TrackId == track);
        Assert.Single(a.Project.MidiChannelRoots);
        Assert.Single(a.Project.EventInstrumentUsages);
        a.Doc.Redo();
        Assert.Single(a.Project.ArrangementTracks);
    }

    [Fact]
    public void ArrangementUnboundShellPastesIntoEmptyProjectAndRejectsContent()
    {
        using Song a = new(), b = new();
        var shell = new LogicalTrack(a.Project) { Name = "", LastBoundEventInstrumentName = "Previous" };
        a.Project.Tracks.Add(shell);
        a.Project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, shell.Id));
        Share(a, Header(false), shell.Id);
        using MidoraProject empty = new(480);
        using ProjectCompilationSession compilation = new(empty);
        using ProjectDocumentSession doc = new(compilation);
        using var paste = new MusicPasteRequest(doc, Header(false), _slot.Query(), 0).Prepare(_slot);
        var id = Assert.Single(paste.ResultIds);
        paste.Commit(doc);
        Assert.Equal(id, Assert.Single(empty.ArrangementTracks).TrackId);
        Assert.Empty(empty.EventInstruments);
        Assert.Empty(empty.EventInstrumentUsages);
        Assert.Null(Assert.Single(empty.Tracks).EventInstrumentUsageId);
        Assert.Equal("Previous", empty.Tracks[0].LastBoundEventInstrumentName);
        Share(b, Pieces(b.Midi.Id, Kind.MidiSegments), b.Midi.Id);
        Assert.Throws<InvalidOperationException>(() =>
            new MusicPasteRequest(doc, Pieces(id), _slot.Query(), 0).Prepare(_slot));
        doc.Undo();
        Assert.Empty(empty.ArrangementTracks);
        doc.Redo();
        Assert.Equal(id, Assert.Single(empty.Tracks).Id);
    }

    [Theory]
    [InlineData(true, 480)]
    [InlineData(false, 480)]
    [InlineData(false, 960)]
    [InlineData(false, 240)]
    public void ArrangementPasteMatchesFullCompileBeforeAndAfterHistory(bool midi, int tpqn)
    {
        using Song a = new(), b = new(tpqn);
        a.Voice.Events.Add(TemplateEvent.Note(a.Project, 0, 15, 60, 100));
        a.Segment.Notes.Add(new LogicalNote(a.Project) { Note = 60, LengthTicks = 64, Velocity = 90 });
        a.Note();
        var id = midi ? a.Project.PureMidiTracks[0].Id : a.Project.Tracks[0].Id;
        Share(a, Header(midi), id);
        using var compiler = new Midora.Compiler.MidoraCompiler();
        void Check(int notes)
        {
            var actual = b.Doc.Compilation.LastAttempt;
            var full = compiler.CompileFull(b.Project);
            Assert.True(actual.IsConsumable);
            Assert.True(full.IsConsumable);
            Assert.Equal(notes, actual.TotalNoteOnEventCount);
            Assert.Equal(full.Fingerprint, actual.Fingerprint);
            Assert.Equal(full.Events.ToArray(), actual.Events.ToArray());
        }
        Check(0);
        Insert(b, Header(midi), 0);
        Check(1);
        b.Doc.Undo();
        Check(0);
        b.Doc.Redo();
        Check(1);
    }

    [Fact]
    public void ArrangementLargeTrackRollsBackPagesOnCancellationStorageAndIdExhaustion()
    {
        using Song a = new(), b = new();
        a.Midi.LengthTicks = 6000;
        for (int i = 0; i < 4097; i++)
            a.Note(i, i % 128, order: i);
        var current = Share(a, Header(true), a.Project.PureMidiTracks[0].Id);
        var target = Header(true);
        b.Project.AdvanceNextStableId(long.MaxValue - 3000);
        long first = b.Project.NextStableId;
        var original = b.Project.PureMidiTracks.ToArray();

        void Verify(BoundedEditResources resources)
        {
            Assert.Equal(0, resources.SpillBytes);
            Assert.Equal(0, resources.WorkingBytes);
            Assert.Equal(0, resources.ResidentBytes);
            Assert.Equal(first, b.Project.NextStableId);
            Assert.Equal(original, b.Project.PureMidiTracks);
            Assert.Same(b.Midi, CurrentMidi(b));
            Assert.Single(b.Project.MidiChannelRoots);
            Assert.False(b.Doc.CanUndo);
            Assert.Equal(current, _slot.Query());
        }

        var tiny = new BoundedEditResources(new(maximumResidentBytes: 0, maximumSpillBytes: 1),
            _paths.CompilerRunsDirectory);
        using (BulkEditPreparationContext.Enter(resources: tiny))
        {
            Assert.Contains("budget", Assert.Throws<InvalidOperationException>(() =>
                Request(b, target).Prepare(_slot)).Message);
            Verify(tiny);
        }

        var normal = new BoundedEditResources(new(maximumResidentBytes: 0, pageRecordCount: 64), _paths.CompilerRunsDirectory);
        using var context = BulkEditPreparationContext.Enter(resources: normal);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, target).Prepare(_slot,
            stop.Token, new CancelOnLastPage(stop)));
        Assert.True(normal.PeakSpillBytes > 0);
        Verify(normal);
        Assert.Contains("exhausted", Assert.Throws<InvalidOperationException>(() =>
            Request(b, target).Prepare(_slot)).Message);
        Verify(normal);
    }
    [Fact]
    public void ArrangementRehashedBadCountsRangeWrapperOwnershipAndPayloadAreRejected()
    {
        using Song a = new();
        AddGroup(a, false);
        ImportedEvent(a, 42, OpaqueMidiEventKind.Meta, [1, 9, 4], 9, 1);
        using var context = BulkEditPreparationContext.Enter(project: a.Project);
        using var frozen = ProjectObjectClipboard.FreezeArrangement(a.Doc, a.Doc.PublicationRevision,
            Pieces(a.Midi.Id, Kind.MidiSegments), new[] { a.Midi.Id }.ToFrozenSet(), context);
        using MemoryStream stream = new();
        var version = MusicCodec.Write(stream, Scope, Generation, frozen, default);
        var good = stream.ToArray();
        const int body = 1216;
        Assert.Equal(body + 224, good.Length);
        // v1: header + three empty directories + track + segment + three raw messages + wrapper + Meta.
        foreach (var (index, replacement) in new[] { (4, (int)MusicType.Segments), (8, 0), (36, int.MaxValue),
            (48, 5), (57, 0), (73, 0), (89, int.MaxValue), (97, 10), (158, 2), (162, 0), (166, 4),
            (192, 0x0FFF_FFFF), (220, 1) })
        {
            var bytes = (byte[])good.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(body + index), replacement);
            SHA256.HashData(bytes.AsSpan(body), bytes.AsSpan(1184, 32));
            SHA256.HashData([.. bytes.AsSpan(1024, 80), .. bytes.AsSpan(1136, 80)], bytes.AsSpan(272, 32));
            using var file = new MemoryStream(bytes);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(file, Scope, Resign(bytes, version), null, default));
        }
    }

    [Fact]
    public void ArrangementRejectsWrongFamilyAndInvalidPrimaryButAllowsEligibleCrossResolution()
    {
        using Song a = new(), b = new(240);
        var previous = Share(a, a.DirectNotes, a.Note());
        Assert.Throws<InvalidOperationException>(() => CutRequest(a, Pieces(a.Midi.Id), a.Segment.Id).Publish(_slot));
        Assert.Throws<InvalidDataException>(() => CutRequest(a, Pieces(a.Midi.Id, Kind.Segments), a.Midi.Id).Publish(_slot));
        Assert.Equal(previous, _slot.Query());
        Assert.Same(a.Midi, CurrentMidi(a));
        Share(a, Pieces(a.Midi.Id), a.Midi.Id);
        var dest = Pieces(b.Project.PureMidiTracks[0].Id);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, dest, _slot.Query(), 96, mode: null));
        using var prepared = Request(b, dest, 96).Prepare(_slot);
        Assert.Equal(MusicTimingMode.PreserveBeats, prepared.Timing!.Scale.Mode);
        Assert.False(b.Doc.CanUndo);
    }
    [Fact]
    public void ArrangementLocalMultiTrackPasteDoesNotPutAnUnboundShellInsideAnExistingBlock()
    {
        using Song a = new();
        var shell = new LogicalTrack(a.Project) { Name = "Empty" };
        a.Project.Tracks.Add(shell);
        a.Project.ArrangementTracks.Insert(0, new(ArrangementTrackKind.LogicalTrack, shell.Id));
        var owner = a.Project.Tracks[0];
        Share(a, Header(false, owner.Id), shell.Id, owner.Id);
        Insert(a, Header(false, owner.Id), 0);
        Assert.Null(a.Project.Tracks[^2].EventInstrumentUsageId);
        Assert.NotEqual(owner.EventInstrumentUsageId, a.Project.Tracks[^1].EventInstrumentUsageId);
        Assert.Equal(owner.Id, a.Project.ArrangementTracks[1].TrackId);
        Assert.Equal(a.Project.Tracks[^2].Id, a.Project.ArrangementTracks[2].TrackId);
        a.Doc.Undo();
        Share(a, Header(false), shell.Id);
        Insert(a, Header(false, owner.Id), 0);
        Assert.Null(a.Project.Tracks.Last().EventInstrumentUsageId);
        Assert.Single(a.Project.EventInstrumentUsages);
    }

    [Fact]
    public void ArrangementSameSessionProofDoesNotSurviveReopeningTheSource()
    {
        using Song b = new();
        using (Song a = new()) Share(a, Header(false), a.Project.Tracks[0].Id);
        var forged = _slot.Query() with { Objects = _slot.Query().Objects!.Value with { Session = b.Doc.MusicSessionId } };
        Assert.False(forged.IsLocal(b.Doc));
        Assert.Throws<InvalidOperationException>(() =>
            new MusicPasteRequest(b.Doc, Header(false), forged, 0).Prepare(_slot));
        Assert.False(b.Doc.CanUndo);
    }
}
