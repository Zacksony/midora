using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Midora.Desktop.Presentation.Controls;

namespace Midora.Desktop;

public partial class MainWindow
{
    private readonly WindowTips _windowTips;

    // ToolTipOpening is a direct event. Keep WPF's initial delay, keyboard lookup,
    // accessible help text and native fallback, but not a second popup for a handled tip.
    internal sealed class WindowTips
    {
        private readonly MainWindow _window;
        private readonly DispatcherTimer _expiry = new(DispatcherPriority.Normal);
        private readonly DependencyPropertyDescriptor _textProperty =
            DependencyPropertyDescriptor.FromProperty(ToolTipService.ToolTipProperty, typeof(FrameworkElement));
        private FrameworkElement? _owner;
        private bool _keyboard;
        private Key _control;
        private Rect _bounds;
        private long _quickUntil;
        private bool _closed;
        private FrameworkElement? _disabledTarget;
        private static readonly object Withdrawn = new();

        static WindowTips()
        {
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(Opening));
            EventManager.RegisterClassHandler(typeof(FrameworkElement), Mouse.MouseEnterEvent,
                new MouseEventHandler(Enter));
            EventManager.RegisterClassHandler(typeof(FrameworkElement), Mouse.MouseLeaveEvent,
                new MouseEventHandler(Leave));
        }

