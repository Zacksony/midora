using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    // Keep the WPF Application's single STA. No HWND, menu opening, system clipboard,
    // real command input or live app data. Only raise Click on detached menu models.
    private static void VerifyCandidateClipboard()
    {
        CurrentTestStage = "C2d detached candidate commands";
        using PreferenceDirectory preferences = new();
        var root = Path.GetDirectoryName(preferences.FilePath)!;
        var paths = MidoraProgramData.Resolve(root);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        MusicSlot slot = new(paths);
        MainWindow window = new(new DesktopWindowLaunch(Path.Combine(root, "Candidate.exe"), root, "Candidate"), slot);
        Set(window, "_preferenceStore", new ApplicationPreferencesStore(preferences.FilePath));
        var session = (DesktopSessionController)Field(window, "_session")!;
        ((DispatcherTimer)Field(window, "_playbackTimer")!).Stop();
        var fixture = CreateFixture();
        bool activated = false;
        try
        {
            ActivateWithoutAudio(session, fixture.Project);
            activated = true;
            window.Content = null;
            Assert.Equal(Visibility.Visible, window.NewWindowMenuItem.Visibility);
            Assert.Equal(Visibility.Visible, window.RecentMusicProjects.Visibility);
            var structure = new MenuItem { Header = "Copy" };
            Invoke(window, "OnStructureClipboardLoaded", structure, new RoutedEventArgs(FrameworkElement.LoadedEvent, structure));
            Assert.False(structure.IsEnabled);
            Assert.Equal(MusicCommandContext.Unsupported, structure.ToolTip);
            var workspace = session.OpenSegment(fixture.Midi.Id);
            var piano = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.PianoRoll, DataContext = workspace };
            Set(piano, "<ContextTargetPosition>k__BackingField", new Point(piano.LaneHeaderWidth + 16, piano.TimelineRulerHeight + 12));
            Set(piano, "<ContextTargetHasObject>k__BackingField", false);
            workspace.Selection.ApplyRange(fixture.Midi.Notes.Take(2).Select(n => n.Id).ToArray(),
                WorkspaceSelectionRangeMode.Replace, new(WorkspaceTimelineSelectionKind.DirectMidiNote, fixture.Midi.Id));
            workspace.EditCursorTick = 3001;
            var menu = Build();
            var copy = Get(menu, "Copy");
            Assert.True(copy.IsEnabled);
            Assert.False(Get(menu, "Paste").IsEnabled);
            Click(copy);
            var original = slot.Query();
            Assert.Equal(2, original.Timeline?.Count);
            Assert.Null(Field(window, "_projectClipboard"));
            var actions = Complete((Task<IReadOnlySet<TimelineSelectionAction>>)Invoke(window,
                "ReadSelectionActionAvailabilityAsync", piano, CancellationToken.None)!);
            Assert.Contains(TimelineSelectionAction.Copy, actions);
            Assert.Contains(TimelineSelectionAction.Cut, actions);
            CurrentTestStage = "C2d stale menu and shared generation";
            var paste = Get(Build(), "Paste");
            Assert.True(paste.IsEnabled);
            Invoke(window, "OnEditMusicMenuOpened", window.EditMenu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, window.EditMenu));
            Settle();
            Assert.True(window.ClearMusicMenu.IsEnabled);
            Assert.True(window.EditCopy.IsEnabled && window.EditCut.IsEnabled && window.EditPaste.IsEnabled);
            var clear = window.ClearMusicMenu;
            var ids = workspace.Selection.SharedIds;
            using (var receipt = new MusicCopyRequest(session.Document!, new(ProjectObjectClipboardKind.DirectMidiNotes,
                fixture.Midi.Id), ids).Publish(new MusicSlot(paths)))
                Assert.Equal(MusicOutcome.Copied, receipt.Complete(session.Document).Outcome);
            var next = slot.Query();
            Assert.NotEqual(original.Change, next.Change);
            Invoke(window, "RefreshMusicState");
            Settle();
            Click(clear);
            Assert.Equal(next.Change, slot.Query().Change);
            Click(paste);
            Assert.Empty(session.Document!.History);
            Assert.Same(ids, workspace.Selection.SharedIds);
            CurrentTestStage = "C2d successful paste, clear, undo, redo";
            Click(Get(Build(), "Paste"));
            Assert.Single(session.Document.History);
            var notes = session.Project!.PureMidiTracks.Single().Segments.Single().Notes;
            Assert.Equal(302, notes.Count);
            Assert.Equal([3001L, 3009L], notes.Where(n => workspace.Selection.IdSet.Contains(n.Id)).Select(n => n.StartTick));
            CurrentTestStage = "C2d Paste Here freezes the original unsnapped right-click tick";
            piano.StartTick = 3100;
            piano.TickSpan = 800;
            piano.Measure(new Size(852, 500));
            piano.Arrange(new Rect(0, 0, 852, 500));
            var point = new Point(383, 90);
            Set(piano, "<ContextTargetPosition>k__BackingField", point);
            Assert.True(piano.TryGetNavigationTick(point, out long at));
            var here = Get(Build(), "Paste Here");
            piano.StartTick = 100;
            Click(here);
            Assert.Equal([at, at + 8], session.Project!.PureMidiTracks.Single().Segments.Single().Notes
                .Where(n => workspace.Selection.IdSet.Contains(n.Id)).Select(n => n.StartTick));
            session.Undo();
            Invoke(window, "OnEditMusicMenuOpened", window.EditMenu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, window.EditMenu));
            Settle();
            Click(window.ClearMusicMenu);
            Assert.True(slot.Query().Empty);
            session.Undo();
            Assert.Equal(300, session.Project!.PureMidiTracks.Single().Segments.Single().Notes.Count);
            session.Redo();
            Assert.Equal(302, session.Project!.PureMidiTracks.Single().Segments.Single().Notes.Count);
            Assert.Null(PresentationSource.FromVisual(window));

            ContextMenu Build()
            {
                var model = new ContextMenu { PlacementTarget = piano };
                Invoke(window, "OnTimelineContextMenuOpened", model, new RoutedEventArgs(ContextMenu.OpenedEvent, model));
                Settle();
                Assert.False(model.IsOpen);
                return model;
            }
            static MenuItem Get(ContextMenu model, string header) => model.Items.OfType<MenuItem>().Single(i => Equals(i.Header, header));
            void Click(MenuItem item)
            {
                Assert.True(item.IsEnabled);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                Settle();
            }
            void Settle()
            {
                PumpUntil(() => !session.IsForegroundTaskRunning && Field(window, "_readingMusic") is not Task { IsCompleted: false });
                Pump();
            }
        }
        finally
        {
            foreach (var workspace in session.Workspaces) workspace.CancelBackgroundPresentationWork();
            Complete(session.DisposeAsync().AsTask());
            Set(window, "_closeApproved", true);
            window.Close();
            if (!activated) fixture.Project.Dispose();
            Pump();
        }
    }
}
