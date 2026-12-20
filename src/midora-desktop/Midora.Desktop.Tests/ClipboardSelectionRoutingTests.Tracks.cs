using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.CoordinationProbe;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using Site = Midora.Desktop.MusicCommandContext.Site;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    private static MusicCommandContext Sidebar(DesktopSessionController session, MidoraId? id = null)
    {
        var view = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
        Assert.True(view.ShowTracks);
        var arrangement = session.Workspaces.OfType<TimelineWorkspaceViewModel>().Single(t => t.IsArrangement);
        arrangement.SelectedArrangementTrackId = id;
        Assert.Same(view, session.ActiveWorkspace);
        return MusicCommandContext.For(session.Document, view, Site.Header, id)!.Value;
    }

    private static Task<MusicPublication> CopyHeader(DesktopSessionController session, MusicSlot slot,
        MusicCommandContext request, bool cut = false)
    {
        var view = session.ActiveWorkspace!;
        request.Copy(session.Document!, view, cut, false, out var endpoint).Require();
        return InTask(session, () => session.CopyMusicAsync(slot, view, endpoint, cut, single: request.Single,
            deletionConfirmed: true, validate: () => request.Matches(session.Document, session.ActiveWorkspace),
            origin: request));
    }

    private static Task<ProjectEditExecution> PasteHeader(DesktopSessionController session, MusicSlot slot,
        MusicCommandContext request, MusicCurrent current, MusicTimingMode mode = MusicTimingMode.PreserveBeats,
        MusicPrompts? prompts = null)
    {
        var view = session.ActiveWorkspace!;
        request.Paste(session.Document!, current, false, out var endpoint, mode).Require();
        return InTask(session, () => session.PasteMusicAsync(slot, view, endpoint, current, request.Tick,
            mode: mode, prompts: prompts, validate: () => request.Matches(session.Document, session.ActiveWorkspace),
            origin: request));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task TracksAcrossTpqnPreserveContentSelectionAndSelectOnlyTheNewHeader(bool logical, bool keep)
    {
        var mode = keep ? MusicTimingMode.KeepTicks : MusicTimingMode.PreserveBeats;
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var a = new DesktopSessionController();
        await using var b = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
        await b.OpenProjectAsync(Path.Combine(root, "C-960.midora"));
        var from = a.Project!;
        var to = b.Project!;
        var source = a.OpenSegment(from.PureMidiTracks[0].Segments[0].Id);
        var rowId = logical ? from.Tracks[0].Id : from.PureMidiTracks[0].Id;
        var target = b.OpenSegment(to.Tracks[0].Segments[0].Id);
        var note = to.Tracks[0].Segments[0].Notes.First().Id;
        target.Selection.Replace(note);
        var originalSelection = target.Selection.SharedIds;
        var row = Sidebar(a, rowId);
        Assert.Equal(MusicOutcome.Copied, (await CopyHeader(a, storage.Slot, row)).Outcome);
        Assert.Same(source, a.ActiveWorkspace);
        var empty = Sidebar(b);
        var current = storage.Slot.Query();
        Assert.False(empty.Paste(b.Document!, current, true, out _).Allowed);
        Assert.True((await PasteHeader(b, storage.Slot, empty, current, mode)).Changed);
        var id = target.TrackHeaders.SelectedTrackId;
        Assert.NotNull(id);
        Assert.Equal(id, to.ArrangementTracks.Last().TrackId);
        long length = logical ? to.Tracks.Single(t => t.Id == id).Segments.Single().LengthTicks
            : to.PureMidiTracks.Single(t => t.Id == id).Segments.Single().LengthTicks;
        long expected = logical ? from.Tracks[0].Segments[0].LengthTicks : from.PureMidiTracks[0].Segments[0].LengthTicks;
        Assert.Equal(mode == MusicTimingMode.KeepTicks ? expected : 2 * expected, length);
        Assert.Same(target, b.ActiveWorkspace);
        Assert.Same(originalSelection, target.Selection.SharedIds);
        b.Undo();
        Assert.Null(target.TrackHeaders.SelectedTrackId);
        b.Redo();
        Assert.Equal(id, target.TrackHeaders.SelectedTrackId);
        Assert.Equal(note, target.Selection.Primary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TracksNeverRetargetCutWhenSelectionCyclesOrPanelCloses(bool afterPublication)
    {
        using var storage = new PrivateSlot();
        await using var session = await CreateSession();
        var project = session.Project!;
        var m = project.PureMidiTracks.Single();
        var clip = m.Segments.Single();
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiNote(clip.Id, 0, 100, 64, 110));
        var view = session.OpenSegment(clip.Id);
        var note = clip.Notes.First().Id;
        view.Selection.Replace(note);
        long revision = session.Document!.PublicationRevision;
        var req = Sidebar(session, m.Id);
        var slot = new MusicSlot(storage.Paths)
        {
            Checkpoint = stage =>
            {
                if (afterPublication && stage == MusicStage.Switched) view.ShowTracks = false;
                if (!afterPublication && stage == MusicStage.BeforeSwitch)
                {
                    Sidebar(session, null);
                    Sidebar(session, m.Id);
                }
            }
        };
        Task<MusicPublication> Cut() => CopyHeader(session, slot, req, true);
        if (afterPublication) Assert.Equal(MusicOutcome.CopiedNotCut, (await Cut()).Outcome);
        else await Assert.ThrowsAsync<InvalidOperationException>(Cut);
        Assert.Equal(!afterPublication, storage.Slot.Query().Empty);
        Assert.Single(project.PureMidiTracks);
        Assert.Single(project.MidiChannelRoots);
        Assert.Equal(revision, session.Document.PublicationRevision);
        Assert.Same(view, session.ActiveWorkspace);
        Assert.False(req.Matches(session.Document, view));
        Assert.Equal(note, view.Selection.Primary);
        view.ShowTracks = true;
        Assert.Equal(MusicOutcome.Cut, (await CopyHeader(session, storage.Slot, Sidebar(session, m.Id), true)).Outcome);
        Assert.Empty(project.PureMidiTracks);
        Assert.Empty(project.MidiChannelRoots);
        Assert.True(view.IsDisposed);
        session.Undo();
        Assert.Single(project.PureMidiTracks);
        Assert.Single(project.MidiChannelRoots);
        Assert.DoesNotContain(session.Workspaces, w => w.Key == view.Key);
        Assert.Equal(m.Id, session.OpenArrangement().SelectedArrangementTrackId);
    }

    [Theory]
    [InlineData(ArrangementTrackKind.LogicalTrack)]
    [InlineData(ArrangementTrackKind.PureMidiTrack)]
    public async Task DamagedTrackIsNotAHeaderClipboardEndpointOrARequestForBlankPaste(ArrangementTrackKind kind)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var arrangement = session.OpenArrangement();
        var editor = session.OpenSegment(project.Tracks[0].Segments[0].Id);
        var id = project.AllocateStableId();
        var damaged = kind == ArrangementTrackKind.PureMidiTrack
            ? project.DamagedPureMidiTracks : project.DamagedLogicalTracks;
        damaged.Add(new(id, "Broken", "broken.pb", "Unreadable", project.ArrangementTracks.Count));
        project.ArrangementTracks.Add(new(kind, id));
        arrangement.Rebuild(project, session.Document!.PublicationRevision);
        arrangement.SelectedArrangementTrackId = id;
        Assert.Equal(id, editor.TrackHeaders.SelectedTrackId);
        foreach (var view in new[] { editor, arrangement })
        {
            Assert.Null(MusicCommandContext.For(session.Document, view, Site.Header, id));
            Assert.Null(MusicCommandContext.For(session.Document, view, Site.Header));
        }
    }

    [Fact]
    public async Task TracksSameSessionVerifyRealOriginAndFreezeTheSharedGeneration()
    {
        using var storage = new PrivateSlot();
        await using var session = await CreateSession();
        var p = session.Project!;
        var midi = p.PureMidiTracks[0];
        var view = session.OpenSegment(p.Tracks[0].Segments[0].Id);
        var request = Sidebar(session, midi.Id);
        request.Copy(session.Document!, view, false, false, out var endpoint).Require();
        await Assert.ThrowsAsync<InvalidOperationException>(() => InTask(session, () =>
            session.CopyMusicAsync(storage.Slot, view, endpoint, false, single: midi.Id, validate: () => true)));
        Assert.True(storage.Slot.Query().Empty);
        await CopyHeader(session, storage.Slot, request);
        var stale = storage.Slot.Query();
        await CopyHeader(session, storage.Slot, request);
        var empty = Sidebar(session);
        Assert.False(empty.Copy(session.Document!, view, false, false, out _).Allowed);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => PasteHeader(session, storage.Slot, empty, stale));
        Assert.Single(p.PureMidiTracks);
        Assert.True((await PasteHeader(session, storage.Slot, empty, storage.Slot.Query())).Changed);
        Assert.Equal(2, p.PureMidiTracks.Count);
        Assert.Equal(p.PureMidiTracks.Last().Id, view.TrackHeaders.SelectedTrackId);
        Assert.Empty(view.Selection.SharedIds);
        Assert.Same(view, session.ActiveWorkspace);
        session.Undo();
        Assert.Null(view.TrackHeaders.SelectedTrackId);
        session.Redo();
        Assert.Equal(p.PureMidiTracks.Last().Id, view.TrackHeaders.SelectedTrackId);
    }
}
