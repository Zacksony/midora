using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class SegmentStripEditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothEntrancesCropOneAndNeverBorrowTheOtherSelection(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        foreach (var (start, length, offset) in new[] { (10000, 768, 96), (10778, 128, 0), (11000, 192, 0) })
            session.Execute(midi ? CreateMidiSegment(direct.Id, start, length, offset)
                : CreateSegment(logical.Id, start, length, offset));
        MidoraId Id(int n) => midi ? direct.Segments[n].Id : logical.Segments[n].Id;
        var a = Id(1);
        var b = Id(2);
        var c = Id(3);
        session.Execute(midi ? CreateDirectMidiNote(a, 850, 7, 60, 80) : CreateLogicalNote(a, 850, 7, 60, 80));
        var note = midi ? direct.Segments[1].Notes[0].Id : logical.Segments[1].Notes[0].Id;
        var sibling = session.OpenSegment(b);
        var page = session.OpenSegment(a);
        var strip = page.Strip;
        session.SelectWorkspaceObject(page, note);
        Assert.False(strip.IsPresented);
        Assert.Equal(864, strip.Editing!.Owner.LocalEnd);
        Assert.Equal(10778, strip.Editing.Owner.NextStart);
        var grid = new SegmentEditGrid(96, false, null);
        void Apply(SegmentDragPlan plan, long raw) =>
            Assert.True(session.ExecutePreservingWorkspaceSelection(new SegmentStripEditCommand(plan, raw), page).Changed);
        void Check(long length)
        {
            Assert.Same(page, session.ActiveWorkspace);
            Assert.Equal(96 + length, page.RangeEndTick);
            Assert.Equal(length, strip.Editing!.Owner.Length);
            Assert.Equal(note, Assert.Single(page.Selection.Ids));
            Assert.Equal(note, midi ? direct.Segments[1].Notes[0].Id : logical.Segments[1].Notes[0].Id);
            Assert.Equal(10778, midi ? direct.Segments[2].ProjectStartTick : logical.Segments[2].ProjectStartTick);
            Assert.Equal(128, sibling.RangeEndTick);
            if (strip.IsPresented) Assert.Equal(10000 + length, strip.Guide!.Value.End);
        }
        Apply(new(strip.Editing!, grid), -200);
        Check(576);
        session.Undo();
        Check(768);
        strip.Expanded = true;
        strip.Select(b, ModifierKeys.None);
        strip.Select(c, ModifierKeys.Shift);
        Apply(new(strip.Editing!, grid), 15);
        Check(778);
        Assert.True(strip.Selection.IdSet.SetEquals([b, c]));
        session.Undo();
        Check(768);
        Assert.True(strip.Selection.IdSet.SetEquals([b, c]));
        await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
        strip.Select(a, ModifierKeys.None);
        Apply(Drag(strip, a, TimelineItemEditKind.ResizeEnd, 96), 95);
        Check(778);
        session.Undo();
        Apply(Drag(strip, a, TimelineItemEditKind.ResizeStart, 96), 101);
        Assert.Equal(192, page.RangeStartTick);
        Assert.Equal(10096, strip.Editing!.Owner.Start);
        Assert.Equal(864, page.RangeEndTick);
        session.Undo();
        Check(768);
        strip.Expanded = false;
        Apply(new(strip.Editing!, new(1, false, null)), 7);
        Check(775);
        session.Undo();
        Check(768);
        session.Redo();
        Check(775);
        await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
    }

    private static SegmentDragPlan Drag(SegmentStrip strip, MidoraId id, TimelineItemEditKind kind,
        long step = 1, bool copy = false) =>
        SegmentDragPlan.ForStrip(strip.Editing!, new(step, false, null), strip.Snapshot!, strip.SelectionSnapshot,
            id, kind, copy)!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateMoveCopyErasePreserveNotesAndRecordExactAfterSelection(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        MidoraId Id(int n) => midi ? direct.Segments[n].Id : logical.Segments[n].Id;
        var a = Id(0);
        session.Execute(midi ? CreateDirectMidiNote(a, 20, 20, 60, 100) : CreateLogicalNote(a, 20, 20, 60, 100));
        var note = midi ? direct.Segments[0].Notes[0].Id : logical.Segments[0].Notes[0].Id;
        session.Execute(midi ? CreateMidiSegment(direct.Id, 2200, 100) : CreateSegment(logical.Id, 2200, 100));
        var b = Id(1);
        var page = session.OpenSegment(a);
        var strip = page.Strip;
        strip.Expanded = true;
        session.SelectWorkspaceObject(page, note);
        strip.Select(a, ModifierKeys.None);
        void Apply(SegmentStripEditCommand command)
        {
            Assert.True(session.ExecutePreservingWorkspaceSelection(command, page).Changed);
            Assert.Same(page, session.ActiveWorkspace);
            Assert.Equal(note, Assert.Single(page.Selection.Ids));
        }

        SegmentStripEditCommand? Add(long start) =>
            SegmentStripEditCommand.Create(strip.Editing!, strip.Snapshot!, strip.Selection.Revision, start, 384);
        Assert.Null(Add(1919));
        Assert.Null(Add(2200));
        Apply(Add(2000)!);
        Assert.Equal(Id(1), Assert.Single(strip.Selection.Ids));
        Assert.True(strip.Snapshot!.TryGetSegmentWindow(Id(1), out var created));
        Assert.Equal(200, created.Length);
        Apply(SegmentStripEditCommand.Erase(strip.Editing!, strip.Snapshot, strip.Selection.Revision, Id(1))!);
        Assert.Empty(strip.Selection.Ids);
        session.Undo();
        Assert.Equal(created.SegmentId, Assert.Single(strip.Selection.Ids));
        session.Undo();
        Assert.Equal(a, Assert.Single(strip.Selection.Ids));
        strip.Select(b, ModifierKeys.Shift);
        await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
        Apply(new(Drag(strip, b, TimelineItemEditKind.Move, copy: true), 4000));
        var copies = new[] { Id(2), Id(3) };
        Assert.True(strip.Selection.IdSet.SetEquals(copies));
        Assert.NotEqual(note, midi ? direct.Segments[2].Notes[0].Id : logical.Segments[2].Notes[0].Id);
        Assert.True(strip.SelectionSnapshot.MetricsAreComplete);
        session.Undo();
        Assert.True(strip.Selection.IdSet.SetEquals([a, b]));
        session.Redo();
        Assert.True(strip.Selection.IdSet.SetEquals(copies));
        Assert.True(strip.SelectionSnapshot.MetricsAreComplete);
        Apply(new(Drag(strip, Id(2), TimelineItemEditKind.Move), 110));
        await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
        Assert.Equal(4110, midi ? direct.Segments[2].ProjectStartTick : logical.Segments[2].ProjectStartTick);
        Assert.Equal(6310, midi ? direct.Segments[3].ProjectStartTick : logical.Segments[3].ProjectStartTick);
        session.Undo();
        Assert.True(strip.Selection.IdSet.SetEquals(copies));
        Assert.Equal(4000, midi ? direct.Segments[2].ProjectStartTick : logical.Segments[2].ProjectStartTick);
        Assert.Equal(note, Assert.Single(page.Selection.Ids));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultiTrimUpdatesAnAlreadyOpenSiblingAndKeepsHiddenContent(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        foreach (var (start, length) in new[] { (2200, 48), (2450, 300), (2800, 100) })
            session.Execute(midi ? CreateMidiSegment(direct.Id, start, length) : CreateSegment(logical.Id, start, length));
        MidoraId Id(int i) => midi ? direct.Segments[i].Id : logical.Segments[i].Id;
        var (a, b, c) = (Id(0), Id(1), Id(2));
        session.Execute(midi ? CreateDirectMidiNote(c, 192, 48, 60, 80) : CreateLogicalNote(c, 192, 48, 60, 80));
        var note = midi ? direct.Segments[2].Notes[0].Id : logical.Segments[2].Notes[0].Id;
        var sibling = session.OpenSegment(c);
        sibling.Strip.Expanded = true;
        session.SelectWorkspaceObject(sibling, note);
        var page = session.OpenSegment(a);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.Select(b, ModifierKeys.None);
        strip.Select(c, ModifierKeys.Shift);
        void Check(long length, long offset)
        {
            Assert.True(strip.Snapshot!.TryGetSegmentWindow(b, out var small));
            Assert.Equal(48, small.Length);
            Assert.True(strip.Snapshot.TryGetSegmentWindow(c, out var edited));
            Assert.Equal(length, edited.Length);
            Assert.Equal(offset, edited.Offset);
            Assert.Equal(2450 + offset, edited.Start);
            Assert.Same(sibling, session.OpenSegment(c));
            Assert.Equal(edited, sibling.Strip.Editing!.Owner);
            Assert.Equal(offset, sibling.RangeStartTick);
            Assert.Equal(length + offset, sibling.RangeEndTick);
            Assert.Equal(note, Assert.Single(sibling.Selection.Ids));
            Assert.Equal(192, midi ? direct.Segments[2].Notes[0].StartTick : logical.Segments[2].Notes[0].StartTick);
            Assert.Same(page, session.OpenSegment(a));
            Assert.True(strip.Selection.IdSet.SetEquals([b, c]));
        }
        foreach (var kind in new[] { TimelineItemEditKind.ResizeEnd, TimelineItemEditKind.ResizeStart })
        {
            bool left = kind == TimelineItemEditKind.ResizeStart;
            var plan = Drag(strip, b, kind, 96);
            long raw = left ? 192 : -192;
            Assert.Equal(48, plan.Resolve(raw).AnchorLength);
            Assert.True(session.ExecutePreservingWorkspaceSelection(new SegmentStripEditCommand(plan, raw), page).Changed);
            Check(108, left ? 192 : 0);
            await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
            session.Undo();
            Check(300, 0);
            session.Redo();
            Check(108, left ? 192 : 0);
            session.Undo();
            Check(300, 0);
        }
        await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
    }

    [Fact]
    public async Task PreparedGesturesCannotCommitAcrossFocusSelectionRevisionOrNeighbourChanges()
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var track = project.Tracks[0];
        var a = track.Segments[0].Id;
        session.Execute(CreateSegment(track.Id, 2200, 100));
        var b = track.Segments[1].Id;
        var page = session.OpenSegment(a);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.Select(a, ModifierKeys.None);
        long revision = session.Document!.PublicationRevision;
        var copy = new SegmentStripEditCommand(Drag(strip, a, TimelineItemEditKind.Move, copy: true), 6000);
        using var staged = session.PrepareProjectEdit(copy, page, default);
        strip.Select(b, ModifierKeys.Shift);
        Assert.Throws<InvalidOperationException>(() => session.ExecutePreparedPreservingWorkspaceSelection(staged, page));
        var invalid = new SegmentStripEditCommand(Drag(strip, a, TimelineItemEditKind.ResizeEnd), 281);
        Assert.Throws<InvalidOperationException>(() => session.ExecutePreservingWorkspaceSelection(invalid, page));
        var move = new SegmentStripEditCommand(Drag(strip, a, TimelineItemEditKind.Move), 3000);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => session.PrepareProjectEdit(move, page, cancelled.Token));
        session.OpenArrangement();
        Assert.False(move.IsCurrent(session.ActiveWorkspace, revision));
        session.OpenSegment(a);
        Assert.False(move.IsCurrent(page, revision));
        Assert.Equal(revision, session.Document.PublicationRevision);
        var local = new SegmentStripEditCommand(new(strip.Editing!, new(1, false, null)), 400);
        session.Execute(CreateSegment(track.Id, 2000, 20));
        Assert.False(local.IsCurrent(page, session.Document.PublicationRevision));
        Assert.Throws<InvalidOperationException>(() => session.ExecutePreservingWorkspaceSelection(local, page));
        Assert.Equal(1920, track.Segments[0].LengthTicks);
        Assert.Equal(2000, strip.Editing!.Owner.NextStart);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EraseClosesOnlyTheRemovedSegmentAndUndoDoesNotReopenItsPage(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var track = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        var a = midi ? direct.Segments[0].Id : track.Segments[0].Id;
        session.Execute(midi ? CreateMidiSegment(direct.Id, 2500, 100) : CreateSegment(track.Id, 2500, 100));
        var b = midi ? direct.Segments[1].Id : track.Segments[1].Id;
        var sibling = session.OpenSegment(b);
        var page = session.OpenSegment(a);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.SelectAll();
        var command = SegmentStripEditCommand.Erase(strip.Editing!, strip.Snapshot!, strip.Selection.Revision, a)!;
        session.ExecutePreservingWorkspaceSelection(command, page);
        Assert.True(page.IsDisposed);
        Assert.DoesNotContain(page, session.Workspaces);
        Assert.Contains(sibling, session.Workspaces);
        Assert.Null(strip.Editing);
        Assert.Null(strip.Snapshot);
        Assert.Equal(b, midi ? direct.Segments.Single().Id : track.Segments.Single().Id);
        session.Undo();
        Assert.DoesNotContain(session.Workspaces, current => current.Key == page.Key);
        Assert.Equal(a, midi ? direct.Segments[0].Id : track.Segments[0].Id);
        var reopened = session.OpenSegment(a);
        Assert.NotSame(page, reopened);
        Assert.NotNull(reopened.Strip.Editing);
        session.Redo();
        Assert.True(reopened.IsDisposed);
        Assert.False(sibling.IsDisposed);
    }
}
