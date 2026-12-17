using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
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
        Enter(surface, true);
        Assert.Equal(EditorArea.Headers, Area());
        browser.SelectedIndex = 0;
        arrangement.SelectedBrowserInstrumentId = instrument.Id;
        Invoke(window, "TrackCommandInput", title.Inlines.FirstInline, null);
        Assert.Equal(EditorArea.Browser, Area());
        Assert.Equal(instrument.Id, arrangement.SelectedBrowserInstrumentId);
        Assert.Null(decorator.AdornerLayer.GetAdorners(surface));
        var outline = Assert.IsType<CommandRegionOutline>(Assert.Single(decorator.AdornerLayer.GetAdorners(pane)!));
        Assert.False(outline.IsHitTestVisible);
        Assert.False(outline.Focusable);
        Invoke(window, "ActivateBrowserBlank", browser);
        Assert.Null(arrangement.SelectedBrowserInstrumentId);
        Assert.Null(browser.SelectedItem);
        Assert.Equal(track, arrangement.SelectedArrangementTrackId);
        Assert.Equal(EditorArea.Browser, Area());
        Enter(surface);
        Assert.Null(decorator.AdornerLayer.GetAdorners(pane));
        Assert.Equal(EditorArea.Arrangement, Area());
        var header = CommandRegionOutline.Bounds(new Size(1024, 600), EditorArea.Headers, 256);
        var body = CommandRegionOutline.Bounds(new Size(1024, 600), EditorArea.Arrangement, 256);
        Assert.Equal(header.Right, body.Left);
        Assert.Equal(1024, body.Right);
        Assert.Equal(0, header.Left);
        Assert.Equal(600, header.Height);
        Assert.Equal(600, body.Height);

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
