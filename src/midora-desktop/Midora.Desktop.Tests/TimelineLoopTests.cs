using Midora.Application;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class TimelineLoopTests
{
    private static NewProjectCreationRequest Project(string name) =>
        new() { ProjectName = name, PersistenceMode = NewProjectPersistenceMode.CreateUnsaved };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SegmentLoopKeepsItsLocalAnchorUntilTheIntersectionIsEmpty(bool midi)
    {
        await using DesktopSessionController session = new(ApplicationPreferences.Default);
        await session.CreateProjectAsync(Project("Loop anchor"));
        var project = session.Project!;
        MidoraId id;
        if (midi)
        {
            session.Execute(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot("MIDI"));
            var track = Assert.Single(project.PureMidiTracks);
            session.Execute(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 1000, 400, 100));
            id = Assert.Single(track.Segments).Id;
        }
        else
        {
            session.Execute(ProjectDomainEditCommands.CreateEventInstrument("Instrument"));
            session.Execute(ProjectDomainEditCommands.CreateLogicalTrack("Logical", project.EventInstruments.Single().Id));
            var track = Assert.Single(project.Tracks);
            session.Execute(ProjectDomainEditCommands.CreateSegment(track.Id, 1000, 400, 100));
            id = Assert.Single(track.Segments).Id;
        }
        void Window(long start, long length, long offset) =>
            session.Execute(midi ? ProjectDomainEditCommands.SetMidiSegmentWindow(id, start, length, offset)
                : ProjectDomainEditCommands.SetSegmentWindow(id, start, length, offset));

        var editor = session.OpenSegment(id);
        editor.SetTimeRange(0, 100);
        Assert.False(session.CanToggleLoop);
        editor.SetTimeRange(120, 220);
        Assert.True(session.CanToggleLoop);
        session.SetLoopEnabled(true);
        Assert.Equal(new TickRange(1020, 1120), session.ProjectLoopRange);
        var arrangement = session.OpenArrangement();
        arrangement.ClearTimeRange();
        Window(2000, 400, 100);
        Assert.Equal(new TickRange(2020, 2120), session.ProjectLoopRange);
        Window(2070, 330, 170);
        Assert.Equal(new TickRange(2070, 2120), session.ProjectLoopRange);
        Assert.Equal(120, editor.TimeRangeStartTick);
        Assert.Contains("[2070, 2120)", session.LoopToolTip);
        session.Undo();
        Assert.Equal(new TickRange(2020, 2120), session.ProjectLoopRange);
        session.Redo();
        Assert.Equal(new TickRange(2070, 2120), session.ProjectLoopRange);
        Window(2120, 280, 220);
        Assert.False(session.IsLoopEnabled);
        session.Undo();
        Assert.False(session.IsLoopEnabled);
        arrangement.SetTimeRange(300, 400);
        session.SetLoopEnabled(true);
        Window(3000, 400, 100);
        Assert.Equal(new TickRange(300, 400), session.ProjectLoopRange);
        session.ActiveWorkspace = editor;
        editor.SetTimeRange(100, long.MaxValue);
        Assert.Equal(new TickRange(3000, 3400), session.ProjectLoopRange);
        session.CloseWorkspace(editor);
        Assert.False(session.IsLoopEnabled);
    }

    [Fact]
    public async Task RemovingTheLoopSourceInvalidatesItEvenIfTheRemovalIsUndone()
    {
        await using DesktopSessionController session = new(ApplicationPreferences.Default);
        await session.CreateProjectAsync(Project("Delete Loop Source"));
        session.Execute(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot("MIDI"));
        var track = Assert.Single(session.Project!.PureMidiTracks);
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 1000, 400, 100));
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 3000, 100));
        var id = track.Segments[0].Id;
        var other = session.OpenSegment(track.Segments[1].Id);
        var owner = session.OpenSegment(id);
        owner.SetTimeRange(120, 220);
        session.SetLoopEnabled(true);
        session.CloseWorkspace(other);
        Assert.Equal(new TickRange(1020, 1120), session.ProjectLoopRange);
        session.OpenArrangement();
        session.Execute(ProjectDomainEditCommands.DeleteMidiSegments([id]));
        Assert.Null(session.ProjectLoopRange);
        session.Undo();
        Assert.False(session.IsLoopEnabled);
        owner.SetTimeRange(140, 240);
        Assert.Null(session.ProjectLoopRange);
    }

    [Fact]
    public async Task ObjectRangesTransferControlAndProjectReplacementDiscardsTheOwnerOnlyOnCommit()
    {
        await using DesktopSessionController session = new(ApplicationPreferences.Default);
        await session.CreateProjectAsync(Project("First"));
        var arrangement = session.OpenArrangement();
        session.Execute(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot("Track"));
        var track = session.Project!.PureMidiTracks.Single();
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 100, 400));
        var segment = track.Segments.Single();
        var editor = session.OpenSegment(segment.Id);
        editor.SetTimeRange(10, 20);
        session.SetLoopEnabled(true);
        session.ActiveWorkspace = arrangement;
        arrangement.Selection.Replace(segment.Id);
        Assert.True(arrangement.SetTimeRangeFromObjectSelection());
        editor.ClearTimeRange();
        Assert.Equal(new TickRange(100, 500), session.ProjectLoopRange);
        Assert.Contains("Arrangement", session.LoopToolTip);
        arrangement.ClearTimeRange();
        Assert.False(session.IsLoopEnabled);
        Assert.False(session.CanToggleLoop);
        arrangement.SetTimeRange(1, 2);
        session.SetLoopEnabled(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.OpenProjectAsync("cancelled.midora", cancellationToken: new(true)));
        Assert.True(session.IsLoopEnabled);
        List<string?> changes = [];
        session.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        await session.CreateProjectAsync(Project("Second"));
        Assert.Contains(nameof(session.IsLoopEnabled), changes);
        Assert.False(session.IsLoopEnabled);
        var next = session.OpenArrangement();
        next.SetTimeRange(40, 80);
        session.SetLoopEnabled(true);
        arrangement.SetTimeRange(20, 100);
        Assert.Equal(new TickRange(40, 80), session.ProjectLoopRange);
        await session.CloseProjectAsync();
        Assert.False(session.IsLoopEnabled);
        Assert.False(session.CanToggleLoop);
    }
}
