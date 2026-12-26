using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Desktop;
using static Sample;

// W+A only. Same probe assembly against both subjects. WPF's ShowToolTip
// (called in Tips.cs) raises the real service event on the actual owner.
sealed class TipObservation(MainWindow window, FrameworkElement owner, string kind)
{
    readonly FrameworkElement? surface = window.FindName("WindowTip") as FrameworkElement;
    readonly TextBlock? label = window.FindName("WindowTipText") as TextBlock;
    readonly FrameworkElement root = (FrameworkElement)window.Content;
    bool inPlace, ready, layout, hit, complete;
    double enterMs;
    long enterBytes;
    bool validBefore;
    static bool ButtonDown() => Mouse.LeftButton == MouseButtonState.Pressed ||
        Mouse.RightButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed;

    string Context() => $"active={window.IsActive}, enabled={owner.IsEnabled}, visible={owner.IsVisible}, " +
        $"windowEnabled={window.IsEnabled}, ownerConnected={PresentationSource.FromVisual(owner) != null}, " +
        $"captured={Mouse.Captured != null}, buttonDown={ButtonDown()}, " +
        $"modal={System.Windows.Interop.ComponentDispatcher.IsThreadModal}, " +
        $"locked={((DesktopSessionController)window.DataContext).IsMainWindowTaskLocked}";

    public void Enter()
    {
        if (kind != "auto") return;
        if (ButtonDown() || Mouse.Captured != null || !owner.IsEnabled || !owner.IsVisible ||
            !window.IsEnabled || ((DesktopSessionController)window.DataContext).IsMainWindowTaskLocked)
            throw new InvalidDataException("No valid passive hover before opening: " + Context());
        var before = Now;
        long initial = GC.GetAllocatedBytesForCurrentThread();
        owner.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
        enterBytes = GC.GetAllocatedBytesForCurrentThread() - initial;
        enterMs = Ms(before);
        Require(surface?.IsVisible != true, "A previous tip is still visible");
        validBefore = root.IsMeasureValid && root.IsArrangeValid;
    }

    public void OnReturn(ToolTip? popup)
    {
        if (kind != "auto") return;
        inPlace = surface != null;
        layout = root.IsMeasureValid && root.IsArrangeValid;
        ready = inPlace ? popup == null && surface!.IsVisible && surface.ActualWidth > 0 && surface.ActualHeight > 0
            : popup?.IsOpen == true;
        if (!ready)
            throw new InvalidDataException($"Auto tip not presented immediately. window={inPlace} visible={surface?.IsVisible} popup={popup?.IsOpen} " + Context());
    }

    public void View(ToolTip? popup, ref bool open, ref bool real, ref double dx, ref double? width)
    {
        if (kind != "auto") return;
        if (!inPlace)
        {
            Require(popup != null && PresentationSource.FromVisual(popup) != PresentationSource.FromVisual(owner), "Missing native popup");
            complete = Equals(popup!.Content, owner.ToolTip);
            hit = !popup.IsKeyboardFocusWithin && popup.StaysOpen;
            return;
        }
        var tip = surface!;
        open = tip.IsVisible && tip.Opacity > 0 && popup == null;
        real = PresentationSource.FromVisual(tip) == PresentationSource.FromVisual(owner) && PresentationSource.FromVisual(owner) != null;
        width = tip.ActualWidth;
        dx = VisualTreeHelper.GetDpi(tip).DpiScaleX;
        var rect = new Rect(tip.TranslatePoint(default, root), tip.RenderSize);
        var p = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        hit = !tip.IsHitTestVisible && !tip.IsKeyboardFocusWithin
            && root.InputHitTest(p) is DependencyObject element && !tip.IsAncestorOf(element);
        complete = label != null && Equals(label.Text, owner.ToolTip) && label.IsVisible
            && new Rect(root.RenderSize).Contains(rect) && label.RenderSize.Width >= label.DesiredSize.Width - .01
            && label.RenderSize.Height >= label.DesiredSize.Height - .01;
    }

    public void Leave()
    {
        owner.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
    }

    public object? Finish(ToolTip? popup)
    {
        if (kind != "auto") return null;
        bool closed = popup?.IsOpen != true && surface?.IsVisible != true;
        Require(ready && layout && hit && closed && complete,
            $"Window tip validation: ready={ready} layout={layout} hit={hit} closed={closed} complete={complete}");
        return new { carrier = inPlace ? "window" : "native", enterMs, enterBytes, validBefore, ready, layout, hit, closed, complete };
    }
}
