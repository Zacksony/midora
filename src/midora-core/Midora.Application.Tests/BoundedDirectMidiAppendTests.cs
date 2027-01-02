using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed class BoundedDirectMidiAppendTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(4095, true)]
    [InlineData(4096, false)]
    [InlineData(4097, true)]
    [InlineData(8195, false)]
    public void AppendMatchesGenericReceiptAndKeepsSurvivorsInInputOrder(int count, bool dense)
    {
        using var f = new Fixture();
        var source = f.Current;
        var first = f.Project.NextStableId;
        var input = Enumerable.Range(0, count)
            .Select(i => Note(dense ? i / 128 : 4L * i, i % 128, order: 2L * i)).ToArray();
        using var staged = f.Document.PrepareEdit(PasteDirectMidiNoteClipboard(input, source.Id, 3));
        var selection = Assert.IsType<PreparedTimelineSelection>(staged.PreparedSelection);
        Assert.Empty(selection.OriginalSelectionIds);
        var expected = Enumerable.Range(0, count).Select(i => new MidoraId(first + i)).ToArray();
        Assert.Equal(expected, selection.ResultSelectionIds);
        Assert.Same(source, f.Current);
        Assert.Equal(first, f.Project.NextStableId);
        var changes = staged.Prepared.Changes;
        Assert.True(f.Document.ExecutePrepared(staged).Changed);
        var current = f.Current;
        var receipt = AssertEquivalent(changes, source, current, expected);
        Assert.Equal(dense ? Math.Min(128, count) : count, receipt.ContentRanges.Count);
        if (count > 4096 && !dense)
            Assert.IsType<BoundedImmutableValueSource<ProjectTimelineContentChangeRange>>(receipt.ContentRanges);
        Assert.Single(f.Document.History);
        f.Document.Undo();
        Assert.Same(source, f.Current);
        Assert.Equal(first + count, f.Project.NextStableId);
        f.Document.Redo();
        Assert.Same(current, f.Current);
        Assert.Equal(expected, selection.ResultSelectionIds);
    }

    [Fact]
    public void PartialAndTotalCollisionsRespectImportedDuplicatesOldHolesAndNewTombstones()
    {
        using var f = new Fixture(paged: true);
        var imported = f.Current.Notes.CreateObjectSource();
        var old = imported.GetByOrdinal(4096);
        f.Document.Execute(DeleteDirectMidiNotes(f.Current.Id, [old.Id]));
        var before = f.Current;
        Assert.Equal(4096, before.Notes.Count);
        Assert.Equal(4097, Assert.IsType<BoundedDirectMidiNoteSource>(before.Notes.PagedSource).FormalExtent);

        // Both imported notes at (0,60) must stay intact. The first contender
        // for the deleted location wins despite a lower order on the next page.
        var input = Enumerable.Repeat(Note(0, 60), 8194).ToArray();
        input[1] = Note(old.StartTick, old.Key, order: 70);
        input[4095] = Note(12, 127);
        input[4096] = Note(old.StartTick, old.Key, order: 1);
        input[8192] = Note(18, 127);
        long first = f.Project.NextStableId;
        using var paste = f.Document.PrepareEdit(PasteDirectMidiNoteClipboard(input, before.Id, 0));
        var selection = Assert.IsType<PreparedTimelineSelection>(paste.PreparedSelection);
        MidoraId[] winners = [new(first + 1), new(first + 4095), new(first + 8192)];
        Assert.Equal(winners, selection.ResultSelectionIds);
        var changes = paste.Prepared.Changes;
        Assert.True(f.Document.ExecutePrepared(paste).Changed);
        var result = f.Current;
        var trace = AssertEquivalent(changes, before, result, Enumerable.Range(0, input.Length)
            .Select(i => new MidoraId(first + i)));
        Assert.Equal(new TimelineOrdinalRange(4096, 3), Assert.Single(trace.CurrentOrdinalRanges));
        Assert.Equal(new ProjectTimelineContentChangeRange(12, 24, 127, 127), trace.ContentRanges[^1]);
        var notes = result.Notes.CreateObjectSource();
        for (int i = 0; i < 4096; i++)
            Assert.Equal(imported.GetByOrdinal(i), notes.GetByOrdinal(i));
        Assert.Equal(70, notes.GetByOrdinal(4096).NoteOnOrder);
        Assert.Equal(71, notes.GetByOrdinal(4096).NoteOffOrder);
        Assert.Equal(97, notes.GetByOrdinal(4096).NoteOffVelocity);
        Assert.Equal(winners, Enumerable.Range(4096, 3).Select(i => notes.GetByOrdinal(i).Id));
        Assert.Equal(first + input.Length, f.Project.NextStableId);

        using var rejected = f.Document.PrepareEdit(PasteDirectMidiNoteClipboard(input, result.Id, 0));
        Assert.Empty(rejected.PreparedSelection!.ResultSelectionIds);
        Assert.Empty(rejected.Prepared.Changes.TimelineOwnerChanges);
        Assert.False(f.Document.ExecutePrepared(rejected).Changed);
        Assert.Equal(2, f.Document.History.Count);
        Assert.Same(result, f.Current);
        Assert.Equal(first + input.Length, f.Project.NextStableId);

        using var create = f.Document.PrepareEdit(CreateDirectMidiNote(result.Id, 3, 1, 0, 99, 10));
        var createdId = Assert.Single(create.PreparedSelection!.ResultSelectionIds);
        var nextChanges = create.Prepared.Changes;
        f.Document.ExecutePrepared(create);
        var next = AssertEquivalent(nextChanges, result, f.Current, [createdId]);
        Assert.Equal(new TimelineOrdinalRange(4099, 1), Assert.Single(next.CurrentOrdinalRanges));
        f.Document.Undo();
        f.Document.Undo();
        Assert.Same(before, f.Current);
        f.Document.Redo();
        Assert.Same(result, f.Current);
        Assert.Equal(winners, selection.ResultSelectionIds);
    }

    [Fact]
    public void CtrlDragPreservesOriginalSelectionAndOmitsClippedAndOccupiedCopies()
    {
        using var f = new Fixture(paged: true);
        var original = f.Current;
        var notes = original.Notes.CreateObjectSource();
        MidoraId[] ids = [notes.GetByOrdinal(3).Id, notes.GetByOrdinal(2).Id, notes.GetByOrdinal(0).Id];
        // Key 127 falls outside MIDI, (0,60) lands on (10,61); only (10,61) is copied.
        using var edit = f.Document.PrepareEdit(DuplicateDirectMidiNotes(original.Id, ids, 10, 1));
        Assert.Equal(ids, edit.PreparedSelection!.OriginalSelectionIds);
        var only = Assert.Single(edit.PreparedSelection.ResultSelectionIds);
        long first = f.Project.NextStableId;
        Assert.Equal(first + 1, only.Value);
        var changes = edit.Prepared.Changes;
        f.Document.ExecutePrepared(edit);
        AssertEquivalent(changes, original, f.Current, [new(first), only]);
        var copy = f.Current.Notes.CreateObjectSource().GetByOrdinal(original.Notes.Count);
        // ORD05: the old key-127 note ends at 20 with order 7. The copied
        // attack may not reuse order 4 before it; its untouched tail keeps 5.
        Assert.Equal(7, notes.GetByOrdinal(3).NoteOffOrder);
        Assert.Equal(notes.GetByOrdinal(2) with { Id = only, StartTick = 20, Key = 62, NoteOnOrder = 8 }, copy);
        f.Document.Undo();
        Assert.Same(original, f.Current);
        f.Document.Redo();
        Assert.Equal(copy, f.Current.Notes.CreateObjectSource().GetByOrdinal(original.Notes.Count));
    }

    [Fact]
    public void CtrlDragKeepsBothNumbersWhenTheDestinationEndpointsAreVacant()
    {
        using var f = new Fixture(paged: true);
        var original = f.Current;
        var note = original.Notes.CreateObjectSource().GetByOrdinal(2);
        using var edit = f.Document.PrepareEdit(DuplicateDirectMidiNotes(original.Id, [note.Id], 11, 1));
        var id = Assert.Single(edit.PreparedSelection!.ResultSelectionIds);
        f.Document.ExecutePrepared(edit);
        var copy = f.Current.Notes.CreateObjectSource().GetByOrdinal(original.Notes.Count);
        Assert.Equal(note with { Id = id, StartTick = 21, Key = 62 }, copy);
    }

    [Fact]
    public void NewRangesKeepGapsAndOnlyMergeAdjacentAndOverlappingNotesOnTheSameKey()
    {
        using var f = new Fixture();
        var original = f.Current;
        DirectMidiNoteClipboardSnapshot[] input =
        [
            Note(12, 0), Note(9, 0), Note(3, 0), Note(19, 0), Note(4, 1),
            Note(long.MaxValue - 6, 127)
        ];
        using var edit = f.Document.PrepareEdit(PasteDirectMidiNoteClipboard(input, original.Id, 0));
        var changes = edit.Prepared.Changes;
        f.Document.ExecutePrepared(edit);
        var trace = AssertEquivalent(changes, original, f.Current, edit.PreparedSelection!.ResultSelectionIds);
        ProjectTimelineContentChangeRange[] expected =
        [
            new(3, 18, 0, 0), new(19, 25, 0, 0), new(4, 10, 1, 1),
            new(long.MaxValue - 6, long.MaxValue, 127, 127)
        ];
        Assert.Equal(expected, trace.ContentRanges);
    }

    [Fact]
    public void CancelledAbandonedStaleAndFailedAppendsReleaseStorageWithoutAdvancingIds()
    {
        using var f = new Fixture();
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0));
        var original = f.Current;
        long first = f.Project.NextStableId;
        var entries = Enumerable.Range(0, 4097).Select(i => Note(i * 20, 0)).ToArray();
        var command = PasteDirectMidiNoteClipboard(entries, original.Id, 0);
        using (BulkEditPreparationContext.Enter(resources: resources))
        {
            using var stop = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => f.Document.PrepareEdit(command, stop.Token, new CancelAfterIndex(stop)));
            Assert.True(stop.IsCancellationRequested);
            AssertReleased(resources);
            using (var abandoned = f.Document.PrepareEdit(command))
                Assert.Equal(entries.Length, abandoned.PreparedSelection!.ResultSelectionIds.Count);
            AssertReleased(resources);
            using var stale = f.Document.PrepareEdit(command);
            Assert.True(resources.SpillBytes > 0);
            f.Document.Execute(RenamePureMidiTrack(f.Project.PureMidiTracks[0].Id, "Changed"));
            Assert.Throws<InvalidOperationException>(() => f.Document.ExecutePrepared(stale));
            AssertReleased(resources);
            Assert.Throws<OverflowException>(() => f.Document.PrepareEdit(
                PasteDirectMidiNoteClipboard([Note(0, 1), Note(long.MaxValue - 5, 127)], original.Id, 0)));
            AssertReleased(resources);
        }
        var small = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0, maximumSpillBytes: 4096));
        using (BulkEditPreparationContext.Enter(resources: small))
            Assert.Throws<InvalidOperationException>(() => f.Document.PrepareEdit(command));
        AssertReleased(small);
        Assert.Equal(first, f.Project.NextStableId);
        Assert.Single(f.Document.History);
        Assert.Same(original, f.Current);
        Assert.Empty(f.Current.Notes);
        Assert.True(f.Document.Execute(command).Changed);
    }

    [Fact]
    public void AppendReceiptRejectsGapsExistingOrdinalsAndWrongSurvivorCountsBeforePublication()
    {
        using var f = new Fixture();
        var before = f.Current;
        f.Document.Execute(PasteDirectMidiNoteClipboard([Note(0, 0)], before.Id, 0));
        var after = f.Current;
        var note = after.Notes.CreateObjectSource().GetByOrdinal(0);
        var addition = new BoundedDirectNoteDelta(0, false, default, note);
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0));
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        Check(addition with { Ordinal = 1 });
        Check(addition with { Original = note });
        Check(addition with { Deleted = true });
        Check(addition, addition with { Ordinal = 1 });

        void Check(params BoundedDirectNoteDelta[] patch)
        {
            var changes = new ProjectChangeSet();
            Assert.Throws<InvalidOperationException>(() =>
                ProjectTimelineOwnerChangeSetBuilder.AddAppendedDirectNotes(changes, before, after, 0, patch));
            Assert.Empty(changes.TimelineOwnerChanges);
            AssertReleased(resources);
        }
    }

    private sealed class CancelAfterIndex(CancellationTokenSource cancellation) : IProgress<TimelineEditPreparationProgress>
    {
        public void Report(TimelineEditPreparationProgress value)
        {
            if (value.Phase == TimelineEditPreparationPhase.BuildingResult && value.Completed == 6 && value.Total == 6)
                cancellation.Cancel();
        }
    }

    private static void AssertReleased(BoundedEditResources resources)
    {
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.ResidentBytes);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.BorrowedPayloadBytes);
    }

    private static ProjectTimelineSourceChange AssertEquivalent(ProjectChangeSet actual, MidiSegment previous,
        MidiSegment current, IEnumerable<MidoraId> candidates)
    {
        // Keep the general resolver as an independent reference, including
        // candidates that never entered the live sequence.
        ProjectChangeSet expected = new();
        ProjectTimelineOwnerChangeSetBuilder.AddDirectNotes(expected, previous, current, candidates);
        var owner = Assert.Single(actual.TimelineOwnerChanges);
        Assert.Equal(previous.Id, owner.OwnerId);
        Assert.Equal(ProjectTimelineOwnerKind.DirectMidiSegment, owner.OwnerKind);
        var reference = Assert.Single(Assert.Single(expected.TimelineOwnerChanges).Sources);
        var trace = Assert.Single(owner.Sources);
        Assert.Equal(reference.SourceKind, trace.SourceKind);
        Assert.Equal(reference.LaneOrCurveId, trace.LaneOrCurveId);
        Assert.Equal(reference.PreviousRevision, trace.PreviousRevision);
        Assert.Equal(reference.CurrentRevision, trace.CurrentRevision);
        Assert.Equal(reference.OrdinalRanges, trace.OrdinalRanges);
        Assert.Equal(reference.CurrentOrdinalRanges, trace.CurrentOrdinalRanges);
        Assert.Empty(trace.PageIndices);
        Assert.Empty(trace.CurrentPageIndices);
        Assert.Equal(reference.PreviousContentRanges, trace.PreviousContentRanges);
        Assert.Equal(reference.CurrentContentRanges, trace.CurrentContentRanges);
        Assert.Equal(reference.ContentRanges, trace.ContentRanges);
        Assert.Same(trace.CurrentContentRanges, trace.ContentRanges);
        return trace;
    }

    private static DirectMidiNoteClipboardSnapshot Note(long tick, int key, long order = 0) =>
        new(tick, 6, key, 101, 97, order, order + 1, true);

    private sealed class Fixture : IDisposable
    {
        private readonly PureMidiTrack _track;
        private readonly ProjectCompilationSession _compilation;
        private readonly string _path = Path.Combine(AppContext.BaseDirectory, ".tmp", "append-" + Guid.NewGuid().ToString("N"));
        public MidoraProject Project { get; } = new(480);
        public ProjectDocumentSession Document { get; }
        public MidiSegment Current => _track.Segments.Single();

        public Fixture(bool paged = false)
        {
            _track = new(Project) { Name = "MIDI" };
            ProjectGraphConstruction.AddPureMidiTrack(Project, new(Project) { Name = "Root" }, _track, addRoot: true);
            _track.Segments.Add(new(Project) { LengthTicks = 100_000 });
            if (paged)
            {
                Directory.CreateDirectory(_path);
                using var writer = new PureMidiContentPackWriter(Path.Combine(_path, "source.mpk"));
                for (int i = 0; i < 4097; i++)
                {
                    (long tick, int key) = i switch
                    {
                        0 or 1 => (0, 60),
                        2 => (10, 61),
                        3 => (15, 127),
                        _ => (i * 10, 60)
                    };
                    writer.AddNote(Current.Id, new(Project.AllocateStableId(), tick, 5, key, 98, i % 128, 2L * i, 2L * i + 1));
                }
                var pack = writer.Complete();
                Project.RegisterRuntimeResource(pack);
                Current.AttachPagedContent(pack.GetSegmentSource(Current.Id));
            }
            _compilation = new(Project, executionMode: ProjectCompilationExecutionMode.Background,
                backgroundDebounce: TimeSpan.FromMinutes(1));
            Document = new(_compilation);
        }

        public void Dispose()
        {
            Document.Dispose();
            _compilation.Dispose();
            Project.Dispose();
            if (Directory.Exists(_path)) Directory.Delete(_path, recursive: true);
        }
    }
}
