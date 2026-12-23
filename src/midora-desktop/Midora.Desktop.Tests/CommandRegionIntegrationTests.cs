using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    private static void VerifyCommandRegionVisuals(MainWindow window)
    {
        CurrentTestStage = "Selection tool glyph alignment and editor keyboard cues";
        Assert.Null(new TimelineSurface().FocusVisualStyle);
        Assert.Null(new ConductorEventList().FocusVisualStyle);
        Assert.Null(new TimelineObjectListPane().FocusVisualStyle);
        Assert.Null(new InstrumentChangeLane().FocusVisualStyle);
        Assert.NotNull(window.FindResource(SystemParameters.FocusVisualStyleKey));
        foreach (var type in new[] { typeof(TimelineWorkspaceViewModel), typeof(InstrumentWorkspaceViewModel) })
        {
            var template = (DataTemplate)window.FindResource(new DataTemplateKey(type));
            var root = (FrameworkElement)template.LoadContent();
            Assert.Null(PresentationSource.FromVisual(root));
            var button = Assert.IsType<Button>(root.FindName("SelectionToolsButton"));
            Assert.False(button.Focusable);
            Assert.Equal("Selection Tools (T)", button.ToolTip);
            var icon = Assert.IsType<FluentIcon>(button.Content);
            Assert.Same(window.FindResource("Fluent.WindowToolbox20Regular"), icon.Data);
            button.Measure(new Size(30, 24));
            button.Arrange(new Rect(0, 0, 30, 24));
            var path = Assert.Single(Descendants<System.Windows.Shapes.Path>(icon));
            var ink = path.TransformToAncestor(button).TransformBounds(path.RenderedGeometry.Bounds);
            Assert.True(ink.Width > 12);
            Assert.InRange(Math.Abs(ink.Left + ink.Width / 2 - button.ActualWidth / 2), 0, .51);
            Assert.InRange(Math.Abs(ink.Top + ink.Height / 2 - button.ActualHeight / 2), 0, .51);
            if (type != typeof(TimelineWorkspaceViewModel)) continue;
            var browser = Assert.IsType<ListBox>(root.FindName("BrowserList"));
            Assert.Null(browser.FocusVisualStyle);
            Assert.Null(Assert.IsType<Border>(root.FindName("BrowserRegion")).FocusVisualStyle);
            Assert.Null(new ListBoxItem { Style = browser.ItemContainerStyle }.FocusVisualStyle);
        }
        var list = new ListBox { Style = (Style)window.FindResource("CommandRegionList") };
        Assert.Null(list.FocusVisualStyle);
        Assert.Null(new ListBoxItem { Style = list.ItemContainerStyle }.FocusVisualStyle);
    }

    private static void VerifyCommandRegions(MainWindow window, DesktopSessionController session, EventInstrument instrument)
    {
        VerifyCommandRegionVisuals(window);
        CurrentTestStage = "C3g offscreen editor target, title, empty list and adorner";
        var arrangement = session.OpenArrangement();
        arrangement.IsEventInstrumentPaneVisible = true;
        var track = session.Project!.Tracks[0].Id;
        arrangement.SelectedArrangementTrackId = track;
        var browser = new ListBox { DataContext = arrangement, ItemsSource = arrangement.EventInstrumentBrowser };
        var title = new TextBlock { Text = "Event Instruments" };
        var panel = new DockPanel();
        DockPanel.SetDock(title, Dock.Top);
        panel.Children.Add(title);
        panel.Children.Add(browser);
        var pane = new Border { Name = "BrowserRegion", Child = panel, DataContext = arrangement };
        var surface = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.Arrangement, DataContext = arrangement };
        var columns = new DockPanel();
        columns.Children.Add(pane);
        columns.Children.Add(surface);
        var decorator = new AdornerDecorator { Child = columns };
        decorator.Measure(new(1300, 600));
        decorator.Arrange(new(0, 0, 1300, 600));
        Assert.Null(PresentationSource.FromVisual(decorator));

        void Enter(FrameworkElement target, bool headers = false) => Invoke(window, "EnterRegion", target, headers);
        EditorArea Area() => ((CommandRegion)Field(window, "_region")!).Area;
        bool TryClear() => (bool)Invoke(window, "TryDeselectAllShortcut", Key.A,
            ModifierKeys.Control | ModifierKeys.Shift, false, surface)!;
        var segment = session.Project.Tracks[0].Segments[0].Id;
        arrangement.Selection.AdoptMaterialized([segment]);
        Enter(surface, true);
        Assert.Equal(EditorArea.Headers, Area());
        Assert.True(TryClear());
        Assert.Empty(arrangement.TrackHeaders.SelectedIds);
        Assert.Contains(segment, arrangement.Selection.Ids);
        arrangement.SelectedArrangementTrackId = track;
        browser.SelectedIndex = 0;
        arrangement.SelectedBrowserInstrumentId = instrument.Id;
        Invoke(window, "TrackCommandInput", title.Inlines.FirstInline, null);
        Assert.Equal(EditorArea.Browser, Area());
        Assert.Equal(instrument.Id, arrangement.SelectedBrowserInstrumentId);
        var head = new ContentPresenter { Name = "ArrangementHeader", DataContext = arrangement };
        var bar = new System.Windows.Controls.Primitives.ScrollBar { DataContext = arrangement };
        var overview = new TimelineOverviewSurface { DataContext = arrangement };
        foreach (var chrome in new FrameworkElement[] { head, bar, overview })
            CommandAnchor.SetEditor(chrome, surface);
        void Track(FrameworkElement chrome) => Invoke(window, "TrackCommandInput", chrome, null);
        var editTick = arrangement.EditCursorTick;
        Track(bar);
        Assert.Equal(EditorArea.Arrangement, Area());
        Track(head);
        Assert.Equal(EditorArea.Headers, Area());
        Track(bar);
        Assert.Equal(EditorArea.Headers, Area());
        Assert.True(TryClear());
        Assert.Null(arrangement.SelectedArrangementTrackId);
        Assert.Contains(segment, arrangement.Selection.Ids);
        arrangement.SelectedArrangementTrackId = track;
        Track(overview);
        Assert.Equal(EditorArea.Arrangement, Area());
        Enter(browser);
        bar.IsEnabled = false;
        Track(bar);
        Assert.Equal(EditorArea.Browser, Area());
        Assert.Equal(editTick, arrangement.EditCursorTick);
        Assert.Equal(track, arrangement.SelectedArrangementTrackId);
        Assert.Contains(segment, arrangement.Selection.Ids);
        foreach (var lower in new[] { EditorArea.Events, EditorArea.Velocity, EditorArea.InstrumentChanges })
        {
            Assert.Equal(lower, CommandAnchor.Resolve(EditorArea.Piano, lower, true, false));
            Assert.Equal(EditorArea.Piano, CommandAnchor.Resolve(EditorArea.Piano, lower, false, true));
        }
        Assert.Equal(EditorArea.Meta, CommandAnchor.Resolve(EditorArea.Tempo, EditorArea.Meta, true, false));
        Assert.Equal(EditorArea.Piano, CommandAnchor.Resolve(EditorArea.Piano, EditorArea.SegmentStrip, true, false));
        Assert.Null(decorator.AdornerLayer.GetAdorners(surface));
        var outline = Assert.IsType<CommandRegionOutline>(Assert.Single(decorator.AdornerLayer.GetAdorners(pane)!));
        Assert.False(outline.IsHitTestVisible);
        Assert.False(outline.Focusable);
        Assert.False(TryClear());
        Assert.Contains(segment, arrangement.Selection.Ids);
        Invoke(window, "ActivateBrowserBlank", browser);
        Assert.Null(arrangement.SelectedBrowserInstrumentId);
        Assert.Null(browser.SelectedItem);
        Assert.Equal(track, arrangement.SelectedArrangementTrackId);
        Assert.Equal(EditorArea.Browser, Area());
        Enter(surface);
        Assert.Null(decorator.AdornerLayer.GetAdorners(pane));
        Assert.Equal(EditorArea.Arrangement, Area());
        Assert.True(TryClear());
        Assert.Empty(arrangement.Selection.Ids);
        Assert.Equal(track, arrangement.SelectedArrangementTrackId);
        var header = CommandRegionOutline.Bounds(new Size(1024, 600), EditorArea.Headers, 256);
        var body = CommandRegionOutline.Bounds(new Size(1024, 600), EditorArea.Arrangement, 256);
        Assert.Equal(header.Right, body.Left);
        Assert.Equal(1024, body.Right);
        Assert.Equal(0, header.Left);
        Assert.Equal(600, header.Height);
        Assert.Equal(600, body.Height);
        foreach (double scale in new[] { 1d, 1.25, 1.5, 2d })
        foreach (Rect region in new[] { header, body, new Rect(256, 8, 12, 21) })
        {
            var group = new DrawingGroup();
            using (var context = group.Open()) outline.DrawCorners(context, region, new DpiScale(scale, scale));
            Assert.Equal(region, group.Bounds);
            Assert.Equal(8, group.Children.Count);
            var red = ((SolidColorBrush)window.FindResource("Brush.Red")).Color;
            var strokes = group.Children.Select(child =>
            {
                var stroke = Assert.IsType<GeometryDrawing>(child);
                Assert.Equal(red, Assert.IsType<SolidColorBrush>(stroke.Brush).Color);
                Assert.False(stroke.Bounds.Contains(region.Left + region.Width / 2, stroke.Bounds.Top));
                Assert.False(stroke.Bounds.Contains(stroke.Bounds.Left, region.Top + region.Height / 2));
                return stroke.Bounds;
            }).ToArray();
            double thickness = 2 / scale;
            foreach (Point corner in new[] { region.TopLeft, region.TopRight, region.BottomLeft, region.BottomRight })
            {
                Rect horizontal = Assert.Single(strokes, r => r.Contains(corner));
                Assert.Equal(thickness, horizontal.Height);
                Assert.Equal(region.Width < 36 ? 4 : 12, horizontal.Width);
                Rect vertical = Assert.Single(strokes, r => r.Width == thickness &&
                    r.Contains(corner.X, corner.Y == region.Top ? region.Top + 3 : region.Bottom - 3));
                Assert.Equal(region.Height < 36 ? 7 : 12, vertical.Height + thickness, 6);
            }
        }
        var tiny = new DrawingGroup();
        using (var context = tiny.Open()) outline.DrawCorners(context, new Rect(0, 0, 2, 100), new DpiScale(1, 1));
        Assert.Empty(tiny.Children);

        var voice = session.OpenInstrument(instrument.Id);
        Assert.Null(decorator.AdornerLayer.GetAdorners(surface));
        Assert.Equal(EditorArea.None, Area());
        var lists = new[] { voice.SubVoices as System.Collections.IEnumerable, voice.Parameters, voice.ParameterMappings,
            voice.MappingChains, voice.MappingSteps, voice.Envelopes, voice.MappingFunctions };
        var distinct = new HashSet<CommandRegion>();
        foreach (var rows in lists)
        {
            ListBox list = new() { ItemsSource = rows, DataContext = voice };
            Enter(list);
            Assert.Equal(EditorArea.Structure, Area());
            Assert.True(distinct.Add((CommandRegion)Field(window, "_region")!));
            Assert.Equal(false, Invoke(window, "AllowsRegionSelection", voice, Key.Delete));
        }
        Assert.Empty(session.Document!.History);
        Assert.False(session.Document.IsModified);
    }
}
