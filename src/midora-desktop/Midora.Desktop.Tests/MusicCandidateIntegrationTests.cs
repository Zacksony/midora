using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Threading;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    // Keep the WPF Application's single STA. No HWND, menu opening, system clipboard,
    // real command input or live app data. Only raise Click on detached menu models.
    private static void VerifySharedMusicCommands(bool crossLane = false)
    {
        CurrentTestStage = "C4e detached desktop music commands";
        using PreferenceDirectory preferences = new();
        var root = Path.GetDirectoryName(preferences.FilePath)!;
        var paths = MidoraProgramData.Resolve(root);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        MusicSlot slot = new(paths);
        slot.EnsureStorageReady();
        List<(string Title, string Message, bool Locked)> errors = [];
        MainWindow window = new(slot, (owner, title, message) =>
            errors.Add((title, message, ((DesktopSessionController)owner.DataContext).IsMainWindowTaskLocked)));
        Set(window, "_preferenceStore", new ApplicationPreferencesStore(preferences.FilePath));
        var session = (DesktopSessionController)Field(window, "_session")!;
        ((DispatcherTimer)Field(window, "_playbackTimer")!).Stop();
        var fixture = CreateFixture();
        bool activated = false;
        try
        {
            if (crossLane)
            {
                AddEventLanes(fixture.Project, fixture.Midi, fixture.Logical, fixture.Instrument);
                ActivateWithoutAudio(session, fixture.Project);
                activated = true;
                window.Content = null;
                VerifyMultiLaneCommands(window, session, slot, Settle);
                Assert.Empty(errors);
                Assert.Null(PresentationSource.FromVisual(window));
                return;
            }
            ActivateWithoutAudio(session, fixture.Project);
            activated = true;
            VerifyEditProgressOnDispatcher(window, session);
            Assert.Empty(errors);
            Action failAudition = () => throw new InvalidOperationException("Preview failed.");
            Invoke(window, "EndAudition", "Edit Gesture", failAudition, true);
            Assert.Empty(errors);
            Assert.True(session.StatusMessageIsError);
            Invoke(window, "EndAudition", "Stop Preview", failAudition, false);
            Assert.Equal(("Stop Preview", "Preview failed.", false), Assert.Single(errors));
            errors.Clear();
            session.SetStatusMessage(null);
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
            Invoke(window, "EnterRegion", piano, false);
            Invoke(window, "OnPasteClick", window, new RoutedEventArgs());
            Settle();
            Assert.Empty(errors);
            Assert.False(session.StatusMessageIsError);
            Assert.Contains("empty", session.StatusMessage);
            Assert.Empty(session.Document!.History);
            Click(copy);
            var original = slot.Query();
            Assert.True(original.Timeline.HasValue, $"Music copy: {session.StatusMessage} (empty={original.Empty}, type={original.Objects?.Family})");
            Assert.Equal(2, original.Timeline?.Count);
            Assert.Equal(original, new MusicSlot(paths).Query());
            CurrentTestStage = "C3g typed selection: switching to a CC lane blocks note actions, not Paste or Snap";
            var cc = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.EventLanes, Tag = "ParameterLanes", DataContext = workspace };
            var velocity = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.Velocity, Tag = "Velocity", DataContext = workspace };
            var selectedNotes = workspace.Selection.SharedIds;
            Invoke(window, "EnterRegion", cc, false);
            foreach (var key in new[] { Key.Delete, Key.P, Key.E, Key.T, Key.Q, Key.X, Key.C, Key.D })
                Assert.Equal(false, Invoke(window, "AllowsRegionSelection", workspace, key));
            Invoke(window, "InvokeRegionSelectionCommand", workspace, Key.Delete);
            Invoke(window, "OnEditMusicMenuOpened", window.EditMenu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, window.EditMenu));
            Settle();
            Assert.False(window.EditCut.IsEnabled || window.EditCopy.IsEnabled || window.EditDuplicate.IsEnabled);
            Assert.Same(selectedNotes, workspace.Selection.SharedIds);
            Assert.Empty(session.Document!.History);
            // No visual tree owns these controls. The production command region
            // deliberately holds only weak references; keep the test surfaces
            // alive through the same asynchronous boundary as a real visual tree.
            GC.Collect();
            Assert.Same(cc, ((WeakReference<FrameworkElement>)Field(window, "_regionElement")!).TryGetTarget(out var target)
                ? target : null);
            Assert.Same(workspace.LaneEditorSettings, Invoke(window, "GetFocusedEditorSettings"));
            Invoke(window, "EnterRegion", velocity, false);
            Assert.Equal(true, Invoke(window, "AllowsRegionSelection", workspace, Key.C));
            Assert.Same(workspace.LaneEditorSettings, Invoke(window, "GetFocusedEditorSettings"));
            Invoke(window, "EnterRegion", piano, false);
            Assert.Same(workspace.EditorSettings, Invoke(window, "GetFocusedEditorSettings"));
            GC.KeepAlive(velocity);
            Assert.Equal(true, Invoke(window, "AllowsRegionSelection", workspace, Key.Delete));
            Assert.Same(selectedNotes, workspace.Selection.SharedIds);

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
            Assert.Equal(Visibility.Collapsed, window.ResetMusicMenu.Visibility);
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
            Assert.Equal("Clear Music Clipboard", Assert.Single(errors).Title);
            Assert.False(errors[0].Locked);
            Assert.True(session.StatusMessageIsError);
            Assert.Equal(next.Change, slot.Query().Change);
            Click(paste);
            Assert.Equal(2, errors.Count);
            Assert.Equal("Paste Music", errors[1].Title);
            Assert.False(errors[1].Locked);
            Assert.True(session.StatusMessageIsError);
            Assert.Empty(session.Document!.History);
            Assert.Same(ids, workspace.Selection.SharedIds);
            CurrentTestStage = "C2d successful paste, clear, undo, redo";
            Click(Get(Build(), "Paste"));
            Assert.False(session.StatusMessageIsError);
            Assert.Equal(2, errors.Count);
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
            Pump();
            CurrentTestStage = "EP-W1 one progress lifetime for selection read and duplicate";
            MidiSegment ActiveMidi() => session.Project!.PureMidiTracks.Single().Segments.Single();
            workspace.Selection.ApplyRange(ActiveMidi().Notes.Take(2).Select(n => n.Id).ToArray(),
                WorkspaceSelectionRangeMode.Replace, new(WorkspaceTimelineSelectionKind.DirectMidiNote, fixture.Midi.Id));
            workspace.EditCursorTick = 3400;
            HashSet<DesktopTaskViewModel> tasks = [];
            void RecordTask(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(session.ActiveForegroundTask) && session.ActiveForegroundTask is { } task)
                    tasks.Add(task);
            }
            session.PropertyChanged += RecordTask;
            try
            {
                Invoke(window, "DuplicateFocusedSelection");
                Settle();
            }
            finally { session.PropertyChanged -= RecordTask; }
            var duplicate = Assert.Single(tasks);
            Assert.Equal("Duplicate Selection", duplicate.Name);
            Assert.True(duplicate.Status == "Succeeded", duplicate.Detail);
            Assert.False(duplicate.IsProgressVisible);
            Assert.Equal(304, ActiveMidi().Notes.Count);
            Assert.Equal([3400L, 3408L], ActiveMidi().Notes.Where(n => workspace.Selection.IdSet.Contains(n.Id)).Select(n => n.StartTick));
            session.Undo();
            // Undo restores the selection at Render priority, before the next
            // input. Do not open the next context menu in the same dispatch.
            Pump();
            Assert.Equal(302, ActiveMidi().Notes.Count);
            CurrentTestStage = "EP-W1 stale preparation cannot delete a new selection";
            var frozen = workspace.Selection.SharedIds;
            var beforeRead = session.Document.PublicationRevision;
            var newTarget = ActiveMidi().Notes.First(note => !frozen.Contains(note.Id)).Id;
            var segmentId = ActiveMidi().Id;
            using (var proceed = new ManualResetEventSlim())
            {
                IProjectEditCommand Read(MidoraProject project, CancellationToken token)
                {
                    if (!proceed.Wait(TimeSpan.FromSeconds(5), token)) throw new TimeoutException();
                    return ProjectDomainEditCommands.DeleteDirectMidiNotes(segmentId, frozen);
                }
                var run = (Task<bool>)Invoke(window, "ExecuteDeleteSelectionAsync",
                    (Func<MidoraProject, CancellationToken, IProjectEditCommand>)Read)!;
                try
                {
                    workspace.Selection.ApplyRange([newTarget], WorkspaceSelectionRangeMode.Replace,
                        new(WorkspaceTimelineSelectionKind.DirectMidiNote, segmentId));
                }
                finally { proceed.Set(); }
                Assert.False(Complete(run));
            }
            Assert.Equal(beforeRead, session.Document.PublicationRevision);
            Assert.Equal(newTarget, Assert.Single(workspace.Selection.Ids));
            Assert.Equal(302, ActiveMidi().Notes.Count);
            Assert.Equal(3, errors.Count);
            Assert.Contains("selection changed", errors[^1].Message);
            Assert.False(errors[^1].Locked);
            CurrentTestStage = "C3f cross-TPQN menu variants";
            using (var other = new MidoraProject(384))
            {
                var track = new PureMidiTrack(other) { Name = "Foreign" };
                ProjectGraphConstruction.AddPureMidiTrack(other, new(other) { Name = "Root" }, track, addRoot: true);
                var segment = new MidiSegment(other) { LengthTicks = 400 };
                track.Segments.Add(segment);
                var note = new DirectMidiNote(other) { Key = 62, LengthTicks = 120, NoteOnVelocity = 80 };
                segment.Notes.Add(note);
                using var compilation = new Midora.Playback.ProjectCompilationSession(other);
                using var source = new ProjectDocumentSession(compilation);
                using var receipt = new MusicCopyRequest(source, new(ProjectObjectClipboardKind.DirectMidiNotes,
                    segment.Id), CompressedMidoraIdSet.Create([note.Id])).Publish(slot);
                Assert.Equal(MusicOutcome.Copied, receipt.Complete(source).Outcome);
            }
            workspace.EditCursorTick = 3600;
            var timingMenu = Build();
            Assert.Contains(timingMenu.Items.OfType<MenuItem>(), i => Equals(i.Header, "Paste (Keep Original Ticks)"));
            var alternative = Get(timingMenu, "Paste (Keep Original Ticks)");
            Assert.Equal(Visibility.Visible, alternative.Visibility);
            Assert.True(Get(timingMenu, "Paste Here (Keep Original Ticks)").IsEnabled);
            Click(alternative);
            Assert.True(session.Project.PureMidiTracks.Single().Segments.Single().Notes.Any(n => n.StartTick == 3600), session.StatusMessage);
            Assert.Equal(120, session.Project.PureMidiTracks.Single().Segments.Single().Notes.Single(n => n.StartTick == 3600).LengthTicks);
            session.Undo();
            Pump();
            Click(Get(Build(), "Paste"));
            Assert.True(session.Project.PureMidiTracks.Single().Segments.Single().Notes.Any(n => n.StartTick == 3600), session.StatusMessage);
            Assert.Equal(60, session.Project.PureMidiTracks.Single().Segments.Single().Notes.Single(n => n.StartTick == 3600).LengthTicks);
            CurrentTestStage = "C3f browser menu and track header use the same slot";
            var arrangement = session.OpenArrangement();
            var browser = new ListBox { DataContext = arrangement, ItemsSource = arrangement.EventInstrumentBrowser };
            arrangement.SelectedBrowserInstrumentId = fixture.Instrument.Id;
            var browserMenu = new ContextMenu { PlacementTarget = browser };
            var browserCopy = new MenuItem { Header = "Copy" };
            var browserPaste = new MenuItem { Header = "Paste" };
            browserMenu.Items.Add(browserCopy);
            browserMenu.Items.Add(browserPaste);
            Invoke(window, "OnStructureMusicMenuOpened", browserMenu, new RoutedEventArgs(ContextMenu.OpenedEvent, browserMenu));
            Settle();
            Assert.True(browserCopy.IsEnabled);
            Assert.False(browserPaste.IsEnabled);
            Assert.False(browserMenu.IsOpen);
            Invoke(window, "OnCopyClick", browserCopy, new RoutedEventArgs(MenuItem.ClickEvent, browserCopy));
            Settle();
            Assert.Equal(ProjectObjectClipboardKind.EventInstrument, slot.Query().Objects?.Family);
            CurrentTestStage = "C3f track header to blank Arrangement";
            var sourceTrack = session.Project!.PureMidiTracks.Single(t => t.Segments.Any(s => s.Id == fixture.Midi.Id));
            int tracks = session.Project.PureMidiTracks.Count;
            arrangement.SelectedArrangementTrackId = sourceTrack.Id;
            CurrentTestStage = "C3g keyboard after track header -> blank browser; frozen menu invalidation";
            int definitions = session.Project.EventInstruments.Count;
            var arrangementSurface = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.Arrangement, DataContext = arrangement };
            Invoke(window, "EnterRegion", arrangementSurface, true);
            Invoke(window, "TrackCommandInput", browser, null);
            arrangement.SelectedBrowserInstrumentId = null;
            Invoke(window, "OnEditMusicMenuOpened", window.EditMenu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, window.EditMenu));
            Settle();
            Assert.True(window.EditPaste.IsEnabled, window.EditPaste.ToolTip as string);
            Assert.False(window.EditCopy.IsEnabled);
            Invoke(window, "EnterRegion", arrangementSurface, false);
            Invoke(window, "EnterRegion", browser, false);
            Invoke(window, "OnPasteClick", window.EditPaste, new RoutedEventArgs());
            Settle();
            Assert.Equal(definitions, session.Project.EventInstruments.Count);
            Invoke(window, "OnPasteClick", window, new RoutedEventArgs());
            Settle();
            Assert.Equal(definitions + 1, session.Project.EventInstruments.Count);
            Assert.Equal(fixture.Instrument.Id, session.Project.EventInstruments[0].Id);
            Assert.Equal(tracks, session.Project.PureMidiTracks.Count);
            Assert.Equal(sourceTrack.Id, arrangement.SelectedArrangementTrackId);
            session.Undo();
            Settle();
            Assert.Equal(definitions, session.Project.EventInstruments.Count);
            arrangement.SelectedArrangementTrackId = sourceTrack.Id;
            Invoke(window, "EnterRegion", arrangementSurface, true);
            CurrentTestStage = "C3f track header to blank Arrangement";
            var header = new ContextMenu();
            var copyTrack = new MenuItem { Header = "Copy" };
            var pasteTrack = new MenuItem { Header = "Paste" };
            header.Items.Add(copyTrack);
            header.Items.Add(pasteTrack);
            Invoke(window, "BindObjectMenu", header, MusicCommandContext.For(session.Document, arrangement,
                MusicCommandContext.Site.Header, sourceTrack.Id));
            Settle();
            Assert.True(copyTrack.IsEnabled);
            Invoke(window, "OnCopyClick", copyTrack, new RoutedEventArgs(MenuItem.ClickEvent, copyTrack));
            Settle();
            Assert.Equal(ProjectObjectClipboardKind.PureMidiTrack, slot.Query().Objects?.Family);
            arrangement.SelectedArrangementTrackId = null;
            Invoke(window, "BindObjectMenu", header, MusicCommandContext.For(session.Document, arrangement,
                MusicCommandContext.Site.Arrangement));
            Settle();
            Assert.True(pasteTrack.IsEnabled, pasteTrack.ToolTip as string);
            Invoke(window, "OnPasteClick", pasteTrack, new RoutedEventArgs(MenuItem.ClickEvent, pasteTrack));
            Settle();
            Assert.Equal(tracks + 1, session.Project.PureMidiTracks.Count);
            Assert.NotNull(arrangement.SelectedArrangementTrackId);
            Assert.NotEqual(sourceTrack.Id, arrangement.SelectedArrangementTrackId);
            Assert.False(header.IsOpen);
            CurrentTestStage = "C3h logical header: both modes from the same frozen generation";
            using (var other = new MidoraProject(384))
            {
                var instrument = EventInstrumentLibrary.Create(other, "C3h");
                var logical = new LogicalTrack(other) { Name = "Other logical" };
                ProjectGraphConstruction.AddIndependentLogicalTrack(other, logical, instrument.Id);
                logical.Segments.Add(new(other) { LengthTicks = 144 });
                using var compilation = new Midora.Playback.ProjectCompilationSession(other);
                using var source = new ProjectDocumentSession(compilation);
                using var receipt = new MusicCopyRequest(source, new(ProjectObjectClipboardKind.LogicalTrack,
                    logical.Id), CompressedMidoraIdSet.Create([logical.Id])).Publish(slot);
                Assert.Equal(MusicOutcome.Copied, receipt.Complete(source).Outcome);
            }
            arrangement.SelectedArrangementTrackId = null;
            Invoke(window, "BindObjectMenu", header, MusicCommandContext.For(session.Document, arrangement,
                MusicCommandContext.Site.Arrangement));
            Settle();
            Assert.True(pasteTrack.IsEnabled, pasteTrack.ToolTip as string);
            var keepLogical = Get(header, "Paste (Keep Original Ticks)");
            Assert.Equal(Visibility.Visible, keepLogical.Visibility);
            Click(keepLogical);
            Assert.Equal(144, session.Project.Tracks.Last().Segments.Single().LengthTicks);
            Assert.Equal(definitions + 1, session.Project.EventInstruments.Count);
            session.Undo();
            Settle();
            arrangement.SelectedArrangementTrackId = null;
            Invoke(window, "EnterRegion", arrangementSurface, false);
            Invoke(window, "OnPasteClick", window, new RoutedEventArgs());
            Settle();
            Assert.Equal(72, session.Project.Tracks.Last().Segments.Single().LengthTicks);
            Assert.Equal(definitions + 1, session.Project.EventInstruments.Count);
            Assert.False(header.IsOpen);
            Assert.Equal(slot.Query(), new MusicSlot(paths).Query());
            Assert.Null(PresentationSource.FromVisual(window));

            CurrentTestStage = "C4b detached recovery menu; no dialog";
            errors.Clear();
            using var storage = new MusicSlotFiles(paths);
            var index = File.ReadAllBytes(storage.Index);
            var unknown = (byte[])index.Clone();
            unknown[8]++;
            File.WriteAllBytes(storage.Index, unknown);
            InspectEdit();
            Assert.Equal(Visibility.Collapsed, window.ResetMusicMenu.Visibility);
            Assert.False(window.ClearMusicMenu.IsEnabled);
            Assert.Contains("compatible version", window.ClearMusicMenu.ToolTip as string);
            Assert.Empty(errors);
            Invoke(window, "OnPasteClick", window, new RoutedEventArgs());
            Settle();
            Assert.Contains("compatible version", Assert.Single(errors).Message);
            Assert.True(session.StatusMessageIsError);
            Assert.False(errors[0].Locked);
            errors.Clear();
            File.WriteAllBytes(storage.Index, index);
            File.Delete(Assert.Single(Directory.GetFiles(storage.Data, "*.music")));
            InspectEdit();
            Assert.False(window.ClearMusicMenu.IsEnabled);
            Assert.True(window.ResetMusicMenu.IsEnabled);
            Assert.Empty(errors);
            Invoke(window, "OnPasteClick", window, new RoutedEventArgs());
            Settle();
            Assert.False(Assert.Single(errors).Locked);
            Assert.True(session.StatusMessageIsError);
            Assert.DoesNotContain("is empty", session.StatusMessage);
            Assert.Equal(Visibility.Visible, window.ResetMusicMenu.Visibility);
            var damage = Assert.IsType<MusicDamage>(window.ResetMusicMenu.Tag);
            Assert.Equal(index, File.ReadAllBytes(storage.Index));
            slot.ResetDamage(damage);
            InspectEdit();
            Assert.Null(window.ResetMusicMenu.Tag);
            Assert.Equal(Visibility.Collapsed, window.ResetMusicMenu.Visibility);
            Assert.True(slot.Query().Empty);
            Assert.Null(PresentationSource.FromVisual(window));
            GC.KeepAlive(arrangementSurface);
            GC.KeepAlive(browser);

            void InspectEdit()
            {
                Invoke(window, "OnEditMusicMenuOpened", window.EditMenu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, window.EditMenu));
                Settle();
                PumpUntil(() => !Equals(window.ClearMusicMenu.ToolTip, "Reading music clipboard…"));
            }

            ContextMenu Build()
            {
                var model = new ContextMenu { PlacementTarget = piano };
                Invoke(window, "OnTimelineContextMenuOpened", model, new RoutedEventArgs(ContextMenu.OpenedEvent, model));
                Settle();
                Assert.False(model.IsOpen);
                return model;
            }
            static MenuItem Get(ContextMenu model, string header) => Assert.Single(model.Items.OfType<MenuItem>(), i => Equals(i.Header, header));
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

    private static void AddEventLanes(MidoraProject project, MidiSegment midi, Segment logical, EventInstrument instrument)
    {
        var first = logical.ParameterLanes[0].Points;
        first[0] = first[0] with { Interpolation = CurveInterpolation.Step };
        foreach (var cc in new[] { 7, 74 })
        {
            long tick = cc == 7 ? 80 : 96;
            midi.ChannelEvents.Add(new(project) { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = cc, Data2 = 77 });
            instrument.SubVoices[0].Events.Add(new(project) { Tick = tick, Kind = TemplateEventKind.ControlChange, Number = cc, Value = 77 });
            LogicalParameterDefinition parameter = new(project) { Name = $"Parameter {cc}", Maximum = 127, DisplayMaximum = 127 };
            instrument.LogicalParameters.Add(parameter);
            LogicalParameterLane lane = new(project) { ParameterId = parameter.Id };
            lane.Points.Add(new(project, tick, 77, CurveInterpolation.Step));
            logical.ParameterLanes.Add(lane);
        }
    }

    private static void VerifyMultiLaneCommands(MainWindow window, DesktopSessionController session, MusicSlot slot, Action settle)
    {
        MidiSegment Midi() => session.Project!.PureMidiTracks.Single().Segments.Single();
        Segment Logical() => session.Project!.Tracks.Single().Segments.Single();
        SubVoice Voice() => session.Project!.EventInstruments.Single().SubVoices.Single();
        int[] controllers = [11, 7, 74];

        var midi = session.OpenSegment(Midi().Id);
        foreach (int cc in controllers) midi.AddDirectMidiLaneTarget(new(DirectMidiChannelEventKind.ControlChange, cc));
        session.RefreshWorkspace(midi);
        Check(midi, i => Select(midi, midi.ParameterLaneOptions.Single(o => o.DirectMidiTarget?.Data1 == controllers[i])),
            () => Midi().ChannelEvents.Select(e => e.Id).ToArray());
        var logical = session.OpenSegment(Logical().Id);
        Check(logical, i => Select(logical, logical.ParameterLaneOptions.Single(o => o.LaneId == Logical().ParameterLanes[i].Id)),
            () => Logical().ParameterLanes.SelectMany(l => l.Points.Select(p => p.Id)).ToArray());
        var instrument = session.OpenInstrument(session.Project!.EventInstruments.Single().Id);
        instrument.ActiveSectionIndex = 1;
        session.RefreshWorkspace(instrument);
        Check(instrument, i =>
        {
            var target = MidiValueTarget.ControlChange(controllers[i]);
            Assert.True(instrument.TryActivateEventLane(target));
            instrument.PresentedLane = (window, Voice().Id, LaneTabKey.From(target));
        }, () => Voice().Events.Where(e => e.Kind == TemplateEventKind.ControlChange).Select(e => e.Id).ToArray());

        void Select(TimelineWorkspaceViewModel view, ParameterLaneOption option)
        {
            view.IsLowerEditorVisible = true;
            view.ActiveParameterLaneIndex = view.ParameterLaneOptions.IndexOf(option);
            view.PresentedLane = (window, view.ObjectId!.Value, LaneTabKey.From(option));
        }

        void Check(WorkspaceViewModel view, Action<int> activate, Func<MidoraId[]> read)
        {
            CurrentTestStage = $"Multi-lane event shortcuts {view.Key}";
            var lane = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.EventLanes, DataContext = view,
                Tag = view is TimelineWorkspaceViewModel ? "ParameterLanes" : "SubVoiceEvents" };
            var ids = read();
            Assert.Equal(3, ids.Length);
            activate(0);
            Invoke(window, "EnterRegion", lane, false);
            view.Selection.Replace(ids[0], MainWindow.GetTimelineSelectionSource(view, lane)!.Value);
            activate(1);
            view.Selection.ApplyRange([ids[1]], WorkspaceSelectionRangeMode.Toggle,
                MainWindow.GetTimelineSelectionSource(view, lane)!.Value);
            Assert.Null(view.Selection.HomogeneousTimelineSource);
            Assert.Equal(2, view.Selection.Ids.Count);

            // Cold keyboard path: no menu, selection cache or List required.
            var before = slot.Query();
            Invoke(window, "InvokeRegionSelectionCommand", view, Key.C);
            settle();
            var copied = slot.Query();
            Assert.True(before.Change != copied.Change, $"Ctrl+C {view.Key}: {session.StatusMessage}");
            Assert.Equal(2, copied.Timeline?.Count ?? copied.Objects?.Count);
            Key[] common = [Key.C, Key.X, Key.P, Key.Delete];
            foreach (var key in common)
                Assert.Equal(true, Invoke(window, "AllowsRegionSelection", view, key));
            foreach (var key in new[] { Key.Q, Key.E, Key.T, Key.D })
                Assert.Equal(false, Invoke(window, "AllowsRegionSelection", view, key));
            var input = ObjectPropertiesSelectionContext.Capture(view);
            var properties = ObjectPropertiesProjection.ReadMultiSelection(session.Project!, input, default, null);
            Assert.True(ObjectPropertiesProjection.CanEditInPropertiesDialog(view, properties));
            Assert.Equal(2, input.Ids.Count);
            if (view == midi) Assert.Contains(properties.Fields, f => f.Key == "batch.midiEvent.value" && f.IsEditable);

            // Test the actual template connection, not just the menu builder.
            // Do this after the cold Ctrl+C check so the toolbar cannot warm its selection.
            var template = (DataTemplate)window.FindResource(new DataTemplateKey(view.GetType()));
            var root = (FrameworkElement)template.LoadContent();
            var tools = Assert.IsType<TimelineSurface>(root.FindName(view is InstrumentWorkspaceViewModel
                ? "SubVoiceEventTimeline" : "SegmentParameterTimeline"));
            tools.DataContext = view;
            tools.CanEdit = true;
            tools.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Pump();
            Assert.Null(PresentationSource.FromVisual(tools));
            Assert.NotNull(tools.SelectionActionAvailabilityProvider);
            var kind = view is InstrumentWorkspaceViewModel ? TimelineItemKind.TemplateEvent :
                view == midi ? TimelineItemKind.DirectMidiEvent : TimelineItemKind.LogicalParameterPoint;
            void CheckTools(bool singleLane)
            {
                var selection = view.Selection;
                tools.SelectionSnapshot = new(selection.Revision, selection.SharedIds, selection.Primary,
                    [new TimelineRenderItem(ids[1], kind, 80, 80, 0, .5, 0, TimelineItemState.None)]);
                Assert.True(tools.HasSelectionToolTarget);
                bool Enabled(TimelineSelectionAction action) =>
                    (bool)Invoke(tools, "SelectionActionEnabled", (int)action)!;
                TimelineSelectionAction[] valueTools =
                    [TimelineSelectionAction.BatchEdit, TimelineSelectionAction.FlipHorizontal, TimelineSelectionAction.Scale];
                // A newly cross-lane selection cannot borrow the previous
                // single-lane permissions, even before the next redraw.
                if (!singleLane) Assert.All(valueTools, action => Assert.False(Enabled(action)));
                Invoke(tools, "EnsureSelectionActionAvailability");
                PumpUntil(() => Field(tools, "_availableSelectionActions") != null);
                foreach (var action in valueTools)
                    Assert.True(Enabled(action) == singleLane, $"{view.Key}: {action}, singleLane={singleLane}");
                foreach (var action in new[] { TimelineSelectionAction.Copy, TimelineSelectionAction.Cut, TimelineSelectionAction.Delete,
                             TimelineSelectionAction.Quantize, TimelineSelectionAction.Properties, TimelineSelectionAction.DeselectAll })
                    Assert.True(Enabled(action), $"{view.Key}: {action} should remain available, singleLane={singleLane}");
            }
            CheckTools(singleLane: false);
            view.Selection.Replace(ids[1], MainWindow.GetTimelineSelectionSource(view, lane)!.Value);
            CheckTools(singleLane: true);
            activate(0);
            view.Selection.ApplyRange([ids[0]], WorkspaceSelectionRangeMode.Toggle, MainWindow.GetTimelineSelectionSource(view, lane)!.Value);
            activate(1);
            CheckTools(singleLane: false);

            activate(2);
            foreach (var key in common)
                Assert.Equal(false, Invoke(window, "AllowsRegionSelection", view, key));
            Invoke(window, "InvokeRegionSelectionCommand", view, Key.Delete);
            settle();
            Assert.Equal(ids, read());

            var state = view.ObjectList;
            state.IsVisible = true;
            state.SetActive(true);
            var pane = new TimelineObjectListPane { DataContext = view, Source = state.Source, IsActive = true };
            state.ApplyFilter(new ObjectListFilter { Tick = ListIntervals<long>.Parse("80", "tick", 0, long.MaxValue) });
            Invoke(window, "EnterRegion", pane, false);
            Invoke(window, "InvokeRegionSelectionCommand", view, Key.C);
            settle();
            var filtered = slot.Query();
            Assert.Equal(1, filtered.Timeline?.Count ?? filtered.Objects?.Count);
            var listSelection = Invoke(window, "GetCachedObjectListSelection", view);
            Assert.Single(Assert.IsType<TimelineObjectSelection>(listSelection).Ids);
            activate(1);
            CheckTools(singleLane: false);
            Assert.Same(listSelection, Invoke(window, "GetCachedObjectListSelection", view));
            tools.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            activate(0);
            Invoke(window, "EnterRegion", lane, false);
            Invoke(window, "OnEditMusicMenuOpened", window.EditMenu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, window.EditMenu));
            // The List partition is filtered. Reclassification for the Lane
            // asynchronously precedes the clipboard read observed by settle.
            PumpUntil(() => !Equals(window.ClearMusicMenu.ToolTip, "Reading music clipboard…"));
            settle();
            Assert.True(window.EditCut.IsEnabled && window.EditCopy.IsEnabled,
                $"{view.Key}: cut={window.EditCut.ToolTip}, copy={window.EditCopy.ToolTip}");
            Invoke(window, "InvokeRegionSelectionCommand", view, Key.X);
            settle();
            var cut = slot.Query();
            Assert.NotEqual(filtered.Change, cut.Change);
            Assert.Equal(2, cut.Timeline?.Count ?? cut.Objects?.Count);
            Assert.Equal(ids[2], Assert.Single(read()));
            session.Undo();
            Assert.Equal(ids, read());
            pane.Source = null;
            pane.IsActive = false;
            state.ApplyFilter(null);
            state.IsVisible = false;
            GC.KeepAlive(lane);
        }
    }

    // Real dispatcher + compiled bindings, no presentation source or native input.
    private static void VerifyEditProgressOnDispatcher(MainWindow window, DesktopSessionController session)
    {
        CurrentTestStage = "EP-W1 delayed progress and cancellation";
        Task<bool> Run(Func<CancellationToken, Task> work) =>
            (Task<bool>)Invoke(window, "RunEditOperationAsync", "Editing", work, true, null, false)!;
        Assert.True(Complete(Run(token =>
        {
            Assert.True(session.IsMainWindowTaskLocked);
            Assert.False(session.ActiveForegroundTask!.IsProgressVisible);
            return Task.CompletedTask;
        })));
        Pump();
        Assert.Equal(Visibility.Collapsed, window.TaskLockOverlay.Visibility);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> pending = Run(token => gate.Task.WaitAsync(token));
        try
        {
            var active = Assert.IsType<DesktopTaskViewModel>(session.ActiveForegroundTask);
            active.Report("Preparing edit", 0.4);
            Assert.False(Complete(Run(_ => throw new InvalidOperationException("Should not reenter"))));
            Assert.Same(active, session.ActiveForegroundTask);
            PumpUntil(() => window.TaskLockPanel.Visibility == Visibility.Visible);
            Assert.True(active.IsMainProgressVisible);
            Assert.Equal(Visibility.Visible, window.TaskLockOverlay.Visibility);
            Assert.True(window.TaskLockCancelButton.IsEnabled);
            Assert.Same(active, window.TaskLockCancelButton.Tag);
            using (active.SuspendForConfirmation())
            {
                Pump();
                Assert.Equal(Visibility.Collapsed, window.TaskLockPanel.Visibility);
                Assert.True(session.IsMainWindowTaskLocked);
            }
            Pump();
            Assert.Equal(Visibility.Visible, window.TaskLockPanel.Visibility);
            active.RequestCancel();
            Assert.False(Complete(pending));
            Assert.Equal("Cancelled", active.Status);
            Assert.False(session.StatusMessageIsError);
            Assert.False(session.IsMainWindowTaskLocked);
            Pump();
            Assert.Equal(Visibility.Collapsed, window.TaskLockOverlay.Visibility);
        }
        finally
        {
            gate.TrySetResult();
            if (!pending.IsCompleted) Complete(pending);
        }
        CurrentTestStage = "C4e detached desktop music commands";
    }
}
