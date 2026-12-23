using System.IO;
using Midora.Domain;
using Midora.Persistence;
using Xunit;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class TrackMonitoringBatchTests
{
    [Fact]
    public async Task BatchMonitoringAndGroupRetirementDoNotTouchMusicHistory()
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var first = p.PureMidiTracks.Single();
        var root = first.MidiChannelRootId;
        session.Execute(CreatePureMidiTrack(root, "Second"));
        session.Execute(CreatePureMidiTrack(root, "Third"));
        var second = p.PureMidiTracks[1];
        var third = p.PureMidiTracks[2];
        session.Document!.MarkSaveSucceeded();
        var revision = session.Document.PublicationRevision;
        session.SetSharedGroupMuted(root, true);
        session.SetTracksMonitoringState([first.Id, third.Id], true, isSolo: true);
        Assert.True(session.IsTrackSolo(first.Id));
        Assert.True(session.IsTrackSolo(third.Id));
        Assert.False(session.IsTrackSolo(second.Id));
        Assert.Throws<InvalidOperationException>(() => session.SetTracksMonitoringState(
            [first.Id, new MidoraId(10009)], false, isSolo: true));
        Assert.True(session.IsTrackSolo(first.Id));
        Assert.Equal(revision, session.Document.PublicationRevision);
        session.Execute(DeletePureMidiTrack(third.Id, true));
        Assert.False(session.IsTrackSolo(third.Id));
        Assert.True(session.IsSharedGroupMuted(root));
        session.Execute(DeletePureMidiTrack(second.Id, true));
        Assert.False(session.IsSharedGroupMuted(root));
        Assert.Throws<InvalidOperationException>(() => session.SetSharedGroupSolo(root, true));
        session.Undo();
        Assert.False(session.IsSharedGroupMuted(root));
        session.SetSharedGroupSolo(root, true);
        session.Undo();
        Assert.True(session.IsSharedGroupSolo(root));
        Assert.True(session.IsTrackSolo(first.Id));
        Assert.False(session.IsTrackSolo(third.Id));
    }

    [Fact]
    public async Task SingletonSwitchesAreReportedOnceAndOnlyExplicitSaveCleansTheOriginal()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "original.midora"), copy = Path.Combine(dir.FullName, "copy.midora");
            await using (var seed = await CreateSession())
            {
                var p = seed.Project!;
                var state = seed.Persistence!.Presentation.Current with
                {
                    WorkspaceState = ProjectPresentationWorkspaceStateV4.Empty with
                    {
                        Monitoring = new([p.Tracks[0].Id], [p.PureMidiTracks[0].Id],
                            [p.Tracks[0].EventInstrumentUsageId!.Value], [p.PureMidiTracks[0].MidiChannelRootId])
                    }
                };
                await new MidoraProjectPackageV1("1.0.0-dev-test").SaveCopyAsync(p, state, path);
            }
            foreach (var (file, dirty) in new[] { (path, true), (copy, false), (path, true), (path, false) })
            {
                await using var session = new DesktopSessionController();
                await session.OpenProjectAsync(file);
                var p = session.Project!;
                Assert.Equal(dirty, session.Persistence!.Presentation.IsModified);
                Assert.Equal(dirty, session.MonitoringRestoreNotice is not null);
                Assert.False(session.Document!.IsModified);
                Assert.True(session.IsTrackMuted(p.Tracks[0].Id));
                Assert.True(session.IsTrackSolo(p.PureMidiTracks[0].Id));
                Assert.False(session.IsSharedGroupSolo(p.PureMidiTracks[0].MidiChannelRootId));
                Assert.False(session.IsSharedGroupMuted(p.Tracks[0].EventInstrumentUsageId!.Value));
                if (!dirty) continue;
                Assert.Contains("#1 Logical: Mute", session.MonitoringRestoreNotice);
                Assert.Contains("#2 MIDI: Solo", session.MonitoringRestoreNotice);
                if (File.Exists(copy)) await session.SaveProjectAsync();
                else
                {
                    await session.SaveCopyAsync(copy, false);
                    Assert.True(session.Persistence.Presentation.IsModified);
                }
            }
        }
        finally { dir.Delete(true); }
    }
}
