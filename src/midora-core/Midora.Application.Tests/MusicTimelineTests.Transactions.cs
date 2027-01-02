using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Direct = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    private static MusicCopyRequest CopyRequest(Song song, MusicEndpoint endpoint, params MidoraId[] ids) =>
        new(song.Doc, endpoint, ids.ToFrozenSet());

    private static MusicCopyRequest CutRequest(Song song, MusicEndpoint endpoint, params MidoraId[] ids) =>
        new(song.Doc, endpoint, ids.ToFrozenSet(), cut: true);

    private static MidiSegment CurrentMidi(Song song) => song.Project.PureMidiTracks.Single().Segments.Single();
    private static Segment CurrentLogical(Song song) => song.Project.Tracks.Single().Segments.Single();

    private MidoraId[] Insert(Song song, MusicEndpoint endpoint, long tick, bool changed = true)
    {
        using var staged = new MusicPasteRequest(song.Doc, endpoint, _slot.Query(), tick).Prepare(_slot);
        var ids = staged.ResultIds.ToArray();
        Assert.Equal(changed, staged.Commit(song.Doc).Changed);
        Assert.Throws<ObjectDisposedException>(() => staged.Commit(song.Doc));
        return ids;
    }

    [Theory]
    [InlineData("Reserved")]
    [InlineData("FirstPage")]
    [InlineData("Flushed")]
    [InlineData("Verified")]
    [InlineData("Placed")]
    [InlineData("BeforeSwitch")]
    public void CutIsAtomicBeforeSwitch(string point)
    {
        using Song source = new(), prior = new();
        var original = Send(prior, prior.DirectNotes, prior.Note());
        var id = source.Note();
        var request = CutRequest(source, source.DirectNotes, id);
        using var cancel = new CancellationTokenSource();
        MusicSlot writer = new(_paths) { Checkpoint = s => { if (s.ToString() == point) cancel.Cancel(); } };
        Assert.ThrowsAny<OperationCanceledException>(() => request.Publish(writer, cancel.Token));
        Assert.Equal(original, _slot.Query());
        Assert.Equal(id, Assert.Single(CurrentMidi(source).Notes).Id);
        Assert.False(source.Doc.CanUndo);
        Assert.Equal(0, _slot.Collect());
    }

    [Theory]
    [InlineData("before")]
    [InlineData("verified")]
    [InlineData("seal")]
    [InlineData("dispose")]
    public void StaleCutNeverSwitchesEvenAfterUndoToSameHistoryState(string at)
    {
        using Song source = new(), prior = new();
        var original = Send(prior, prior.DirectNotes, prior.Note());
        var id = source.Note();
        var request = CutRequest(source, source.DirectNotes, id);
        void Race()
        {
            source.Edit();
            source.Doc.Undo();
        }
        if (at == "before") Race();
        MusicSlot writer = new(_paths) { Checkpoint = s =>
        {
            if (s == MusicStage.Verified && at == "verified") Race();
            if (s == MusicStage.BeforeSwitch && at == "dispose") source.Doc.Dispose();
        } };
        Assert.Throws<InvalidOperationException>(() => request.Publish(writer, sealCancellation: () =>
        {
            Assert.Equal(original, _slot.Query());
            if (at == "seal") Race();
        }));
        Assert.Equal(original, _slot.Query());
        Assert.Equal(id, Assert.Single(CurrentMidi(source).Notes).Id);
        Assert.False(source.Doc.CanUndo);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("cancel")]
    [InlineData("close")]
    [InlineData("switch")]
    [InlineData("edit")]
    [InlineData("refuse")]
    public void AcknowledgementAndCutCompletionAreSeparate(string action)
    {
        using Song source = new(), other = new();
        var id = source.Note();
        var request = CutRequest(source, source.DirectNotes, id);
        using var cancel = new CancellationTokenSource();
        MusicSlot writer = new(_paths) { Checkpoint = s =>
        {
            if (s == MusicStage.Switched && action == "unknown") throw new IOException("acknowledgement lost");
        } };
        using var receipt = request.Publish(writer, cancel.Token);
        var published = _slot.Query();
        if (action == "edit") source.Edit();
        if (action == "close") source.Doc.Dispose();
        if (action == "cancel") cancel.Cancel();
        int attempts = 0;
        var outcome = receipt.Complete(action == "switch" ? other.Doc : source.Doc, _ =>
        {
            attempts++;
            throw new InvalidOperationException("The workspace is read-only.");
        });
        Assert.Equal(action == "refuse" ? 1 : 0, attempts);
        Assert.Equal(action == "unknown" ? MusicOutcome.PublicationUncertain : MusicOutcome.CopiedNotCut,
            outcome.Outcome);
        Assert.NotNull(outcome.Reason);
        Assert.Equal(action == "unknown" ? Guid.Empty : published.Change, outcome.Change);
        Assert.Throws<InvalidOperationException>(() => receipt.Complete(source.Doc));
        Assert.Throws<InvalidOperationException>(() => request.Publish(writer));
        Assert.Equal(id, Assert.Single(CurrentMidi(source).Notes).Id);
        Assert.Equal(action == "edit" ? 1 : 0, source.Doc.History.Count);
        Assert.Equal(published, _slot.Query());
        Assert.Single(Insert(other, other.LogicalNotes, 0));
    }

    [Fact]
    public async Task CutUndoDoesNotRetractCopyAndTargetOutlivesBothSourceAndSlot()
    {
        using Song b = new();
        using (Song a = new())
        {
            var id = a.Note();
            using var receipt = CutRequest(a, a.DirectNotes, id).Publish(_slot);
            Assert.False(a.Doc.CanUndo);
            var result = receipt.Complete(a.Doc);
            Assert.Equal(MusicOutcome.Cut, result.Outcome);
            Assert.Empty(CurrentMidi(a).Notes);
            Assert.Single(a.Doc.History);
            a.Doc.Undo();
            Assert.Equal(id, Assert.Single(CurrentMidi(a).Notes).Id);
            Assert.Equal(result.Change, _slot.Query().Change);
            Assert.Single(Insert(a, a.DirectNotes, 1));
            Assert.Equal(2, CurrentMidi(a).Notes.Count);
        }

        var first = Assert.Single(Insert(b, b.DirectNotes, 0));
        var second = Assert.Single(Insert(b, b.DirectNotes, 21));
        Assert.NotEqual(first, second);
        Assert.True(_slot.Clear(_slot.Query().Change));
        Assert.Equal(2, b.Doc.History.Count);
        b.Doc.Undo();
        b.Doc.Undo();
        Assert.Empty(CurrentMidi(b).Notes);
        b.Doc.Redo();
        b.Doc.Redo();
        Assert.Equal([first, second], CurrentMidi(b).Notes.Select(n => n.Id));
        var package = new Midora.Persistence.MidoraProjectPackageV1("1.0.0-dev",
            instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
        string path = Path.Combine(_root, "pasted.midora");
        await package.SaveCopyAsync(b.Project, path);
        using var reopened = (await package.OpenAsync(path)).Project;
        var notes = reopened.PureMidiTracks.Single().Segments.Single().Notes;
        Assert.Equal([first, second], notes.Select(n => n.Id));
        Assert.Equal([0L, 21L], notes.Select(n => n.StartTick));
        // Only the second attack meets an existing release (510).
        Assert.Equal([10L, 511L], notes.Select(n => n.NoteOnOrder));
        Assert.All(notes, n => Assert.Equal((60, 89, 97, 510L),
            (n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOffOrder)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeasePinsXButDoesNotBlockReplacementOrClear(bool clear)
    {
        using Song a = new(), b = new(), c = new();
        var x = Send(a, a.DirectNotes, a.Note(key: 61));
        var stale = new MusicPasteRequest(b.Doc, b.DirectNotes, x, 13);
        MusicSlot reader = new(_paths) { Checkpoint = s =>
        {
            if (s != MusicStage.Reading) return;
            if (clear) Assert.True(_slot.Clear(x.Change));
            else Send(c, c.DirectNotes, c.Note(key: 75));
        } };
        using var paste = new MusicPasteRequest(b.Doc, b.DirectNotes, x, 0).Prepare(reader);
        Assert.False(_slot.Clear(x.Change));
        Assert.Throws<InvalidOperationException>(() => stale.Prepare(reader));
        using (var files = new MusicSlotFiles(_paths))
            Assert.Equal(clear ? 0 : 1, Directory.GetFiles(files.Data, "*.music").Length);
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal(61, Assert.Single(CurrentMidi(b).Notes).Key);
        if (!clear)
        {
            Insert(b, b.DirectNotes, 13);
            Assert.Contains(CurrentMidi(b).Notes, n => n.Key == 75 && n.StartTick == 13);
        }
    }

    [Theory]
    [InlineData("before")]
    [InlineData("read")]
    [InlineData("complete")]
    [InlineData("cancel")]
    [InlineData("close")]
    [InlineData("switch")]
    [InlineData("edit")]
    public void FailedPasteCannotMutateEitherDocument(string when)
    {
        using Song a = new(), b = new();
        using var cut = CutRequest(a, a.DirectNotes, a.Note()).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        var request = new MusicPasteRequest(b.Doc, b.LogicalNotes, _slot.Query(), 0);
        long first = b.Project.NextStableId;
        using var cancel = new CancellationTokenSource();
        MusicSlot reader = new(_paths) { Checkpoint = s =>
        {
            if (s == MusicStage.Reading && when == "read") b.Edit();
            if (s == MusicStage.ReadComplete && when == "complete") cancel.Cancel();
        } };
        if (when == "before") b.Edit();
        if (when == "complete")
            Assert.ThrowsAny<OperationCanceledException>(() => request.Prepare(reader, cancel.Token));
        else if (when is "before" or "read")
            Assert.Throws<InvalidOperationException>(() => request.Prepare(reader));
        else
        {
            using var paste = request.Prepare(reader, cancel.Token);
            Assert.Equal(1, paste.NonzeroReleaseVelocitiesLost);
            if (when == "close") b.Doc.Dispose();
            if (when == "edit") b.Edit();
            if (when == "cancel")
            {
                cancel.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => paste.Commit(b.Doc));
            }
            else Assert.Throws<InvalidOperationException>(() => paste.Commit(when == "switch" ? a.Doc : b.Doc));
        }
        Assert.True(_slot.Clear(_slot.Query().Change));
        Assert.Empty(CurrentLogical(b).Notes);
        Assert.Equal(first, b.Project.NextStableId);
        Assert.Equal(when is "before" or "read" or "edit" ? 1 : 0, b.Doc.History.Count);
        Assert.Empty(CurrentMidi(a).Notes);
        Assert.Single(a.Doc.History);
    }

    [Theory]
    [InlineData("logical")]
    [InlineData("direct")]
    [InlineData("template")]
    public void OnlySurvivorsAreSelectedAndFullCollisionIsANoOp(string type)
    {
        using Song a = new(), b = new();
        MusicEndpoint destination;
        if (type == "template")
        {
            var first = TemplateEvent.Note(a.Project, 2, 5, 60, 100);
            var second = TemplateEvent.Note(a.Project, 2, 7, 61, 90);
            a.Voice.Events.Add(first);
            a.Voice.Events.Add(second);
            b.Voice.Events.Add(TemplateEvent.Note(b.Project, 12, 3, 60, 44));
            Send(a, a.TemplateEvents, first.Id, second.Id);
            destination = b.TemplateEvents;
        }
        else
        {
            Send(a, a.DirectNotes, a.Note(2), a.Note(2, 61));
            if (type == "direct")
            {
                b.Note(12, velocity: 44);
                b.Note(13, velocity: 45);
                b.Note(13, velocity: 46);
                destination = b.DirectNotes;
            }
            else
            {
                b.Segment.Notes.Add(new LogicalNote(b.Project)
                    { StartTick = 12, LengthTicks = 3, Note = 60, Velocity = 44 });
                destination = b.LogicalNotes;
            }
        }
        var id = Assert.Single(Insert(b, destination, 12));
        long allocator = b.Project.NextStableId;
        Assert.Empty(Insert(b, destination, 12, false));
        Assert.Equal(allocator, b.Project.NextStableId);
        Assert.Single(b.Doc.History);
        void Check()
        {
            if (type == "direct")
            {
                Assert.Equal(4, CurrentMidi(b).Notes.Count);
                Assert.Equal(id, CurrentMidi(b).Notes.Single(n => n.Key == 61).Id);
                Assert.Equal(44, CurrentMidi(b).Notes.Single(n => n.Key == 60 && n.StartTick == 12).NoteOnVelocity);
            }
            else if (type == "logical")
                Assert.Equal(id, CurrentLogical(b).Notes.Single(n => n.Note == 61).Id);
            else Assert.Equal(id, b.Instrument.SubVoices[0].Events.Single(n => n.Number == 61).Id);
        }
        Check();
        b.Doc.Undo();
        Assert.False(b.Doc.CanUndo);
        b.Doc.Redo();
        Check();
    }

    [Fact]
    public void RefreshFailureAfterCutIsNotMisreportedOrAllowedToDisposeHistory()
    {
        using Song a = new();
        var id = a.Note();
        using var receipt = CutRequest(a, a.DirectNotes, id).Publish(_slot);
        static void Fail(object? sender, EventArgs args) => throw new InvalidOperationException("observer");
        a.Doc.HistoryChanged += Fail;
        var result = receipt.Complete(a.Doc);
        a.Doc.HistoryChanged -= Fail;
        Assert.Equal(MusicOutcome.Cut, result.Outcome);
        Assert.Equal("observer", result.Reason?.Message);
        Assert.Empty(CurrentMidi(a).Notes);
        a.Doc.Undo();
        Assert.Equal(id, Assert.Single(CurrentMidi(a).Notes).Id);
        a.Doc.Redo();
        Assert.Empty(CurrentMidi(a).Notes);
    }

    [Fact]
    public void CutFinishesOnlyItsOwnDeletionEvenIfAnotherProjectReplacedTheSlot()
    {
        using Song a = new(), b = new();
        var id = a.Event(Direct.ControlChange, 11, 88);
        var other = a.Event(Direct.ControlChange, 7, 100);
        using var receipt = CutRequest(a, a.Events, id).Publish(_slot);
        var after = Send(b, b.DirectNotes, b.Note());
        Assert.Equal(MusicOutcome.Cut, receipt.Complete(a.Doc).Outcome);
        Assert.Equal(other, Assert.Single(CurrentMidi(a).ChannelEvents).Id);
        Assert.Equal(after, _slot.Query());
        a.Doc.Undo();
        Assert.Equal([id, other], CurrentMidi(a).ChannelEvents.Select(x => x.Id));
        Assert.Equal(after, _slot.Query());
    }

    [Fact]
    public void ReplacementOfRawMemberAcrossAPageRestoresAssociationAndExactSourceOrder()
    {
        using Song a = new(), b = new();
        var program = WrapMidi(b);
        var sibling = b.Event(Direct.ProgramChange, 3, 0, 43, 4);
        var duplicate = b.Event(Direct.ProgramChange, 8, 0, 43, 5);
        var previous = b.Midi.ChannelEvents.Select(e => e.Id).ToArray();
        var ids = Enumerable.Range(0, 4097).Select(i =>
            a.Event(Direct.ProgramChange, i == 4096 ? 77 : 11, 0, 8, 8192 - i)).ToArray();
        using var receipt = CopyRequest(a, a.Events, ids).Publish(_slot);
        Assert.Equal(MusicOutcome.Copied, receipt.Complete(a.Doc).Outcome);
        var winner = Assert.Single(Insert(b, b.Events, 42));
        void Check()
        {
            var midi = CurrentMidi(b);
            Assert.Equal(0, midi.InstrumentChanges.Count);
            Assert.Equal(77, midi.ChannelEvents.Single(e => e.Id == winner).Data1);
            Assert.Equal([sibling, duplicate], midi.ChannelEvents.Where(e => e.Tick == 43).Select(e => e.Id));
        }
        Check();
        b.Doc.Undo();
        Assert.Equal(previous, CurrentMidi(b).ChannelEvents.Select(e => e.Id));
        Assert.True(CurrentMidi(b).InstrumentChanges.TryGetByMember(program, out _));
        b.Doc.Redo();
        Check();
    }

    [Fact]
    public void PlacementChecksWholeSpanBeforeAllocatingAnyObjects()
    {
        using Song a = new(), b = new();
        var x = Send(a, a.DirectNotes, a.Note(7), a.Note(13, key: 127));
        var first = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, b.DirectNotes, x, -1));
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, b.DirectNotes, x, long.MaxValue - 26));
        Assert.Equal(first, b.Project.NextStableId);
        Assert.Empty(CurrentMidi(b).Notes);
        Assert.Empty(b.Doc.History);
        Assert.Equal(2, Insert(b, b.DirectNotes, long.MaxValue - 27).Length);
        Assert.Equal(long.MaxValue, CurrentMidi(b).Notes.Max(n => checked(n.StartTick + n.LengthTicks)));
        b.Doc.Undo();
        Assert.Empty(CurrentMidi(b).Notes);
    }

    [Fact]
    public void DestinationTemplateAndWrapperMembershipRemainLocal()
    {
        using Song a = new(), b = new();
        var bank = TemplateEvent.Bank(b.Project, 3, 1, 2);
        var program = TemplateEvent.Program(b.Project, 3, 6);
        b.Voice.Events.Add(bank);
        b.Voice.Events.Add(program);
        b.Voice.InstrumentChanges = InstrumentChangeSet.Empty.Add(
            new(b.Project.AllocateStableId(), bank.Id, null, program.Id), false);
        var value = TemplateEvent.Program(a.Project, 0, 73);
        a.Voice.Events.Add(value);
        var shared = Send(a, a.TemplateEvents, value.Id);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(a.Doc, a.OtherEvents, shared, 3));
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, b.TemplateEvents, shared, 480));
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, b.TemplateEvents, shared,
            3, templateLane: MidiValueTarget.PitchBend));
        var id = Assert.Single(Insert(b, b.TemplateEvents, 3));
        Assert.Equal(73, b.Voice.Events.Single(e => e.Id == id).Value);
        Assert.Equal(0, b.Voice.InstrumentChanges.Count);
        b.Doc.Undo();
        Assert.True(b.Voice.InstrumentChanges.TryGetByMember(program.Id, out _));
        Assert.Equal([bank.Id, program.Id], b.Voice.Events.Select(e => e.Id));
    }

    [Fact]
    public void CancelLargeEditAfterStagingReleasesBothInputAndResultPages()
    {
        using Song a = new(), b = new();
        const int count = 16_385;
        var ids = Enumerable.Range(0, count).Select(i => a.Note(i / 128, i % 128, order: i)).ToFrozenSet();
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var context = BulkEditPreparationContext.Enter(resources: resources);
        var progress = new ProgressLog();
        var request = new MusicCopyRequest(a.Doc, a.DirectNotes, ids, cut: true);
        using var cancel = new CancellationTokenSource();
        using var result = request.Publish(_slot, cancel.Token, progress);
        cancel.Cancel();
        Assert.Equal(MusicOutcome.CopiedNotCut, result.Complete(a.Doc).Outcome);
        Assert.Equal(count, CurrentMidi(a).Notes.Count);
        Assert.False(a.Doc.CanUndo);
        Assert.Contains(progress.Items, v => v.Phase == TimelineEditPreparationPhase.ResolvingSelection);
        Assert.Contains(progress.Items, v => v.Detail == "Publishing music clipboard");
        Assert.Contains(progress.Items, v => v.Detail == "Writing music clipboard" && v.Completed == count);
        Assert.Contains(progress.Items, v => v.Detail == "Verifying music clipboard" && v.Completed == count);
        Assert.True(progress.Items.Select(v => v.OverallFraction).SequenceEqual(
            progress.Items.Select(v => v.OverallFraction).Order()));
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.SpillBytes);

        for (int i = 0; i < 3; i++)
        {
            using var stop = new CancellationTokenSource();
            var paste = new MusicPasteRequest(b.Doc, b.LogicalNotes, _slot.Query(), 40);
            using var staged = paste.Prepare(_slot, stop.Token);
            Assert.Equal(count, staged.ResultIds.Count);
            stop.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => staged.Commit(b.Doc));
            Assert.Equal(0, resources.WorkingBytes);
            Assert.Equal(0, resources.SpillBytes);
            Assert.False(b.Doc.CanUndo);
        }
        Assert.Equal(count, Insert(b, b.LogicalNotes, 40).Length);
        Assert.True(_slot.Clear(_slot.Query().Change));
        b.Doc.Undo();
        b.Doc.Redo();
        Assert.Equal(count, CurrentLogical(b).Notes.Count);
    }

    private sealed class ProgressLog : IProgress<TimelineEditPreparationProgress>
    {
        internal List<TimelineEditPreparationProgress> Items { get; } = [];
        public void Report(TimelineEditPreparationProgress value) => Items.Add(value);
    }
}
