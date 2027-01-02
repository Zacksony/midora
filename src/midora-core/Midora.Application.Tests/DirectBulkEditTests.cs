using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using EventKind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectBulkEditTests
{
    [Fact]
    public void VelocityOnlyHumanizeUsesFormalOrderForTouchedImportedDuplicates()
    {
        using var f = new Fixture();
        var ids = Enumerable.Range(0, 4097).Select(i => f.Add(false, 4L * i, 10 + i * 2)).ToArray();
        var selectedLoser = f.Add(false, 0, 30);
        var unselectedLoser = f.Add(false, 4, 90);
        var unselectedWinner = f.Add(false, 8, 0);
        var untouched = new[] { f.Add(false, 94000, 1), f.Add(false, 94000, 2) };
        var selected = ids.Append(selectedLoser).ToHashSet();
        var before = f.Ids(false);
        var survivors = ids.Where(id => id != ids[2]).ToArray();
        var command = HumanizeDirectMidiNotes(f.Current.Id, selected,
            new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-5, 5), 123));
        f.Document.Execute(command);
        Assert.Equal(survivors, command.ResultSelectionIds);
        Assert.DoesNotContain(unselectedLoser, f.Ids(false));
        Assert.Equal(survivors.Append(unselectedWinner).Concat(untouched), f.Ids(false));
        f.Document.Undo();
        Assert.Equal(before, f.Ids(false));
        Assert.Equal(ids.Append(selectedLoser), command.ResultSelectionIds);
        f.Document.Redo();
        Assert.Equal(survivors, command.ResultSelectionIds);
    }

    // Physical order differs from tick, ID input order and collision order.
    // Over 4096 values makes these exercise the production bounded path.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void QuantizeIncludesUnchangedAndOnlySurvivingSelectedValues(bool events, int pattern)
    {
        const int n = 4100;
        using var f = new Fixture();
        var before = f.Current;
        long Tick(int i) => 12L * i + (pattern == 0 || pattern == 1 && i % 3 == 0 ? 0 : 1);
        var ids = Enumerable.Range(0, n).Select(i => f.Add(events, Tick(i), 10_000 - i)).ToArray();
        // Off-selection incumbents: with opposite rules for events and notes.
        // One must lose to our edit, the other must exclude a selected result.
        var loses = f.Add(events, 0, events ? 0 : 20_000);
        var wins = f.Add(events, 12L * 4096, events ? 20_000 : 0);
        var imported1 = f.Add(events, 90_000, 2);
        var imported2 = f.Add(events, 90_000, 3);
        var expected = ids.Where((_, i) => i != 4096).ToArray();
        var command = Quantize(events, before.Id, ids.Reverse().ToArray(), 4);
        using var context = BulkEditPreparationContext.Enter(resources: new(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        using var staged = f.Document.PrepareEdit(command);
        var selected = Assert.IsType<PreparedTimelineSelection>(staged.PreparedSelection);
        Assert.Equal(ids, selected.OriginalSelectionIds);
        Assert.Equal(expected, selected.ResultSelectionIds);
        Assert.Same(before, f.Current);
        Assert.True(f.Document.ExecutePrepared(staged).Changed);
        var after = f.Current;
        Assert.Equal(expected, command.ResultSelectionIds);
        var values = f.Ids(events);
        Assert.DoesNotContain(loses, values);
        Assert.Equal(expected.Concat([wins, imported1, imported2]), values);
        Assert.Single(f.Document.History);
        f.Document.Undo();
        Assert.Same(before, f.Current);
        Assert.Equal(ids, command.ResultSelectionIds);
        f.Document.Redo();
        Assert.Same(after, f.Current);
        Assert.Equal(expected, command.ResultSelectionIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FullyAlignedQuantizePreservesSelectionWithoutHistory(bool events)
    {
        using var f = new Fixture();
        var ids = Enumerable.Range(0, 4097).Select(i => f.Add(events, i * 4L, i)).ToArray();
        var command = Quantize(events, f.Current.Id, ids, 4);
        using var staged = f.Document.PrepareEdit(command);
        Assert.Equal(ids, staged.PreparedSelection!.ResultSelectionIds);
        Assert.False(f.Document.ExecutePrepared(staged).Changed);
        Assert.Empty(f.Document.History);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DenseCollisionsAcrossEditedPagesDoNotReselectDiscardedObjects(bool events)
    {
        using var f = new Fixture();
        var ids = Enumerable.Range(0, 8196).Select(i => f.Add(events, i * 4L, i)).ToArray();
        var surviving = ids.Where((_, i) => i % 2 == (events ? 1 : 0)).ToArray();
        var first = Quantize(events, f.Current.Id, ids, 8);
        f.Document.Execute(first);
        Assert.Equal(surviving, first.ResultSelectionIds);
        var previous = f.Current;
        var expected = surviving.Where((_, i) => i % 2 == (events ? 1 : 0)).ToArray();
        var second = Quantize(events, f.Current.Id, surviving, 16);
        using var ready = f.Document.PrepareEdit(second);
        Assert.Equal(surviving, ready.PreparedSelection!.OriginalSelectionIds);
        Assert.Equal(expected, ready.PreparedSelection.ResultSelectionIds);
        f.Document.ExecutePrepared(ready);
        Assert.Equal(expected, f.Ids(events));
        f.Document.Undo();
        Assert.Same(previous, f.Current);
        f.Document.Redo();
        Assert.Equal(expected, second.ResultSelectionIds);
    }

    [Fact]
    public void EventPasteSelectsOnlyLastWinnersAcrossPagesEvenWhenEveryOldPointIsReplaced()
    {
        using var f = new Fixture();
        const int n = 4097;
        var old = Enumerable.Range(0, n).Select(i => f.Add(true, i, i)).ToArray();
        long first = f.Project.NextStableId;
        DirectMidiEventClipboardSnapshot[] input = Enumerable.Range(0, n * 2)
            .Select(i => new DirectMidiEventClipboardSnapshot(i % n, EventKind.ControlChange, 11, i / n + 20, i)).ToArray();
        var expected = Enumerable.Range(n, n).Select(i => new MidoraId(first + i)).ToArray();
        using var ready = f.Document.PrepareEdit(PasteDirectMidiEventClipboard(input, f.Current.Id, 0));
        Assert.Empty(ready.PreparedSelection!.OriginalSelectionIds);
        Assert.Equal(expected, ready.PreparedSelection.ResultSelectionIds);
        f.Document.ExecutePrepared(ready);
        Assert.Equal(expected, f.Ids(true));
        Assert.All(f.Current.ChannelEvents, value => Assert.Equal(21, value.Data2));
        f.Document.Undo();
        Assert.Equal(old, f.Ids(true));
        f.Document.Redo();
        Assert.Equal(expected, f.Ids(true));
    }

    [Fact]
    public void ScopedMoveOmitsClippedAndOccupiedNotesFromSelection()
    {
        using var f = new Fixture();
        const int n = 4101;
        var ids = Enumerable.Range(0, n).Select(i => f.Add(false, i * 10, 2 * i, i % 2 == 0 ? 127 : 60)).ToArray();
        var occupied = f.Add(false, 11, 10000, 61);
        var owner = f.Current.Id;
        var expected = ids.Where((_, i) => i % 2 != 0 && i != 1).ToArray();
        var command = WithTimelineObjectSelection(MoveDirectMidiNotes(owner, ids, 1, 1),
            new(ProjectTimelineOwnerKind.DirectMidiSegment, owner), ids);
        using var ready = f.Document.PrepareEdit(command);
        Assert.Equal(expected, ready.PreparedSelection!.ResultSelectionIds);
        f.Document.ExecutePrepared(ready);
        Assert.Equal(expected.Append(occupied), f.Ids(false));
        Assert.Equal(expected, command.ResultSelectionIds);
        f.Document.Undo();
        Assert.Equal(ids, command.ResultSelectionIds);
        f.Document.Redo();
        Assert.Equal(expected, command.ResultSelectionIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DenseDirectEventSelectionOnlyReusesTheSameRequestedSet(bool includeNote)
    {
        using var f = new Fixture();
        const int n = 4097;
        var selected = Enumerable.Range(0, n).Select(i => f.Add(true, i * 4, i)).ToArray();
        var outsider = f.Add(true, 1, n + 10);
        var note = f.Add(false, 2, n + 11);
        var ids = selected.Reverse().ToHashSet();
        var request = includeNote ? ids.Append(note).ToHashSet() : ids;
        var owner = f.Current.Id;
        var counted = new CountEventPrepares(AdjustDirectMidiEventPoints(owner, ids, 1, 0, 0, false));
        var wrapped = WithTimelineObjectSelection(counted, new(ProjectTimelineOwnerKind.DirectMidiSegment, owner), request);
        using var ready = f.Document.PrepareEdit(wrapped);
        Assert.Equal(1, counted.PrepareCount);
        Assert.Empty(wrapped.ResultSelectionIds);
        var expected = includeNote ? selected.Prepend(note) : selected;
        Assert.Equal(expected, ready.PreparedSelection!.OriginalSelectionIds);
        Assert.Equal(expected, ready.PreparedSelection.ResultSelectionIds);
        Assert.True(f.Document.ExecutePrepared(ready).Changed);
        Assert.DoesNotContain(outsider, f.Ids(true));
        Assert.Equal(expected, wrapped.ResultSelectionIds);
        f.Document.Undo();
        Assert.Contains(outsider, f.Ids(true));
        Assert.Equal(expected, wrapped.ResultSelectionIds);
        f.Document.Redo();
        Assert.Equal(expected, wrapped.ResultSelectionIds);
        using var ordinary = f.Document.PrepareEdit(AdjustDirectMidiEventPoints(owner, ids, 1, 0, 0, false));
        Assert.Null(ordinary.PreparedSelection);
    }

    private sealed class CountEventPrepares(IProjectEditCommand edit) : IProjectEditCommand
    {
        public int PrepareCount { get; private set; }
        public string Name => edit.Name;
        public IPreparedProjectEdit Prepare(MidoraProject project)
        {
            PrepareCount++;
            return edit.Prepare(project);
        }
    }

    private static ITimelineSelectionResultEditCommand Quantize(bool events, MidoraId segment,
        IReadOnlyCollection<MidoraId> ids, int step)
    {
        var grid = TimelineQuantizeGrid.FromCustomTicks(step);
        return events ? QuantizeDirectMidiEvents(segment, ids, grid) : QuantizeDirectMidiNotes(segment, ids, new(grid));
    }

    private sealed class Fixture : IDisposable
    {
        private ProjectCompilationSession? _compilation;
        private ProjectDocumentSession? _document;
        internal MidoraProject Project { get; } = new(480);
        internal ProjectDocumentSession Document => _document ??= new(_compilation = new(Project,
            executionMode: ProjectCompilationExecutionMode.Background, backgroundDebounce: TimeSpan.FromMinutes(5)));
        internal MidiSegment Current => Project.PureMidiTracks.Single().Segments.Single();

        internal Fixture()
        {
            PureMidiTrack track = new(Project) { Name = "Direct" };
            ProjectGraphConstruction.AddPureMidiTrack(Project, new(Project) { Name = "Root" }, track, addRoot: true);
            track.Segments.Add(new(Project) { LengthTicks = 200_000 });
        }

        internal MidoraId Add(bool events, long tick, long order, int lane = 11)
        {
            if (events)
            {
                DirectMidiChannelEvent point = new(Project)
                    { Tick = tick, Kind = EventKind.ControlChange, Data1 = lane, Data2 = 77, Order = order };
                Current.ChannelEvents.Add(point);
                return point.Id;
            }
            DirectMidiNote note = new(Project)
            {
                StartTick = tick, LengthTicks = 2, Key = lane, NoteOnOrder = order, NoteOffOrder = order + 1,
                NoteOnVelocity = 99, NoteOffVelocity = 73
            };
            Current.Notes.Add(note);
            return note.Id;
        }

        internal MidoraId[] Ids(bool events) => events
            ? Current.ChannelEvents.Select(v => v.Id).ToArray() : Current.Notes.Select(v => v.Id).ToArray();

        public void Dispose()
        {
            _document?.Dispose();
            _compilation?.Dispose();
            Project.Dispose();
        }
    }
}
