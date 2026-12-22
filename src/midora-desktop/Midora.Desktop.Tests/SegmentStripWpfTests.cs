using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    private static void VerifyPianoWindow(TimelineSurface piano, TimelineSurface strip)
    {
        Assert.Equal(TimelineSurfaceMode.PianoRoll, piano.SurfaceMode);
        Assert.True(piano.ActualHeight > 24);
        var expected = new PianoKeyWindow(piano.FirstLane,
            Math.Min(128, piano.FirstLane + (piano.ActualHeight - 24) / piano.LaneHeight));
        Assert.Equal(expected, piano.VisibleKeys);
        Assert.Equal(expected, strip.StripKeys);
    }

    private static void VerifySegmentStrip(MainWindow window, DesktopSessionController session, Segment logical, MidiSegment midi,
        Action<string> report)
    {
        CurrentTestStage = "Strip: detached Segment BAML, independent command targets and projection lifetime";
        var template = (DataTemplate)window.FindResource(new DataTemplateKey(typeof(TimelineWorkspaceViewModel)));
        var root = Assert.IsType<Grid>(template.LoadContent());
        root.Resources.MergedDictionaries.Add(window.Resources);
        var frame = new AdornerDecorator { Child = root };
        var toggle = Assert.IsType<ToggleButton>(root.FindName("SegmentsToggle"));
        var host = Assert.IsType<ContentControl>(root.FindName("StripHost"));
        var grip = Assert.IsType<GridSplitter>(root.FindName("StripSplitter"));
        var piano = Assert.IsType<TimelineSurface>(root.FindName("Timeline"));
        var coordinates = Assert.IsType<TextBlock>(root.FindName("TimelineCoordinates"));
        var readout = Assert.IsType<StackPanel>(coordinates.Parent);
        void Arrange(int height = 840)
        {
            frame.Measure(new Size(1600, height));
            frame.Arrange(new Rect(0, 0, 1600, height));
            root.UpdateLayout();
            Pump();
            root.UpdateLayout();
        }
        void Press(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Arrange();
        }
        void Resize(bool cancel)
        {
            double previous = host.ActualHeight;
            Assert.True(grip.ShowsPreview);
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(0, 18) { RoutedEvent = Thumb.DragDeltaEvent });
            Arrange();
            Assert.Equal(previous, host.ActualHeight);
            Assert.NotEmpty(frame.AdornerLayer.GetAdorners(grip)!);
            grip.RaiseEvent(new DragCompletedEventArgs(0, 18, cancel) { RoutedEvent = Thumb.DragCompletedEvent });
            Arrange();
            Assert.Equal(cancel ? previous : previous + 18, host.ActualHeight);
            Assert.Null(frame.AdornerLayer.GetAdorners(grip));
        }
        foreach (var id in new[] { logical.Id, midi.Id })
        {
            var view = session.OpenSegment(id);
            var strip = view.Strip;
            root.DataContext = view;
            view.ShowTracks = true;
            view.ObjectList.IsVisible = true;
            view.IsLowerEditorVisible = true;
            view.ToolMode = TimelineToolMode.Select;
            var note = id == logical.Id ? logical.Notes.First().Id : midi.Notes.First().Id;
            session.SelectWorkspaceObject(view, note);
            Arrange();
            Assert.Equal(Visibility.Visible, ((StackPanel)toggle.Parent).Visibility);
            Assert.False(toggle.IsChecked);
            Assert.Empty(Descendants<TimelineSurface>(host));
            Assert.NotNull(strip.Editing);
            Assert.Same(strip.Editing, piano.SegmentEditing);
            Assert.Equal(view.RangeEndTick, strip.Editing.Owner.LocalEnd);
            double height = piano.ActualHeight;
            Invoke(toggle, "OnClick");
            Arrange();
            Assert.True(strip.IsPresented);
            Assert.Same(view, host.Content);
            Assert.NotNull(host.ContentTemplate);
            var surface = Assert.Single(Descendants<TimelineSurface>(host));
            Assert.Same(view, surface.DataContext);
            Assert.Same(strip.Snapshot, surface.Snapshot);
            Assert.Equal(TimelineSurfaceMode.SegmentStrip, surface.SurfaceMode);
            Assert.False(surface.IsTimeRangeSelectionEnabled);
            Assert.Equal(strip.Guide, surface.StripGuide);
            VerifyPianoWindow(piano, surface);
            Assert.Same(strip.Editing, surface.SegmentEditing);
            Assert.Equal(session.ArrangementEditorSettings.DefaultLengthTicks, surface.DefaultCreationLengthTicks);
            Assert.Same(session.ArrangementEditorSettings, strip.ArrangementSettings);
            long previewEnd = strip.Editing!.Owner.End - 1;
            strip.Editing.PreviewEnd = previewEnd;
            Arrange();
            Assert.Equal(previewEnd, surface.SegmentPreviewEnd);
            Assert.Equal(previewEnd, piano.SegmentPreviewEnd);
            strip.Editing.PreviewEnd = null;
            Assert.Null(surface.SegmentPreviewEnd);
            Assert.Null(piano.SegmentPreviewEnd);
            Assert.True(surface.ActualWidth > 0);
            var overview = Assert.Single(Descendants<TimelineOverviewSurface>(host));
            Assert.Equal(22, overview.ActualHeight);
            Assert.Equal(96, surface.ActualHeight);
            Assert.Equal(surface.ActualWidth, overview.ActualWidth);
            Assert.Equal(new Point(0, surface.ActualHeight), overview.TranslatePoint(new(), surface));
            Assert.Same(strip.Snapshot, overview.Snapshot);
            Assert.Equal(strip.TimelineExtentEndTick, overview.ExtentEndTick);
            Assert.Equal(strip.PlaybackTick, overview.PlaybackCursorTick);
            Assert.Equal(strip.EditCursorTick, overview.EditCursorTick);
            Assert.Equal(height - 101 - overview.ActualHeight, piano.ActualHeight);
            Assert.Equal(5, grip.ActualHeight);
            var initialKeys = (view.FirstLane, view.LaneHeight);
            var originalWindow = surface.StripKeys;
            view.FirstLane = 11;
            Arrange();
            VerifyPianoWindow(piano, surface);
            Assert.Equal(11, surface.StripKeys.FirstLane);
            view.LaneHeight = 26;
            Arrange();
            VerifyPianoWindow(piano, surface);
            var zoomed = surface.StripKeys;
            view.IsLowerEditorVisible = false;
            Arrange();
            VerifyPianoWindow(piano, surface);
            Assert.True(surface.StripKeys.EndLane > zoomed.EndLane);
            view.IsLowerEditorVisible = true;
            (view.FirstLane, view.LaneHeight) = initialKeys;
            Arrange();
            Assert.Equal(originalWindow, surface.StripKeys);
            Resize(true);
            Resize(false);
            Assert.Equal(114 + overview.ActualHeight, strip.RowHeight.Value);
            Arrange(460);
            VerifyPianoWindow(piano, surface);
            Assert.True(piano.ActualHeight >= 110, $"Piano {piano.ActualHeight}, strip {host.ActualHeight}, lower editor {root.RowDefinitions[3].ActualHeight}");
            Arrange();
            Assert.Equal(114, surface.ActualHeight);

            var lower = (view.StartTick, view.TickSpan, view.EditCursorTick);
            strip.RowHeight = new GridLength(SegmentStrip.MinimumRowHeight);
            Arrange();
            Assert.Equal(SegmentStrip.MinHeight, surface.ActualHeight);
            Assert.True(surface.LaneHeight >= 40);
            Assert.Equal(22, overview.ActualHeight);
            Assert.Equal(new Point(0, surface.ActualHeight), overview.TranslatePoint(new(), surface));
            strip.RowHeight = new GridLength(114 + overview.ActualHeight);
            Arrange();
            Invoke(window, "TrackCommandInput", overview, null);
            Assert.Equal(EditorArea.SegmentStrip, ((CommandRegion)Field(window, "_region")!).Area);
            strip.TickSpan = 256;
            strip.StartTick = 0;
            Arrange();
            Assert.Equal(256, overview.TickSpan);
            Assert.Same(strip.HorizontalAxis, overview.Axis);
            var savedView = strip.View;
            Assert.True(overview.BeginNavigation(new(2, 11)));
            overview.UpdateNavigation(overview.ActualWidth / 4);
            Assert.Equal(256, strip.StartTick + strip.TickSpan);
            Assert.True(surface.StartTick > 0);
            Assert.Equal(strip.TickSpan, surface.TickSpan);
            Assert.Equal(savedView, strip.View);
            Assert.Equal(lower, (view.StartTick, view.TickSpan, view.EditCursorTick));
            overview.CancelNavigation();
            Assert.Equal(0, surface.StartTick);
            Assert.Equal(256, strip.TickSpan);
            Assert.True(overview.BeginNavigation(new(overview.ActualWidth, 11)));
            overview.FinishNavigation(true);
            Assert.Equal(overview.ExtentEndTick - 256, strip.StartTick);
            Assert.Equal(strip.StartTick, surface.StartTick);
            Assert.True(overview.BeginNavigation(new(0, 11)));
            overview.FinishNavigation(true);
            Assert.Equal(0, strip.StartTick);
            Assert.Equal(lower, (view.StartTick, view.TickSpan, view.EditCursorTick));
            strip.StartTick = 99999;
            long span = strip.TickSpan;
            Press(Descendants<Button>(host).Single(b => Equals(b.Tag, "StripIn")));
            Assert.True(strip.TickSpan < span);
            Press(Descendants<Button>(host).Single(b => b.Name == "LocateStrip"));
            Assert.Equal(strip.Guide!.Value.LocateStart(strip.TickSpan), strip.StartTick);
            var reverse = Descendants<Button>(host).Single(b => b.Name == "LocatePiano");
            Assert.True(reverse.IsEnabled);
            var located = strip.StartTick;
            view.StartTick = 123456;
            Press(reverse);
            Assert.Equal(located, strip.StartTick);
            long local = strip.Guide!.Value.LocatePianoTick(located, located + strip.TickSpan, view.RangeStartTick!.Value);
            Assert.Equal(Math.Max(0, local - view.TickSpan / 2), view.StartTick);
            Assert.Equal(view.StartTick, piano.StartTick);
            view.StartTick = lower.StartTick;
            Invoke(window, "OnSegmentStripRuler", surface, new TimelineRulerEventArgs(147, true));
            Assert.Equal(147, strip.EditCursorTick);
            Assert.Equal(lower, (view.StartTick, view.TickSpan, view.EditCursorTick));
            Assert.Equal(EditorArea.SegmentStrip, ((CommandRegion)Field(window, "_region")!).Area);
            bool snap = view.EditorSettings.SnapEnabled, laneSnap = view.LaneEditorSettings.SnapEnabled;
            Assert.Equal(true, Invoke(window, "TryActivateTimelineTool", Key.A));
            Assert.Equal(!snap, view.EditorSettings.SnapEnabled);
            Assert.Equal(laneSnap, view.LaneEditorSettings.SnapEnabled);
            Assert.Equal(true, Invoke(window, "TryActivateTimelineTool", Key.A));
            Assert.Equal(snap, view.EditorSettings.SnapEnabled);
            Assert.Equal(piano.OperationStepTicks, surface.OperationStepTicks);
            Assert.Equal(0, surface.ProjectTickOffset);
            var tools = Assert.IsType<Border>(root.FindName("EditorTools"));
            var shared = Descendants<ToggleButton>(tools)
                .Where(b => b.Tag is "Draw" or "Erase" or "Select" || b.Name == "EditorSnap").ToArray();
            Assert.Equal(4, shared.Length);
            foreach (var button in shared)
            {
                Invoke(window, "TrackCommandInput", button, null);
                Invoke(button, "OnClick");
                Assert.Equal(EditorArea.SegmentStrip, ((CommandRegion)Field(window, "_region")!).Area);
                if (button.Tag is string tool)
                    Assert.Equal(Enum.Parse<TimelineToolMode>(tool), surface.ToolMode);
                else
                    Assert.Equal(!snap, view.EditorSettings.SnapEnabled);
            }
            view.ToolMode = TimelineToolMode.Select;
            view.EditorSettings.SnapEnabled = snap;

            Invoke(window, "OnSelectAllClick", window, new RoutedEventArgs());
            Arrange();
            Assert.Equal(id, Assert.Single(strip.Selection.Ids));
            Assert.Equal(note, Assert.Single(view.Selection.Ids));
            Assert.True(surface.HasSelectionToolTarget);
            Assert.False(view.SelectionTools.IsActive);
            var switchTools = Assert.IsType<Button>(root.FindName("SelectionToolsButton"));
            Assert.True(switchTools.IsEnabled);
            Invoke(window, "TrackCommandInput", switchTools, null);
            Press(switchTools);
            Assert.True(view.SelectionTools.IsActive);
            var toolBounds = Assert.IsType<Rect>(Field(surface, "_selectionToolBounds"));
            Assert.False(toolBounds.IsEmpty);
            Assert.True(toolBounds.Bottom <= surface.ActualHeight);
            foreach (Key key in new[] { Key.C, Key.X, Key.Delete, Key.P, Key.D, Key.Q, Key.T, Key.E })
                Assert.Equal(true, Invoke(window, "AllowsRegionSelection", view, key));
            Assert.Equal(false, Invoke(window, "AllowsRegionSelection", view, Key.F2));
            Assert.Equal(MusicCommandContext.Site.SegmentStrip,
                Assert.IsType<MusicCommandContext>(Invoke(window, "FocusedMusicContext", surface, null)).Place);
            Invoke(window, "PrepareEditorMenu", new object?[] { null });
            Assert.True(window.EditDuplicate.IsEnabled);
            Assert.True(window.EditSelectAll.IsEnabled);
            var menu = surface.ContextMenu;
            menu.PlacementTarget = surface;
            Invoke(window, "OnSegmentStripContextMenuOpened", menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            Assert.False(menu.IsOpen);
            var commands = menu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header);
            Assert.True(commands["Open Segment"].IsEnabled);
            foreach (var label in new[] { "Copy", "Cut", "Properties…", "Duplicate", "Delete", "Scale…", "Transpose…", "Batch Edit…", "Flip Vertical" })
                Assert.True(commands[label].IsEnabled, label);
            Assert.Equal(2, commands["Flip Horizontal"].Items.Count);
            Assert.DoesNotContain("Quantize…", commands.Keys);
            Assert.DoesNotContain("Humanize…", commands.Keys);
            Assert.False(commands["Split Here"].IsEnabled);
            Assert.Equal(true, Invoke(window, "TryDeselectAllShortcut", Key.A, ModifierKeys.Control | ModifierKeys.Shift, false, surface));
            Assert.Empty(strip.Selection.Ids);
            Assert.False(view.SelectionTools.IsActive);
            var stale = commands["Select All"];
            stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, stale));
            Assert.Empty(strip.Selection.Ids);
            Invoke(window, "OnSegmentStripContextMenuClosed", menu, new RoutedEventArgs(ContextMenu.ClosedEvent, menu));
            Assert.Empty(menu.Items);
            // Exercise the released, uncaptured phase of a right-button gesture.
            // The tree is detached: no Popup, real capture, focus, or mouse event.
            Assert.False(surface.IsLoaded);
            strip.StartTick = 0;
            strip.TickSpan = 8192;
            var frameView = new TimelineViewport(0, 8192, 0, 1, surface.ActualWidth,
                surface.LaneHeight, surface.LaneHeight);
            Point At(long tick) => new(frameView.TickToX(tick), 36);
            void HoverStrip()
            {
                Invoke(surface, "UpdatePointerPositionText", At(1920), frameView);
                Assert.Equal("(1920)", coordinates.Text);
                Assert.Equal(Visibility.Visible, readout.Visibility);
            }
            Assert.Equal(Visibility.Collapsed, readout.Visibility);
            HoverStrip();
            Invoke(surface, "OnMouseLeave", new MouseEventArgs(Mouse.PrimaryDevice, 0));
            Assert.Equal(Visibility.Collapsed, readout.Visibility);
            var pianoView = new TimelineViewport(0, 8192, 0, 128, piano.ActualWidth - 52,
                piano.ActualHeight - 24, piano.LaneHeight);
            Invoke(piano, "UpdatePointerPositionText", new Point(52, 25), pianoView);
            Assert.Equal("(0, 127)", coordinates.Text);
            Assert.Equal(Visibility.Visible, readout.Visibility);
            Invoke(piano, "ResetPointerPositionText");
            Assert.Equal(Visibility.Collapsed, readout.Visibility);

            void ContextAt(long tick)
            {
                Invoke(surface, "PrepareDelayedContextMenuQuery", At(tick), ModifierKeys.None, false, true);
                PumpUntil(() => Field(surface, "_delayedContextMenuQueryReady") is true);
                Set(surface, "_delayedContextMenuAwaitingMouseUp", false);
                Invoke(surface, "StartDelayedContextMenuTimer");
                Invoke(surface, "TryOpenDelayedContextMenu");
                Assert.False(menu.IsOpen);
            }

            Assert.True(strip.Snapshot!.TryGetItem(id, out var segmentItem));
            Assert.Equal(TimelineToolMode.Select, surface.ToolMode);
            var playback = strip.PlaybackTick;
            void SelectClick(long tick, ModifierKeys modifiers)
            {
                Invoke(surface, "FreezeMarqueeAnchor", At(tick), frameView, MouseButton.Left, modifiers);
                Invoke(surface, "CompleteMarquee", At(tick), At(tick));
                Assert.Equal(view.EditorSettings.SnapAbsolute(tick), strip.EditCursorTick);
                Assert.Equal(strip.EditCursorTick, overview.EditCursorTick);
                Assert.Equal(playback, strip.PlaybackTick);
                Assert.Equal(lower, (view.StartTick, view.TickSpan, view.EditCursorTick));
            }
            view.EditorSettings.SnapEnabled = true;
            strip.SelectAll();
            SelectClick(107, ModifierKeys.Control);
            Assert.Equal(id, strip.Selection.Primary);
            SelectClick(107, ModifierKeys.None);
            Assert.Empty(strip.Selection.Ids);
            view.EditorSettings.SnapEnabled = false;
            SelectClick(131, ModifierKeys.None);
            SelectClick(5701, ModifierKeys.None);
            Assert.Empty(strip.Selection.Ids);
            Assert.Equal(note, view.Selection.Primary);
            strip.EditCursorTick = 147;
            view.EditorSettings.SnapEnabled = snap;
            // No dispatcher pump between Down selection and creating a drag plan.
            // The same direct gesture must be able to select and move a previously unselected item.
            surface.SetCurrentValue(TimelineSurface.CanEditProperty, true);
            Invoke(window, "OnSegmentStripItem", surface,
                new TimelineItemEventArgs(segmentItem, 100, 0, ModifierKeys.None, false));
            Assert.True(surface.SelectionSnapshot!.Contains(id));
            Assert.True(surface.StartStripEdit(segmentItem, TimelineItemEditKind.Move, false));
            Invoke(surface, "ClearCapturedInteraction");
            strip.Deselect();
            Assert.Empty(surface.SelectionSnapshot.Ids);

            ContextAt(100);
            void CheckCuts(bool hit)
            {
                Invoke(window, "OnSegmentStripContextMenuOpened", menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                var byText = menu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header);
                Assert.Equal(hit, byText["Split Here"].IsEnabled);
                var cursorCut = Assert.Single(byText.Values, item => ((string)item.Header).StartsWith("Split at Edit Cursor", StringComparison.Ordinal));
                Assert.True(cursorCut.IsEnabled);
                Assert.Contains("Tick 147", (string)cursorCut.Header);
                Assert.Equal(147, strip.EditCursorTick);
            }
            CheckCuts(true);
            Assert.Equal(id, strip.Selection.Primary);
            long selected = strip.Selection.Revision;
            ContextAt(120);
            ContextAt(5700);
            Assert.Equal(selected, strip.Selection.Revision);
            Assert.Equal(id, strip.Selection.Primary);
            CheckCuts(false);
            Assert.False(surface.ContextTargetHasObject);
            Invoke(surface, "PrepareDelayedContextMenuQuery", At(160), ModifierKeys.None, false, true);
            strip.Deselect();
            Arrange();
            Assert.Null(Field(surface, "_delayedContextMenuQueryCancellation"));
            Assert.Empty(strip.Selection.Ids);

            void Drag(ModifierKeys modifiers, MouseButton button = MouseButton.Right)
            {
                Invoke(surface, "FreezeMarqueeAnchor", At(300), frameView, button, modifiers);
                Invoke(surface, "CompleteMarquee", At(300), At(1800));
                PumpUntil(() => Field(surface, "_marqueeQueryPending") is false);
            }
            Drag(ModifierKeys.None, MouseButton.Left);
            Assert.Equal(id, strip.Selection.Primary);
            Assert.Equal(147, strip.EditCursorTick);
            strip.Deselect();
            Drag(ModifierKeys.None);
            Assert.Equal(id, strip.Selection.Primary);
            Drag(ModifierKeys.Alt);
            Assert.Empty(strip.Selection.Ids);
            Drag(ModifierKeys.Shift);
            Assert.Equal(id, strip.Selection.Primary);
            Drag(ModifierKeys.Control | ModifierKeys.Alt);
            Assert.Empty(strip.Selection.Ids);
            Assert.Equal(note, view.Selection.Primary);
            Assert.Equal(lower, (view.StartTick, view.TickSpan, view.EditCursorTick));
            strip.SelectAll();
            Arrange();
            Assert.Equal(true, Invoke(window, "TryToggleSelectionTools"));
            HoverStrip();
            Invoke(toggle, "OnClick");
            Arrange();
            Assert.False(strip.IsPresented);
            Assert.Equal(Visibility.Collapsed, readout.Visibility);
            Assert.Null(strip.Snapshot);
            Assert.Empty(strip.Selection.Ids);
            Assert.Equal(note, Assert.Single(view.Selection.Ids));
            Assert.Empty(Descendants<TimelineSurface>(host));
            Assert.Empty(Descendants<TimelineOverviewSurface>(host));
            Assert.Equal(height, piano.ActualHeight);
            Assert.False(view.SelectionTools.IsActive);
            Assert.NotEqual(EditorArea.SegmentStrip, ((CommandRegion)Field(window, "_region")!).Area);
            var tracks = Assert.IsType<SegmentTrackHeaders>(root.FindName("TrackRows"));
            Invoke(window, "EnterRegion", tracks, false);
            Invoke(toggle, "OnClick");
            Arrange();
            Assert.Equal(114 + overview.ActualHeight, host.ActualHeight);
            Assert.Equal(147, strip.EditCursorTick);
            Invoke(toggle, "OnClick");
            Arrange();
            Assert.Equal(EditorArea.SegmentTracks, ((CommandRegion)Field(window, "_region")!).Area);
            Invoke(window, "ResetRegion");
        }
        CompareStripLayouts(template, window, session.OpenSegment(midi.Id), report);
        foreach (var view in new[] { session.OpenArrangement(), session.Workspaces.OfType<TimelineWorkspaceViewModel>().First(w => w.IsConductor) })
        {
            root.DataContext = view;
            Arrange();
            Assert.Equal(Visibility.Collapsed, ((StackPanel)toggle.Parent).Visibility);
            Assert.Empty(Descendants<TimelineSurface>(host));
        }
        root.DataContext = null;
        frame.Child = null;
    }

    // Four matched in-process visual trees; only detached WPF layout and drawing,
    // never a native window. Timings are observations, not scheduler-dependent gates.
    private static void CompareStripLayouts(DataTemplate template, MainWindow window,
        TimelineWorkspaceViewModel view, Action<string> report)
    {
        CurrentTestStage = "Strip: matched offscreen layouts";
        view.ObjectList.IsVisible = false;
        view.IsLowerEditorVisible = false;
        view.TickSpan = view.Strip.TickSpan = 1024;
        const int width = 1400, height = 680;
        const int steps = 8;
        bool measure = Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_LAYOUT_PERF") == "1";
        using var host = Process.GetCurrentProcess();
        foreach (double scale in new[] { 1d, 1.25d, 1.5d })
        {
            var bitmap = measure ? new RenderTargetBitmap((int)(width * scale), (int)(height * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32) : null;
            for (int mode = 0; mode < 4; mode++)
            {
                view.ShowTracks = (mode & 1) != 0;
                view.Strip.Expanded = (mode & 2) != 0;
                view.StartTick = view.Strip.StartTick = 0;
                var tree = (Grid)template.LoadContent();
                tree.Resources.MergedDictionaries.Add(window.Resources);
                VisualTreeHelper.SetRootDpi(tree, new DpiScale(1, 1));
                VisualTreeHelper.SetRootDpi(tree, new DpiScale(scale, scale));
                long start = Stopwatch.GetTimestamp();
                tree.DataContext = view;
                tree.Measure(new Size(width, height));
                tree.Arrange(new Rect(0, 0, width, height));
                tree.UpdateLayout();
                Pump();
                bitmap?.Render(tree);
                double initial = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var strip = (ContentControl)tree.FindName("StripHost");
                var tracks = (Grid)tree.FindName("TracksPane");
                Assert.Equal(view.ShowTracks ? Visibility.Visible : Visibility.Collapsed, tracks.Visibility);
                Assert.Equal(view.ShowTracks, tree.ColumnDefinitions[0].ActualWidth > 0);
                Assert.Equal(view.Strip.Expanded, strip.ActualHeight > 0);
                Assert.Equal(view.Strip.Expanded ? 1 : 0, Descendants<TimelineSurface>(strip).Count());
                Assert.Equal(view.Strip.Expanded ? 1 : 0, Descendants<TimelineOverviewSurface>(strip).Count());
                if (view.Strip.Expanded)
                    VerifyPianoWindow((TimelineSurface)tree.FindName("Timeline"), Descendants<TimelineSurface>(strip).Single());
                for (int round = 0; bitmap != null && round < 3; round++)
                {
                    double total = 0, longest = 0, layoutMs = 0;
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 1; i <= steps; i++)
                    {
                        start = Stopwatch.GetTimestamp();
                        view.StartTick = i * 128;
                        tree.UpdateLayout();
                        layoutMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        bitmap.Render(tree);
                        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        total += elapsed;
                        longest = Math.Max(longest, elapsed);
                    }
                    bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    Assert.Equal(0, view.Strip.StartTick);
                    host.Refresh();
                    report($"TRACK-c WPF {scale:F2}/{mode}: setup {initial:F3}, step {total / steps:F3}, " +
                        $"layout {layoutMs / steps:F3}, max {longest:F3} ms, {bytes / steps} B, GC {GC.CollectionCount(0) - g0}/" +
                        $"{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}, private {host.PrivateMemorySize64 / 1048576} MiB");
                    Pump();
                }
                if (scale == 1 && mode == 0 && Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_END_PERF") == "1")
                    CompareSegmentEnd(tree, view, report);
                tree.DataContext = null;
                Pump();
            }
        }
        view.ShowTracks = false;
        view.Strip.Expanded = false;
    }

    // Same tree, current viewport, and a visible Segment end. Avoid inferring
    // the cost of a handle from render timings taken in different processes.
    private static void CompareSegmentEnd(Grid tree, TimelineWorkspaceViewModel view, Action<string> report)
    {
        var piano = Assert.IsType<TimelineSurface>(tree.FindName("Timeline"));
        var context = Assert.IsType<Presentation.Interaction.SegmentEditContext>(piano.SegmentEditing);
        var target = new RenderTargetBitmap(1400, 680, 96, 96, PixelFormats.Pbgra32);
        const int steps = 8;
        long begin = context.Owner.LocalEnd - 896;
        Assert.True(begin >= 0 && view.TickSpan == 1024);
        // Alternating order across passes. The first two runs warm both states.
        for (int pass = -2; pass < 8; pass++)
        {
            bool show = (pass & 3) is 1 or 2;
            piano.SetCurrentValue(TimelineSurface.SegmentEditingProperty, show ? context : null);
            view.StartTick = begin;
            Pump();
            tree.UpdateLayout();
            target.Render(tree);
            Assert.Equal(begin, piano.StartTick);
            Assert.Equal(show, piano.SegmentEditing is not null);
            Assert.Equal(1024, piano.TickSpan);
            Assert.False(piano.IsLoaded);
            double elapsed = 0, layout = 0;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 1; i <= steps; i++)
            {
                long started = Stopwatch.GetTimestamp();
                view.StartTick = begin + i * 64;
                tree.UpdateLayout();
                layout += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                target.Render(tree);
                elapsed += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.Equal(begin + 512, piano.StartTick);
            if (pass >= 0)
                report($"TRACK-d end {(show ? "on" : "off")}: layout {layout/steps:F3}, total {elapsed/steps:F3} ms, {allocated/steps} B");
        }
        piano.SetCurrentValue(TimelineSurface.SegmentEditingProperty, context);
    }
}
