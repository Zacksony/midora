using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.CoordinationProbe;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Persistence;
using Xunit;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    [Fact]
    public async Task StartupDoesNotReserveAProjectOrBypassTheFinalClaim()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreatePairAsync(root);
        var a = new ApplicationStartupRequest(root, [@".\A.midora"]);
        var b = new ApplicationStartupRequest(root, ["B.midora"]);
        var empty = new ApplicationStartupRequest(root, []);
        async Task<string?> Launch(ApplicationStartupRequest request) =>
            (await DesktopWindowLaunch.PrepareStartupAsync(request, CancellationToken.None))?.FullPath;

        Assert.Null(await Launch(empty));
        Assert.Null(await Launch(empty));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch(new(root, ["Missing.midora"])));
        await Assert.ThrowsAsync<ArgumentException>(() => Launch(new(root, ["A.midora", "B.midora"])));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DesktopWindowLaunch.PrepareStartupAsync(empty, new CancellationToken(true)));
        string file = Path.Combine(root, "A.midora");
        Assert.Equal(file, await Launch(a));
        Assert.Equal(file, await Launch(a));

        // Hold a real candidate, before its window/foreground listener exists.
        // Both checks must refuse a second writer even if nobody can activate.
        var opener = new ProjectOpenCoordinator(new MidoraProjectPackageV1(MidoraSoftwareVersion.InformationalVersion));
        await using (var first = await opener.OpenAsync(file))
        {
            Assert.Equal(file, first.CurrentProjectPath);
            Assert.False((await Assert.ThrowsAsync<ProjectInUseException>(() => Launch(a))).Located);
            await Assert.ThrowsAsync<ProjectInUseException>(() => opener.OpenAsync(file));
            Assert.Null(await Launch(empty));
            Assert.Equal(Path.Combine(root, "B.midora"), await Launch(b));
        }
        Assert.Equal(file, await Launch(a));
        await using var reopened = await opener.OpenAsync(file);
        Assert.Equal(file, reopened.CurrentProjectPath);
    }

    [Fact]
    public async Task ClipboardSurvivesAllSessionsButNotAnInstallationBoundary()
    {
        using var home = new PrivateSlot();
        using var other = new PrivateSlot();
        home.Slot.EnsureStorageReady();
        other.Slot.EnsureStorageReady();
        var folder = home.Paths.TemporaryRoot;
        await MusicSamples.CreatePairAsync(folder);
        MusicCurrent copied;
        await using (var source = new DesktopSessionController())
        {
            await source.OpenProjectAsync(Path.Combine(folder, "A.midora"));
            var piano = Assert.IsType<TimelineWorkspaceViewModel>(source.ActiveWorkspace);
            var segment = source.Project!.PureMidiTracks.Single().Segments.Single();
            piano.Selection.AdoptMaterialized(segment.Notes.Select(n => n.Id).ToArray());
            var result = await InTask(source, () => source.CopyMusicAsync(home.Slot, piano,
                new(Kind.DirectMidiNotes, segment.Id), false));
            Assert.Equal(MusicOutcome.Copied, result.Outcome);
            copied = home.Slot.Query();
            Assert.True(copied.IsLocal(source.Document!));
        }

        var reopened = new MusicSlot(home.Paths);
        reopened.EnsureStorageReady();
        Assert.Equal(copied, reopened.Query());
        Assert.True(other.Slot.Query().Empty);
        await using var destination = new DesktopSessionController();
        await destination.OpenProjectAsync(Path.Combine(folder, "B.midora"));
        Assert.False(copied.IsLocal(destination.Document!));
        var target = Assert.IsType<TimelineWorkspaceViewModel>(destination.ActiveWorkspace);
        MidiSegment Current() => destination.Project!.PureMidiTracks.Single().Segments.Single();
        target.EditCursorTick = 960;
        await InTask(destination, () => destination.PasteMusicAsync(reopened, target,
            new(Kind.DirectMidiNotes, Current().Id), reopened.Query()));
        Assert.Equal([480L, 960L, 1008L], Current().Notes.Select(n => n.StartTick).Order());
        Assert.True(home.Slot.Clear(copied));
        Assert.True(reopened.Query().Empty);
        destination.Undo();
        Assert.Equal(480, Assert.Single(Current().Notes).StartTick);
        destination.Redo();
        Assert.Equal([480L, 960L, 1008L], Current().Notes.Select(n => n.StartTick).Order());
        Assert.True(reopened.Query().Empty);
    }

    [Fact]
    public async Task ProvidedC2ProjectsRestoreBothEditorsAndKeepIndependentCommands()
    {
        using var storage = new PrivateSlot();
        string directory = storage.Paths.TemporaryRoot;
        await MusicSamples.CreatePairAsync(directory);
        await using var a = new DesktopSessionController();
        await using var b = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(directory, "A.midora"));
        await b.OpenProjectAsync(Path.Combine(directory, "B.midora"));
        TimelineWorkspaceViewModel Opened(DesktopSessionController session)
        {
            Assert.Equal(480, session.Project!.TicksPerQuarterNote);
            var editor = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
            Assert.True(editor.IsSegment);
            Assert.True(editor.IsLowerEditorVisible);
            Assert.False(editor.EditorSettings.SnapEnabled);
            Assert.False(editor.LaneEditorSettings.SnapEnabled);
            Assert.Equal(new DirectMidiEventLaneTarget(DirectMidiChannelEventKind.ControlChange, 11),
                editor.GetActiveParameterLaneOption()?.DirectMidiTarget);
            return editor;
        }

        var from = Opened(a);
        var to = Opened(b);
        MidiSegment Segment(DesktopSessionController session) => session.Project!.PureMidiTracks.Single().Segments.Single();
        async Task Transfer(bool events)
        {
            var kind = events ? Kind.DirectMidiEvents : Kind.DirectMidiNotes;
            var source = Segment(a);
            from.Selection.AdoptMaterialized(events ? source.ChannelEvents.Select(e => e.Id).ToArray()
                : source.Notes.Select(n => n.Id).ToArray());
            var publication = await InTask(a, () => a.CopyMusicAsync(storage.Slot, from, new(kind, source.Id), events));
            Assert.Equal(events ? MusicOutcome.Cut : MusicOutcome.Copied, publication.Outcome);
            to.EditCursorTick = 480;
            var target = new MusicEndpoint(kind, Segment(b).Id, Lane: events ? new(MusicShape.Controller, 11) : null);
            await InTask(b, () => b.PasteMusicAsync(storage.Slot, to, target, storage.Slot.Query()));
        }

        await Transfer(false);
        Assert.Equal(2, Segment(b).Notes.Count);
        Assert.Equal(50, Segment(b).Notes.Single(n => n.StartTick == 480).NoteOnVelocity);
        Assert.Equal(Segment(b).Notes.Single(n => n is { StartTick: 528, Key: 64, LengthTicks: 48, NoteOnVelocity: 80 }).Id,
            Assert.Single(to.Selection.Ids));
        b.Undo();
        Assert.Single(Segment(b).Notes);
        Assert.Equal(2, from.Selection.Ids.Count);
        await Transfer(true);
        Assert.Empty(Segment(a).ChannelEvents);
        a.Undo();
        Assert.Equal(2, Segment(a).ChannelEvents.Count);
        Assert.Equal([(480L, 40), (528L, 90)], Segment(b).ChannelEvents.Select(e => (e.Tick, e.Data2)));
        b.Undo();
        Assert.Equal(12, Segment(b).ChannelEvents.Single().Data2);
        b.Redo();
        Assert.Equal(2, Segment(b).ChannelEvents.Count);
    }
}
