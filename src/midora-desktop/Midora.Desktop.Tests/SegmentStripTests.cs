using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Midora.Persistence;
using Xunit;
using Xunit.Abstractions;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class SegmentStripTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CropsBothEditorsAndDoesNotBorrowAnotherCursorOrTracksSelection(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        if (midi)
        {
            session.Execute(ProjectDomainEditCommands.CreateMidiSegment(direct.Id, 10000, 192, 120));
            session.Execute(ProjectDomainEditCommands.CreateMidiSegment(direct.Id, 10192, 10000, 40));
        }
        else
        {
            session.Execute(ProjectDomainEditCommands.CreateSegment(logical.Id, 10000, 192, 120));
            session.Execute(ProjectDomainEditCommands.CreateSegment(logical.Id, 10192, 10000, 40));
        }
        var first = midi ? direct.Segments[1].Id : logical.Segments[1].Id;
        var second = midi ? direct.Segments[2].Id : logical.Segments[2].Id;
        var arrangement = session.OpenArrangement();
        arrangement.EditCursorTick = 19999;
        var editor = session.OpenSegment(first);
        editor.TrackHeaders.SelectedTrackId = midi ? logical.Id : direct.Id;
        session.Document!.MarkSaveSucceeded();
        long revision = session.Document.PublicationRevision;
        editor.EditCursorTick = 320;
        var strip = editor.Strip;
        Assert.False(strip.Expanded);
        Assert.Null(strip.Snapshot);
        strip.Expanded = true;
        Assert.True(strip.IsPresented);
        Assert.Equal(10192, strip.EditCursorTick);
        Assert.Equal(32L * project.TicksPerQuarterNote, arrangement.TickSpan);
        Assert.True(strip.TickSpan >= 32L * project.TicksPerQuarterNote);
        Assert.Equal(Math.Max(strip.StartTick + strip.TickSpan, 20192L + 4L * project.TicksPerQuarterNote),
            strip.TimelineExtentEndTick);
        strip.EditCursorTick = 0;
        strip.RowHeight = new GridLength(120);
        strip.StartTick = 50000;
        editor.SetTimeRange(128, 178);
        editor.UpdatePlaybackCursor(project, 10199);
        Assert.Equal(10199, strip.PlaybackTick);
        Assert.Null(editor.PlaybackCursorTick);
        editor.UpdatePlaybackCursor(project, 10048);
        Assert.Equal(10048, strip.PlaybackTick);
        Assert.Equal(168, editor.PlaybackCursorTick);
        Assert.Equal(0, strip.EditCursorTick);
        Assert.Equal(320, editor.EditCursorTick);
        Assert.Equal(128, editor.TimeRangeStartTick);
        Assert.Equal(178, editor.TimeRangeEndTick);
        var source = strip.Snapshot!;
        Assert.Null(session.NavigateFromStrip(editor, source, first, 10192));
        Assert.Null(session.NavigateFromStrip(editor, source, midi ? logical.Segments[0].Id : direct.Segments[0].Id, null));
        Assert.Same(editor, session.NavigateFromStrip(editor, source, first, 10048));
        Assert.Equal(168, editor.EditCursorTick);
        Assert.Equal(50000, strip.StartTick);
        var target = Assert.IsType<TimelineWorkspaceViewModel>(session.NavigateFromStrip(editor, source, second, 10192));
        Assert.Null(strip.Snapshot);
        Assert.True(target.Strip.Expanded);
        Assert.Equal(40, target.EditCursorTick);
        Assert.Equal(10192, target.Strip.EditCursorTick);
        Assert.Equal(target.Strip.Guide!.Value.LocateStart(target.Strip.TickSpan), target.Strip.StartTick);
        target.EditCursorTick = null;
        target.Strip.TickSpan = 512;
        target.Strip.StartTick = 75000;
        target.Strip.EditCursorTick = 12345;
        target.Strip.Expanded = false;
        target.StartTick = 7421;
        session.NavigateBack();
        Assert.Same(editor, session.ActiveWorkspace);
        Assert.Null(session.NavigateFromStrip(editor, source, second, 10192));
        Assert.Same(target, session.NavigateFromStrip(editor, strip.Snapshot!, second, null));
        Assert.Equal(7421, target.StartTick);
        Assert.Null(target.EditCursorTick);
        Assert.False(target.Strip.Expanded);
        session.NavigateBack();
        Assert.Same(target, session.NavigateFromStrip(editor, strip.Snapshot!, second, 18300));
        Assert.True(target.Strip.IsPresented);
        Assert.Equal(8148, target.EditCursorTick);
        Assert.Equal(12345, target.Strip.EditCursorTick);
        Assert.Equal(512, target.Strip.TickSpan);
        Assert.Equal(target.Strip.Guide!.Value.LocateStart(512), target.Strip.StartTick);
        Assert.InRange(18300, target.Strip.StartTick, target.Strip.StartTick + 511);
        Assert.Equal(19999, arrangement.EditCursorTick);
        session.CloseWorkspace(editor);
        var reopened = session.OpenSegment(first);
        Assert.True(reopened.Strip.Expanded);
        Assert.Equal(50000, reopened.Strip.StartTick);
        Assert.Equal(0, reopened.Strip.EditCursorTick);
        Assert.Equal(120, reopened.Strip.RowHeight.Value);
        Assert.Equal(revision, session.Document.PublicationRevision);
        Assert.False(session.Document.IsModified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocatePianoOnlyCentersTheCurrentCroppedSegmentOnce(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        if (midi) session.Execute(ProjectDomainEditCommands.CreateMidiSegment(direct.Id, 10000, 192, 120));
        else session.Execute(ProjectDomainEditCommands.CreateSegment(logical.Id, 10000, 192, 120));
        var id = midi ? direct.Segments[1].Id : logical.Segments[1].Id;
        var sibling = midi ? direct.Segments[0].Id : logical.Segments[0].Id;
        var editor = session.OpenSegment(id);
        editor.StartTick = 2048;
        editor.TickSpan = 64;
        editor.FirstLane = 31;
        editor.EditCursorTick = 300;
        editor.UpdatePlaybackCursor(project, 10001);
        editor.SetTimeRange(152, 180);
        var strip = editor.Strip;
        strip.LocatePiano();
        Assert.Equal(2048, editor.StartTick);
        strip.Expanded = true;
        strip.Select(sibling, ModifierKeys.None);
        strip.EditCursorTick = 13;
        strip.TickSpan = 96;
        session.Document!.MarkSaveSucceeded();
        long revision = session.Document.PublicationRevision;
        var selection = editor.SelectionSnapshot;
        foreach (var (start, center) in new (long, long)[]
                 { (9904, 120), (9960, 148), (10030, 198), (10150, 291), (10192, 311), (long.MaxValue - 96, 311) })
        {
            strip.StartTick = start;
            strip.LocatePiano();
            Assert.Equal(center - 32, editor.StartTick);
            Assert.Equal((start, 96L, 13L), (strip.StartTick, strip.TickSpan, strip.EditCursorTick!.Value));
            Assert.Equal(sibling, strip.Selection.Primary);
            Assert.Same(selection, editor.SelectionSnapshot);
            Assert.Same(editor, session.ActiveWorkspace);
            Assert.Equal((64L, 31, 300L, 121L), (editor.TickSpan, editor.FirstLane, editor.EditCursorTick, editor.PlaybackCursorTick));
            Assert.Equal((152L, 180L), (editor.TimeRangeStartTick, editor.TimeRangeEndTick));
        }
        strip.StartTick = 0;
        Assert.Equal(279, editor.StartTick);
        editor.TickSpan = 4096;
        strip.LocatePiano();
        Assert.Equal(0, editor.StartTick);
        Assert.Equal(4096, editor.TickSpan);
        Assert.False(session.Document.IsModified);
        Assert.Equal(revision, session.Document.PublicationRevision);
        strip.Expanded = false;
        editor.StartTick = 42;
        strip.LocatePiano();
        Assert.Equal(42, editor.StartTick);
    }

    [Fact]
    public async Task HistoryKeysBothSelectionsAndNeverRevivesPreviousStripLifetime()
    {
        await using var session = await CreateSession();
        var track = session.Project!.Tracks[0];
        session.Execute(ProjectDomainEditCommands.CreateSegment(track.Id, 10000, 192));
        var a = session.OpenSegment(track.Segments[0].Id);
        var strip = a.Strip;
        strip.Expanded = true;
        var one = track.Segments[0].Id;
        var two = track.Segments[1].Id;
        strip.Select(one, ModifierKeys.None);
        strip.Select(two, ModifierKeys.Shift);
        Assert.Equal(one, strip.Selection.Anchor);
        Assert.Equal(two, strip.Selection.Primary);
        long lower = a.Selection.Revision;
        session.ExecutePreservingWorkspaceSelection(ProjectDomainEditCommands.CreateSegment(track.Id, 12000, 192), a);
        strip.Select(two, ModifierKeys.None);
        session.ExecutePreservingWorkspaceSelection(ProjectDomainEditCommands.CreateSegment(track.Id, 13000, 192), a);
        strip.SelectAll();
        Assert.Equal(4, strip.Selection.Ids.Count);
        Assert.Equal(lower, a.Selection.Revision);
        session.Undo();
        Assert.Equal(two, Assert.Single(strip.Selection.Ids));
        session.Undo();
        Assert.Equal(2, strip.Selection.Ids.Count);
        Assert.Equal(one, strip.Selection.Anchor);
        Assert.Equal(two, strip.Selection.Primary);
        session.Redo();
        Assert.Equal(two, Assert.Single(strip.Selection.Ids));
        strip.Expanded = false;
        Assert.Empty(strip.Selection.Ids);
        Assert.Null(strip.Snapshot);
        strip.Expanded = true;
        session.Undo();
        Assert.Empty(strip.Selection.Ids);
        session.CloseWorkspace(a);
        var reopened = session.OpenSegment(one);
        session.Redo();
        Assert.True(reopened.Strip.Expanded);
        Assert.Empty(reopened.Strip.Selection.Ids);
    }

    [Fact]
    public async Task DeletingSiblingPrunesStripAndUndoRestoresItWithoutTouchingNotes()
    {
        await using var session = await CreateSession();
        var track = session.Project!.Tracks[0];
        session.Execute(ProjectDomainEditCommands.CreateSegment(track.Id, 10000, 192));
        var first = track.Segments[0].Id;
        var second = track.Segments[1].Id;
        var a = session.OpenSegment(first);
        var strip = a.Strip;
        strip.Expanded = true;
        strip.Select(first, ModifierKeys.None);
        strip.Select(second, ModifierKeys.Shift);
        var previous = strip.Snapshot!;
        long lower = a.Selection.Revision;
        session.ExecutePreservingWorkspaceSelection(ProjectDomainEditCommands.DeleteSegment(second, false), a);
        Assert.Equal(first, Assert.Single(strip.Selection.Ids));
        Assert.Null(session.NavigateFromStrip(a, previous, second, 10005));
        session.Undo();
        Assert.Equal(2, strip.Selection.Ids.Count);
        Assert.Equal(first, strip.Selection.Anchor);
        Assert.Equal(second, strip.Selection.Primary);
        Assert.True(strip.SelectionSnapshot.MetricsAreComplete);
        Assert.True(strip.Snapshot!.TryGetItem(second, out _));
        session.Redo();
        Assert.Equal(first, Assert.Single(strip.Selection.Ids));
        Assert.Equal(lower, a.Selection.Revision);
    }

    [Fact]
    public void StripBudgetIsOptionalTransferableAndValidatedBeforeReplacingTheRegistry()
    {
        var source = new EditorStateOwner(EditorStateOwnerKind.Segment, new(11));
        var target = new EditorStateOwner(EditorStateOwnerKind.Segment, new(12));
        var strip = new SegmentStripView(true, 96, 1200, 384, 0);
        var view = new EditorLocalView(100, 40, 0);
        using var old = new WorkspaceStateRegistry(192);
        Assert.True(old.SetView(source, view));
        Assert.False(old.SetView(source, view with { Strip = strip }));
        Assert.True(old.TryGetView(source, out var kept));
        Assert.Equal(view, kept);
        using var current = new WorkspaceStateRegistry(256);
        Assert.True(current.SetView(source, view));
        Assert.True(current.SetView(source, view with { Strip = strip }));
        Assert.Equal(256, current.ChargedBytes);
        current.TransferSegmentView(source.Id, target.Id);
        Assert.Equal(256, current.ChargedBytes);
        var snapshot = current.Freeze();
        Assert.True(current.TryRestore(snapshot));
        Assert.False(current.TryRestore(snapshot with
        {
            Views = [new(target, view with { Strip = strip with { StartTick = long.MaxValue } })]
        }));
        Assert.True(current.TryGetView(target, out var saved));
        Assert.Equal(strip, saved.Strip);
        Assert.True(current.SetView(target, view));
        Assert.Equal(192, current.ChargedBytes);
        current.Prune(_ => false);
        Assert.Equal(0, current.ChargedBytes);
    }

    [Fact]
    public async Task ConductorEditUpdatesGlobalAndLocalRulersWithoutRebuildingNotes()
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var a = session.OpenSegment(p.Tracks[0].Segments[0].Id);
        a.Strip.Expanded = true;
        a.Strip.StartTick = 250;
        var b = session.OpenSegment(p.PureMidiTracks[0].Segments[0].Id);
        b.Strip.Expanded = true;
        b.Strip.SelectAll();
        var notes = b.Snapshot;
        long measure = p.TicksPerQuarterNote * 4L;
        session.Execute(ProjectDomainEditCommands.CreateTimeSignature(measure, 3, 4));
        void Check()
        {
            var current = ProjectTimeSignatureMap.GetOrCreate(session.Project!);
            Assert.Same(current, b.EditorSettings.TimeSignatureMap);
            Assert.Same(current, a.EditorSettings.TimeSignatureMap);
            Assert.Same(current, b.LaneEditorSettings.TimeSignatureMap);
            Assert.Same(current, a.LaneEditorSettings.TimeSignatureMap);
            Assert.Same(notes, b.Snapshot);
            var arrangement = session.Workspaces.OfType<TimelineWorkspaceViewModel>().Single(t => t.IsArrangement);
            Assert.True(b.Strip.Snapshot!.ProjectsArrangement(arrangement.Snapshot));
            Assert.Null(a.Strip.Snapshot);
            Assert.Equal(250, a.Strip.StartTick);
            Assert.Single(b.Strip.Selection.Ids);
        }
        Check();
        session.Undo();
        Check();
    }

    [Fact]
    public async Task RepeatedSwitchReleasesInactiveProjectionAndInvalidatesOldTargets()
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var track = project.PureMidiTracks[0];
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 10000, 192));
        var first = track.Segments[0].Id;
        var second = track.Segments[1].Id;
        var a = session.OpenSegment(first);
        a.Strip.Expanded = true;
        a.Strip.StartTick = 128;
        a.Strip.Select(first, ModifierKeys.None);
        var stale = a.Strip.Snapshot!;
        var b = session.OpenSegment(second);
        b.Strip.Expanded = true;
        b.Strip.StartTick = 9600;
        b.Strip.Select(second, ModifierKeys.None);
        session.Document!.MarkSaveSucceeded();
        for (int i = 0; i < 100; i++)
        {
            session.ActiveWorkspace = a;
            Assert.Null(b.Strip.Snapshot);
            Assert.NotNull(a.Strip.Snapshot);
            Assert.Equal(128, a.Strip.StartTick);
            Assert.Equal(first, Assert.Single(a.Strip.Selection.Ids));
            Assert.Null(session.NavigateFromStrip(a, stale, second, 10005));
            session.ActiveWorkspace = b;
            Assert.Null(a.Strip.Snapshot);
            Assert.NotNull(b.Strip.Snapshot);
            Assert.Equal(9600, b.Strip.StartTick);
            Assert.Equal(second, Assert.Single(b.Strip.Selection.Ids));
        }
        Assert.False(session.Document.IsModified);
        var before = b.Strip.Snapshot!;
        session.Execute(ProjectDomainEditCommands.CreateSegment(project.Tracks[0].Id, 15000, 192));
        Assert.NotSame(before, b.Strip.Snapshot);
        Assert.Null(session.NavigateFromStrip(b, before, first, null));
        Assert.Equal(second, Assert.Single(b.Strip.Selection.Ids));
        session.CloseWorkspace(b);
        Assert.Null(b.Strip.Snapshot);
        Assert.Null(b.Strip.Bookmark);
        var registry = session.EditorStates;
        await session.CreateProjectAsync(new NewProjectCreationRequest
        {
            ProjectName = "Fresh", PersistenceMode = NewProjectPersistenceMode.CreateUnsaved
        });
        Assert.True(a.IsDisposed);
        Assert.Null(a.Strip.Snapshot);
        Assert.Null(a.Strip.Bookmark);
        Assert.Equal(0, registry.SubscriberCount);
        Assert.Null(session.NavigateFromStrip(a, stale, second, 10005));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task LazyTargetRestoresOnceThenRespectsExplicitNavigationAndRevealsStripOnlyForDoubleClick(
        bool explicitTick, bool? remembered)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "navigation.midora");
            await using (var session = await CreateSession())
            {
                var track = session.Project!.PureMidiTracks[0];
                session.Execute(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 15000, 50000, 91));
                var target = session.OpenSegment(track.Segments[1].Id);
                target.StartTick = 4040;
                if (remembered is bool visible)
                {
                    target.Strip.Expanded = true;
                    target.Strip.EditCursorTick = 200;
                    target.Strip.StartTick = 118;
                    target.Strip.Expanded = visible;
                }
                session.OpenSegment(track.Segments[0].Id);
                await session.SaveProjectAsync(path);
                await session.CloseProjectAsync();
            }
            await using var opened = new DesktopSessionController();
            await opened.OpenProjectAsync(path);
            var editor = Assert.IsType<TimelineWorkspaceViewModel>(opened.ActiveWorkspace);
            var trackId = editor.TracksOwnerId!.Value;
            var lazy = Assert.Single(opened.Workspaces.OfType<LazyWorkspaceViewModel>());
            var id = lazy.Key.ObjectId!.Value;
            editor.Strip.Expanded = true;
            editor.Strip.Select(id, ModifierKeys.None);
            var original = editor.Strip.Snapshot!;
            var targetView = Assert.IsType<TimelineWorkspaceViewModel>(
                opened.NavigateFromStrip(editor, original, id, explicitTick ? 38000 : null));
            Assert.Equal(lazy.Key, targetView.Key);
            Assert.Equal(trackId, targetView.TracksOwnerId);
            // The menu preserves the restored visibility. A double-click explicitly
            // opens and locates the strip on the page we just materialized.
            Assert.Equal(explicitTick || remembered == true, targetView.Strip.IsPresented);
            Assert.Equal(remembered.HasValue ? 200L : explicitTick ? 38000L : (long?)null, targetView.Strip.EditCursorTick);
            if (!explicitTick && remembered.HasValue) Assert.Equal(118, targetView.Strip.StartTick);
            Assert.Null(editor.Strip.Snapshot);
            if (explicitTick)
            {
                Assert.Equal(23091, targetView.EditCursorTick);
                Assert.Equal(Math.Max(0, 23091 - targetView.TickSpan / 2), targetView.StartTick);
                Assert.Equal(targetView.Strip.Guide!.Value.LocateStart(targetView.Strip.TickSpan), targetView.Strip.StartTick);
            }
            else Assert.Equal(4040, targetView.StartTick);
            targetView.StartTick = 551;
            opened.NavigateBack();
            Assert.Same(editor, opened.ActiveWorkspace);
            Assert.Equal(id, editor.Strip.Selection.Primary);
            Assert.NotSame(original, editor.Strip.Snapshot);
            Assert.Null(opened.NavigateFromStrip(editor, original, id, null));
            opened.NavigateForward();
            Assert.Same(targetView, opened.ActiveWorkspace);
            Assert.Equal(551, targetView.StartTick);
            await opened.CloseProjectAsync();
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, 400_000)]
    [InlineData(false, 1_100_000)]
    [InlineData(true, 400_000)]
    [InlineData(true, 1_100_000)]
    public void OpeningPanningSelectingAndClosingNeverReadLowerSelection(bool midi, int count)
    {
        using var p = new MidoraProject(384);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            MidoraId owner;
            if (midi)
            {
                using var writer = new PureMidiContentPackWriter(Path.Combine(folder.FullName, "notes.mpk"));
                var root = new MidiChannelRoot(p) { Name = "Large" };
                p.MidiChannelRoots.Add(root);
                var track = new PureMidiTrack(p) { MidiChannelRootId = root.Id, Name = "Large" };
                p.PureMidiTracks.Add(track);
                p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
                var segment = new MidiSegment(p) { LengthTicks = count * 8L };
                track.Segments.Add(segment);
                owner = segment.Id;
                for (int i = 0; i < count; ++i)
                    writer.AddNote(owner, new(p.AllocateStableId(), i * 8L, 3, i % 128, 100, 64, i * 2L, i * 2L + 1));
                using var pack = writer.Complete();
                segment.AttachPagedContent(pack.GetSegmentSource(owner));
                Run(() => pack.PageCacheMissCount + pack.PageCacheHitCount);
            }
            else
            {
                var track = new LogicalTrack(p) { Name = "Large" };
                p.Tracks.Add(track);
                p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
                var segment = new Segment(p) { LengthTicks = count * 8L };
                track.Segments.Add(segment);
                owner = segment.Id;
                var source = new SegmentTrackCommandsTests.IndexedNotes(count);
                segment.Notes.AdoptSource(p, source);
                Run(() => source.Reads);
            }

            void Run(Func<long> readCount)
            {
                using var arrangement = new TimelineWorkspaceViewModel(WorkspaceKey.ForType(WorkspaceKind.Arrangement),
                    "Arrangement", TimelineWorkspaceMode.Arrangement);
                arrangement.Rebuild(p, 1);
                using var host = new TimelineWorkspaceViewModel(WorkspaceKey.ForObject(WorkspaceKind.SegmentEditor, owner),
                    "Segment", TimelineWorkspaceMode.Segment);
                host.Strip.Arrangement = arrangement;
                host.Rebuild(p, 1);
                var selection = host.Snapshot!.MaterializeRangeSelection(0, count * 8L, 0, 128, 0, 1, false,
                    new(0, [], null), WorkspaceSelectionRangeMode.Replace);
                Assert.Equal(count, selection.Ids.Count);
                host.Selection.AdoptMaterialized(selection.Ids, selection.Primary, selection.Anchor);
                host.PublishMaterializedSelection(selection.Metrics, true, selection.RenderIndex);
                var snapshot = host.SelectionSnapshot;
                long before = readCount();
                host.Strip.Expanded = true;
                var starts = new int[1024];
                host.Strip.Snapshot!.AccumulateOverviewDensity(host.Strip.TimelineExtentEndTick, starts);
                Assert.Equal(1, starts.Sum());
                Assert.Equal(1, starts[0]);
                Assert.Equal(before, readCount());
                host.Strip.Expanded = false;
                for (int pass = 0; pass < 3; pass++)
                {
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    long time = Stopwatch.GetTimestamp();
                    for (int i = 0; i < 100; i++)
                    {
                        host.Strip.Expanded = true;
                        host.Strip.StartTick = i * 32;
                        host.Strip.SelectAll();
                        host.Strip.LocatePiano();
                        Assert.Equal(owner, host.Strip.Selection.Primary);
                        host.Strip.Expanded = false;
                        Assert.Null(host.Strip.Snapshot);
                    }
                    double ms = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                    bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    output.WriteLine($"TRACK-c {(midi ? "MIDI" : "Logical")} {count}, 100 cycles: {ms:F3} ms, {bytes} B, {readCount() - before} reads");
                    Assert.Equal(before, readCount());
                    var placement = host.Strip.Editing!;
                    var plan = new SegmentDragPlan(placement, new(96, false, null));
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    long begin = Stopwatch.GetTimestamp();
                    long applied = 0;
                    for (int i = 1; i <= 10_000; i++) applied += plan.Resolve(i * 96L).Delta;
                    double duration = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                    allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    Assert.Equal(96L * 5000 * 10001, applied);
                    Assert.Equal(before, readCount());
                    output.WriteLine($"TRACK-d {(midi ? "MIDI" : "Logical")} {count}, 10000 right edges: {duration:F3} ms, {allocated} B, {readCount() - before} reads");
                    Assert.Same(snapshot, host.SelectionSnapshot);
                    Assert.Same(selection.Ids, host.Selection.SharedIds);
                }
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(24, 4, 4)]
    [InlineData(768, 1, 16)]
    [InlineData(384, 4, 4)]
    [InlineData(480, 6, 8)]
    [InlineData(960, 5, 4)]
    [InlineData(32767, 99, 1)]
    public void ArrangementDefaultsToAtLeastEightBarsAndRetainsManualZoomOnRebuild(int tpqn, int n, int d)
    {
        using var project = new MidoraProject(tpqn);
        project.Conductor.TimeSignatures[0] = project.Conductor.TimeSignatures[0] with { Numerator = n, Denominator = d };
        using var view = new TimelineWorkspaceViewModel(WorkspaceKey.ForType(WorkspaceKind.Arrangement),
            "Arrangement", TimelineWorkspaceMode.Arrangement);
        long expected = Math.Max(PianoEditorDefaults.SegmentTickSpan(tpqn), 8L * n * (4L * tpqn / d));
        view.Rebuild(project, 1);
        Assert.Equal(expected, view.TickSpan);
        Assert.Equal(expected, view.EditorSettings.InitialSegmentTimelineSpan(new(0, 8, 0, 8)));
        view.TickSpan = 513;
        view.StartTick = 1001;
        view.Rebuild(project, 2);
        Assert.Equal((1001L, 513L), (view.StartTick, view.TickSpan));
        view.ResetViewport();
        Assert.Equal((0L, expected), (view.StartTick, view.TickSpan));
    }

    [Fact]
    public void StripInitialLocateCoversEightWholeBarsAcrossMeterChangesAndAtEitherLimit()
    {
        const long limit = long.MaxValue;
        var map = new ProjectTimeSignatureMap(384, new ProjectTimeSignaturePoint[]
        {
            new(new(1), 0, 4, 4),
            new(new(2), 9123, 7, 8),
            new(new(3), 38100, 3, 4),
            new(new(4), limit - 12000, 5, 4)
        });
        void Check(SegmentStripGuide guide)
        {
            long span = guide.InitialSpan(map);
            long left = guide.LocateStart(span);
            long right = checked(left + span);
            var first = map.GetBarBounds(left);
            ulong firstFull = first.StartTick == left ? first.Bar : first.Bar + 1;
            Assert.True(map.GetBarBounds(right).Bar >= firstFull + 8,
                $"Too few full bars in [{left}, {right}) for {guide}.");
            Assert.InRange(guide.VisibleStart, left, right);
        }

        Assert.Equal(9123 + 2 * 1344, SegmentStripGuide.EightBarsAround(map, 0));
        foreach (long t in new long[] { 0, 1, 1742, 9122, 9123, 20000, 38099, 38100, limit - 12001, limit - 12000, limit - 1 })
        {
            Check(new(t, t + 1, t, t + 1));
            Check(new(0, limit, t, t + 1));
        }
    }

    [Fact]
    public void GuideClipsOffsetAndSaturatesWithoutLeakingIntoSibling()
    {
        Assert.Equal(new SegmentStripGuide(1000, 1192, 1000, 1000), SegmentStripGuide.Project(1000, 120, 192, 0, 100));
        var tail = SegmentStripGuide.Project(1000, 120, 192, 320, 200);
        Assert.Equal(new SegmentStripGuide(1000, 1192, 1192, 1192), tail);
        Assert.Equal(1160, tail.LocateStart(64));
        Assert.Equal(904, tail.LocateStart(384));
        Assert.Equal(1000, tail.MapEditorTick(null, 120));
        Assert.Equal(1048, tail.MapEditorTick(168, 120));
        const long top = long.MaxValue;
        var extreme = SegmentStripGuide.Project(top - 200, top - 300, 200, top - 180, 2000);
        Assert.Equal(top - 80, extreme.VisibleStart);
        Assert.Equal(top, extreme.VisibleEnd);
        Assert.Equal(top - 160, extreme.LocateStart(160));
        Assert.Equal(top, extreme.MapEditorTick(top, top - 300));
        Assert.Equal(top - 116, extreme.LocatePianoTick(top - 32, top, top - 300));
        Assert.Equal(top - 300, extreme.LocatePianoTick(0, top - 199, top - 300));
        Assert.Equal(top - 1, new SegmentStripGuide(0, 1, 0, 0).LocatePianoTick(0, 16, top - 1));
    }
}
