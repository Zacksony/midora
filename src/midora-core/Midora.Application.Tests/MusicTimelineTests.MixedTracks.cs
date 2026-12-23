using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Compiler;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(240)]
    [InlineData(960)]
    public async Task MixedForeignFixedRegroupIsReviewedAtomicallyAndMatchesFull(int tpqn)
    {
        using Song b = new(tpqn);
        var before = TrackRow.Read(b.Project);
        var firstId = b.Project.NextStableId;
        var target = Header(false, b.Project.Tracks[0].Id);
        using (Song a = new())
        {
            var p = a.Project;
            a.Voice.Events.Add(TemplateEvent.Note(p, 0, 16, 60, 100));
            a.Segment.Notes.Add(new LogicalNote(p) { Note = 60, LengthTicks = 64, Velocity = 90 });
            a.Note(32);
            var root = p.MidiChannelRoots[0];
            root.RoutingMode = MidiChannelRootRoutingMode.Fixed;
            var shell = new LogicalTrack(p) { Name = "Shell" };
            p.Tracks.Add(shell);
            p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, shell.Id));
            AddMidiTrack(a, root, "Second");
            (p.ArrangementTracks[0], p.ArrangementTracks[1]) = (p.ArrangementTracks[1], p.ArrangementTracks[0]);
            Share(a, new(Kind.MixedTracks, shell.Id), p.ArrangementTracks.Select(t => t.TrackId).Reverse().ToArray());
        }

        using var compiler = new Midora.Compiler.MidoraCompiler();
        static CanonicalMidiEvent[] All(CanonicalCompiledResult result) =>
            result.QueryEventPages(result.StartTick, result.EndTick, includeStateAtStart: true)
                .SelectMany(page => page.Items).ToArray();

        void Check(int notes)
        {
            var actual = b.Doc.Compilation.LastAttempt;
            var full = compiler.CompileFull(b.Project);
            Assert.True(full.IsConsumable && actual.IsConsumable);
            Assert.Equal(notes, actual.TotalNoteOnEventCount);
            Assert.Equal(full.Fingerprint, actual.Fingerprint);
            Assert.Equal(full.Events.ToArray(), actual.Events.ToArray());
            Assert.Equal(All(full), All(actual));
        }
        int prompts = 0;
        Assert.Throws<OperationCanceledException>(() => Request(b, target).Prepare(_slot,
            confirmTiming: _ => true, confirmArrangement: q =>
            {
                Assert.Contains("#1 MIDI → #4 Second → #2 Track → #3 Shell", q.Regrouping);
                prompts++;
                return false;
            }));
        Assert.Equal(1, prompts);
        Assert.Equal(firstId, b.Project.NextStableId);
        Assert.Equal(before, TrackRow.Read(b.Project));
        Assert.False(b.Doc.CanUndo);
        Check(0);
        using var paste = Request(b, target).Prepare(_slot,
            confirmTiming: _ => true, confirmArrangement: q => q.Regrouping != null);
        var result = paste.ResultIds.ToArray();
        paste.Commit(b.Doc);
        var after = TrackRow.Read(b.Project);
        Assert.Equal(before[0], after[0]);
        Assert.Equal(before[1], after[^1]);
        Assert.Equal(result, after[1..5].Select(t => t.Id));
        Assert.Equal(["MIDI", "Second", "Track", "Shell"], after[1..5].Select(t => t.Name));
        Assert.Equal(after[1].Group, after[2].Group);
        Assert.NotEqual(before[1].Group, after[1].Group);
        Assert.False(after[1].Route!.Value.Fixed);
        Assert.Null(after[4].Group);
        Check(2);
        b.Doc.Undo();
        Assert.Equal(before, TrackRow.Read(b.Project));
        Check(0);
        b.Doc.Redo();
        Assert.Equal(after, TrackRow.Read(b.Project));
        Check(2);

        var packages = new Midora.Persistence.MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "mixed.midora");
        await new ProjectPersistenceCoordinator(b.Doc, packages).SaveProjectAsync(path);
        await using var reopened = await packages.OpenAsync(path);
        Assert.Equal(after, TrackRow.Read(reopened.Project));
        var compiled = compiler.CompileFull(reopened.Project);
        Assert.True(compiled.IsConsumable);
        var previous = b.Doc.Compilation.LastAttempt;
        Assert.Equal(previous.StartTick, compiled.StartTick);
        Assert.Equal(previous.EndTick, compiled.EndTick);
        Assert.Equal(previous.TotalNoteOnEventCount, compiled.TotalNoteOnEventCount);
        Assert.Equal(previous.SmfTracks.ToArray(), compiled.SmfTracks.ToArray());
        Assert.Equal(previous.Allocations.ToArray(), compiled.Allocations.ToArray());
        Assert.Equal(All(previous), All(compiled));
        Assert.Equal(previous.HasPagedPureMidiEvents, compiled.HasPagedPureMidiEvents);
        // A live paste has independent COW roots for notes/events. A reopened
        // package instead identifies the full pack, including untouched tracks.
        // Compare musical records across the repack, and require identical
        // fingerprints on every compilation of the same source representation.
        using var session = new ProjectCompilationSession(reopened.Project);
        Assert.True(session.LastAttempt.IsConsumable);
        Assert.Equal(compiled.Fingerprint, session.LastAttempt.Fingerprint);
        Assert.Equal(All(compiled), All(session.LastAttempt));
        var pasted = Assert.Single(reopened.Project.PureMidiTracks, t => t.Id == result[0]);
        var note = Assert.Single(Assert.Single(pasted.Segments).Notes);
        Assert.Equal((32L * tpqn / 480, 60, 89, 97, 10L, 510L),
            (note.StartTick, note.Key, note.NoteOnVelocity, note.NoteOffVelocity,
                note.NoteOnOrder, note.NoteOffOrder));
    }

    [Theory]
    [InlineData(240)]
    [InlineData(480)]
    [InlineData(960)]
    public void MixedTracksKeepTypedDirectorySelectionAndSharedDependencies(int tpqn)
    {
        using var a = new Song();
        using var b = new Song(tpqn);
        var l = a.Project.Tracks[0];
        var m = a.Project.PureMidiTracks[0];
        var sibling = AddShared(a, "Shared", 1);
        AddShared(a, "Excluded", 2);
        var siblingMidi = AddMidiTrack(a, a.Project.MidiChannelRoots[0], "Other MIDI");
        var parameter = Define(a);
        AddLane(a, parameter, 21, 18);
        a.Note(288);
        var selection = new[] { sibling.Id, siblingMidi.Id, l.Id, m.Id };
        var current = Share(a, new(Kind.MixedTracks, m.Id), selection);
        Assert.Equal(MusicType.MixedTracks, current.Objects!.Value.Type);
        Assert.Equal(0x3308, (int)current.Objects.Value.Type);
        using var edit = Request(b, Header(true, b.Project.PureMidiTracks[0].Id)).Prepare(_slot,
            confirmTiming: _ => true);
        var ids = edit.ResultIds.ToArray();
        edit.Commit(b.Doc);
        Assert.Equal(ids, b.Project.ArrangementTracks.Skip(2).Select(t => t.TrackId));
        var rows = TrackRow.Read(b.Project);
        Assert.Equal(["Track", "Shared", "MIDI", "Other MIDI"], rows.Skip(2).Select(t => t.Name));
        Assert.Equal(rows[2].Group, rows[3].Group);
        Assert.Equal(rows[4].Group, rows[5].Group);
        Assert.NotEqual(rows[0].Group, rows[2].Group);
        Assert.NotEqual(rows[1].Group, rows[4].Group);
        Assert.Equal(288L * tpqn / 480, b.Project.PureMidiTracks[1].Segments[0].Notes.Single().StartTick);
        Assert.Equal(b.Project.EventInstruments.Last().LogicalParameters.Single().Id,
            b.Project.Tracks[1].Segments[0].ParameterLanes.Single().ParameterId);
        _slot.Clear(current);
        b.Doc.Undo();
        Assert.Equal(2, b.Project.ArrangementTracks.Count);
        b.Doc.Redo();
        Assert.Equal(rows, TrackRow.Read(b.Project));
    }

    [Fact]
    public void MixedTracksRejectInvalidTypeAndSelectPositionWithoutBorrowing()
    {
        using var a = new Song();
        var l = a.Project.Tracks[0];
        var m = a.Project.PureMidiTracks[0];
        var sibling = AddShared(a, "Shared", 1);
        var prior = Share(a, a.DirectNotes, a.Note());
        Assert.Throws<InvalidDataException>(() => Share(a, new(Kind.MixedTracks, l.Id), l.Id, sibling.Id));
        Assert.Throws<InvalidDataException>(() => Share(a, Header(true, m.Id), l.Id, m.Id));
        Assert.Equal(prior, _slot.Query());
        Share(a, new(Kind.MixedTracks, m.Id), l.Id, m.Id);
        var first = Insert(a, Header(false, l.Id), 99999);
        Assert.Equal(first, a.Project.ArrangementTracks.Skip(2).Take(2).Select(t => t.TrackId));
        Assert.Equal(2, a.Project.EventInstruments.Count);
        Assert.NotEqual(l.EventInstrumentUsageId, a.Project.Tracks.Last().EventInstrumentUsageId);
        Assert.NotEqual(m.MidiChannelRootId, a.Project.PureMidiTracks.Last().MidiChannelRootId);
        a.Doc.Undo();
        using var cut = new MusicCopyRequest(a.Doc, new(Kind.MixedTracks, l.Id),
            new[] { l.Id, m.Id }.ToFrozenSet(), cut: true, deletionConfirmed: true).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Single(a.Project.EventInstrumentUsages);
        Assert.Empty(a.Project.MidiChannelRoots);
        Assert.Equal(sibling.Id, Assert.Single(a.Project.ArrangementTracks).TrackId);
        a.Doc.Undo();
        Assert.Single(a.Project.MidiChannelRoots);
        Assert.Equal(3, a.Project.ArrangementTracks.Count);
    }
}