        internal WindowTips(MainWindow window)
        {
            _window = window;
            _expiry.Tick += (_, _) => Cancel();
            window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => Cancel()), true);
            window.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(TrackDisabled), true);
            window.MouseLeave += (_, _) => TrackDisabledOwner(null);
            window.AddHandler(Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => Cancel()), true);
            window.AddHandler(Mouse.GotMouseCaptureEvent, new MouseEventHandler((_, _) => Cancel()), true);
            window.AddHandler(DragDrop.PreviewDragEnterEvent, new DragEventHandler((_, _) => Cancel()), true);
            window.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(FocusChanged), true);
            window.AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(FocusLost), true);
            window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(KeyDown), true);
            window.AddHandler(Keyboard.PreviewKeyUpEvent, new KeyEventHandler(KeyUp), true);
            window.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scroll), true);
            window.AddHandler(ContextMenuService.ContextMenuOpeningEvent, new ContextMenuEventHandler((_, _) => Cancel()), true);
            window.Deactivated += (_, _) => Cancel();
            window.LocationChanged += (_, _) => Cancel();
            window.SizeChanged += (_, _) => Cancel();
            window.DpiChanged += (_, _) => Cancel();
            window.IsEnabledChanged += (_, _) => Cancel();
        }

        internal void Close()
        {
            _closed = true;
            Cancel();
            TrackDisabledOwner(null);
        }

        private bool Blocked => _closed || ComponentDispatcher.IsThreadModal || !_window.IsEnabled || !_window.IsVisible || _window._session.IsMainWindowTaskLocked
            || Mouse.Captured is not null || Mouse.LeftButton == MouseButtonState.Pressed
            || Mouse.RightButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed;

        // Remember the last request on the target, never the target in a window-wide
        // collection. WPF can promote a pending request after a wheel, Escape or unload.
        private static readonly DependencyProperty RequestProperty = DependencyProperty.RegisterAttached(
            "Request", typeof(object), typeof(WindowTips));
        private object? _generation;
        private object Generation => _generation ??= new();

        private static WindowTips? Find(FrameworkElement target) =>
            (PresentationSource.FromVisual(target)?.RootVisual as MainWindow)?._windowTips;

        private static void Enter(object sender, MouseEventArgs e)
        {
            if (sender is not FrameworkElement target) return;
            if (target.ToolTip is string)
                Find(target)?.Request(target, keyboard: false);
            else if (target is TimelineSurface or TimelineObjectListPane or ConductorEventList && Find(target) is { } tips)
                target.SetValue(RequestProperty, tips.Generation);
        }

        private void FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.NewFocus is not FrameworkElement { ToolTip: string } target || Find(target) != this)
                return;
            if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
                Request(target, keyboard: true);
            else if (Ordinary(target))
                target.SetValue(RequestProperty, Generation);
        }

        private void FocusLost(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.OldFocus is not FrameworkElement target) return;
            if (_keyboard && _owner == target) Hide(quick: true);
            if (!target.IsMouseOver && target.GetValue(RequestProperty) != null)
                target.SetValue(RequestProperty, Withdrawn);
        }

        private void Request(FrameworkElement target, bool keyboard)
        {
            if (!Ordinary(target)) return;
            bool blocked = Blocked;
            target.SetValue(RequestProperty, blocked ? Withdrawn : Generation);
            if (blocked || !Enabled(target) || keyboard && ToolTipService.GetShowsToolTipOnKeyboardFocus(target) == false) return;
            if (_owner is not null && _owner != target) Hide(quick: true);
            if (_owner is null && _quickUntil > Environment.TickCount64)
                TryShow(target, keyboard);
        }

        private static void Opening(object sender, ToolTipEventArgs e)
        {
            if (sender is not FrameworkElement target) return;
            object? requested = target.GetValue(RequestProperty);
            if (Find(target) is not { } tips)
            {
                if (requested is not null && PresentationSource.FromVisual(target) is null) e.Handled = true;
                return;
            }
            if (tips._owner == target)
            {
                // The delayed service event can follow a fast switch. Don't start
                // another duration or let a second presenter open.
                e.Handled = true;
                return;
            }
            if (!Ordinary(target))
            {
                tips.Hide(quick: false);
                if (requested is not null && target.ToolTip is null) e.Handled = true;
                return;
            }
            if (requested is not null && requested != tips._generation || tips.Blocked || !Enabled(target))
            {
                e.Handled = true;
                return;
            }
            target.SetValue(RequestProperty, tips.Generation);
            if (!target.IsEnabled) tips.TrackDisabledOwner(target, quick: false);
            bool keyboard = target.IsKeyboardFocused &&
                (!target.IsMouseOver || InputManager.Current.MostRecentInputDevice is KeyboardDevice);
            tips.Hide(quick: false);
            e.Handled = tips.TryShow(target, keyboard) != Placement.Native;
        }

        private static bool Enabled(FrameworkElement target) => target.IsVisible && ToolTipService.GetIsEnabled(target)
            && (target.IsEnabled || ToolTipService.GetShowOnDisabled(target));

        internal static bool Ordinary(FrameworkElement target)
        {
            if (target is not (ButtonBase or TextBox or ComboBox or TextBlock or Ellipse or StackPanel or Border
                or TimelineSurface or TimelineObjectListPane or ConductorEventList)
                || target.ToolTip is not string { Length: > 0 }
                || ToolTipService.GetPlacement(target) != PlacementMode.Mouse
                || ToolTipService.GetPlacementTarget(target) is not null
                || !ToolTipService.GetPlacementRectangle(target).IsEmpty
                || ToolTipService.GetHorizontalOffset(target) != 0 || ToolTipService.GetVerticalOffset(target) != 0)
                return false;

            for (DependencyObject? element = target; element is not null; element = VisualTreeHelper.GetParent(element))
                if (element is MenuBase or MenuItem or ComboBoxItem or Popup or System.Windows.Controls.ToolTip or HwndHost)
                    return false;
            return true;
        }

        private void KeyDown(object sender, KeyEventArgs e)
        {
            _control = Key.None;
            if (e.Key == Key.Escape)
            {
                Cancel();
                return;
            }
            if (e.SystemKey == Key.F10 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
                && Keyboard.FocusedElement is FrameworkElement focused && Ordinary(focused))
            {
                if (_owner == focused)
                {
                    Cancel();
                    e.Handled = true;
                }
                else focused.SetValue(RequestProperty, Generation);
            }
            if (_keyboard && Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.LeftCtrl or Key.RightCtrl)
                _control = e.Key;
        }

        private void KeyUp(object sender, KeyEventArgs e)
        {
            if (_control != Key.None && e.Key == _control && _keyboard && Keyboard.Modifiers == ModifierKeys.None)
                Cancel();
            _control = Key.None;
        }

        private void Scroll(object sender, ScrollChangedEventArgs e)
        {
            if (e.HorizontalChange != 0 || e.VerticalChange != 0)
                Cancel();
        }

        private enum Placement { InWindow, Native, Cancelled }

        private Placement TryShow(FrameworkElement target, bool keyboard)
        {
            _keyboard = keyboard;
            var placement = Place(target);
            if (placement != Placement.InWindow)
            {
                _keyboard = false;
                _window.WindowTipText.Text = "";
                if (placement == Placement.Cancelled) target.SetValue(RequestProperty, Withdrawn);
                else _quickUntil = 0;
                return placement;
            }

            _owner = target;
            target.Unloaded += Unloaded;
            target.IsVisibleChanged += StateChanged;
            target.IsEnabledChanged += StateChanged;
            target.LayoutUpdated += CheckPosition;
            _textProperty.AddValueChanged(target, TextChanged);
            int duration = ToolTipService.GetShowDuration(target);
            if (duration < int.MaxValue)
            {
                _expiry.Interval = TimeSpan.FromMilliseconds(duration);
                _expiry.Start();
            }
            _window.WindowTip.Visibility = Visibility.Visible;
            Notify(target, AutomationEvents.ToolTipOpened);
            return Placement.InWindow;
        }

        private static void Notify(FrameworkElement target, AutomationEvents action)
        {
            if (AutomationPeer.ListenerExists(action))
                UIElementAutomationPeer.CreatePeerForElement(target)?.RaiseAutomationEvent(action);
        }

        private static void Leave(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement target && target.GetValue(RequestProperty) is not null)
                Find(target)?.Withdraw(target);
        }

        private void Withdraw(FrameworkElement target)
        {
            if (_owner == target && _keyboard) return;
            target.SetValue(RequestProperty, Withdrawn);
            if (_owner == target) Hide(quick: true);
        }

        // WPF can target a disabled item (ShowOnDisabled) via its raw hit,
        // while MouseEnter/Leave only reach the nearest enabled parent.
        private void TrackDisabled(object sender, MouseEventArgs e)
        {
            var target = e.OriginalSource is StackPanel { Orientation: Orientation.Horizontal } parent && Mouse.Captured is null
                ? DisabledAt(parent, e.GetPosition(parent)) : null;
            TrackDisabledOwner(target);
        }

        internal static FrameworkElement? DisabledAt(UIElement parent, Point point)
        {
            // Called only on the actual enabled parent of a disabled control.
            // The overlay and any decoration must not mask the raw hit.
            DependencyObject? hit = null;
            VisualTreeHelper.HitTest(parent, static element => element is UIElement { IsHitTestVisible: false } or UIElement { IsVisible: false }
                    ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; }, new PointHitTestParameters(point));
            for (var current = hit; current != null && current != parent; current = GetUiParent(current))
                if (current is FrameworkElement { IsEnabled: false, ToolTip: string } item && Enabled(item))
                    return item;
            return null;
        }

        private void TrackDisabledOwner(FrameworkElement? target, bool quick = true)
        {
            if (target == _disabledTarget) return;
            if (_disabledTarget is { } old)
            {
                old.Unloaded -= DisabledUnloaded;
                if (!old.IsEnabled || !old.IsMouseOver) Withdraw(old);
            }
            _disabledTarget = target;
            if (target == null) return;
            target.Unloaded += DisabledUnloaded;
            if (quick) Request(target, keyboard: false);
        }

        private void DisabledUnloaded(object sender, RoutedEventArgs e) => TrackDisabledOwner(null);

        private void Unloaded(object sender, RoutedEventArgs e) => Cancel();

        private void StateChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_owner is { } target && !Enabled(target)) Cancel();
        }

        private void CheckPosition(object? sender, EventArgs e)
        {
            if (_owner is { } target && (!target.IsVisible || Find(target) != this
                || target.RenderSize != _bounds.Size || target.TranslatePoint(default, _window.WindowTipLayer) != _bounds.TopLeft))
                Cancel();
        }

        private void TextChanged(object? sender, EventArgs e)
        {
            if (_owner is { } target && (!Ordinary(target) || Place(target) != Placement.InWindow))
                Cancel();
        }

        internal void Cancel()
        {
            _generation = null;
            Hide(quick: false);
        }

        private void Hide(bool quick)
        {
            if (!quick) _quickUntil = 0;
            if (_owner is not { } target) return;

            _owner = null;
            _keyboard = false;
            _expiry.Stop();
            target.Unloaded -= Unloaded;
            target.IsVisibleChanged -= StateChanged;
            target.IsEnabledChanged -= StateChanged;
            target.LayoutUpdated -= CheckPosition;
            _textProperty.RemoveValueChanged(target, TextChanged);
            _window.WindowTip.Visibility = Visibility.Hidden;
            _window.WindowTipText.Text = "";
            if (quick)
                _quickUntil = Environment.TickCount64 + ToolTipService.GetBetweenShowDelay(target);
            Notify(target, AutomationEvents.ToolTipClosed);
        }

        private Placement Place(FrameworkElement target)
        {
            Canvas layer = _window.WindowTipLayer;
            if (!layer.IsVisible || !target.IsVisible || Find(target) != this) return Placement.Cancelled;
            _bounds = new Rect(target.TranslatePoint(default, layer), target.RenderSize);
            Rect visible = _bounds;
            for (Visual? visual = target; visual is not null && visual != _window.WindowFrame; visual = VisualTreeHelper.GetParent(visual) as Visual)
            {
                if (visual is UIElement { ClipToBounds: true } clip)
                    visible.Intersect(new Rect(clip.TranslatePoint(default, layer), clip.RenderSize));
                if (VisualTreeHelper.GetClip(visual) is { } geometry)
                    visible.Intersect(visual.TransformToVisual(layer).TransformBounds(geometry.Bounds));
            }
            visible.Intersect(new Rect(layer.RenderSize));
            if (visible.Width <= 0 || visible.Height <= 0) return Placement.Cancelled;

            Point anchor = new(visible.Left + visible.Width / 2, visible.Top + visible.Height / 2);
            Point mouse = Mouse.GetPosition(layer);
            if (!_keyboard && visible.Contains(mouse))
            {
                anchor = mouse;
                // The ruler and the virtual lists are one visual with per-position text.
                if (target is TimelineSurface or TimelineObjectListPane or ConductorEventList)
                    visible = new Rect(anchor.X - 1, anchor.Y - 2, 2, 16);
            }
            Point screen = layer.PointToScreen(anchor);
            IntPtr monitor = MonitorFromPoint(new NativePoint { X = (int)screen.X, Y = (int)screen.Y }, MonitorDefaultToNearest);
            MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return Placement.Native;
            NativeRectangle work = info.WorkArea;
            Rect available = WindowTipPlacement.Available(layer.RenderSize, new Rect(
                layer.PointFromScreen(new Point(work.Left, work.Top)),
                layer.PointFromScreen(new Point(work.Right, work.Bottom))));
            return WindowTipPlacement.Layout(_window.WindowTip, _window.WindowTipText, (string)target.ToolTip, available, visible)
                ? Placement.InWindow : Placement.Native;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    }
}
