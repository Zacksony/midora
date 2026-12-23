using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Reflection;
using Midora.Desktop;
using static Sample;
static class Tips
{
    static IEnumerable<FrameworkElement> Walk(DependencyObject p)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(p); i++)
        {
            var c = VisualTreeHelper.GetChild(p, i);
            if (c is FrameworkElement fe) yield return fe;
            foreach (var child in Walk(c)) yield return child;
        }
    }
    public static async Task Test(string name, MainWindow w, DesktopSessionController s, Timing timing, int loops)
    {
        InteractiveDesktop.Require();
        var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var service = typeof(ToolTip).Assembly.GetType("System.Windows.Controls.PopupControlService")!;
        var current = service.GetProperty("Current", flags)!.GetValue(null);
        var show = service.GetMethod("ShowToolTip", flags)!;
        var dismiss = service.GetMethod("DismissToolTips", flags)!;
        var tip = service.GetProperty("CurrentToolTip", flags)!;
        var items = Walk(w).Where(el => el is Button && el.IsVisible && el.ToolTip is string n && n is "Project Settings" or "Save Project" or "Undo" or "Redo").ToArray();
        var anchor = items.FirstOrDefault(x => x.ToolTip as string == "Project Settings") ?? items.First();
        double dpi = VisualTreeHelper.GetDpi(w).DpiScaleX;

        var outer = (Grid)((Border)w.Content).Child;
        Canvas overlay = new Canvas { IsHitTestVisible = false };
        Grid.SetRowSpan(overlay, outer.RowDefinitions.Count);
        Panel.SetZIndex(overlay, 500);
        outer.Children.Add(overlay);
        Border Build() => new Border { BorderThickness = new Thickness(1), Background = (Brush)w.FindResource("Brush.Surface.3"), BorderBrush = (Brush)w.FindResource("Brush.Border.Strong"), Padding = new(9, 6, 9, 6), CornerRadius = (CornerRadius)w.FindResource("Radius.Small"), Child = new TextBlock { FontFamily = (FontFamily)w.FindResource("Font.UI"), Foreground = (Brush)w.FindResource("Brush.Text.Primary"), Text = "Project Settings" } };
        var inside = Build(); inside.Visibility = Visibility.Collapsed;
        Canvas.SetLeft(inside, 120); Canvas.SetTop(inside, 50);
        overlay.Children.Add(inside);
        Popup Make() => new Popup { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Bottom, PlacementTarget = anchor, Child = Build(), PopupAnimation = PopupAnimation.None };
        Popup exact = Make(), kept = Make();
        var elt = (Border)kept.Child;
        elt.Opacity = 0; elt.IsHitTestVisible = false;


        using var proc = Process.GetCurrentProcess();
        int index = 0;
        try
        {
            kept.IsOpen = true; await Task.Delay(250);
            foreach (var k in new[] { "none", "auto", "inside", "warm", "exact", "warm", "inside", "auto", "none", "exact", "inside", "auto", "warm", "none", "exact", "auto", "warm", "inside", "none", "exact", "auto", "inside", "warm", "exact", "none", "exact", "warm", "inside", "auto", "none", "exact", "inside", "auto", "warm", "none" }.Take(loops))
            {

                Require(s.IsPlaybackActive, "Playback ended during Tooltip series");
                var button = anchor;
                await Task.Delay(550);
                var stamp = proc.TotalProcessorTime;
                double before = Now; int lay = timing.LayoutCount, g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                long alloc = GC.GetAllocatedBytesForCurrentThread();
                ToolTip? pop = null;
                if (k == "inside")
                {
                    ((TextBlock)inside.Child).Text = (string)button.ToolTip;
                    inside.Visibility = Visibility.Visible;
                }
                else if (k == "exact") exact.IsOpen = true;
                else if (k == "warm") elt.Opacity = 1;
                else if (k == "auto")
                {
                    show.Invoke(current, [button, false]);
                    pop = (ToolTip?)tip.GetValue(current);
                }
                double ms = Ms(before); long bytes = GC.GetAllocatedBytesForCurrentThread() - alloc;
                double cpu = (proc.TotalProcessorTime - stamp).TotalMilliseconds;

                await Task.Delay(270);
                bool open = pop != null && pop.IsOpen;
                bool real = pop != null && PresentationSource.FromVisual(pop) != null;
                var dx = pop != null ? VisualTreeHelper.GetDpi(pop).DpiScaleX : 0;
                double? pos = null;
                if (k == "inside" || k == "exact" || k == "warm")
                {
                    var item = k == "inside" ? inside : k == "exact" ? (Border)exact.Child : elt;
                    pos = item.ActualWidth;
                    open = item.IsVisible && item.Opacity > 0;
                    real = PresentationSource.FromVisual(item) != null;
                    dx = VisualTreeHelper.GetDpi(item).DpiScaleX;
                }
                int layouts = timing.LayoutCount - lay;
                int g = GC.CollectionCount(0) - g0, h = GC.CollectionCount(1) - g1, i = GC.CollectionCount(2) - g2;
                double close = Now;
                if (k == "auto") dismiss.Invoke(current, []);
                else if (k == "inside") inside.Visibility = Visibility.Collapsed;
                else if (k == "exact") exact.IsOpen = false;
                else if (k == "warm") elt.Opacity = 0;
                var closeMs = Ms(close);
                await Task.Delay(210);
                Log(new
                {
                    test = "tip",
                    name,
                    k,
                    index,
                    openAt = before,
                    closeAt = close,
                    dpi,
                    dx,
                    real,
                    open,
                    label = button.ToolTip as string,
                    ms,
                    cpu,
                    pos,
                    bytes,
                    layouts,
                    g,
                    h,
                    i,
                    closeMs,
                    before = timing.Window(before - 420, before - 100),
                    around = timing.Window(before - 25, before + ms + 135),
                    after = timing.Window(close - 10, close + 120)
                });
                Require(k == "none" ? !open && !real : open && real, "No visible Tooltip: " + k);
                index++;
            }

            Require(index == loops, "Tooltip series incomplete");
        }
        finally
        {
            dismiss.Invoke(current, []);
            kept.IsOpen = exact.IsOpen = false;
            outer.Children.Remove(overlay);
        }
    }
}
