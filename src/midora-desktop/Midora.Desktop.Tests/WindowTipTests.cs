using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class WpfInteractionRegressionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void WindowTipFitsWorkAreaAndFlipsAtEveryEdge(double dpi)
    {
        // Desktop pixels: a monitor to the left of primary; the window extends
        // beyond it on three sides and the taskbar leaves 40 unavailable pixels.
        Size client = new(1600 / dpi, 1140 / dpi);
        Rect work = new((double)(-1920 - -2040) / dpi, (double)(-1080 - -1090) / dpi, 1920 / dpi, 1040 / dpi);
        var area = WindowTipPlacement.Available(client, work);
        Assert.Equal(work.Left + 6, area.Left, 5);
        Assert.Equal(client.Width - 6, area.Right, 5);
        Assert.Equal(work.Bottom - 6, area.Bottom, 5);
        Size size = new(180, 40);
        foreach (double x in new[] { area.Left - 4, area.Right - 16, area.Right / 2 })
        foreach (double y in new[] { area.Top - 5, area.Bottom - 12 })
        {
            Rect button = new(x, y, 28, 24);
            Assert.True(WindowTipPlacement.TryPlace(area, button, size, out var place));
            Rect tip = new(place, size);
            Assert.True(area.Contains(tip));
            Assert.False(button.IntersectsWith(tip));
            Assert.True(y < area.Top ? place.Y > button.Bottom : tip.Bottom < y);
        }

        foreach (double x in new[] { area.Left, area.Right - 20 })
        {
            Rect side = new(x, area.Top, 20, area.Height);
            Assert.True(WindowTipPlacement.TryPlace(area, side, size, out Point place));
            Assert.True(area.Contains(new Rect(place, size)));
            Assert.False(side.IntersectsWith(new Rect(place, size)));
        }
    }

    [Fact]
    public void WindowTipExactlyFittingAtFractionalMonitorOffsetHasAValidClampRange()
    {
        // At 125%, a work-area edge one device pixel into the window is
        // 0.8 DIP. Computing Right - width or Bottom - height can land below 6.8.
        Rect area = WindowTipPlacement.Available(new Size(200, 200), new Rect(.8, .8, 131, 131));
        Assert.Equal(119, area.Width);
        Assert.True(WindowTipPlacement.TryPlace(area, new Rect(12, 30, 16, 16), new Size(119, 25), out var wide));
        Assert.Equal(area.Left, wide.X);
        Assert.True(WindowTipPlacement.TryPlace(area, new Rect(45, 10, 16, 16), new Size(22, 119), out var tall));
        Assert.Equal(area.Top, tall.Y);
    }

    [Fact]
    public void WindowTipDoesNotClaimUnusableRectsOrTruncateOverflow()
    {
        Rect area = new(0, 0, 330, 160);
        Rect button = new(10, 10, 30, 30);
        Assert.Equal(Rect.Empty, WindowTipPlacement.Available(new Size(90, 200), new Rect(100, 0, 100, 100)));
        Assert.Equal(Rect.Empty, WindowTipPlacement.Available(new Size(90, 11), area));
        foreach (var target in new[] { area, Rect.Empty, new Rect(10, 11, 0, 10), new Rect(0, -90, 80, 12) })
            Assert.False(WindowTipPlacement.TryPlace(area, target, new Size(20, 20), out _));
        foreach (var size in new[] { new Size(331, 60), new Size(30, 170), new Size(300, 120), Size.Empty })
            Assert.False(WindowTipPlacement.TryPlace(area, button, size, out _));
    }

    [Fact]
    public void WindowTipOnlyAcceptsOrdinaryMainContentAndPreservesAccessibility()
    {
        RunOnSta(() =>
        {
            const string description = "Draw (D)";
            foreach (var owner in new FrameworkElement[] { new Button(), new ToggleButton(), new TextBox(),
                new ComboBox(), new TextBlock(), new CheckBox(), new System.Windows.Shapes.Ellipse(), new StackPanel() })
            {
                owner.ToolTip = description;
                AutomationProperties.SetName(owner, "Draw");
                AutomationProperties.SetHelpText(owner, "Use Draw (D)");
                Assert.True(MainWindow.WindowTips.Ordinary(owner));
                Assert.Same(description, owner.ToolTip);
                Assert.Equal("Draw", AutomationProperties.GetName(owner));
                Assert.Equal("Use Draw (D)", AutomationProperties.GetHelpText(owner));
                ToolTipService.SetPlacement(owner, PlacementMode.Right);
                Assert.False(MainWindow.WindowTips.Ordinary(owner));
                ToolTipService.SetPlacement(owner, PlacementMode.Mouse);
                ToolTipService.SetHorizontalOffset(owner, .5);
                Assert.False(MainWindow.WindowTips.Ordinary(owner));
                owner.ClearValue(ToolTipService.HorizontalOffsetProperty);
                ToolTipService.SetPlacementTarget(owner, new Border());
                Assert.False(MainWindow.WindowTips.Ordinary(owner));
                owner.ClearValue(ToolTipService.PlacementTargetProperty);
                ToolTipService.SetPlacementRectangle(owner, new Rect(4, 9, 10, 2));
                Assert.False(MainWindow.WindowTips.Ordinary(owner));
            }
            foreach (object? text in new object?[] { null, "", new TextBlock(), new ToolTip { Content = description } })
                Assert.False(MainWindow.WindowTips.Ordinary(new Button { ToolTip = text }));
            Assert.False(MainWindow.WindowTips.Ordinary(new MenuItem { ToolTip = description }));
            Assert.False(MainWindow.WindowTips.Ordinary(new ComboBoxItem { ToolTip = description }));
            Assert.False(MainWindow.WindowTips.Ordinary(new ListBoxItem { ToolTip = description }));
        });
    }

    [Fact]
    public void WindowTipLayerIsHitTransparentAndDoesNotRemeasureWorkspace()
    {
        RunOnSta(() =>
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var markup = XDocument.Load(System.IO.Path.Combine(FindRepositoryRoot(), "src", "midora-desktop", "Midora.Desktop", "MainWindow.xaml"));
            XElement layer = new(markup.Descendants().Single(el => (string?)el.Attribute(x + "Name") == "WindowTipLayer"));
            layer.SetAttributeValue(XNamespace.Xmlns + "x", x.NamespaceName);
            // Only replace the resource lookup; don't open an Application or a Window.
            layer.Descendants().Single(el => (string?)el.Attribute(x + "Name") == "WindowTip").Attribute("Style")!.Remove();
            var overlay = Assert.IsType<Canvas>(System.Windows.Markup.XamlReader.Parse(layer.ToString()));
            var tip = Assert.IsType<ContentControl>(Assert.Single(overlay.Children.Cast<UIElement>()));
            var label = Assert.IsType<TextBlock>(tip.Content);
            Assert.False(overlay.IsHitTestVisible || overlay.Focusable || tip.Focusable || tip.IsTabStop);
            Assert.Equal(TextTrimming.None, label.TextTrimming);
            Assert.Equal(TextWrapping.Wrap, label.TextWrapping);

            var workspace = new Border { Background = Brushes.Black };
            var root = new Grid { Children = { workspace, overlay } };
            Size size = new(800, 350);
            root.Measure(size);
            root.Arrange(new Rect(size));
            Rect area = new(0, 0, 200, 350), button = new(50, 20, 40, 25);
            Assert.True(WindowTipPlacement.Layout(tip, label, "Short", area, button));
            double small = tip.ActualHeight;
            Assert.True(WindowTipPlacement.Layout(tip, label, new string('W', 150), area, button));
            Assert.True(tip.ActualHeight > small);
            Assert.False(WindowTipPlacement.Layout(tip, label, new string('A', 2000), area, button));
            Assert.True(WindowTipPlacement.Layout(tip, label, new string('W', 150), area, button));
            tip.Visibility = Visibility.Visible;
            Assert.True(workspace.IsMeasureValid && workspace.IsArrangeValid);
            root.Measure(size);
            root.Arrange(new Rect(size));
            Assert.Equal(default, overlay.DesiredSize);
            Assert.Equal(size, workspace.RenderSize);
            Assert.True(tip.ActualHeight > 20 && tip.ActualWidth <= 200, $"tip={tip.RenderSize} / wanted={tip.DesiredSize}; text={label.DesiredSize}");
            // A detached tree is not IsVisible; InputHitTest (including the real mouse)
            // needs a PresentationSource. Exercise its hit-test filter here and use
            // the actual window for the routed hit assertion in the desktop probe.
            var pixels = new System.Windows.Media.Imaging.RenderTargetBitmap(800, 350, 96, 96, PixelFormats.Pbgra32);
            pixels.Render(root);
            DependencyObject? hit = null;
            VisualTreeHelper.HitTest(root, v => v is UIElement { IsHitTestVisible: false }
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                r => { hit = r.VisualHit; return HitTestResultBehavior.Stop; }, new PointHitTestParameters(new Point(100, 70)));
            Assert.Same(workspace, hit);
        });
    }
}
