using System.IO;
using Midora.CoordinationProbe;
using static Midora.Desktop.Tests.SegmentTrackCommandsTests;
using System.Windows.Input;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using Site = Midora.Desktop.MusicCommandContext.Site;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    private static MusicCommandContext StripRequest(DesktopSessionController session) =>
        MusicCommandContext.For(session.Document, session.ActiveWorkspace, Site.SegmentStrip)!.Value;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StripClipboardUsesOnlyItsOwnTrackSelectionAndUnsnappedPlacement(bool midi, bool here)
    {
        using var store = new PrivateSlot();
        await using var session = await CreateSession();
        var logical = session.Project!.Tracks.Single();
        var direct = session.Project.PureMidiTracks.Single();
        // The staged clipboard transaction may replace the project root. Read post-commit tracks from the live project.
        var track = midi ? direct.Id : logical.Id;
        foreach (int start in new[] { 2100, 2624 })
            session.Execute(midi ? CreateMidiSegment(track, start, 300, 40) : CreateSegment(track, start, 300, 40));
        MidoraId Id(int i) => midi ? session.Project!.PureMidiTracks.Single().Segments[i].Id : session.Project!.Tracks.Single().Segments[i].Id;
        long[] Starts() => (midi ? session.Project!.PureMidiTracks.Single().Segments.Select(s => s.ProjectStartTick) :
            session.Project!.Tracks.Single().Segments.Select(s => s.ProjectStartTick)).ToArray();
        var (a, b, c) = (Id(0), Id(1), Id(2));
        session.Execute(midi ? CreateDirectMidiNote(a, 4, 30, 58, 50) : CreateLogicalNote(a, 4, 30, 58, 50));
        var note = midi ? direct.Segments[0].Notes[0].Id : logical.Segments[0].Notes[0].Id;
        var page = session.OpenSegment(a);
        session.SelectWorkspaceObject(page, note);
        var exchange = new Exchange(session, store.Slot);
        page.TrackHeaders.SelectedTrackId = midi ? logical.Id : direct.Id;
        page.EditCursorTick = 37;
        var strip = page.Strip;
        strip.Expanded = true;
        strip.EditCursorTick = 3840;
        strip.Select(b, ModifierKeys.None);
        strip.Select(c, ModifierKeys.Shift);
        var request = StripRequest(session);
        Assert.Equal(3840, request.Tick);
        Assert.True(request.Copy(session.Document!, page, false, true, out var source).Allowed);
        Assert.Equal(c, source.Owner);
        Assert.Equal(track, source.StripTrack);
        Assert.False(request.Copy(session.Document!, page, true, true, out _).Allowed);
        await exchange.Copy(request);
        var current = store.Slot.Query();
        Assert.True(store.Slot.CheckStripSource(current).Allowed);
        Assert.False(request.Paste(session.Document!, current, true, out _).Allowed);
        long target = here ? 4997 : 3840;
        await exchange.Paste(request with { Tick = target });
        var copies = new[] { Id(3), Id(4) };
        Assert.True(store.Slot.Clear(current));
        void Check(bool pasted)
        {
            Assert.Same(page, session.ActiveWorkspace);
            Assert.Equal(note, Assert.Single(page.Selection.Ids));
            Assert.Equal(37, page.EditCursorTick);
            Assert.Equal(3840, strip.EditCursorTick);
            Assert.Equal(pasted ? new long[] { 0, 2100, 2624, target, target + 524 } : [0, 2100, 2624], Starts());
            Assert.True(strip.Selection.IdSet.SetEquals(pasted ? copies : [b, c]));
            Assert.True(strip.SelectionSnapshot.MetricsAreComplete);
            Assert.Single(midi ? session.Project!.Tracks.Single().Segments.Select(x => x.Id) : session.Project!.PureMidiTracks.Single().Segments.Select(x => x.Id));
        }
        Check(true);
        session.Undo();
        Check(false);
        session.Redo();
        Check(true);
        await exchange.Copy(StripRequest(session), cut: true);
        Assert.Empty(strip.Selection.Ids);
        Assert.Equal(note, Assert.Single(page.Selection.Ids));
        session.Undo();
        Check(true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StripClipboardRejectsSeparatedSegmentsFromDifferentRowsEvenWithSharedState(bool midi)
    {
        using var storage = new PrivateSlot();
        await using var s = await CreateSession();
        var project = s.Project!;
        if (midi)
        {
            var midiTrack = project.PureMidiTracks[0];
            s.Execute(CreatePureMidiTrack(project.MidiChannelRoots.Single().Id, midiTrack.Name));
            s.Execute(CreateMidiSegment(project.PureMidiTracks[1].Id, 4000, 900));
        }
        else
        {
            s.Execute(CreateLogicalTrack(project.Tracks[0].Name, project.EventInstruments[0].Id));
            s.Execute(ShareLogicalTrackUsageWith(project.Tracks[1].Id, project.Tracks[0].Id));
            s.Execute(CreateSegment(project.Tracks[1].Id, 4000, 900));
        }
        MidoraId Id(int i) => midi ? project.PureMidiTracks[i].Segments.Single().Id : project.Tracks[i].Segments.Single().Id;
        var arrangement = s.OpenArrangement();
        arrangement.Selection.Replace(Id(0));
        arrangement.Selection.Add(Id(1));
        var exchange = new Exchange(s, storage.Slot);
        var request = MusicCommandContext.For(s.Document, arrangement, Site.Arrangement)!.Value;
        await exchange.Copy(request);
        var current = storage.Slot.Query();
        Assert.Equal(MusicArrangement.StripOnly, storage.Slot.CheckStripSource(current).Reason);
        var page = s.OpenSegment(Id(0));
        page.Strip.Expanded = true;
        page.Strip.Select(Id(0), ModifierKeys.None);
        page.Strip.EditCursorTick = 9000;
        var target = StripRequest(s);
        int history = s.Document!.History.Count;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.Paste(target));
        Assert.Equal(MusicArrangement.StripOnly, error.Message);
        Assert.Equal(history, s.Document.History.Count);
        Assert.Equal(Id(0), Assert.Single(page.Strip.Selection.Ids));
        var source = target.Fixed with { Owner = Id(0) };
        var malicious = new MusicCopyRequest(s.Document, source, CompressedMidoraIdSet.Create([Id(0), Id(1)]), true);
        Assert.Throws<InvalidOperationException>(() => malicious.Publish(storage.Slot));
        Assert.Equal(current, storage.Slot.Query());
        Assert.Equal(history, s.Document.History.Count);
        var normal = request with { Tick = 9000 };
        Assert.True(normal.Paste(s.Document, current, false, out _).Allowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StripClipboardAcrossProjectsReviewsLossAndRechecksFrozenDestination(bool ticks)
    {
        var mode = ticks ? MusicTimingMode.KeepTicks : MusicTimingMode.PreserveBeats;
        using var storage = new PrivateSlot();
        var root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var a = new DesktopSessionController();
        await using var c = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
        await c.OpenProjectAsync(Path.Combine(root, "C-960.midora"));
        var src = new Exchange(a, storage.Slot);
        var slot = new MusicSlot(storage.Paths);
        var dst = new Exchange(c, slot);
        var logical = a.OpenSegment(a.Project!.Tracks.Single().Segments[0].Id);
        logical.Strip.Expanded = true;
        logical.Strip.SelectAll();
        Assert.NotEmpty(a.Project.Tracks.Single().Segments[0].ParameterLanes);
        await src.Copy(StripRequest(a));
        Assert.True(slot.CheckStripSource(slot.Query()).Allowed);
        Assert.Throws<OperationCanceledException>(() => slot.CheckStripSource(slot.Query(), new CancellationToken(true)));
        var origin = a.OpenSegment(a.Project!.PureMidiTracks.Single().Segments[0].Id);
        var target = c.OpenSegment(c.Project!.Tracks.Single().Segments[0].Id);
        origin.Strip.Expanded = target.Strip.Expanded = true;
        origin.Strip.SelectAll();
        target.Strip.SelectAll();
        target.Strip.EditCursorTick = 4501;
        var from = StripRequest(a);
        await src.Copy(from);
        var observed = slot.Query();
        var to = StripRequest(c);
        int calls = 0, history = c.Document!.History.Count;
        Func<bool> answer = () => false;
        bool Review(bool loss)
        {
            Assert.True(loss);
            calls++;
            return answer();
        }
        var prompts = new MusicPrompts(_ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
            q => Review(q.Losses.HasLoss), q => Review(q.Losses.HasLoss));
        void NoChange()
        {
            Assert.Equal(history, c.Document!.History.Count);
            Assert.Single(c.Project!.Tracks.Single().Segments);
            Assert.Equal(target.ObjectId, Assert.Single(target.Strip.Selection.Ids));
        }
        Task Paste() => dst.Paste(to, mode, prompts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Paste);
        NoChange();
        answer = () => { target.Strip.EditCursorTick++; return true; };
        await Assert.ThrowsAsync<InvalidOperationException>(Paste);
        NoChange();
        target.Strip.EditCursorTick = 4501;
        answer = () => storage.Slot.Clear(observed);
        await Assert.ThrowsAsync<InvalidOperationException>(Paste);
        NoChange();
        Assert.True(slot.Query().Empty);
        await src.Copy(from);
        answer = () => true;
        await Paste();
        Assert.Equal(4, calls);
        int scale = mode == MusicTimingMode.PreserveBeats ? 2 : 1;
        var created = c.Project!.Tracks.Single().Segments[1];
        Assert.Equal(created.Id, Assert.Single(target.Strip.Selection.Ids));
        Assert.Equal(4501L, created.ProjectStartTick);
        Assert.Equal(3840L * scale, created.LengthTicks);
        Assert.Equal(new[] { (0L, 120L * scale), (240L * scale, 60L * scale) },
            created.Notes.Select(n => (n.StartTick, n.LengthTicks)));
        Assert.Empty(created.ParameterLanes);
        await AssertCanonicalMatchesFull(c);
        c.Undo();
        Assert.Single(c.Project!.Tracks.Single().Segments);
        c.Redo();
        Assert.Equal(created.Id, Assert.Single(target.Strip.Selection.Ids));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StripClipboardCutNeverDeletesAfterLosingItsRegion(bool afterSwitch)
    {
        using var store = new PrivateSlot();
        await using var session = await CreateSession();
        var id = session.Project!.Tracks.Single().Segments.Single().Id;
        var page = session.OpenSegment(id);
        page.Strip.Expanded = true;
        page.Strip.SelectAll();
        var request = StripRequest(session);
        int history = session.Document!.History.Count;
        request.Copy(session.Document, page, true, false, out var source).Require();
        var slot = new MusicSlot(store.Paths) { Checkpoint = stage =>
        {
            if (stage == (afterSwitch ? MusicStage.Switched : MusicStage.BeforeSwitch))
                page.Strip.EditCursorTick++;
        } };
        Task<MusicPublication> Cut() => InTask(session, () => session.CopyMusicAsync(slot, page,
            source, true, origin: request));
        if (afterSwitch) Assert.Equal(MusicOutcome.CopiedNotCut, (await Cut()).Outcome);
        else await Assert.ThrowsAsync<InvalidOperationException>(Cut);
        Assert.Equal(!afterSwitch, store.Slot.Query().Empty);
        Assert.Equal(id, Assert.Single(page.Strip.Selection.Ids));
        Assert.False(request.Matches(session.Document, page));
        Assert.Equal(history, session.Document.History.Count);
        var fresh = StripRequest(session);
        page.Strip.Expanded = false;
        page.Strip.Expanded = true;
        page.Strip.SelectAll();
        Assert.False(fresh.Matches(session.Document, page));
        var again = StripRequest(session);
        session.OpenArrangement();
        session.OpenSegment(id);
        Assert.False(again.Matches(session.Document, session.ActiveWorkspace));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StripClipboardCutOwnerCannotTransferStateToSuccessor(bool midi)
    {
        using var store = new PrivateSlot();
        await using var session = await CreateSession();
        var a = session.Project!.Tracks[0].Segments[0].Id;
        var b = session.Project.PureMidiTracks[0].Segments[0].Id;
        var successor = session.OpenSegment(midi ? a : b);
        successor.Strip.Expanded = true;
        successor.Strip.SelectAll();
        var page = session.OpenSegment(midi ? b : a);
        page.Strip.Expanded = true;
        page.Strip.SelectAll();
        await new Exchange(session, store.Slot).Copy(StripRequest(session), cut: true);
        Assert.DoesNotContain(page, session.Workspaces);
        Assert.True(page.IsDisposed);
        Assert.Equal(successor.ObjectId, Assert.Single(successor.Strip.Selection.Ids));
        Assert.Empty(successor.Selection.Ids);
        session.Undo();
        Assert.DoesNotContain(page, session.Workspaces);
        Assert.Equal(a, session.Project!.Tracks[0].Segments[0].Id);
        Assert.Equal(b, session.Project.PureMidiTracks[0].Segments[0].Id);
        Assert.Equal(successor.ObjectId, Assert.Single(successor.Strip.Selection.Ids));
    }

    [Fact]
    public async Task StripClipboardPrefixCanRejectWithoutReadingSegmentBodiesAndCommitChecksTheSameGeneration()
    {
        using var storage = new PrivateSlot();
        await using var session = await CreateSession();
        var source = session.Project!.PureMidiTracks[0].Segments[0].Id;
        var page = session.OpenSegment(source);
        page.Strip.Expanded = true;
        page.Strip.SelectAll();
        page.Strip.EditCursorTick = 3072;
        var request = StripRequest(session);
        var exchange = new Exchange(session, storage.Slot);
        await exchange.Copy(request);
        var current = storage.Slot.Query();
        int pages = 0;
        var verifier = new MusicSlot(storage.Paths) { PageRead = _ => pages++ };
        Assert.True(verifier.CheckStripSource(current).Allowed);
        Assert.Equal(1, pages);
        request.Paste(session.Document!, current, false, out var endpoint).Require();
        int count = session.Document!.History.Count;
        using var prepared = new MusicPasteRequest(session.Document, endpoint, current, request.Tick).Prepare(verifier);
        Assert.True(pages > 2);
        Assert.True(storage.Slot.Clear(current));
        Assert.Throws<InvalidOperationException>(() => prepared.Commit(session.Document));
        Assert.False(verifier.CheckStripSource(current).Allowed);
        Assert.Equal(count, session.Document.History.Count);
        Assert.Single(session.Project.PureMidiTracks[0].Segments);
        Assert.Equal(source, Assert.Single(page.Strip.Selection.Ids));
    }

    [Fact]
    public async Task StripClipboardOverlapAndUnrelatedPayloadCannotFallThrough()
    {
        using var storage = new PrivateSlot();
        await using var session = await CreateSession();
        var page = session.OpenSegment(session.Project!.Tracks[0].Segments[0].Id);
        page.Strip.Expanded = true;
        page.Strip.SelectAll();
        page.Strip.EditCursorTick = 1919;
        var request = StripRequest(session);
        var exchange = new Exchange(session, storage.Slot);
        await exchange.Copy(request);
        int before = session.Document!.History.Count;
        await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.Paste(request));
        Assert.Equal(before, session.Document.History.Count);
        Assert.Single(page.Strip.Selection.Ids);
        await exchange.Copy(exchange.Header(session.Project.Tracks[0].Id));
        session.OpenSegment(page.ObjectId!.Value);
        var current = storage.Slot.Query();
        Assert.False(storage.Slot.CheckStripSource(current).Allowed);
        Assert.False(StripRequest(session).Paste(session.Document, current, false, out _).Allowed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StripClipboardLargeSegmentPrefixAndFullTransferMatchArrangement(bool midi)
    {
        bool perf = Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_TRANSFER") == "1";
        int count = perf ? 400_000 : 8192;
        using var store = new PrivateSlot();
        await using var session = await CreateSession();
        var project = session.Project!;
        var track = midi ? project.PureMidiTracks[0].Id : project.Tracks[0].Id;
        var id = midi ? project.PureMidiTracks[0].Segments[0].Id : project.Tracks[0].Segments[0].Id;
        var host = project.EventInstruments.Single();
        session.Execute(DeleteSubVoice(host.Id, host.SubVoices[^1].Id, true));
        session.Execute(CreateTemplateNote(host.Id, host.SubVoices[0].Id, 0, 1, host.RootNote, 100));
        session.Execute(midi ? SetMidiSegmentWindow(id, 0, 4096, 0) : SetSegmentWindow(id, 0, 4096, 0));
        var page = session.OpenSegment(id);
        var kind = midi ? WorkspaceTimelineSelectionKind.DirectMidiNote : WorkspaceTimelineSelectionKind.LogicalNote;
        WorkspaceTimelineSelectionSource source = new(kind, id);
        using (var create = new TimelineCreationEditCommand(MainWindow.CreateTimelineGenerationCommand(source,
            new NoteGenerationOptions { MaximumCandidates = count, TickExpression = "=Floor(i/128)", KeyExpression = "=i%128" }, null), source))
        using (var prepared = session.PrepareProjectEdit(create, page))
            session.ExecutePreparedPreservingWorkspaceSelection(prepared, page);
        Assert.Equal(count, page.Selection.Ids.Count);
        page.Strip.Expanded = true;
        int pages = 0;
        var reader = new MusicSlot(store.Paths) { PageRead = _ => pages++ };
        var exchange = new Exchange(session, reader);
        long? bytes = null;
        bool reverse = Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_ORDER") == "reverse";
        bool copyOnly = perf && Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_COPY_ONLY") == "1";
        if (!perf || Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_IDLE") == "1")
        {
            var compiled = await session.Document!.Compilation.EnsureCurrentCompilationAsync();
            output.WriteLine($"TRACK-idle midi={midi} notes={compiled.TotalNoteOnEventCount} diagnostics={compiled.Diagnostics.Count}");
            Assert.True(compiled.IsConsumable, string.Join("; ", compiled.Diagnostics.Take(4).Select(d => d.Message)));
            Assert.Equal(count, compiled.TotalNoteOnEventCount);
        }
        var order = new[] { reverse, !reverse };
        if (copyOnly && Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_CLEAR_LOWER") == "1")
        {
            page.Selection.Clear();
            page.RefreshSelectionPresentation();
        }
        bool grouped = copyOnly && Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_GROUPED") == "1";
        var iterations = grouped ? order.SelectMany(site => Enumerable.Repeat(site, 4)) :
            copyOnly ? order.Concat(order.Reverse()).Concat(order).Concat(order.Reverse()) : order;
        foreach (bool upper in iterations)
        {
            var view = upper ? session.OpenSegment(id) : session.OpenArrangement();
            if (upper)
            {
                page.Strip.SelectAll();
                page.Strip.EditCursorTick = 8192;
            }
            else
            {
                view.SelectedArrangementTrackId = track;
                view.Selection.Replace(id);
                view.EditCursorTick = 8192;
            }
            var request = MusicCommandContext.For(session.Document, view, upper ? Site.SegmentStrip : Site.Arrangement)!.Value;
            Assert.Equal(track, request.Fixed.Owner);
            long initial = GC.GetTotalAllocatedBytes();
            var gc = GC.CollectionCount(2);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await exchange.Copy(request);
            double copy = timer.Elapsed.TotalMilliseconds;
            var current = store.Slot.Query();
            Assert.Equal(bytes ??= current.Bytes, current.Bytes);
            if (copyOnly)
            {
                output.WriteLine($"TRACK-copy {(midi ? "MIDI" : "Logical")} {(upper ? "Strip" : "Arrangement")} n={count} bytes={current.Bytes} " +
                    $"copy={copy:F3} allocated={GC.GetTotalAllocatedBytes() - initial} gc2={GC.CollectionCount(2) - gc}");
                continue;
            }
            pages = 0;
            timer.Restart();
            for (int probe = 0; probe < 10; probe++)
                Assert.True(reader.CheckStripSource(current).Allowed);
            double menu = timer.Elapsed.TotalMilliseconds / 10;
            Assert.Equal(10, pages);
            pages = 0;
            timer.Restart();
            await exchange.Paste(request);
            double paste = timer.Elapsed.TotalMilliseconds;
            Assert.True(pages > 2);
            var copiedId = midi ? session.Project!.PureMidiTracks[0].Segments[1].Id : session.Project!.Tracks[0].Segments[1].Id;
            Assert.Equal(copiedId, Assert.Single((upper ? page.Strip.Selection : view.Selection).Ids));
            Assert.Equal(count, midi ? session.Project.PureMidiTracks[0].Segments[1].Notes.Count : session.Project.Tracks[0].Segments[1].Notes.Count);
            timer.Restart();
            session.Undo();
            double undo = timer.Elapsed.TotalMilliseconds;
            Assert.Equal(id, Assert.Single((upper ? page.Strip.Selection : view.Selection).Ids));
            Assert.Equal(count, page.Selection.Ids.Count);
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            output.WriteLine($"TRACK-f {(midi ? "MIDI" : "Logical")} {(upper ? "Strip" : "Arrangement")} n={count} bytes={current.Bytes} " +
                $"pages={pages} copy={copy:F3} prefix={menu:F3} paste={paste:F3} undo={undo:F3} " +
                $"allocated={GC.GetTotalAllocatedBytes() - initial} gc2={GC.CollectionCount(2) - gc} private={process.PrivateMemorySize64}");
        }
    }
}
