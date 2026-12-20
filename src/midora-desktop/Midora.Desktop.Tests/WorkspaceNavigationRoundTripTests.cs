using System.IO;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Playback;
using Xunit;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class WorkspaceNavigationRoundTripTests
{
    [Fact]
    public async Task SaveAndColdOpenPreserveOrderedTabsAndLazyViewsAcrossSaveCopy()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "navigation.midora");
            string copy = Path.Combine(directory.FullName, "copy.midora");
            WorkspaceKey[] keys;
            (string Header, WorkspaceTabIconKind Icon)[] labels;
            WorkspaceKey active;
            MidoraId voice;
            await using (var session = await CreateSession())
            {
                var arrangement = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
                var conductor = Assert.IsType<TimelineWorkspaceViewModel>(Open(session, ProjectTreeNodeKind.Conductor));
                var project = session.Project!;
                var logical = session.OpenSegment(project.Tracks[0].Segments[0].Id);
                var midi = session.OpenSegment(project.PureMidiTracks[0].Segments[0].Id);
                midi.IsLowerEditorVisible = true;
                midi.BottomEditorRowHeight = new(235);
                midi.IsLowerEditorVisible = false;
                var instrument = session.OpenInstrument(project.EventInstruments[0].Id);
                voice = project.EventInstruments[0].SubVoices[^1].Id;
                session.ActivateSubVoiceEditor(instrument, voice);
                var all = session.OpenAllTracks();
                Open(session, ProjectTreeNodeKind.ProjectSettings);
                Open(session, ProjectTreeNodeKind.Diagnostics);
                session.ReorderWorkspace(midi, 1);
                session.ActiveWorkspace = instrument;
                arrangement.StartTick = 42;
                conductor.StartTick = 83;
                conductor.BottomEditorRowHeight = new(355);
                logical.StartTick = 175;
                midi.StartTick = 180;
                all.StartTick = 225;
                all.FirstLane = 22;
                keys = session.Workspaces.Select(tab => tab.Key).ToArray();
                labels = session.Workspaces.Select(tab => (tab.Header, tab.TabIconKind)).ToArray();
                active = instrument.Key;
                Assert.Equal(8, keys.Length);
                Assert.Equal(1, instrument.ActiveSectionIndex);
                Assert.Equal(voice, instrument.ActiveSubVoiceId);
                var result = await session.SaveProjectAsync(path);
                Assert.Empty(result.OmittedPresentationSections ?? []);
                await session.CloseProjectAsync();
            }

            await using (var reopened = new DesktopSessionController())
            {
                await reopened.OpenProjectAsync(path);
                Assert.Equal(keys, reopened.Workspaces.Select(tab => tab.Key));
                Assert.Equal(labels, reopened.Workspaces.Select(tab => (tab.Header, tab.TabIconKind)));
                Assert.Equal(6, reopened.Workspaces.OfType<LazyWorkspaceViewModel>().Count());
                Assert.Equal(active, reopened.ActiveWorkspace!.Key);
                var instrument = Assert.IsType<InstrumentWorkspaceViewModel>(reopened.ActiveWorkspace);
                Assert.Equal(1, instrument.ActiveSectionIndex);
                Assert.Equal(voice, instrument.ActiveSubVoiceId);
                Assert.Empty(instrument.Selection.Ids);
                Assert.Empty(reopened.Document!.History);
                Assert.False(reopened.Document.IsModified);
                Assert.Equal(PlaybackState.Stopped, reopened.PlaybackState);
                var result = await reopened.SaveCopyAsync(copy, overwriteAuthorized: false);
                Assert.Empty(result.OmittedPresentationSections ?? []);
            }

            await using var savedCopy = new DesktopSessionController();
            await savedCopy.OpenProjectAsync(copy);
            Assert.Equal(keys, savedCopy.Workspaces.Select(tab => tab.Key));
            Assert.Equal(active, savedCopy.ActiveWorkspace!.Key);
            Assert.Equal(42, Activate<TimelineWorkspaceViewModel>(savedCopy, keys[0]).StartTick);
            var midiView = Activate<TimelineWorkspaceViewModel>(savedCopy, keys[1]);
            Assert.Equal(180, midiView.StartTick);
            Assert.False(midiView.IsLowerEditorVisible);
            midiView.IsLowerEditorVisible = true;
            Assert.Equal(235, midiView.BottomEditorRowHeight.Value);
            var conductorView = Activate<TimelineWorkspaceViewModel>(savedCopy, keys[2]);
            Assert.Equal(83, conductorView.StartTick);
            Assert.Equal(355, conductorView.BottomEditorRowHeight.Value);
            Assert.Equal(175, Activate<TimelineWorkspaceViewModel>(savedCopy, keys[3]).StartTick);
            var allView = Activate<AllTracksWorkspaceViewModel>(savedCopy, keys[5]);
            Assert.Equal(225, allView.StartTick);
            Assert.Equal(22, allView.FirstLane);
            Activate<SettingsWorkspaceViewModel>(savedCopy, keys[6]);
            Activate<DiagnosticsWorkspaceViewModel>(savedCopy, keys[7]);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(WorkspaceKind.Diagnostics)]
    [InlineData(WorkspaceKind.Arrangement)]
    [InlineData(WorkspaceKind.SegmentEditor)]
    [InlineData(WorkspaceKind.EventInstrumentEditor)]
    public async Task DefaultOrCollapsedEditorDoesNotDiscardOtherTabs(WorkspaceKind kind)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "navigation.midora");
            await using var session = await CreateSession();
            Open(session, ProjectTreeNodeKind.ProjectSettings);
            switch (kind)
            {
                case WorkspaceKind.Arrangement:
                    var arrangement = session.OpenArrangement();
                    arrangement.FirstLane = 145;
                    arrangement.TickSpan = 1843;
                    break;
                case WorkspaceKind.SegmentEditor:
                    var segment = session.OpenSegment(session.Project!.Tracks[0].Segments[0].Id);
                    Assert.Equal(-1, segment.ActiveParameterLaneIndex);
                    break;
                case WorkspaceKind.EventInstrumentEditor:
                    var editor = session.OpenInstrument(session.Project!.EventInstruments[0].Id);
                    editor.IsLowerEditorVisible = true;
                    editor.BottomEditorRowHeight = new(256);
                    editor.IsLowerEditorVisible = false;
                    break;
                default:
                    Open(session, ProjectTreeNodeKind.Diagnostics);
                    break;
            }
            var keys = session.Workspaces.Select(tab => tab.Key).ToArray();
            var result = await session.SaveProjectAsync(path);
            Assert.Empty(result.OmittedPresentationSections ?? []);
            await session.CloseProjectAsync();
            await session.OpenProjectAsync(path);
            Assert.Equal(keys, session.Workspaces.Select(tab => tab.Key));
            Assert.Equal(kind, session.ActiveWorkspace!.Kind);
            if (kind == WorkspaceKind.Arrangement)
            {
                var restoredArrangement = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
                Assert.Equal(145, restoredArrangement.FirstLane);
                Assert.Equal(1843, restoredArrangement.TickSpan);
            }
            if (session.ActiveWorkspace is InstrumentWorkspaceViewModel restored)
            {
                Assert.False(restored.IsLowerEditorVisible);
                restored.IsLowerEditorVisible = true;
                Assert.Equal(256, restored.BottomEditorRowHeight.Value);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static T Activate<T>(DesktopSessionController session, WorkspaceKey key) where T : WorkspaceViewModel
    {
        session.ActiveWorkspace = session.Workspaces.Single(tab => tab.Key == key);
        return Assert.IsType<T>(session.ActiveWorkspace);
    }

    private static WorkspaceViewModel Open(DesktopSessionController session, ProjectTreeNodeKind kind) =>
        session.OpenWorkspace(session.ProjectTree.Single(item => item.Kind == kind));

    internal static async Task<DesktopSessionController> CreateSession()
    {
        var session = new DesktopSessionController();
        await session.CreateProjectAsync(new NewProjectCreationRequest
        {
            ProjectName = "Navigation",
            PersistenceMode = NewProjectPersistenceMode.CreateUnsaved
        });
        session.Execute(ProjectDomainEditCommands.CreateEventInstrument("Instrument"));
        var project = session.Project!;
        var instrument = project.EventInstruments[0];
        session.Execute(ProjectDomainEditCommands.CreateSubVoice(instrument.Id, "Second"));
        session.Execute(ProjectDomainEditCommands.CreateLogicalTrack("Logical", instrument.Id));
        session.Execute(ProjectDomainEditCommands.CreateSegment(project.Tracks[0].Id, 0, 1920));
        session.Execute(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot("MIDI"));
        session.Execute(ProjectDomainEditCommands.CreateMidiSegment(project.PureMidiTracks[0].Id, 0, 1920));
        return session;
    }
}
