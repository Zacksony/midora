using System.Diagnostics;
using System.IO;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Midora.Persistence;
using Midora.Playback;
using Xunit;
using Xunit.Abstractions;
using static Midora.Desktop.DesktopSessionController;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class SegmentTrackNavigationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task NavigateMapsBothCropsUsesOneHistoryStepAndPreservesProfileAndSelection()
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var midi = project.PureMidiTracks[0];
        session.Execute(ProjectDomainEditCommands.CreateSegment(logical.Id, 10000, 192, 120));
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(midi.Id, 10024, 96, 40));
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(midi.Id, 10192, 96, 8));
        var arrangement = session.OpenArrangement();
        arrangement.EditCursorTick = 50;
        var b = session.OpenSegment(midi.Segments[1].Id);
        b.ShowTracks = false;
        b.TracksWidth = 349;
        var a = session.OpenSegment(logical.Segments[1].Id);
        Assert.True(a.ShowTracks);
        Assert.Same(a.TrackHeaders, arrangement.TrackHeaders);
        Assert.Same(a.TrackHeaders, b.TrackHeaders);
        a.EditCursorTick = 168;
        session.Document!.MarkSaveSucceeded();
        long revision = session.Document.PublicationRevision;
        Assert.Same(b, session.NavigateFromTracks(a, midi.Id));
        Assert.Equal(64, b.EditCursorTick);
        Assert.Equal(50, arrangement.EditCursorTick);
        Assert.Equal(349, b.TracksWidth);
        Assert.True(b.ShowTracks);
        Assert.False(b.TracksPreferred);
        Assert.Null(session.NavigateFromTracks(a, logical.Id));
        Assert.Same(b, session.NavigateFromTracks(b, midi.Id));
        b.EditCursorTick = 41;
        session.NavigateBack();
        Assert.Same(a, session.ActiveWorkspace);
        session.NavigateForward();
        Assert.Same(b, session.ActiveWorkspace);
        Assert.False(b.ShowTracks);
        Assert.Equal(41, b.EditCursorTick);
        Assert.Same(a, session.NavigateFromTracks(b, logical.Id));
        Assert.Equal(145, a.EditCursorTick);

        a.EditCursorTick = 320;
        var c = Assert.IsType<TimelineWorkspaceViewModel>(session.NavigateFromTracks(a, midi.Id));
        Assert.Equal(midi.Segments[2].Id, c.ObjectId);
        Assert.Equal(8, c.EditCursorTick);
        Assert.False(c.TracksPreferred);
        Assert.True(c.ShowTracks);
        Assert.Equal(349, c.TracksWidth);
        c.ShowTracks = false;
        Assert.False(c.ShowTracks);
        c.ShowTracks = true;
        session.ActiveWorkspace = b;
        Assert.True(b.ShowTracks);
        Assert.Equal(revision, session.Document.PublicationRevision);
        session.ActiveWorkspace = a;
        a.EditCursorTick = 96;
        Assert.Same(b, session.NavigateFromTracks(a, midi.Id));
        Assert.Equal(41, b.EditCursorTick); // P=10000, before the cropped target.
    }

    [Fact]
    public async Task MissRestoresViewportNoCursorFallsBackAndEmptyTracksDoNotNavigate()
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var midi = p.PureMidiTracks[0];
        var logical = p.Tracks[0];
        session.Execute(ProjectDomainEditCommands.CreateSegment(logical.Id, 1920, 20000));
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(midi.Id, 10000, 20000, 10400));
        session.Execute(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot("MIDI"));
        var arrangement = session.OpenArrangement();
        var b = session.OpenSegment(midi.Segments[1].Id);
        b.StartTick = 13000;
        b.EditCursorTick = 13321;
        var a = session.OpenSegment(logical.Segments[1].Id);
        a.EditCursorTick = 7500;
        int count = session.Workspaces.Count;
        Assert.Null(session.NavigateFromTracks(a, p.PureMidiTracks[1].Id));
        Assert.Null(session.NavigateFromTracks(a, logical.Segments[0].Id));
        Assert.Same(a, session.ActiveWorkspace);
        Assert.Equal(count, session.Workspaces.Count);
        Assert.Same(b, session.NavigateFromTracks(a, midi.Id));
        Assert.Equal(13000, b.StartTick);
        Assert.Equal(13321, b.EditCursorTick);
        session.ActiveWorkspace = a;
        a.EditCursorTick = null;
        arrangement.EditCursorTick = 12000;
        Assert.Same(b, session.NavigateFromTracks(a, midi.Id));
        Assert.Equal(12400, b.EditCursorTick);
        Assert.Equal(Math.Max(0, 12400 - b.TickSpan / 2), b.StartTick);
        session.ActiveWorkspace = a;
        arrangement.EditCursorTick = null;
        Assert.Equal(midi.Segments[0].Id, session.NavigateFromTracks(a, midi.Id)!.ObjectId);
        session.ActiveWorkspace = a;
        a.EditCursorTick = 0;
        arrangement.EditCursorTick = 12000;
        Assert.Equal(midi.Segments[0].Id, session.NavigateFromTracks(a, midi.Id)!.ObjectId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReopenedLazyTargetRestoresOnceBeforeExplicitLocation(bool customized)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "tracks.midora");
            await using (var session = await CreateSession())
            {
                var p = session.Project!;
                var b = session.OpenSegment(p.PureMidiTracks[0].Segments[0].Id);
                b.EditCursorTick = 80;
                if (customized)
                {
                    b.ShowTracks = false;
                    b.TracksWidth = 400;
                }
                session.OpenSegment(p.Tracks[0].Segments[0].Id);
                await session.SaveProjectAsync(path);
                await session.CloseProjectAsync();
            }
            await using var reopened = new DesktopSessionController();
            await reopened.OpenProjectAsync(path);
            var source = Assert.IsType<TimelineWorkspaceViewModel>(reopened.ActiveWorkspace);
            var lazy = Assert.Single(reopened.Workspaces.OfType<LazyWorkspaceViewModel>());
            source.EditCursorTick = 781;
            var target = reopened.NavigateFromTracks(source, reopened.Project!.PureMidiTracks[0].Id)!;
            Assert.Equal(lazy.Key, target.Key);
            Assert.True(target.ShowTracks);
            Assert.Equal(!customized, target.TracksPreferred);
            Assert.Equal(customized ? 400 : Presentation.Controls.TimelineSurface.ArrangementLaneHeaderWidth, target.TracksWidth);
            Assert.Equal(781, target.EditCursorTick);
            target.EditCursorTick = 782;
            reopened.NavigateBack();
            Assert.Equal(!customized, target.ShowTracks);
            reopened.NavigateForward();
            Assert.Same(target, reopened.ActiveWorkspace);
            Assert.Equal(782, target.EditCursorTick);
            await reopened.CloseProjectAsync();
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task SourceCheckboxEditsManualListWithoutLosingOpacityOrChoosingAnImplicitNeighbor()
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        session.Execute(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot("MIDI"));
        var a = session.OpenSegment(p.Tracks[0].Segments[0].Id);
        var b = p.PureMidiTracks[0].Id;
        var c = p.PureMidiTracks[1].Id;
        session.Document!.MarkSaveSucceeded();
        long revision = session.Document.PublicationRevision;
        session.SetTrackOnion(new(p.Tracks[0].Id, false, .45, [c]));
        Assert.True(a.TrackIndicators.IsChecked(c));
        Assert.False(a.TrackIndicators.IsShown(c));
        session.ShowAdjacentOnionSource(a, previous: false);
        Assert.True(a.TrackIndicators.IsShown(b));
        Assert.False(a.TrackIndicators.IsChecked(b));
        Assert.True(a.TrackIndicators.IsChecked(c));
        session.ToggleTrackSource(a, p.Tracks[0].Id);
        Assert.Equal(OnionSourceMode.Next, session.GetOnionControls(a)!.SourceMode);
        session.ToggleTrackSource(a, b);
        Assert.True(a.TrackIndicators.IsShown(b));
        Assert.True(a.TrackIndicators.IsShown(c));
        Assert.Equal(OnionSourceMode.Custom, session.GetOnionControls(a)!.SourceMode);
        session.ToggleTrackSource(a, c);
        session.SetOnionEnabled(a, false);
        session.ToggleTrackSource(a, b);
        var state = session.GetOnionControls(a)!;
        Assert.Empty(state.Sources);
        Assert.True(state.Enabled);
        Assert.Equal(.45, state.Opacity);
        Assert.False(a.TrackIndicators.IsShown(b));
        Assert.Equal(revision, session.Document.PublicationRevision);
    }

    [Fact]
    public async Task RepeatedNavigationDoesNotAccumulateTabsOrSubscriptionsOrCarryStateToNextProject()
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var registry = session.EditorStates;
        var arrangement = session.OpenArrangement();
        var source = session.OpenSegment(p.Tracks[0].Segments[0].Id);
        var destination = p.PureMidiTracks[0].Id;
        var rows = source.TrackHeaders.Rows;
        var snapshot = source.Snapshot;
        int subscribers = registry.SubscriberCount;
        long revision = session.Document!.PublicationRevision;
        int open = session.Workspaces.Count;
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++)
        {
            source.ShowTracks = false;
            source.ShowTracks = true;
            var next = Assert.IsType<TimelineWorkspaceViewModel>(session.NavigateFromTracks(source, destination));
            next.ShowTracks = false;
            Assert.Same(source, session.NavigateFromTracks(next, p.Tracks[0].Id));
            session.CloseWorkspace(next);
            Assert.True(next.IsDisposed);
            Assert.Equal(open, session.Workspaces.Count);
            Assert.Equal(subscribers, registry.SubscriberCount);
            Assert.Same(rows, source.TrackHeaders.Rows);
            Assert.Same(snapshot, source.Snapshot);
        }
        output.WriteLine($"TRACK 100 round trips with reopen+close: {timer.Elapsed.TotalMilliseconds:F2} ms");
        Assert.Equal(revision, session.Document.PublicationRevision);
        arrangement.SelectedArrangementTrackId = destination;
        await session.CreateProjectAsync(new NewProjectCreationRequest
        {
            ProjectName = "Fresh", PersistenceMode = NewProjectPersistenceMode.CreateUnsaved
        });
        Assert.True(source.IsDisposed);
        Assert.Equal(0, registry.SubscriberCount);
        Assert.Null(session.NavigateFromTracks(source, destination));
        var fresh = session.OpenArrangement();
        Assert.NotSame(source.TrackHeaders, fresh.TrackHeaders);
        Assert.Null(fresh.SelectedArrangementTrackId);
        Assert.Single(fresh.TrackHeaders.Rows!.ArrangementLanes);
    }

    [Fact]
    public async Task HeaderChangesPropagateToUnrelatedSegmentAndRemovedRowCannotBecomeAnotherTrack()
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var arrangement = session.OpenArrangement();
        var a = session.OpenSegment(p.Tracks[0].Segments[0].Id);
        var midi = p.PureMidiTracks[0].Id;
        arrangement.SelectedArrangementTrackId = midi;
        session.Execute(ProjectDomainEditCommands.RenamePureMidiTrack(midi, "Logical"));
        Assert.Equal("Logical", a.TrackHeaders.Rows!.LaneLabels[2]);
        session.Execute(ProjectDomainEditCommands.DuplicateLogicalTrackAndShareState(p.Tracks[0].Id, "Logical"));
        var rows = a.TrackHeaders.Rows!;
        Assert.True(rows.ArrangementLanes[1].IsSharedGroupStart);
        Assert.True(rows.ArrangementLanes[2].IsSharedGroupEnd);
        Assert.Equal(midi, rows.ArrangementLanes[3].ObjectId);
        Assert.Equal(midi, a.TrackHeaders.SelectedTrackId);
        Assert.Equal(p.Tracks[0].Id, a.TracksOwnerId);
        session.Undo();
        Assert.False(a.TrackHeaders.Rows!.ArrangementLanes[1].IsSharedGroup);
        Assert.Equal(midi, a.TrackHeaders.Rows.ArrangementLanes[2].ObjectId);
    }

    [Fact]
    public void IntervalResolutionMatchesOrderedReferenceForUnsortedTenThousandAndExtremeTicks()
    {
        var p = new MidoraProject(192);
        var track = new LogicalTrack(p) { Name = "Intervals" };
        p.Tracks.Add(track);
        var sorted = Enumerable.Range(0, 10000).Select(i => new Segment(p)
        {
            ProjectStartTick = 100 + 200L * i, LengthTicks = 100, ContentOffsetTick = i
        }).ToList();
        sorted.Add(new(p) { ProjectStartTick = long.MaxValue - 2, LengthTicks = 1 });
        sorted.Add(new(p) { ProjectStartTick = long.MaxValue - 1, LengthTicks = 1, ContentOffsetTick = long.MaxValue - 1 });
        foreach (var s in sorted.AsEnumerable().Reverse()) track.Segments.Add(s);
        foreach (long t in new long[] { 0, 100, 199, 200, 250, 251, 300, 400, long.MaxValue - 2, long.MaxValue - 1, long.MaxValue }
            .Concat(Enumerable.Range(0, 100).Select(i => i * 21001L)))
        {
            var previous = sorted.LastOrDefault(s => s.ProjectStartTick <= t);
            var next = sorted.FirstOrDefault(s => s.ProjectStartTick > t);
            bool hit = previous != null && t < previous.ProjectStartTick + previous.LengthTicks;
            var expected = previous == null || next != null && t - (previous.ProjectStartTick + previous.LengthTicks) > next.ProjectStartTick - t
                ? next! : previous;
            var actual = FindTrackDestination(p, track.Id, t);
            Assert.Equal(new SegmentDestination(expected.Id, hit ? expected.ContentOffsetTick + (t - expected.ProjectStartTick) : null), actual);
        }
    }

    [Theory]
    [InlineData(50)]
    [InlineData(200)]
    [InlineData(400)]
    public void HeaderProjectionAndRangeLookupNeverReadPagedNotes(int count)
    {
        using MidoraProject p = new(192);
        MidiChannelRoot root = new(p) { Name = "Shared port", RoutingMode = MidiChannelRootRoutingMode.Fixed };
        p.MidiChannelRoots.Add(root);
        for (int i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                var logical = new LogicalTrack(p) { Name = "Same name" };
                p.Tracks.Add(logical);
                p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, logical.Id));
            }
            else
            {
                var midi = new PureMidiTrack(p) { Name = "Same name", MidiChannelRootId = root.Id };
                p.PureMidiTracks.Add(midi);
                p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, midi.Id));
            }
        }
        var last = p.PureMidiTracks[^1];
        var first = new MidiSegment(p) { LengthTicks = 50000 };
        last.Segments.Add(first);
        for (int i = 1; i < 10000; i++)
            last.Segments.Add(new(p) { ProjectStartTick = 50000L + i * 20L, LengthTicks = 10 });
        using var arrangement = new TimelineWorkspaceViewModel(WorkspaceKey.ForType(WorkspaceKind.Arrangement),
            "Arrangement", TimelineWorkspaceMode.Arrangement);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using PureMidiContentPackWriter writer = new(Path.Combine(directory.FullName, "paging.mpk"));
            for (int i = 0; i < 50000; i++)
                writer.AddNote(first.Id, new(p.AllocateStableId(), i, 1, i % 128, 100, 64, 2L * i, 2L * i + 1));
            using var pack = writer.Complete();
            first.AttachPagedContent(pack.GetSegmentSource(first.Id));
            var start = (pack.PageCacheHitCount, pack.PageCacheMissCount, pack.DecodedCacheByteCount);
            var cold = Stopwatch.GetTimestamp();
            var rows = arrangement.BuildTrackHeaders(p);
            double elapsed = Stopwatch.GetElapsedTime(cold).TotalMilliseconds;
            Assert.Equal(count + 1, rows.ArrangementLanes.Count);
            Assert.Equal(ArrangementLaneKind.Conductor, rows.ArrangementLanes[0].Kind);
            Assert.Equal(p.ArrangementTracks.Select(r => r.TrackId), rows.ArrangementLanes.Skip(1).Select(r => r.ObjectId!.Value));
            Assert.All(rows.ArrangementLanes, row => Assert.False(row.IsSharedGroup));
            Assert.Contains("Unbound", rows.LaneSecondaryLabels[1]);
            Assert.Equal(first.Id, FindTrackDestination(p, last.Id, 0)!.Value.Id);
            output.WriteLine($"TRACK cold rows {count}: {elapsed:F3} ms");
            for (int round = 0; round < 3; round++)
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long time = Stopwatch.GetTimestamp();
                for (int j = 0; j < 20; j++) rows = arrangement.BuildTrackHeaders(p);
                var ms = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                output.WriteLine($"TRACK rows {count}: {ms/20:F3} ms, {bytes/20} B");
                time = Stopwatch.GetTimestamp();
                bytes = GC.GetAllocatedBytesForCurrentThread();
                SegmentDestination? result = null;
                for (int j = 0; j < 100; j++) result = FindTrackDestination(p, last.Id, 50012 + j * 20);
                ms = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Assert.Equal(last.Segments[99].Id, result!.Value.Id);
                output.WriteLine($"TRACK seek {count}: {ms/100:F3} ms, {bytes/100} B");
            }
            Assert.Equal(start, (pack.PageCacheHitCount, pack.PageCacheMissCount, pack.DecodedCacheByteCount));
            long before = Stopwatch.GetTimestamp();
            var layers = OnionPresentation.CaptureTracks(p, new HashSet<MidoraId> { last.Id });
            output.WriteLine($"TRACK onion {count}: {Stopwatch.GetElapsedTime(before).TotalMilliseconds:F3} ms");
            Assert.Equal(last.Id, Assert.Single(layers).Id);
            // Include an actual Arrangement shell and its shared 10k-interval projection.
            // Construction of existing preview providers is outside the timed strip work.
            arrangement.Rebuild(p, 1);
            var parent = arrangement.Snapshot!;
            var pages = (pack.PageCacheHitCount, pack.PageCacheMissCount, pack.DecodedCacheByteCount);
            List<TimelineRenderItem> visible = new(8);
            for (int round = 0; round < 3; ++round)
            {
                long time = Stopwatch.GetTimestamp();
                var strip = parent.ProjectSegmentStrip(last.Id, first.Id)!;
                double create = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                Assert.Equal(10000, strip.TotalItemCount);
                Assert.Same(parent.SegmentPreviews[first.Id], strip.SegmentPreviews[first.Id]);
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                time = Stopwatch.GetTimestamp();
                bool correct = true;
                for (int i = 0; i < 2000; i++)
                {
                    int j = 1 + i * 4999 % 9993;
                    long tick = 50000 + j * 20;
                    visible.Clear();
                    correct &= strip.TryQueryIntoCached(tick, tick + 100, 0, 1, visible)
                        && visible.Count == 5 && visible[0].Id == last.Segments[j].Id && visible[0].Lane == 0
                        && visible[^1].Id == last.Segments[j + 4].Id;
                }
                double us = Stopwatch.GetElapsedTime(time).TotalMicroseconds;
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Assert.True(correct);
                output.WriteLine($"TRACK-c strip {count}: create {create:F3} ms, visible {us/2000:F3} us, {bytes} B / 2000");

                // The blue cursor may point far outside the current viewport.
                // Seams and holes are not nearest-neighbour navigation.
                bytes = GC.GetAllocatedBytesForCurrentThread();
                time = Stopwatch.GetTimestamp();
                for (int i = 0; i < 10_000; i++)
                {
                    int j = 1 + i * 4999 % 9999;
                    long tick = 50000 + j * 20;
                    correct &= strip.TryGetStripInterior(tick + 7, out var hit) && hit == last.Segments[j].Id
                        && !strip.TryGetStripInterior(tick, out _) && !strip.TryGetStripInterior(tick + 10, out _)
                        && !strip.TryGetStripInterior(tick + 15, out _);
                }
                us = Stopwatch.GetElapsedTime(time).TotalMicroseconds;
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Assert.True(correct);
                Assert.InRange(bytes, 0, 4096);
                output.WriteLine($"TRACK-e cut {count}: {us / 40000:F3} us, {bytes} B / 40000");
            }
            var source = parent.ProjectSegmentStrip(last.Id, first.Id)!;
            Assert.True(source.TryGetSegmentWindow(first.Id, out var owner));
            var context = new SegmentEditContext(1, last.Id, true, owner);
            foreach (int stride in new[] { 1, 2 })
            {
                var ids = last.Segments.Where((_, i) => i % stride == 0).Select(v => v.Id).ToArray();
                var selection = new TimelineSelectionSnapshot(1, ids, first.Id);
                var begin = Stopwatch.GetTimestamp();
                var plan = SegmentDragPlan.ForStrip(context, new(1, false, null), source, selection, first.Id,
                    Presentation.Controls.TimelineItemEditKind.Move, false)!;
                var ms = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                bool valid = true;
                begin = Stopwatch.GetTimestamp();
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                for (int k = 0; k < 128; k++)
                {
                    long delta = stride == 1 ? k + 1 : 250_000 + k;
                    var edit = plan.Resolve(delta);
                    valid &= edit.IsValid && edit.Delta == delta;
                }
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                double us = Stopwatch.GetElapsedTime(begin).TotalMicroseconds;
                Assert.True(valid);
                Assert.Equal(stride == 1, plan.Resolve(21).IsValid);
                output.WriteLine($"TRACK-d drag {count}/{ids.Length}: down {ms:F3} ms, step {us/128:F3} us, {bytes} B / 128");
            }
            Assert.Equal(pages, (pack.PageCacheHitCount, pack.PageCacheMissCount, pack.DecodedCacheByteCount));
        }
        finally { directory.Delete(recursive: true); }
    }
}
