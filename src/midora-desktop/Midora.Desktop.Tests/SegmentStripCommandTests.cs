using System.Diagnostics;
using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Compiler;
using Midora.Domain;
using Xunit;
using Xunit.Abstractions;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;
using static Midora.Desktop.Tests.SegmentTrackCommandsTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class SegmentStripCommandTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CutAnotherSegmentDeleteUndoTwiceAndRedoTwice(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        foreach (int tick in new[] { 2200, 2600 })
            session.Execute(midi ? CreateMidiSegment(direct.Id, tick, 400, 40) : CreateSegment(logical.Id, tick, 400, 40));
        MidoraId Id(int index) => midi ? direct.Segments[index].Id : logical.Segments[index].Id;
        var a = Id(0);
        var b = Id(1);
        var c = Id(2);
        session.Execute(midi ? CreateDirectMidiNote(a, 100, 24, 50, 95) : CreateLogicalNote(a, 100, 24, 50, 95));
        session.Execute(midi ? CreateDirectMidiNote(c, 120, 85, 60, 68) : CreateLogicalNote(c, 120, 85, 60, 68));
        session.Execute(midi ? CreateDirectMidiNote(c, 141, 30, 67, 88) : CreateLogicalNote(c, 141, 30, 67, 88));
        var lower = midi ? direct.Segments[0].Notes[0].Id : logical.Segments[0].Notes[0].Id;
        var sibling = session.OpenSegment(c);
        var leftNote = midi ? direct.Segments[2].Notes[0].Id : logical.Segments[2].Notes[0].Id;
        var rightNote = midi ? direct.Segments[2].Notes[1].Id : logical.Segments[2].Notes[1].Id;
        sibling.Selection.Add(leftNote);
        sibling.Selection.Add(rightNote);
        var page = session.OpenSegment(a);
        session.SelectWorkspaceObject(page, lower);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.TickSpan = 200;
        strip.StartTick = 0;
        strip.Select(b, ModifierKeys.None);
        strip.Select(c, ModifierKeys.Shift);
        strip.Select(b, ModifierKeys.None, context: true);
        foreach (int invalid in new[] { 0, 1920, 2100, 2200, 2600, 3000, 4000 })
        {
            strip.EditCursorTick = invalid;
            Assert.Null(Target().AtCursor());
        }
        strip.EditCursorTick = 2701;
        SegmentStripTarget Target() => SegmentStripTarget.Capture(strip)!;
        var before = Target();
        Assert.Null(before.AtHit(b, 2600));
        Assert.Null(before.AtHit(b, 2601));
        Assert.Null(before.AtHit(null, 2450));
        Assert.Null(before.AtHit(c, null));
        Assert.Equal(b, before.AtHit(b, 2450)!.Value.Window.SegmentId);
        var split = before.AtCursor()!.Value;
        Assert.Equal("[2600, 3000) · Tick 2701", split.Caption);
        Assert.Equal(c, split.Window.SegmentId);
        Assert.True(session.ExecutePreservingWorkspaceSelection(before.Split(split), page).Changed);
        var right = Id(3);
        Assert.NotEqual(c, right);
        Assert.DoesNotContain(session.Workspaces, w => w.ObjectId == right);
        Assert.Equal(141, sibling.RangeEndTick);
        Assert.Equal(leftNote, Assert.Single(sibling.Selection.Ids));
        Assert.Equal(21, midi ? direct.Segments[2].Notes[0].LengthTicks : logical.Segments[2].Notes[0].LengthTicks);
        Assert.Equal(141, midi ? direct.Segments[3].Notes[0].StartTick : logical.Segments[3].Notes[0].StartTick);
        Assert.Null(Target().AtCursor());
        void Check(params MidoraId[] ids)
        {
            Assert.Equal(c, Id(2));
            Assert.Same(page, session.ActiveWorkspace);
            Assert.True(strip.Selection.IdSet.SetEquals(ids));
            Assert.Equal(lower, Assert.Single(page.Selection.Ids));
        }
        Check(right);
        await AssertCanonicalMatchesFull(session);
        Assert.True(session.ExecutePreservingWorkspaceSelection(Target().Delete(), page).Changed);
        Check();
        strip.EditCursorTick = 2400;
        session.Undo();
        Check(right);
        session.Undo();
        Check(b, c);
        Assert.Equal(before.Primary, strip.Selection.Primary);
        Assert.Equal(440, sibling.RangeEndTick);
        Assert.True(sibling.Selection.IdSet.SetEquals([leftNote, rightNote]));
        await AssertCanonicalMatchesFull(session);
        session.Redo();
        Check(right);
        Assert.Equal(right, Id(3));
        session.Redo();
        Check();
        await AssertCanonicalMatchesFull(session);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CuttingCurrentPagePrunesOnlyRightHandContent(bool midi)
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var m = p.PureMidiTracks[0];
        var l = p.Tracks[0];
        var id = midi ? m.Segments[0].Id : l.Segments[0].Id;
        foreach (long tick in new long[] { 192, 480, 960, 1488 })
            session.Execute(midi ? CreateDirectMidiNote(id, tick, 96, 60, 80) : CreateLogicalNote(id, tick, 96, 60, 80));
        if (midi)
        {
            foreach (long tick in new long[] { 192, 960 })
                session.Execute(CreateDirectMidiChannelEvent(id, tick, DirectMidiChannelEventKind.ControlChange, 11, 100));
        }
        var page = session.OpenSegment(id);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.EditCursorTick = 960;
        MidoraId[] notes = midi ? m.Segments[0].Notes.Select(n => n.Id).ToArray() : l.Segments[0].Notes.Select(n => n.Id).ToArray();
        MidoraId[] events = midi ? m.Segments[0].ChannelEvents.Select(e => e.Id).ToArray() : [];
        var original = notes.Concat(events).ToArray();
        foreach (var item in original) page.Selection.Add(item);
        session.RefreshWorkspaceSelection(page);
        var ticket = SegmentStripTarget.Capture(strip)!;
        Assert.True(session.ExecutePreservingWorkspaceSelection(ticket.Split(ticket.AtCursor()!.Value), page).Changed);
        Assert.Same(page, session.ActiveWorkspace);
        Assert.Equal(id, page.ObjectId);
        Assert.Equal(960, page.RangeEndTick);
        var right = Assert.Single(strip.Selection.Ids);
        Assert.True(page.Selection.IdSet.SetEquals(notes.Take(2).Concat(events.Take(1))),
            $"Expected {2 + events.Take(1).Count()} retained selections; got {page.Selection.Ids.Count}.");
        var opened = session.OpenSegment(right);
        session.OpenSegment(id);
        session.Undo();
        Assert.True(opened.IsDisposed);
        Assert.True(page.Selection.IdSet.SetEquals(original));
        strip.Expanded = false;
        session.Redo();
        Assert.Empty(strip.Selection.Ids);
        strip.Expanded = true;
        Assert.Empty(strip.Selection.Ids);
        Assert.DoesNotContain(session.Workspaces, x => x.ObjectId == right);
        await AssertCanonicalMatchesFull(session);
    }

    [Fact]
    public async Task BoundedMultiSegmentEditPrunesEachOwnersLowerSelectionIndependently()
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        session.Execute(CreateMidiSegment(project.PureMidiTracks[0].Id, 1920, 1920));
        var pages = new List<TimelineWorkspaceViewModel>();
        const int count = 5120;
        var original = new List<CompressedMidoraIdSet>();
        foreach (var id in project.PureMidiTracks[0].Segments.Select(s => s.Id).ToArray())
        {
            var page = session.OpenSegment(id);
            pages.Add(page);
            WorkspaceTimelineSelectionSource source = new(WorkspaceTimelineSelectionKind.DirectMidiNote, id);
            using var edit = new TimelineCreationEditCommand(MainWindow.CreateTimelineGenerationCommand(source,
                new NoteGenerationOptions { MaximumCandidates = count, TickExpression = "=Floor(i/128)", KeyExpression = "=i%128" }, null), source);
            using var staged = session.PrepareProjectEdit(edit, page);
            session.ExecutePreparedPreservingWorkspaceSelection(staged, page);
            Assert.Equal(count, page.Selection.Ids.Count);
            original.Add(page.Selection.SharedIds);
        }
        var active = pages[1];
        active.Strip.Expanded = true;
        active.Strip.SelectAll();
        var target = SegmentStripTarget.Capture(active.Strip)!;
        Assert.Equal(2, target.Ids.Count);
        var change = target.Wrap(TransposeArrangementSegments(target.Ids, 32));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => session.PrepareProjectEdit(change, active, cancelled.Token));
        Check(false);
        session.ExecutePreservingWorkspaceSelection(change, active);
        Check(true);
        session.Undo();
        Check(false);
        session.Redo();
        Check(true);
        await AssertCanonicalMatchesFull(session);

        void Check(bool transposed)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                var segment = project.PureMidiTracks[0].Segments.Single(s => s.Id == pages[i].ObjectId);
                var ids = pages[i].Selection.SharedIds;
                Assert.Equal(transposed ? count * 3 / 4 : count, ids.Count);
                Assert.True(ids.IsSubsetOf(original[i]));
                Assert.True(ids.SetEquals(segment.Notes.Select(n => n.Id)));
            }
        }
    }

    [Fact]
    public async Task CursorSearchIsIndexedAndLateActionsCannotChangeTarget()
    {
        await using var session = await CreateSession();
        var page = session.OpenSegment(session.Project!.Tracks[0].Segments[0].Id);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.EditCursorTick = 200;
        var ticket = SegmentStripTarget.Capture(strip)!;
        var command = ticket.Split(ticket.AtCursor()!.Value);
        using var staged = session.PrepareProjectEdit(command, page, default);
        strip.EditCursorTick = 201;
        Assert.Throws<InvalidOperationException>(() => session.ExecutePreparedPreservingWorkspaceSelection(staged, page));
        strip.SelectAll();
        Assert.False(ticket.IsCurrent(page, session.Document!.PublicationRevision));
        Assert.Single(session.Project.Tracks[0].Segments);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long time = Stopwatch.GetTimestamp();
        int hits = 0;
        for (int i = 0; i < 100000; i++) if (ticket.AtCursor().HasValue) hits++;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        output.WriteLine($"100k interior + target: {Stopwatch.GetElapsedTime(time).TotalMilliseconds:F3} ms, {bytes} B");
        Assert.Equal(100000, hits);
        Assert.InRange(bytes, 0, 4096);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WholeSegmentCommandsMatchArrangementAcrossUndoAndRedo(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        MidoraId Id(int i) => midi ? project.PureMidiTracks[0].Segments[i].Id : project.Tracks[0].Segments[i].Id;
        var a = Id(0);
        session.Execute(midi ? CreateDirectMidiNote(a, 0, 40, 50, 96) : CreateLogicalNote(a, 0, 40, 50, 96));
        var lower = midi ? project.PureMidiTracks[0].Segments[0].Notes[0].Id : project.Tracks[0].Segments[0].Notes[0].Id;
        foreach (int start in new[] { 2200, 2620 })
        {
            session.Execute(midi ? CreateMidiSegment(project.PureMidiTracks[0].Id, start, 300, 40) : CreateSegment(project.Tracks[0].Id, start, 300, 40));
            var id = Id(start == 2200 ? 1 : 2);
            foreach (var (tick, key) in new[] { (0, 45), (55, 65), (221, 115), (400, 50) })
                session.Execute(midi ? CreateDirectMidiNote(id, tick, 15, key, 64, 33) : CreateLogicalNote(id, tick, 15, key, 64));
            if (midi)
                session.Execute(CreateDirectMidiChannelEvent(id, 90, DirectMidiChannelEventKind.ControlChange, 11, 38));
        }
        var (b, c) = (Id(1), Id(2));
        var page = session.OpenSegment(a);
        session.SelectWorkspaceObject(page, lower);
        var strip = page.Strip;
        strip.Expanded = true;
        strip.Select(b, ModifierKeys.None);
        strip.Select(c, ModifierKeys.Shift);
        SegmentStripTarget Target() => SegmentStripTarget.Capture(strip)!;
        var ids = Target().Ids;
        string Read() => string.Join(";", midi
            ? project.PureMidiTracks[0].Segments.Select(s => $"{s.Id}/{s.ProjectStartTick}/{s.ContentOffsetTick}/{s.LengthTicks}:"
                + string.Join(",", s.Notes.Select(n => $"{n.Id}/{n.Key}/{n.NoteOnVelocity}/{n.NoteOffVelocity}/{n.StartTick}/{n.LengthTicks}"))
                + string.Join(",", s.ChannelEvents.Select(e => $"{e.Id}/{e.Tick}/{e.Data1}/{e.Data2}")))
            : project.Tracks[0].Segments.Select(s => $"{s.Id}/{s.ProjectStartTick}/{s.ContentOffsetTick}/{s.LengthTicks}:"
                + string.Join(",", s.Notes.Select(n => $"{n.Id}/{n.Note}/{n.Velocity}/{n.StartTick}/{n.LengthTicks}"))));
        var baseline = Read();

        using var program = BatchEditExpressionProgram.Compile(new Dictionary<BatchEditField, string?>
        {
            [BatchEditField.Velocity] = "+7", [BatchEditField.Gate] = "",
            [BatchEditField.KeyNumber] = "", [BatchEditField.Tick] = ""
        });
        const SegmentSelectionTransformScope content = SegmentSelectionTransformScope.ExposedContentOnly;
        const SegmentSelectionTransformScope both = SegmentSelectionTransformScope.ExposedContentAndSegments;
        Func<IProjectEditCommand>[] transformations =
        [
            () => FlipArrangementSegmentsHorizontal(ids, content), () => FlipArrangementSegmentsHorizontal(ids, both),
            () => FlipArrangementSegmentsVertical(ids), () => ScaleArrangementSegments(ids, 0.75, content),
            () => ScaleArrangementSegments(ids, 0.75, both), () => TransposeArrangementSegments(ids, 24),
            () => BatchEditArrangementSegmentExposedNotes(ids, program)
        ];
        foreach (var make in transformations)
        {
            var control = make();
            output.WriteLine(control.Name);
            Assert.True(session.Execute(control).Changed);
            var expected = Read();
            Assert.NotEqual(baseline, expected);
            session.Undo();
            Assert.Equal(baseline, Read());
            var target = Target();
            Assert.True(session.ExecutePreservingWorkspaceSelection(target.Wrap(make()), page).Changed);
            Assert.Equal(expected, Read());
            Assert.True(strip.Selection.IdSet.SetEquals([b, c]));
            Assert.Equal(lower, Assert.Single(page.Selection.Ids));
            await AssertCanonicalMatchesFull(session);
            session.Undo();
            Assert.Equal(baseline, Read());
            session.Redo();
            Assert.Equal(expected, Read());
            session.Undo();
        }

        var properties = ObjectPropertiesProjection.ReadMultiSelection(project, Target().Properties, default, null);
        Assert.Equal(3, properties.Fields.Count);
        Assert.Null(Target().UpdateProperties(new Dictionary<string, string>()));
        var invalid = Target().UpdateProperties(new Dictionary<string, string> { ["batch.segment.length"] = "500" });
        Assert.Throws<InvalidOperationException>(() => session.ExecutePreservingWorkspaceSelection(invalid!, page));
        Assert.Equal(baseline, Read());
        var valid = Target().UpdateProperties(new Dictionary<string, string> { ["batch.segment.length"] = "222" });
        Assert.True(session.ExecutePreservingWorkspaceSelection(valid!, page).Changed);
        Assert.Equal(222, midi ? project.PureMidiTracks[0].Segments[1].LengthTicks : project.Tracks[0].Segments[1].LengthTicks);
        session.Undo();
        Assert.Equal(baseline, Read());
        strip.EditCursorTick = 6000;
        Assert.True(session.ExecutePreservingWorkspaceSelection(Target().Duplicate(), page).Changed);
        Assert.True(strip.Selection.IdSet.SetEquals([Id(3), Id(4)]));
        Assert.Equal(lower, Assert.Single(page.Selection.Ids));
        session.Undo();
        Assert.Equal(baseline, Read());

        var sibling = session.OpenSegment(b);
        var dropped = midi ? project.PureMidiTracks[0].Segments[1].Notes[2].Id : project.Tracks[0].Segments[1].Notes[2].Id;
        session.SelectWorkspaceObject(sibling, dropped);
        session.OpenSegment(a);
        var command = Target().Wrap(TransposeArrangementSegments(ids, 24));
        Assert.True(session.ExecutePreservingWorkspaceSelection(command, page).Changed);
        Assert.Empty(sibling.Selection.Ids);
        Assert.Equal(lower, Assert.Single(page.Selection.Ids));
        session.Undo();
        Assert.Equal(dropped, Assert.Single(sibling.Selection.Ids));
        Assert.Equal(baseline, Read());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SplitCancellationInSecondPassCannotPublishPartialRootsOrDiscardSelectedNotes(bool midi)
    {
        int count = Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_SPLIT") == "1" ? 1_048_576 : 8192;
        int ticks = count / 128;
        await using var session = await CreateSession();
        var p = session.Project!;
        var doc = session.Document!;
        var id = midi ? p.PureMidiTracks[0].Segments[0].Id : p.Tracks[0].Segments[0].Id;
        var instrument = p.EventInstruments.Single();
        session.Execute(DeleteSubVoice(instrument.Id, instrument.SubVoices[^1].Id, true));
        session.Execute(CreateTemplateNote(instrument.Id, instrument.SubVoices[0].Id, 0, 1, instrument.RootNote, 100));
        session.Execute(midi ? SetMidiSegmentWindow(id, 0, ticks, 0) : SetSegmentWindow(id, 0, ticks, 0));
        var page = session.OpenSegment(id);
        var kind = midi ? WorkspaceTimelineSelectionKind.DirectMidiNote : WorkspaceTimelineSelectionKind.LogicalNote;
        WorkspaceTimelineSelectionSource source = new(kind, id);
        using (var generator = new TimelineCreationEditCommand(MainWindow.CreateTimelineGenerationCommand(source,
            new NoteGenerationOptions { MaximumCandidates = count, TickExpression = "=Floor(i/128)", KeyExpression = "=i%128" }, null), source))
        using (var prepared = session.PrepareProjectEdit(generator, page))
            session.ExecutePreparedPreservingWorkspaceSelection(prepared, page);
        Assert.Equal(count, page.Selection.Ids.Count);
        var compiled = await doc.Compilation.EnsureCurrentCompilationAsync();
        Assert.True(compiled.IsConsumable);
        Assert.Equal(count, compiled.TotalNoteOnEventCount);
        page.Strip.Expanded = true;
        page.Strip.SelectAll();
        page.Strip.EditCursorTick = ticks / 2;
        var target = SegmentStripTarget.Capture(page.Strip)!;
        var cut = target.AtCursor()!.Value;
        var revision = doc.PublicationRevision;
        var next = p.NextStableId;
        var history = doc.History.Count;
        var selected = page.Selection.SharedIds;
        using var cancelled = new CancellationTokenSource();
        var progress = new CancelOnRight(count, cancelled);
        var timer = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            session.PrepareProjectEdit(target.Split(cut), page, cancelled.Token, progress));
        double elapsed = timer.Elapsed.TotalMilliseconds;
        Assert.True(cancelled.IsCancellationRequested);
        Assert.Equal(revision, doc.PublicationRevision);
        Assert.Equal(next, p.NextStableId);
        Assert.Equal(history, doc.History.Count);
        Assert.Same(selected, page.Selection.SharedIds);
        Assert.Same(compiled, await doc.Compilation.EnsureCurrentCompilationAsync());
        Assert.True(target.IsCurrent(page, revision));
        CheckWhole();

        timer.Restart();
        Assert.True(session.ExecutePreservingWorkspaceSelection(target.Split(cut), page).Changed);
        double split = timer.Elapsed.TotalMilliseconds;
        var right = Assert.Single(page.Strip.Selection.Ids);
        Assert.Equal(midi ? p.PureMidiTracks[0].Segments[1].Id : p.Tracks[0].Segments[1].Id, right);
        Assert.Equal(count / 2, page.Selection.Ids.Count);
        Assert.Equal(count / 2, midi ? p.PureMidiTracks[0].Segments[1].Notes.Count : p.Tracks[0].Segments[1].Notes.Count);
        Assert.True(page.Selection.SharedIds.IsSubsetOf(selected));
        Assert.True(page.Selection.IdSet.SetEquals(midi
            ? p.PureMidiTracks[0].Segments[0].Notes.Select(n => n.Id)
            : p.Tracks[0].Segments[0].Notes.Select(n => n.Id)));
        timer.Restart();
        session.Undo();
        double undo = timer.Elapsed.TotalMilliseconds;
        CheckWhole();
        Assert.True(selected.SetEquals(page.Selection.Ids));
        var restored = await doc.Compilation.EnsureCurrentCompilationAsync();
        Assert.Equal(count, restored.TotalNoteOnEventCount);
        output.WriteLine($"TRACK-cancel midi={midi} count={count} cancelledAt={progress.At} cancelMs={elapsed:F2} retryMs={split:F2} undoMs={undo:F2}");

        void CheckWhole()
        {
            Assert.Equal(id, Assert.Single(page.Strip.Selection.Ids));
            Assert.Equal(count, midi ? Assert.Single(p.PureMidiTracks[0].Segments).Notes.Count : Assert.Single(p.Tracks[0].Segments).Notes.Count);
            Assert.Equal(ticks, page.RangeEndTick);
        }
    }

    private sealed class CancelOnRight(int count, CancellationTokenSource cancellation) : IProgress<TimelineEditPreparationProgress>
    {
        public long At { get; private set; }
        public void Report(TimelineEditPreparationProgress progress)
        {
            // Delivery is throttled. The final read checkpoint is guaranteed even on
            // small fixtures; it still precedes the last yield and publication.
            if (progress.Total >= 2L * count && progress.Completed >= count * 7L / 4 &&
                !cancellation.IsCancellationRequested)
            {
                At = progress.Completed;
                cancellation.Cancel();
            }
        }
    }

    [Fact]
    public void DenseLogicalSelectionReconcilesNotesAndLaneIdsInOnePassWithoutScanningForSmallSelections()
    {
        using var p = new MidoraProject(384);
        var track = new LogicalTrack(p) { Name = "Split owner" };
        p.Tracks.Add(track);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
        const int count = 16384;
        var part = new Segment(p) { LengthTicks = count * 8L };
        track.Segments.Add(part);
        var lane = new LogicalParameterLane(p) { ParameterId = p.AllocateStableId() };
        var point = new CurvePoint(p, 0, 60, CurveInterpolation.Step);
        lane.Points.Add(point);
        part.ParameterLanes.Add(lane);
        var notes = new IndexedNotes(count);
        part.Notes.AdoptSource(p, notes);
        var key = WorkspaceKey.ForObject(WorkspaceKind.SegmentEditor, part.Id);
        using var dense = new TimelineWorkspaceViewModel(key, "Segment", TimelineWorkspaceMode.Segment);
        var stale = new MidoraId(1000 + count);
        var valid = CompressedMidoraIdSet.Create(Enumerable.Range(0, count)
            .Where(i => i % 5 != 0).Select(i => new MidoraId(1000 + i)).Append(lane.Id).Append(point.Id));
        dense.Selection.AdoptMaterialized(valid.Append(stale), point.Id);
        notes.Reads = notes.OrdinalLookups = 0;
        dense.Rebuild(p, 1);
        Assert.True(valid.SetEquals(dense.Selection.Ids));
        Assert.Equal(point.Id, dense.Selection.Primary);
        Assert.InRange(notes.OrdinalLookups, 0, 4);
        Assert.InRange(notes.Reads, count, count + 8);

        using var sparse = new TimelineWorkspaceViewModel(key, "Segment", TimelineWorkspaceMode.Segment);
        sparse.Selection.AdoptMaterialized([new(1001), stale], stale);
        notes.Reads = notes.OrdinalLookups = 0;
        sparse.Rebuild(p, 2);
        Assert.Equal(new MidoraId(1001), Assert.Single(sparse.Selection.Ids));
        Assert.Equal(new MidoraId(1001), sparse.Selection.Primary);
        Assert.InRange(notes.Reads, 0, 10);
    }
}
