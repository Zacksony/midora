using System.Diagnostics;
using System.IO;
using System.Reflection;
using Midora.Audio;
using Midora.Compiler;
using Midora.Playback;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;
using Xunit.Abstractions;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class SegmentTrackCommandsTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(16384)]
    [InlineData(1100000)]
    public void RebuildingTrackShellDoesNotResolveOrDiscardAnUnchangedNoteSelection(int count)
    {
        using var p = new MidoraProject(384);
        var track = new LogicalTrack(p) { Name = "Original" };
        p.Tracks.Add(track);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
        var part = new Segment(p) { LengthTicks = count * 8L };
        track.Segments.Add(part);
        var source = new IndexedNotes(count);
        part.Notes.AdoptSource(p, source);
        using var host = new TimelineWorkspaceViewModel(WorkspaceKey.ForObject(WorkspaceKind.SegmentEditor, part.Id),
            "Segment", TimelineWorkspaceMode.Segment);
        host.Rebuild(p, 1);
        var ids = CompressedMidoraIdSet.Create(Enumerable.Range(0, count).Select(i => new MidoraId(1000L + i)));
        host.Selection.AdoptMaterialized(ids, new(1000));
        var materialized = host.Snapshot!.MaterializeSelectionPresentation(ids);
        host.PublishMaterializedSelection(materialized.Metrics, true, materialized.RenderIndex);
        var selection = host.SelectionSnapshot;
        Assert.True(selection.TryGetMetrics(TimelineItemKind.LogicalNote, out var notes));
        Assert.Equal(count, notes.Count);

        // Detached operations swap wrappers and keep the immutable roots, including on Undo.
        using var draft = new MidoraProject(384);
        var moved = new LogicalTrack(draft) { Name = "Changed" };
        draft.Tracks.Add(moved);
        draft.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, moved.Id));
        var copy = new Segment(draft) { LengthTicks = part.LengthTicks };
        Assert.Equal(part.Id, copy.Id);
        copy.Notes.AdoptSnapshot(draft, part.Notes.CreateQuerySnapshot());
        moved.Segments.Add(copy);
        source.Reads = 0;
        var sw = Stopwatch.StartNew();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        host.Rebuild(draft, 2);
        host.RefreshSelectionPresentation();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        output.WriteLine($"TRACK refresh {count} Logical: {sw.Elapsed.TotalMilliseconds:F3} ms, {bytes} B, {source.Reads} reads");
        Assert.Equal(0, source.Reads);
        Assert.Same(selection, host.SelectionSnapshot);
        Assert.Same(ids, host.Selection.SharedIds);
        Assert.Contains("Changed", host.Header);
    }

    [Fact]
    public void RemovingPointsOrReplacingNotesStillRepairsSelectionAndGeometry()
    {
        using var p = new MidoraProject(384);
        var track = new LogicalTrack(p) { Name = "Musical edits" };
        p.Tracks.Add(track);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
        var part = new Segment(p) { LengthTicks = 384 };
        track.Segments.Add(part);
        var note = new LogicalNote(p) { Note = 60, Velocity = 100, StartTick = 120, LengthTicks = 16 };
        part.Notes.Add(note);
        var lane = new LogicalParameterLane(p) { ParameterId = p.AllocateStableId() };
        lane.Points.Add(new(p, 0, 60, CurveInterpolation.Step));
        part.ParameterLanes.Add(lane);
        using var host = new TimelineWorkspaceViewModel(WorkspaceKey.ForObject(WorkspaceKind.SegmentEditor, part.Id),
            "Segment", TimelineWorkspaceMode.Segment);
        void Refresh(int revision)
        {
            host.Rebuild(p, revision);
            host.RefreshSelectionPresentation();
        }
        Refresh(1);
        var pointId = lane.Points[0].Id;
        host.Selection.AdoptMaterialized([note.Id, pointId], pointId);
        Refresh(2);
        Assert.Equal(2, host.SelectionSnapshot.Count);
        lane.Points[0] = new(p, 0, 80, CurveInterpolation.Step);
        Refresh(3);
        Assert.Equal(note.Id, Assert.Single(host.Selection.Ids));
        Assert.Equal(note.Id, host.Selection.Primary);
        Assert.True(host.SelectionSnapshot.TryGetMetrics(TimelineItemKind.LogicalNote, out var before));
        Assert.Equal(120, before.MinimumStartTick);
        note.StartTick = 144;
        Refresh(4);
        Assert.True(host.SelectionSnapshot.TryGetMetrics(TimelineItemKind.LogicalNote, out var moved));
        Assert.Equal(144, moved.MinimumStartTick);
        part.Notes[0] = new(p) { Note = 60, Velocity = 100, StartTick = 144, LengthTicks = 16 };
        Refresh(5);
        Assert.Empty(host.Selection.Ids);
        Assert.Equal(0, host.SelectionSnapshot.Count);
    }

    internal sealed class IndexedNotes(int count) : IIndexedImmutableTimelineValueSource<LogicalNoteSnapshotValue>
    {
        internal int Reads;
        internal int OrdinalLookups;
        private (int Page, LogicalNoteSnapshotValue[] Values) _cache = (-1, []);
        public int Count => count;
        public int PageCapacity => 4096;
        public LogicalNoteSnapshotValue this[int index]
        {
            get
            {
                Interlocked.Increment(ref Reads);
                return new(new(1000L + index), index * 8L, 3, index % 128, 100);
            }
        }
        public bool TryFindOrdinalById(MidoraId id, out int ordinal)
        {
            Interlocked.Increment(ref Reads);
            Interlocked.Increment(ref OrdinalLookups);
            ordinal = (int)(id.Value - 1000);
            return (uint)ordinal < count;
        }
        public ReadOnlyMemory<LogicalNoteSnapshotValue> ReadPage(int pageIndex)
        {
            int start = pageIndex * PageCapacity;
            if (_cache.Page != pageIndex)
                _cache = (pageIndex, Enumerable.Range(start, Math.Min(PageCapacity, count - start)).Select(i => this[i]).ToArray());
            return _cache.Values;
        }
        public IEnumerator<LogicalNoteSnapshotValue> GetEnumerator() =>
            Enumerable.Range(0, count).Select(i => this[i]).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteClosesOnlyAffectedLiveAndUnmaterializedTabsEvenWhenAdjacent(bool logical)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "delete.midora");
            await using (var session = await CreateSession())
            {
                var project = session.Project!;
                var l = project.Tracks[0];
                var m = project.PureMidiTracks[0];
                session.Execute(CreateSegment(l.Id, 1920, 384));
                session.Execute(CreateMidiSegment(m.Id, 1920, 384));
                session.OpenSegment(logical ? m.Segments[0].Id : l.Segments[0].Id);
                session.OpenSegment(logical ? m.Segments[1].Id : l.Segments[1].Id);
                session.OpenSegment(logical ? l.Segments[0].Id : m.Segments[0].Id);
                session.OpenSegment(logical ? l.Segments[1].Id : m.Segments[1].Id);
                await session.SaveProjectAsync(path);
                await session.CloseProjectAsync();
            }

            await using var current = new DesktopSessionController();
            await current.OpenProjectAsync(path);
            var p = current.Project!;
            var active = Assert.IsType<TimelineWorkspaceViewModel>(current.ActiveWorkspace);
            var id = logical ? p.Tracks[0].Id : p.PureMidiTracks[0].Id;
            var hidden = current.Workspaces[^2];
            var unaffected = current.Workspaces[1];
            Assert.IsType<LazyWorkspaceViewModel>(hidden);
            Assert.Equal(id, active.TracksOwnerId);
            Assert.Equal(3, current.Workspaces.OfType<LazyWorkspaceViewModel>().Count());
            var arrangement = current.Workspaces.OfType<TimelineWorkspaceViewModel>().Single(t => t.IsArrangement);
            arrangement.SelectedArrangementTrackId = id;
            current.Execute(logical ? RenameLogicalTrack(id, "New") : RenamePureMidiTrack(id, "New"));
            Assert.Contains("New", hidden.Header);
            Assert.Contains("New", active.Header);
            Assert.Throws<InvalidOperationException>(() => current.Execute(logical ?
                DeleteLogicalTrack(id, false) : DeletePureMidiTrack(id, false)));
            Assert.False(hidden.IsDisposed);
            Assert.False(active.IsDisposed);
            Assert.Same(active, current.ActiveWorkspace);
            var measured = Stopwatch.StartNew();
            current.Execute(logical ? DeleteLogicalTrack(id, true) : DeletePureMidiTrack(id, true));
            Assert.True(active.IsDisposed);
            Assert.True(hidden.IsDisposed);
            Assert.Null(active.EditorState);
            Assert.Empty(active.Selection.Ids);
            Assert.Null(arrangement.SelectedArrangementTrackId);
            output.WriteLine($"TRACK remove {(logical ? "Logical" : "MIDI")} real + lazy: {measured.Elapsed.TotalMilliseconds:F2} ms");
            Assert.Same(unaffected, current.Workspaces[1]);
            Assert.Equal(3, current.Workspaces.Count);
            Assert.Single(current.Workspaces.OfType<LazyWorkspaceViewModel>());
            Assert.NotEqual(active, current.ActiveWorkspace);
            Assert.DoesNotContain(current.Workspaces, w => w.Key == hidden.Key || w.Key == active.Key);
            current.Undo();
            Assert.Contains(id, p.ArrangementTracks.Select(t => t.TrackId));
            Assert.Equal(3, current.Workspaces.Count);
            Assert.DoesNotContain(current.Workspaces, w => w.Key == hidden.Key || w.Key == active.Key);
            current.Redo();
            Assert.Equal(3, current.Workspaces.Count);
            Assert.Same(unaffected, current.Workspaces[1]);
            await current.CloseProjectAsync();
        }
        finally { dir.Delete(recursive: true); }
    }

    internal static async Task AssertCanonicalMatchesFull(DesktopSessionController session)
    {
        var actual = await session.Document!.Compilation.EnsureCurrentCompilationAsync();
        using var compiler = new MidoraCompiler();
        var expected = compiler.CompileFull(session.Project!);
        Assert.True(expected.IsConsumable);
        Assert.True(actual.IsConsumable);
        Assert.Equal(expected.Fingerprint, actual.Fingerprint);
        Assert.Equal(expected.Allocations.ToArray(), actual.Allocations.ToArray());
        Assert.Equal(expected.SmfTracks.ToArray(), actual.SmfTracks.ToArray());
        Assert.Equal(expected.QueryEventPages(expected.StartTick, expected.EndTick).SelectMany(page => page.Items),
            actual.QueryEventPages(actual.StartTick, actual.EndTick).SelectMany(page => page.Items));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovingLastMidiMemberReleasesEmptyRootAndUndoRestoresExactRoute(bool fromArrangement)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var original = project.PureMidiTracks.Single();
        session.Execute(CreateDirectMidiNote(original.Segments[0].Id, 0, 480, 60, 100));
        session.Execute(CreatePureMidiTrackWithNewRoot("Fixed", MidiChannelRootRoutingMode.Fixed, 2, 4));
        var fixedTrack = project.PureMidiTracks.Single(t => t.Name == "Fixed");
        session.Execute(CreateMidiSegment(fixedTrack.Id, 0, 1920));
        session.Execute(CreateDirectMidiNote(fixedTrack.Segments[0].Id, 96, 384, 64, 100));
        var arrangement = session.OpenArrangement();
        var host = fromArrangement ? arrangement : session.OpenSegment(original.Segments[0].Id);
        var sourceNote = original.Segments[0].Notes.Single().Id;
        if (!fromArrangement) session.SelectWorkspaceObject(host, sourceNote);
        await AssertCanonicalMatchesFull(session);
        var roots = project.MidiChannelRoots.Select(r => r.Id).ToArray();
        var originalOrder = project.ArrangementTracks.ToArray();
        foreach (bool targetFixed in new[] { true, false })
        {
            var target = targetFixed ? fixedTrack : original;
            var moving = targetFixed ? original : fixedTrack;
            arrangement.SelectedArrangementTrackId = moving.Id;
            var order = project.ArrangementTracks;
            int Row(MidoraId track) => order.FindIndex(t => t.TrackId == track) + 1;
            var drag = new TimelineLaneHeaderReorderEventArgs(Row(moving.Id), Row(target.Id), true,
                false, false, false) { Rows = host.TrackHeaders.Rows };
            var command = session.PlanTrackDrop(host, drag, _ => throw new InvalidOperationException());
            Assert.NotNull(command);
            session.ExecutePreservingWorkspaceSelection(new SequentialProjectEditCommand(command.Name, [_ => command]), host);
            void Check()
            {
                Assert.Equal(target.MidiChannelRootId, Assert.Single(project.MidiChannelRoots).Id);
                Assert.All(project.PureMidiTracks, t => Assert.Equal(target.MidiChannelRootId, t.MidiChannelRootId));
                Assert.All(host.TrackHeaders.Rows!.ArrangementLanes.Where(l => l.Kind == ArrangementLaneKind.PureMidiTrack),
                    row => Assert.Equal(!targetFixed, row.IsSharedGroup));
                Assert.Equal(moving.Id, host.TrackHeaders.SelectedTrackId);
                Assert.Same(host, session.ActiveWorkspace);
                if (!fromArrangement) Assert.Equal(sourceNote, Assert.Single(host.Selection.Ids));
            }
            Check();
            await AssertCanonicalMatchesFull(session);
            session.Undo();
            Assert.Equal(roots, project.MidiChannelRoots.Select(r => r.Id));
            Assert.Equal(originalOrder, project.ArrangementTracks);
            await AssertCanonicalMatchesFull(session);
            session.Redo();
            Check();
            session.Undo();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SameDropPlanAndHistoryFromAllThreeHosts(int site)
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var first = p.Tracks[0].Id;
        session.Execute(DuplicateLogicalTrackAndShareState(first, "L2"));
        var second = p.Tracks[1].Id;
        session.Execute(CreateLogicalTrackWithNewEventInstrument("Other"));
        var other = p.Tracks[2].Id;
        var arrangement = session.OpenArrangement();
        var host = site switch
        {
            0 => arrangement,
            1 => session.OpenSegment(p.Tracks[0].Segments[0].Id),
            _ => session.OpenSegment(p.PureMidiTracks[0].Segments[0].Id)
        };
        arrangement.SelectedArrangementTrackId = second;
        MidoraId[] Order() => p.ArrangementTracks.Select(t => t.TrackId).ToArray();
        var original = Order();
        var midi = p.PureMidiTracks[0].Id;
        Assert.Equal([first, second, midi, other], original);
        int prompts = 0;
        TimelineLaneHeaderReorderEventArgs Drop(int from, int to, bool join = false, bool whole = false,
            bool after = false, bool detach = false) => new(from, to, join, whole, after, detach)
            { Rows = host.TrackHeaders.Rows };
        void Apply(TimelineLaneHeaderReorderEventArgs drop)
        {
            var command = session.PlanTrackDrop(host, drop, _ => { prompts++; return true; });
            Assert.NotNull(command);
            session.ExecutePreservingWorkspaceSelection(
                new SequentialProjectEditCommand(command.Name, [_ => command]), host);
            Assert.Same(host, session.ActiveWorkspace);
            Assert.Equal(second, host.TrackHeaders.SelectedTrackId);
            Assert.Equal(Array.IndexOf(Order(), second) + 1, arrangement.ActiveLane);
        }
        var old = Drop(1, 2, after: true);
        Apply(old);
        Assert.Equal([second, first, midi, other], Order());
        Assert.Null(session.PlanTrackDrop(host, old, _ => true));
        session.Undo();
        Assert.Equal(original, Order());
        Apply(Drop(2, 2, after: true, detach: true));
        Assert.Equal(original, Order());
        Assert.NotEqual(p.Tracks[0].EventInstrumentUsageId, p.Tracks[1].EventInstrumentUsageId);
        session.Undo();
        Assert.Equal(p.Tracks[0].EventInstrumentUsageId, p.Tracks[1].EventInstrumentUsageId);
        Apply(Drop(1, 3, whole: true, after: true));
        Assert.Equal([midi, first, second, other], Order());
        session.Undo();
        var join = Drop(4, 1, join: true);
        long state = session.Document!.CurrentStateId;
        Assert.Null(session.PlanTrackDrop(host, join, _ => { prompts++; return false; }));
        Assert.Equal(state, session.Document.CurrentStateId);
        Assert.Equal(original, Order());
        Apply(join);
        Assert.Equal(2, prompts);
        Assert.Equal([first, second, other, midi], Order());
        Assert.Equal(2, p.EventInstruments.Count);
        Assert.Single(p.EventInstrumentUsages);
        session.Undo();
        Assert.Equal(original, Order());
        Assert.Equal(2, p.EventInstrumentUsages.Count);
        Assert.Null(session.PlanTrackDrop(host, Drop(3, 1, join: true), _ => true));
        // A modal rebind confirmation must not outlive the originating page.
        Assert.Null(session.PlanTrackDrop(host, Drop(4, 1, join: true), _ =>
        {
            if (host.IsArrangement) session.OpenSegment(p.Tracks[0].Segments[0].Id);
            else session.OpenArrangement();
            return true;
        }));
        Assert.Equal(state, session.Document.CurrentStateId);
        if (host.IsArrangement) session.OpenArrangement();
        else session.OpenSegment(host.ObjectId!.Value);
        if (site != 0)
        {
            host.ShowTracks = false;
            Assert.Null(session.PlanTrackDrop(host, Drop(2, 3), _ => true));
        }
        Assert.Equal(second, host.TrackHeaders.SelectedTrackId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public async Task RejectedMonitoringRevertsTrackAndSharedSwitchesInBothViews(bool group, bool solo, bool batch = false)
    {
        string font = Path.Combine(Path.GetTempPath(), $"midora-monitor-{Guid.NewGuid():N}.sf2");
        using (File.Create(font)) { }
        try
        {
            await using var session = await CreateSession();
            var p = session.Project!;
            var first = p.PureMidiTracks.Single();
            var root = first.MidiChannelRootId;
            session.Execute(CreateDirectMidiNote(first.Segments[0].Id, 0, 480, 60, 100));
            session.Execute(CreatePureMidiTrack(root, "Second"));
            session.Execute(CreatePureMidiTrackWithNewRoot("Other"));
            var other = p.PureMidiTracks.Last();
            session.Execute(CreateMidiSegment(other.Id, 0, 1920));
            session.Execute(CreateDirectMidiNote(other.Segments[0].Id, 0, 480, 64, 100));
            var arrangement = session.OpenArrangement();
            var view = session.OpenSegment(first.Segments[0].Id);
            var context = typeof(DesktopSessionController).GetField("_context",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
            var playback = context.GetType().GetProperty("Playback")!;
            (playback.GetValue(context) as PlaybackController)?.Dispose();
            var compilation = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
            compilation.SetEffectiveSoundFontPath(font);
            await compilation.EnsureCurrentCompilationAsync();
            var fake = new RejectingBackend();
            var controller = new PlaybackController(compilation, fake);
            playback.SetValue(context, controller);
            void Switch(bool enabled)
            {
                if (batch && !enabled) session.ResetAllTrackMonitoringStates();
                else if (batch) session.SetTracksMonitoringState([first.Id, p.PureMidiTracks[1].Id], true, solo);
                else if (group && solo) session.SetSharedGroupSolo(root, enabled);
                else if (group) session.SetSharedGroupMuted(root, enabled);
                else if (solo) session.SetTrackSolo(first.Id, enabled);
                else session.SetTrackMuted(first.Id, enabled);
            }
            controller.Start();
            Assert.True(session.IsPlaybackActive);
            session.Document!.MarkSaveSucceeded();
            var revision = session.Document.PublicationRevision;
            var timeline = arrangement.Snapshot;
            var piano = view.Snapshot;
            var rows = view.TrackHeaders.Rows!;
            var baseline = session.WorkspaceRebuildCount;
            foreach (bool desired in new[] { true, false })
            {
                void Check(bool enabled)
                {
                    Assert.Equal(group && solo && enabled, session.IsSharedGroupSolo(root));
                    Assert.Equal(group && !solo && enabled, session.IsSharedGroupMuted(root));
                    Assert.Equal(!group && solo && enabled, session.IsTrackSolo(first.Id));
                    Assert.Equal(!group && !solo && enabled, session.IsTrackMuted(first.Id));
                    Assert.Same(rows, view.TrackHeaders.Rows);
                    Assert.Same(view.TrackHeaders, arrangement.TrackHeaders);
                    var flags = arrangement.TrackHeaders.Monitoring ?? rows.LaneStates;
                    Assert.Equal(!group && enabled ? solo ? TimelineLaneState.Solo : TimelineLaneState.Muted
                        : TimelineLaneState.None, flags[2]);
                    Assert.Equal(batch && enabled ? flags[2] : TimelineLaneState.None, flags[3]);
                    Assert.Equal(batch && enabled && solo, session.IsTrackSolo(p.PureMidiTracks[1].Id));
                    Assert.Equal(batch && enabled && !solo, session.IsTrackMuted(p.PureMidiTracks[1].Id));
                }
                var shown = arrangement.TrackHeaders.Monitoring;
                fake.Reject = true;
                Assert.Equal("Monitoring failure", Assert.Throws<InvalidOperationException>(() => Switch(desired)).Message);
                Assert.Same(shown, arrangement.TrackHeaders.Monitoring);
                Check(!desired);
                fake.Reject = false;
                Switch(desired);
                Check(desired);
            }
            Assert.Equal(4, fake.Changes);
            Assert.Equal(baseline, session.WorkspaceRebuildCount);
            Assert.Same(timeline, arrangement.Snapshot);
            Assert.Same(piano, view.Snapshot);
            Assert.False(session.Document.IsModified);
            Assert.Equal(revision, session.Document.PublicationRevision);
            controller.Stop();
        }
        finally { File.Delete(font); }
    }

    private sealed class RejectingBackend : IRealtimePlaybackBackend
    {
        public int ActualSampleRate => 48000;
        public long PositionFrames => 0;
        public long RenderPositionFrames => 0;
        public bool IsBuffering => false;
        public bool IsCompleted => false;
        public bool IsFaulted => false;
        public string? FaultDescription => null;
        public bool OutputDeviceSelectionRequired => false;
        public string? OutputDeviceSelectionReason => null;
        public int Prepare() => ActualSampleRate;
        public void Start(MidiRenderPlan plan, string soundFontPath, PlaybackMasterConfiguration master) { }
        public void ApplyMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands)
        {
            Assert.NotEqual(0, commands.Length);
            Changes++;
            if (Reject) throw new InvalidOperationException("Monitoring failure");
        }
        public bool Reject { get; set; }
        public int Changes { get; private set; }
        public void Stop(bool flush) { }
        public void Reset() { }
        public void SelectOutputDevice(string? deviceId) { }
        public void Dispose() { }
    }
}
