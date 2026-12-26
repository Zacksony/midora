using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using static Sample;

// W+A only. No OS-level input: route events on isolated controls and invoke
// the same WPF service that promotes a pending request after its actual delay.
static class WindowCases
{
    const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object? Invoke(MainWindow window, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, Flags)!.Invoke(window, args);

    static IEnumerable<FrameworkElement> Elements(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element) yield return element;
            foreach (var inner in Elements(child)) yield return inner;
        }
    }

    static async Task WaitUntil(Func<bool> satisfied, string message, double timeout = 5000)
    {
        double deadline = Now + timeout;
        while (!satisfied())
        {
            if (Now > deadline) throw new TimeoutException(message);
            await Task.Delay(5);
        }
    }

    sealed class Service(MainWindow window)
    {
        readonly Type type = typeof(ToolTip).Assembly.GetType("System.Windows.Controls.PopupControlService")!;
        readonly FrameworkElement? panel = window.FindName("WindowTip") as FrameworkElement;
        readonly TextBlock? text = window.FindName("WindowTipText") as TextBlock;
        object Instance => type.GetProperty("Current", Flags)!.GetValue(null)!;
        ToolTip? Native => type.GetProperty("CurrentToolTip", Flags)!.GetValue(Instance) as ToolTip;
        public bool Migrated => panel is not null;
        public bool Open => panel?.IsVisible == true || Native?.IsOpen == true;
        public int InWindow, Fallback;
        public Rect Bounds => panel != null ? new Rect(panel.TranslatePoint(default, window), panel.RenderSize) : Rect.Empty;

        public static void Enter(FrameworkElement target) =>
            target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });

        public void Begin(FrameworkElement target, string from)
        {
            var begin = type.GetMethod("BeginShowToolTip", Flags)!;
            var action = Enum.Parse(begin.GetParameters()[1].ParameterType, from);
            begin.Invoke(Instance, [target, action]);
        }

        public void Dismiss() => type.GetMethod("DismissToolTips", Flags)!.Invoke(Instance, []);

        public void Show(FrameworkElement target, bool keyboard = false)
        {
            type.GetMethod("ShowToolTip", Flags)!.Invoke(Instance, [target, keyboard]);
        }

        public void Escape()
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(e);
        }

        public void Visible(FrameworkElement target, bool native = false)
        {
            if (native || !Migrated)
            {
                Require(Native?.IsOpen == true && panel?.IsVisible != true && (Equals(Native.Content, target.ToolTip) || ReferenceEquals(Native, target.ToolTip))
                    && PresentationSource.FromVisual(Native) != null
                    && PresentationSource.FromVisual(Native) != PresentationSource.FromVisual(window),
                    "Expected a native tip on " + target.GetType().Name);
                Fallback++;
                return;
            }
            Require(panel!.IsVisible && !panel.IsHitTestVisible && !panel.IsKeyboardFocusWithin && text!.IsVisible &&
                text.Text == target.ToolTip as string && Native == null &&
                PresentationSource.FromVisual(panel) == PresentationSource.FromVisual(window) &&
                new Rect(window.RenderSize).Contains(Bounds) && Bounds.Width > 10 && Bounds.Height > 8 &&
                text.RenderSize.Height >= text.DesiredSize.Height - .01 && text.RenderSize.Width >= text.DesiredSize.Width - .01,
                $"Wrong presenter or text: '{target.ToolTip as string ?? "other"}' on {target.GetType().Name} visible={panel.IsVisible} native={Native != null}");
            InWindow++;
        }

        public void Leave(FrameworkElement target)
        {
            Dismiss();
            target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            if (Migrated) Require(!Open, "Tip survived leave");
        }

        public async Task<(double ms, double close, long bytes)> Cycle(FrameworkElement target)
        {
            Require(target.IsVisible && target.IsEnabled && target.ToolTip is string, "Missing ordinary target");
            await Task.Delay(160);
            var focus = Keyboard.FocusedElement;
            var capture = Mouse.Captured;
            long before = GC.GetAllocatedBytesForCurrentThread();
            double start = Now;
            Enter(target);
            Show(target);
            double ms = Ms(start);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Visible(target);
            await Task.Delay(120);
            Visible(target);
            Require(Keyboard.FocusedElement == focus && Mouse.Captured == capture, "Tip changed focus/capture");
            double close = Now;
            Leave(target);
            var elapsed = Ms(close);
            Require(!Open, "Tip did not close");
            return (ms, elapsed, bytes);
        }
    }

    public static async Task Run(string suite, int round, MainWindow w, DesktopSessionController s)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        Require(suite == "screen" && Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) == "host"
            && new ApplicationPreferencesStore().Load().Preferences.Playback.MasterVolumeDecibels == -90,
            "Tip probes require a fresh isolated screen host.");
        Log(new { test = "viewports", screens = SystemParameters.VirtualScreenWidth, y = SystemParameters.VirtualScreenHeight, monitors = SystemParameters.IsRemoteSession });
        Screens.Compare(w);
        await Screens.MoveTo(w, round % 2);

        string file = Source.WriteMidi(12, 16, 120, 16);
        var imported = await Task.Run(() => MidiProjectImportService.ImportFile(file, "VI-tip"));
        foreach (var r in imported.Project.MidiChannelRoots) r.ChannelMode = MidiChannelMode.Melodic;
        var instrument = new EventInstrument(imported.Project) { Name = "Tip test", TemplateLengthTicks = 480 };
        var voice = new SubVoice(imported.Project);
        voice.Events.Add(TemplateEvent.Note(imported.Project, 0, 480, 60, 80));
        instrument.SubVoices.Add(voice);
        imported.Project.EventInstruments.Add(instrument);
        await s.AdoptMidiImportAsNewProjectAsync(imported);
        var context = Field<object>(s, "_context");
        var pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
        var compile = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
        var backend = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
        await compile.EnsureCurrentCompilationAsync();
        if (await s.TryInitializeAudioWorkerAsync() is { } failed) throw failed;
        var raw = Field<SharedAudioWorkerControl>(Field<object>(backend, "_host"), "_control");
        using var control = SharedAudioWorkerControl.Open(raw.Name);
        var arrangement = s.OpenArrangement();
        const int cursor = 175;
        await s.SetPlaybackCursorAsync(cursor);
        await Task.Delay(500);

        var service = new Service(w);
        FrameworkElement Button(string name) => Elements(w).First(e => e is ButtonBase && e.IsVisible && Equals(e.ToolTip, name));
        var normal = Button("Project Settings");
        var undo = Button("Undo");
        var initial = ToolTipService.GetInitialShowDelay(normal);
        Require(initial == 250, "Initial delay changed");
        var peer = UIElementAutomationPeer.CreatePeerForElement(normal)!;
        Require(peer.GetHelpText() == "Project Settings" && !string.IsNullOrEmpty(peer.GetName()), "Lost accessible text");
        double t = Now;
        Service.Enter(normal);
        service.Begin(normal, "Mouse");
        Require(!service.Open, "Initial tip opened early");
        await WaitUntil(() => service.Open, "initial tip");
        double delay = Ms(t);
        Require(delay >= initial - 18, "Initial tooltip delay bypassed");
        service.Visible(normal);
        service.Leave(normal);
        service.Begin(null!, "Mouse");
        Log(new { test = "tip-start", initial, delay, label = peer.GetHelpText(), accessible = true, window = service.Migrated });

        foreach (string state in new[] { "stopped", "preview", "playing" })
        {
            SessionId = $"tip-{round}-{state}";
            var before = control.ReadStatus();
            var args = new PianoKeyEventArgs(60, 80);
            var keys = new FrameworkElement();
            if (state == "preview")
            {
                keys.DataContext = s.OpenInstrument(instrument.Id);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Invoke(w, "OnPreviewNotePressed", keys, args);
                await WaitUntil(() => pb.IsHeldPreviewGateOpen && s.IsInstrumentKeyboardPreview, "audition");
            }
            else if (state == "playing")
            {
                s.OpenArrangement();
                await s.StartPlaybackAsync(cursor);
                await WaitUntil(() => s.CurrentTick > cursor, "main progress");
            }

            int index = 0;
            var start = control.ReadStatus();
            foreach (var target in new[] { normal, undo, normal, normal, undo, Button("Close") })
            {
                var (ms, close, bytes) = await service.Cycle(target);
                var now = control.ReadStatus();
                bool owns = state switch
                {
                    "preview" => s.IsInstrumentKeyboardPreview && pb.IsHeldPreviewGateOpen && !s.CanEditProject && s.CurrentTick == cursor,
                    "playing" => pb.ActiveTaskKind == PlaybackTaskKind.MainTimeline && !s.CanEditProject && s.CurrentTick > cursor,
                    _ => !s.IsPlaybackActive && s.CanEditProject && s.CurrentTick == cursor
                };
                bool advances = state == "stopped" ? now.PersistentPlaybackAcceptedGeneration == before.PersistentPlaybackAcceptedGeneration :
                    now.PersistentPlaybackAcceptedGeneration > before.PersistentPlaybackAcceptedGeneration && now.PositionFrame > start.PositionFrame;
                Require(owns && advances && now.CallbackAllocatedBytes == 0 && now.RenderingAllocatedBytes == 0 && now.UnderrunCount == 0,
                    $"Bad task while showing {state}: owner={owns} advances={advances} frame={now.PositionFrame} under={now.UnderrunCount}");
                Log(new { test = "tip-cycle", state, index, label = (string)target.ToolTip,
                    ms, close, bytes, owns, advances, frame = now.PositionFrame,
                    now.CallbackAllocatedBytes, now.RenderingAllocatedBytes, now.UnderrunCount });
                start = now;
                index++;
            }
            if (state == "preview")
            {
                Invoke(w, "OnPreviewNoteReleased", keys, args);
                await s.StopEventInstrumentKeyboardPreviewForEditingAsync();
            }
            if (state == "playing") await s.StopPlaybackAsync();
            await WaitUntil(() => !s.IsPlaybackActive && s.CanEditProject, "reclaim playback");
            Require(!compile.EditsLocked && s.CurrentTick == cursor && s.PlaybackFailure == null && !service.Open, state + " didn't reset cleanly");
        }

        SessionId = $"tip-{round}-lifecycle";
        if (service.Migrated)
            await CheckLifecycle(w, s, service, normal, undo);
        Log(new { test = "tip-end", window = service.Migrated, service.InWindow, service.Fallback, cursor = s.CurrentTick,
            stopped = !s.IsPlaybackActive && s.CanEditProject && !compile.EditsLocked && !service.Open });
    }

    static async Task CheckLifecycle(MainWindow w, DesktopSessionController s, Service tip, FrameworkElement normal, FrameworkElement other)
    {
        await Task.Delay(250);
        var root = (Grid)((Border)w.Content).Child;
        Canvas fixture = new();
        Grid.SetRowSpan(fixture, root.RowDefinitions.Count);
        Panel.SetZIndex(fixture, 700);
        root.Children.Add(fixture);
        var a = new Button { ToolTip = "Test", Width = 24, Height = 24 };
        fixture.Children.Add(a);
        Canvas.SetRight(a, 0);
        Canvas.SetBottom(a, 0);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        void Passed(string name) => Log(new { test = "tip-check", name, unique = true });
        void Open(FrameworkElement element)
        {
            Service.Enter(element);
            tip.Show(element);
            tip.Visible(element);
        }
        async Task Cancel(string reason, Action action)
        {
            tip.Escape();
            Open(a);
            action();
            Require(!tip.Open, reason + ": tip survived cancellation");
            tip.Show(a);
            Require(!tip.Open, reason + ": stale event reopened a tip");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Passed(reason);
        }

        try
        {
            Open(normal);
            tip.Leave(normal);
            Service.Enter(other);
            tip.Visible(other);
            tip.Show(other);
            tip.Visible(other);
            tip.Show(normal);
            tip.Visible(other);
            tip.Leave(other);
            Passed("quick");
            await Task.Delay(ToolTipService.GetBetweenShowDelay(other) + 80);
            Service.Enter(a);
            Require(!tip.Open, "BetweenShowDelay did not expire");
            tip.Show(a);
            tip.Visible(a);
            var edge = a.TranslatePoint(default, w);
            Require(tip.Bounds.Bottom < edge.Y, "Tip did not flip above the bottom edge");
            double small = tip.Bounds.Height;
            a.ToolTip = "Draw (D) " + new string('W', 150);
            tip.Visible(a);
            Require(tip.Bounds.Height > small, "Long text not wrapped");
            a.ToolTip = "Test";
            tip.Visible(a);
            Require(tip.Bounds.Height == small, "Short text stayed large");
            tip.Leave(a);
            Passed("edge-wrap");

            await Cancel("escape", tip.Escape);
            await Cancel("wheel", () => a.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent }));
            await Cancel("click", () => a.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent }));
            await Cancel("capture", () => a.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = Mouse.GotMouseCaptureEvent }));
            await Cancel("drag", () =>
            {
                var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
                var ev = (DragEventArgs)ctor.Invoke([new DataObject(), DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, a, new Point(8, 8)]);
                ev.RoutedEvent = DragDrop.PreviewDragEnterEvent;
                a.RaiseEvent(ev);
            });

            var tabs = new TabControl { Items = { new TabItem { Header = "One" }, new TabItem { Header = "Two" } }, SelectedIndex = 0 };
            fixture.Children.Add(tabs);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Cancel("inner-tab", () => tabs.SelectedIndex = 1);
            fixture.Children.Remove(tabs);
            var box = new StackPanel { Width = 120 };
            var button = new Button { ToolTip = "Scrollable", Height = 30 };
            box.Children.Add(button);
            box.Children.Add(new Border { Height = 480 });
            var scroll = new ScrollViewer { Content = box, Width = 180, Height = 70 };
            fixture.Children.Add(scroll);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Open(button);
            scroll.ScrollToVerticalOffset(70);
            await WaitUntil(() => scroll.VerticalOffset == 70 && !tip.Open, "scroll cancellation");
            Service.Enter(button);
            tip.Show(button);
            Require(!tip.Open, "Target scrolled out of the client spawned a native tip");
            fixture.Children.Remove(scroll);
            Passed("scroll-clip");

            System.Windows.Interop.ComponentDispatcher.PushModal();
            try
            {
                Service.Enter(a);
                tip.Show(a);
                Require(!tip.Open, "Blocked target showed a tooltip over a modal surface");
            }
            finally { System.Windows.Interop.ComponentDispatcher.PopModal(); }
            tip.Show(a);
            Require(!tip.Open, "A blocked request survived its modal context");
            Open(a);
            tip.Leave(a);
            Passed("blocked-reentry");

            tip.Escape();
            Service.Enter(a);
            tip.Begin(a, "Mouse");
            Require(!tip.Open, "Expected a pending request");
            tip.Escape();
            await Task.Delay(380);
            Require(!tip.Open, "Cancelled pending tip reappeared");
            tip.Begin(null!, "Mouse");
            Passed("pending");
            Service.Enter(a);
            a.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            tip.Show(a);
            Require(!tip.Open, "Departed candidate returned");
            Passed("pending-leave");
            var loop = Elements(w).OfType<ToggleButton>().First(e =>
                e.IsVisible && !e.IsEnabled && ToolTipService.GetShowOnDisabled(e) && Equals(e.ToolTip, s.LoopToolTip));
            var row = (StackPanel)VisualTreeHelper.GetParent(loop);
            var middle = loop.TranslatePoint(new Point(loop.ActualWidth / 2, loop.ActualHeight / 2), row);
            var windowTips = typeof(MainWindow).GetNestedType("WindowTips", Flags)!;
            Require(ReferenceEquals(windowTips.GetMethod("DisabledAt", Flags)!.Invoke(null, [row, middle]), loop), "Disabled hit missed Loop");
            // WPF sends the delayed raw hit but does not send mouse-enter to
            // the disabled control. The pointer's next move should dismiss it.
            tip.Show(loop);
            tip.Visible(loop);
            fixture.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.PreviewMouseMoveEvent });
            Require(!tip.Open, "Disabled Loop did not dismiss over empty space");
            Passed("disabled-raw");

            a.IsEnabled = false;
            Service.Enter(a);
            tip.Show(a);
            Require(!tip.Open, "Disabled tip opened without permission");
            ToolTipService.SetShowOnDisabled(a, true);
            Open(a);
            tip.Leave(a);
            a.IsEnabled = true;
            ToolTipService.SetShowOnDisabled(a, false);
            Passed("disabled");

            tip.Escape();
            ToolTipService.SetShowDuration(a, 70);
            Open(a);
            await WaitUntil(() => !tip.Open, "tip duration");
            tip.Show(a);
            Require(!tip.Open, "Expired tip was reopened by a late request");
            a.ClearValue(ToolTipService.ShowDurationProperty);
            Passed("duration");
            Open(a);
            a.Visibility = Visibility.Collapsed;
            Require(!tip.Open, "Collapsed owner retained the tip");
            a.Visibility = Visibility.Visible;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Open(a);
            fixture.Children.Remove(a);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!tip.Open, "Removed owner retained the tip");
            tip.Show(a);
            Require(!tip.Open, "Detached target opened a native window");
            fixture.Children.Add(a);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Passed("unload");

            Open(normal);
            s.OpenSegment(s.Project!.PureMidiTracks[0].Segments[0].Id);
            s.OpenArrangement();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!tip.Open, "Workspace switch kept old tip");
            tip.Show(normal);
            Require(!tip.Open, "Workspace switch revived old tip");
            Passed("tabs");
            Open(a);
            Canvas.SetRight(a, 140);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!tip.Open, "Moved owner retained the tip");
            Passed("move");

            async Task Fallback(FrameworkElement target, string reason)
            {
                tip.Escape();
                Service.Enter(target);
                tip.Show(target);
                tip.Visible(target, native: true);
                tip.Leave(target);
                await Task.Delay(200);
                Passed(reason);
            }

            a.ToolTip = new ToolTip { Content = new TextBlock { Text = "Complex" } };
            await Fallback(a, "complex");
            a.ToolTip = "Offset";
            ToolTipService.SetVerticalOffset(a, 2);
            await Fallback(a, "offset");
            a.ClearValue(ToolTipService.VerticalOffsetProperty);
            a.ToolTip = string.Join('\n', Enumerable.Repeat("Line", 110));
            await Fallback(a, "overflow");
            a.ToolTip = "Test";

            var item = new MenuItem { Header = "Fixture", ToolTip = "Menu command" };
            var menu = new ContextMenu { PlacementTarget = a, Items = { item } };
            try
            {
                menu.IsOpen = true;
                await WaitUntil(() => item.IsVisible, "native menu");
                await Fallback(item, "menu");
            }
            finally { menu.IsOpen = false; }
            await Task.Delay(250);

            var childButton = new Button { ToolTip = "Child command" };
            var child = new Window { Owner = w, Width = 260, Height = 150, Title = "VI-c", Content = childButton };
            Open(a);
            try
            {
                child.Show();
                await WaitUntil(() => !tip.Open, "deactivation");
                Passed("deactivate");
                await Fallback(childButton, "dialog");
            }
            finally { child.Close(); }
            w.Activate();
            await Task.Delay(120);
            Require(a.Focus(), "Cannot focus target for keyboard");
            tip.Begin(a, "KeyboardShortcut");
            tip.Visible(a);
            Require(Keyboard.FocusedElement == a, "Keyboard tip stole focus");
            normal.Focus();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(Keyboard.FocusedElement == normal && (!tip.Open || (w.FindName("WindowTipText") as TextBlock)?.Text == (string)normal.ToolTip),
                "Keyboard focus transfer left old tip");
            tip.Escape();
            Require(!tip.Open, "Escape from keyboard tip");
            Passed("keyboard");
        }
        finally
        {
            tip.Dismiss();
            root.Children.Remove(fixture);
        }
    }
}
