using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    private static void VerifyTracks(MainWindow window, DesktopSessionController session, Segment logical, MidiSegment midi)
    {
        VerifyTrackDraftControls();
        CurrentTestStage = "Tracks: detached Segment BAML, region routing and independent pane geometry";
        var template = (DataTemplate)window.FindResource(new DataTemplateKey(typeof(TimelineWorkspaceViewModel)));
        var root = Assert.IsType<Grid>(template.LoadContent());
        root.Resources.MergedDictionaries.Add(window.Resources);
        var headers = Assert.IsType<SegmentTrackHeaders>(root.FindName("TrackRows"));
        var panel = Assert.IsType<Grid>(root.FindName("TracksPane"));
        var timeline = Assert.IsType<TimelineSurface>(root.FindName("Timeline"));
        var frame = new System.Windows.Documents.AdornerDecorator { Child = root };
        var splitter = Assert.IsType<GridSplitter>(root.FindName("TracksSplitter"));
        var arrSplitter = Assert.IsType<GridSplitter>(root.FindName("ArrangementSplitter"));
        var arrHeader = Assert.IsType<ContentPresenter>(root.FindName("ArrangementHeader"));
        var sidebar = Assert.IsType<ContentPresenter>(root.FindName("SidebarTools"));
        Button Tool(ContentPresenter owner, string name) =>
            Descendants<Button>(owner).Single(button => Equals(button.ToolTip, name));
        void Press(ContentPresenter owner, string name)
        {
            var button = Tool(owner, name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Pump();
        }
        void Drag(GridSplitter grip, Action checkPreview, bool cancel = false)
        {
            Assert.True(grip.ShowsPreview);
            Assert.Same(Descendants<GridSplitter>(root).First(item =>
                Grid.GetColumn(item) == 3 && item.Parent == root).Style, grip.Style);
            Assert.Equal(5, grip.ActualWidth);
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(18, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            Layout(1600);
            checkPreview();
            Assert.NotEmpty(frame.AdornerLayer.GetAdorners(grip)!);
            grip.RaiseEvent(new DragCompletedEventArgs(18, 0, cancel) { RoutedEvent = Thumb.DragCompletedEvent });
            Layout(1600);
            Assert.Null(frame.AdornerLayer.GetAdorners(grip));
        }
        void Layout(int width)
        {
            frame.Measure(new Size(width, 840));
            frame.Arrange(new Rect(0, 0, width, 840));
            root.UpdateLayout();
            Pump();
            root.UpdateLayout();
        }
        void Click(Point at, int count = 1, bool right = false)
        {
            headers.BeginPress(at, count, right);
            headers.EndPress(at, right);
        }
        Dictionary<string, MenuItem> Commands(int? lane, bool group = false)
        {
            var menu = new ContextMenu();
            var row = lane is int index ? headers.Rows!.ArrangementLanes[index] : (ArrangementLaneDescriptor?)null;
            Invoke(window, "PopulateTrackHeaderMenu", menu, row, group ? row?.SharedGroupId : null);
            Assert.False(menu.IsOpen);
            return menu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header);
        }
        void Run(MenuItem item)
        {
            Assert.True(item.IsEnabled);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Pump();
        }
        MusicCommandContext? Context() =>
            (MusicCommandContext?)Invoke(window, "FocusedMusicContext", headers, null);
        void VerifyArea(TimelineWorkspaceViewModel view, bool track)
        {
            foreach (Key key in new[] { Key.Delete, Key.C, Key.X, Key.P, Key.D, Key.F2 })
                Assert.Equal(track, Invoke(window, "AllowsRegionSelection", view, key));
            Assert.Equal(false, Invoke(window, "AllowsRegionSelection", view, Key.Q));
            Invoke(window, "PrepareEditorMenu", new object?[] { null });
            Assert.Equal(track, window.EditDuplicate.IsEnabled);
            Assert.True(window.EditSelectAll.IsEnabled);
        }
        var arrangement = session.OpenArrangement();
        root.DataContext = arrangement;
        Layout(1600);
        Assert.Equal(Visibility.Collapsed, panel.Visibility);
        Assert.Equal(0, root.ColumnDefinitions[0].ActualWidth);
        var overlay = Assert.Single(Descendants<TimelinePlaybackCursorOverlay>(timeline.Parent));
        var overview = Assert.Single(Descendants<TimelineOverviewSurface>(timeline.Parent));
        var vertical = Assert.Single(Assert.IsType<Grid>(timeline.Parent).Children.OfType<ScrollBar>());
        void CheckArrangementWidth(double width)
        {
            Assert.Equal(width, arrHeader.ActualWidth);
            Assert.Equal(width, arrSplitter.TranslatePoint(new Point(), timeline).X);
            Assert.Equal(width + arrSplitter.ActualWidth, timeline.LaneHeaderWidth);
            Assert.Equal(timeline.LaneHeaderWidth, overlay.LaneHeaderWidthOverride);
            Assert.Equal(5, timeline.HeaderSeparatorWidth);
            var origin = overview.TranslatePoint(new(), timeline);
            Assert.Equal(timeline.LaneHeaderWidth, origin.X);
            Assert.Equal(timeline.ActualWidth - origin.X, overview.ActualWidth);
            Assert.Equal(timeline.ActualHeight, origin.Y + overview.ActualHeight);
            Assert.Equal(timeline.ActualHeight, arrSplitter.ActualHeight);
            Assert.Equal(timeline.TimelineBodyBottom, overlay.ActualHeight);
            Assert.Equal(timeline.TimelineBodyBottom, vertical.ActualHeight);
            Assert.Equal(timeline.TimelineBodyBottom + 1, origin.Y);
            // Detached visuals have no input source. Render first for hit-test bounds.
            new RenderTargetBitmap(2, 2, 96, 96, PixelFormats.Pbgra32).Render(root);
            DependencyObject? Hit(double x, double y = 94)
            {
                DependencyObject? hit = null;
                VisualTreeHelper.HitTest(root,
                    visual => visual is UIElement { IsHitTestVisible: false } or UIElement { Visibility: not Visibility.Visible }
                        ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                    result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; },
                    new PointHitTestParameters(timeline.TranslatePoint(new(x, y), root)));
                return hit;
            }
            Assert.Same(timeline, Hit(width - 1));
            Assert.Same(timeline, Hit(width + 5.5));
            Assert.Same(arrSplitter, MainWindow.FindVisualAncestor<GridSplitter>(Hit(width + 2)));
            double bottom = origin.Y + overview.ActualHeight / 2;
            Assert.Same(timeline, Hit(width - 1, bottom));
            Assert.Same(arrSplitter, MainWindow.FindVisualAncestor<GridSplitter>(Hit(width + 2, bottom)));
            Assert.Same(overview, Hit(width + 12, bottom));
        }
        CheckArrangementWidth(232);
        Drag(arrSplitter, () => CheckArrangementWidth(232));
        CheckArrangementWidth(250);
        Assert.Equal(250, arrangement.TrackHeaders.ArrangementColumnWidth.Value);
        Drag(arrSplitter, () => CheckArrangementWidth(250), cancel: true);
        CheckArrangementWidth(250);
        arrangement.IsEventInstrumentPaneVisible = true;
        Layout(1600);
        CheckArrangementWidth(250);
        arrangement.IsEventInstrumentPaneVisible = false;
        double originalHeight = timeline.LaneHeight;
        Press(arrHeader, "Vertical zoom in");
        Assert.True(timeline.LaneHeight > originalHeight);
        Press(arrHeader, "Vertical zoom out");
        Assert.Equal(originalHeight, timeline.LaneHeight, 5);
        var menuForArrangement = Assert.IsType<ContextMenu>(Invoke(window, "BuildAddTrackMenu", Tool(arrHeader, "Add Track")));
        Assert.False(menuForArrangement.IsOpen);
        Assert.Equal(3, menuForArrangement.Items.OfType<MenuItem>().Count());
        Assert.Equal(56, arrangement.TrackHeaders.SidebarRowHeight);
        foreach (var id in new[] { logical.Id, midi.Id })
        {
            var view = session.OpenSegment(id);
            root.DataContext = view;
            view.TracksWidth = 345;
            foreach (bool lanes in new[] { false, true })
            foreach (bool list in new[] { false, true })
            foreach (bool tracks in new[] { false, true })
            {
                view.ObjectList.IsVisible = list;
                view.IsLowerEditorVisible = lanes;
                view.ShowTracks = tracks;
                Layout(1600);
                Assert.Equal(tracks ? Visibility.Visible : Visibility.Collapsed, panel.Visibility);
                Assert.Equal(tracks ? 345 : 0, root.ColumnDefinitions[0].ActualWidth);
                Assert.Equal(tracks ? 5 : 0, root.ColumnDefinitions[1].ActualWidth);
                Assert.Equal(52, timeline.LaneHeaderWidth);
                Assert.Equal(timeline.ActualHeight, timeline.TimelineBodyBottom);
                Assert.Equal(new Point(0, timeline.ActualHeight + 1), overview.TranslatePoint(new(), timeline));
                Assert.Equal(timeline.ActualWidth + vertical.ActualWidth, overview.ActualWidth);
                Assert.True(double.IsNaN(overlay.LaneHeaderWidthOverride));
                Assert.Equal(view.ObjectList.ColumnWidth.Value, root.ColumnDefinitions[2].ActualWidth);
                Assert.True(timeline.ActualWidth > 300 && timeline.ActualHeight > 100);
            }
            view.ObjectList.LayoutWidth = 700;
            var indicators = view.TrackIndicators;
            view.TrackIndicators = new([], new HashSet<MidoraId>(), true, "Previous");
            Layout(1060);
            Assert.Equal(164, panel.ActualWidth);
            var label = Descendants<TextBlock>(sidebar).Single(t => Equals(t.ToolTip, "Onion: Previous"));
            Assert.Equal("Previous", label.Text);
            var add = Tool(sidebar, "Add Track");
            var zoomOut = Tool(sidebar, "Vertical zoom out");
            Assert.True(add.TranslatePoint(new Point(add.ActualWidth, 0), sidebar).X <= label.TranslatePoint(new Point(), sidebar).X);
            Assert.True(label.TranslatePoint(new Point(label.ActualWidth, 0), sidebar).X <= zoomOut.TranslatePoint(new Point(), sidebar).X);
            Assert.Null(LayoutInformation.GetLayoutClip(label));
            Assert.InRange(root.ColumnDefinitions[2].ActualWidth, 240, 576);
            Assert.True(timeline.ActualWidth >= 300,
                $"piano={timeline.ActualWidth} host={root.ActualWidth} list={root.ColumnDefinitions[2].ActualWidth} tracks={panel.ActualWidth}");
            Assert.Equal(700, view.ObjectList.LayoutWidth);
            Assert.Equal(345, view.TracksWidth);
            Layout(1600);
            Assert.Equal(700, root.ColumnDefinitions[2].ActualWidth);
            Assert.Equal(345, panel.ActualWidth);
            Assert.Equal("Onion: Previous", label.Text);
            view.TrackIndicators = indicators;
            var scroll = Assert.Single(panel.Children.OfType<ScrollBar>());
            Assert.Equal(scroll.TranslatePoint(new Point(scroll.ActualWidth, 0), root).X,
                splitter.TranslatePoint(new Point(), root).X, 5);
            Assert.Equal(12, scroll.ActualWidth);
            Drag(splitter, () =>
            {
                Assert.Equal(345, view.TracksWidth);
                Assert.Equal(345, panel.ActualWidth);
            });
            Assert.Equal(363, panel.ActualWidth);
            Assert.Equal(363, view.TracksWidth);
            Assert.Equal(700, view.ObjectList.LayoutWidth);
            Drag(splitter, () => Assert.Equal(363, panel.ActualWidth), cancel: true);
            Assert.Equal(363, view.TracksWidth);
            Assert.Equal(363, panel.ActualWidth);
            view.ObjectList.IsVisible = false;
            Layout(1600);
            Assert.Equal(0, root.ColumnDefinitions[2].ActualWidth);
            Drag(splitter, () => Assert.Equal(363, panel.ActualWidth));
            Assert.Equal(381, view.TracksWidth);
            Assert.Equal(381, panel.ActualWidth);
            Drag(splitter, () => Assert.Equal(381, panel.ActualWidth), cancel: true);
            Assert.Equal(381, panel.ActualWidth);
            view.ObjectList.IsVisible = true;
            Layout(1600);
            Assert.Equal(381, panel.ActualWidth);
            Assert.Equal(700, root.ColumnDefinitions[2].ActualWidth);
            Assert.Equal(56, headers.RowHeight, 6);
            Assert.Same(arrHeader.ContentTemplate, sidebar.ContentTemplate);
            Assert.Same(headers, sidebar.Tag);
            double pianoLane = timeline.LaneHeight;
            Press(sidebar, "Vertical zoom in");
            Assert.Equal(64.4, headers.RowHeight, 6);
            Assert.Equal(64.4, view.TrackHeaders.SidebarRowHeight, 6);
            Assert.Equal(pianoLane, timeline.LaneHeight);
            Press(sidebar, "Vertical zoom out");
            Assert.Equal(56, headers.RowHeight, 6);
            Assert.Equal(pianoLane, timeline.LaneHeight);
            Layout(1600);
            Assert.Null(PresentationSource.FromVisual(headers));
            Assert.Same(arrangement.TrackHeaders.Rows, headers.Rows);
            Assert.NotNull(headers.Rows);
            Assert.Equal(view.TracksOwnerId, headers.OwnerTrack);
            var note = id == logical.Id ? logical.Notes.First().Id : midi.Notes.First().Id;
            session.SelectWorkspaceObject(view, note);
            Point body = new(65, 26 + 56 + 14);
            Click(body, right: true);
            Assert.Equal(session.Project!.Tracks[0].Id, arrangement.SelectedArrangementTrackId);
            Assert.Equal(EditorArea.SegmentTracks, ((CommandRegion)Field(window, "_region")!).Area);
            Assert.Null(frame.AdornerLayer.GetAdorners(headers));
            var outline = Assert.IsType<CommandRegionOutline>(Assert.Single(frame.AdornerLayer.GetAdorners(panel)!));
            Assert.False(outline.IsHitTestVisible);
            Assert.Equal(headers.ActualWidth + scroll.ActualWidth, outline.AdornedElement.RenderSize.Width);
            VerifyArea(view, true);
            var row = Context();
            Assert.True(row is { Place: MusicCommandContext.Site.Header });
            Assert.Equal(view.Key, row.Value.Key);
            Assert.Equal(arrangement.SelectedArrangementTrackId, row.Value.Single);
            var logicalMenu = Commands(1);
            Assert.Equal("Ctrl+D", logicalMenu["Duplicate"].InputGestureText);
            Assert.True(logicalMenu["Duplicate and Share State"].IsEnabled);
            Assert.True(logicalMenu["Edit Event Instrument…"].IsEnabled);
            Assert.True(logicalMenu["Copy"].IsEnabled);
            Assert.False(logicalMenu.ContainsKey("MIDI Route Settings…"));
            Assert.DoesNotContain(logicalMenu.Keys, h => h.Contains("Segment"));
            Click(new(65, body.Y + 56), right: true);
            var midiMenu = Commands(2);
            Assert.False(midiMenu.ContainsKey("MIDI Route Settings…"));
            Assert.True(midiMenu["Properties…"].IsEnabled);
            Assert.False(midiMenu.ContainsKey("Duplicate and Share State"));
            Assert.Equal(session.Project.PureMidiTracks[0].Id, Context()?.Single);
            var state = view.TrackHeaders;
            state.SelectAll();
            var frozen = state.Selection;
            var multiMenu = Commands(1);
            Assert.True(multiMenu["Properties…"].IsEnabled);
            Assert.True(multiMenu["Copy"].IsEnabled);
            Assert.Equal("Ctrl+D", multiMenu["Duplicate Nearby"].InputGestureText);
            Assert.True(multiMenu["Duplicate Together"].IsEnabled);
            Assert.True(multiMenu["Reverse Track Order"].IsEnabled);
            Assert.False(multiMenu.ContainsKey("Rename…"));
            Assert.False(multiMenu.ContainsKey("Duplicate and Share State"));
            Assert.False(multiMenu.ContainsKey("Share Instrument State With…"));
            Assert.False(multiMenu.ContainsKey("Share MIDI Channel With…"));
            Assert.False(multiMenu["Share State With…"].IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(multiMenu["Share State With…"]));
            Assert.Contains("only MIDI tracks", Assert.IsType<string>(multiMenu["Share State With…"].ToolTip));
            Run(multiMenu["Mute Selected Tracks"]);
            Assert.All(frozen.Ids, track => Assert.True(session.IsTrackMuted(track)));
            Run(Commands(2)["Unmute Selected Tracks"]);
            Assert.All(frozen.Ids, track => Assert.False(session.IsTrackMuted(track)));
            Assert.Equal(frozen, state.Selection);
            Assert.Equal(note, view.Selection.Primary);
            state.SelectedTrackId = session.Project.PureMidiTracks[0].Id;
            Assert.False(row.Value.Matches(session.Document, view));
            Click(new(65, 39), right: true);
            VerifyArea(view, false);
            Assert.Null(Context());
            var openConductor = Assert.Single(Commands(0)).Value;
            Click(body, right: true);
            Run(openConductor);
            Assert.Same(view, session.ActiveWorkspace);
            Assert.Equal(note, view.Selection.Primary);
            Assert.False(row.Value.Matches(session.Document, view));
            foreach (var key in new[] { Key.A, Key.S, Key.D, Key.E })
                Assert.Equal(false, Invoke(window, "TryActivateTimelineTool", key));
            Invoke(window, "ResetRegion");
            // All tracks fit in this fixture. Disabled chrome must not become
            // a shortcut target; make the same template scrollable as well.
            Assert.Same(headers, CommandAnchor.GetEditor(scroll));
            Assert.False(scroll.IsEnabled);
            Invoke(window, "TrackCommandInput", scroll, null);
            Assert.Equal(EditorArea.None, ((CommandRegion)Field(window, "_region")!).Area);
            scroll.SetCurrentValue(RangeBase.MaximumProperty, 100d);
            Assert.True(scroll.IsEnabled);
            Invoke(window, "TrackCommandInput", scroll, null);
            Assert.Equal(EditorArea.SegmentTracks, ((CommandRegion)Field(window, "_region")!).Area);
            scroll.GetBindingExpression(RangeBase.MaximumProperty)!.UpdateTarget();
            Click(body);
            Assert.Null(arrangement.SelectedArrangementTrackId);
            Click(body);
            Click(new Point(60, headers.ActualHeight - 4));
            Assert.Null(arrangement.SelectedArrangementTrackId);
            VerifyArea(view, false);
            Assert.True(Context() is { Place: MusicCommandContext.Site.Header, Single: null });
            Assert.Equal(note, view.Selection.Primary);
            Assert.Same(view, session.ActiveWorkspace);
        }
        var source = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
        source.EditCursorTick = 520;
        var targetId = session.Project!.Tracks[0].Id;
        int[] EyePixels()
        {
            Layout(1600);
            var pixels = new RenderTargetBitmap((int)headers.ActualWidth, (int)headers.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            pixels.Render(headers);
            var data = new int[16 * 16];
            pixels.CopyPixels(new Int32Rect(pixels.PixelWidth - 23, 108, 16, 16), data, 4 * 16, 0);
            return data;
        }
        Assert.Same(window.FindResource("Toggle.TrackState"),
            Assert.IsType<ToggleButton>(Assert.IsType<VisualBrush>(headers.SourceOnBrush).Visual).Style);
        Assert.False(Assert.IsType<ToggleButton>(Assert.IsType<VisualBrush>(headers.SourceOffBrush).Visual).IsChecked);
        var off = EyePixels();
        Assert.True(off.Count(p => (p & 255) > 100) > 10, "EyeOff glyph missing");
        Click(new Point(headers.ActualWidth - 15, SegmentTrackHeaders.Header + 1.5 * headers.RowHeight));
        Assert.True(source.TrackIndicators.IsChecked(targetId));
        Assert.Null(arrangement.SelectedArrangementTrackId);
        var on = EyePixels();
        Assert.True(on.Count(p => (p >> 16 & 255) > 130 && (p & 255) < 130) > 10, "Eye glyph missing");
        var before = session.Project.Tracks.Count;
        var blank = Commands(null);
        Assert.True(blank.ContainsKey("New MIDI Track…"));
        Assert.True(blank.ContainsKey("New Logical Track with Instrument…"));
        Assert.True(blank.ContainsKey("Paste"));
        Assert.False(blank.ContainsKey("Delete…"));
        Point row1 = new(65, 96);
        Click(row1);
        Run(blank["New Logical Track"]);
        Assert.Equal(before, session.Project.Tracks.Count);
        Click(row1);
        Run(Commands(null)["New Logical Track"]);
        Assert.Equal(before + 1, session.Project.Tracks.Count);
        Assert.Same(source, session.ActiveWorkspace);
        session.Undo();
        var addMenu = Assert.IsType<ContextMenu>(Invoke(window, "BuildAddTrackMenu", Tool(sidebar, "Add Track")));
        Assert.False(addMenu.IsOpen);
        Assert.Equal(menuForArrangement.Items.OfType<MenuItem>().Select(i => i.Header),
            addMenu.Items.OfType<MenuItem>().Select(i => i.Header));
        Run(addMenu.Items.OfType<MenuItem>().First());
        Assert.Equal(before + 1, session.Project.Tracks.Count);
        Assert.Same(source, session.ActiveWorkspace);
        session.Undo();
        Pump();
        Pump();
        session.Execute(Midora.Application.ProjectDomainEditCommands.DuplicateLogicalTrackAndShareState(targetId));
        Layout(1600);
        Assert.True(headers.Rows!.ArrangementLanes[1].IsSharedGroup);
        Click(row1);
        Click(new Point(4, 96));
        VerifyArea(source, false);
        Assert.Null(Context());
        Assert.Equal(targetId, arrangement.SelectedArrangementTrackId);
        var group = Commands(1, true);
        Assert.False(group.ContainsKey("Delete…"));
        Assert.False(group.ContainsKey("Cut"));
        Assert.False(group["Move Shared Group Up"].IsEnabled);
        Assert.True(group["Move Shared Group Down"].IsEnabled);
        Assert.True(Commands(2, true)["Move Shared Group Down"].IsEnabled);
        Run(group["Mute Shared Group"]);
        var groupId = headers.Rows.ArrangementLanes[1].SharedGroupId!.Value;
        Assert.True(session.IsSharedGroupMuted(groupId));
        Assert.False(session.IsTrackMuted(targetId));
        Assert.True(Commands(2, true)["Mute Shared Group"].IsChecked);
        Click(new Point(headers.ActualWidth - 38, 96));
        Assert.True(session.IsTrackSolo(targetId));
        Assert.False(session.IsSharedGroupSolo(groupId));
        Pump();
        Assert.Same(arrangement.TrackHeaders.Monitoring, headers.Monitoring);
        Assert.Equal(TimelineLaneState.Solo, headers.Monitoring![1]);
        Assert.Equal(TimelineLaneState.None, headers.Monitoring[2]);
        Press(sidebar, "Reset all Track mute and solo states");
        Assert.False(session.IsSharedGroupMuted(groupId));
        Assert.False(session.IsTrackSolo(targetId));
        session.Undo();
        Layout(1600);
        Click(new Point(60, headers.ActualHeight - 4));
        Point music = new(72, 26 + 56 + 14);
        int open = session.Workspaces.Count;
        Click(music);
        Click(music, 2);
        var target = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
        Assert.Equal(logical.Id, target.ObjectId);
        Assert.Equal(520, target.EditCursorTick);
        Assert.Equal(open, session.Workspaces.Count);
        Assert.Equal(targetId, arrangement.SelectedArrangementTrackId);
        session.NavigateBack();
        Assert.Same(source, session.ActiveWorkspace);
        Point conductor = new(65, 39);
        Click(conductor);
        Click(conductor, 2);
        Assert.True(Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace).IsConductor);
        root.DataContext = null;
        Invoke(window, "ResetRegion");
    }
}
