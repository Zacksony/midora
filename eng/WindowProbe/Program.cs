using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop;
using Midora.Testing;

namespace Midora.WindowProbe;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Also gate unrecognised/direct launches and every verifier child, before
        // constructing the WPF application, contacting peers or starting audio.
        if (!InteractiveDesktop.IsEnabled)
        {
            Console.Error.WriteLine(InteractiveDesktop.DisabledReason);
            return 2;
        }

        if (args is ["--verify-audio", _] && !InteractiveAudio.IsEnabled)
        {
            Console.Error.WriteLine(InteractiveAudio.DisabledReason);
            return 2;
        }

        if (args is ["--verify"] or ["--verify-audio", _])
            return Verification.RunAsync(args.Length == 2 ? args[1] : null).GetAwaiter().GetResult();

        var launch = DesktopWindowLaunch.Current();
        string? role = Environment.GetEnvironmentVariable(Verification.Role);
        if (Guid.TryParseExact(role, "N", out Guid check))
            return Participant.VerifyEmptyChild(launch, check);
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) role = null;
        var app = role == "single" ? new App() : new App(launch);
        if (role is "participant" or "single")
        {
            app.WindowCreated += window => Participant.Prepare(window, role == "single");
            app.StartupNotice += message => Console.Error.WriteLine(message);
        }
        app.InitializeComponent();
        return app.Run();
    }
}

// Test-only process. WPF creates a real HWND; no simulated mouse/keyboard input.
internal static class Participant
{
    // Only the isolated verifier understands this rendezvous. The actual File
    // command launches an ordinary child without any probe or project arguments.
    private static string SignalName(Guid check) => $@"Local\Midora.WindowProbe.{check:N}";

    internal static int VerifyEmptyChild(DesktopWindowLaunch launch, Guid check)
    {
        using var ready = EventWaitHandle.OpenExisting(SignalName(check));
        var app = new App(launch);
        bool empty = false;
        app.WindowCreated += window =>
        {
            Hide(window);
            _ = window.Dispatcher.InvokeAsync(() =>
            {
                var session = (DesktopSessionController)window.DataContext;
                empty = window.IsVisible && window.NewWindowMenuItem.Visibility == Visibility.Visible
                    && session.Document is null && session.ActiveForegroundTask is null;
                window.Close();
            }, DispatcherPriority.ApplicationIdle);
        };
        app.StartupNotice += message => Console.Error.WriteLine(message);
        app.InitializeComponent();
        int exit = app.Run();
        if (empty && exit == 0) ready.Set();
        return exit;
    }

    private static async Task CheckMenuAsync(MainWindow window)
    {
        Guid check = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(check));
        string? previous = Environment.GetEnvironmentVariable(Verification.Role);
        try
        {
            Environment.SetEnvironmentVariable(Verification.Role, check.ToString("N"));
            var item = window.NewWindowMenuItem;
            item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, item));
        }
        finally { Environment.SetEnvironmentVariable(Verification.Role, previous); }
        if (!await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(15))))
            throw new TimeoutException("File / New Window did not produce an independent empty window.");
    }

    internal static void Prepare(MainWindow window, bool single)
    {
        Hide(window);
        _ = window.Dispatcher.InvokeAsync(() => Serve(window, single), DispatcherPriority.ApplicationIdle);
    }

    private static void Hide(MainWindow window)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Opacity = 0;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -24000;
        window.Top = -24000;
    }

    private static async void Serve(MainWindow window, bool single)
    {
        try
        {
            var session = (DesktopSessionController)window.DataContext;
            while (session.ActiveForegroundTask is not null)
                await Task.Delay(20);
            if (!window.IsVisible || (window.NewWindowMenuItem.Visibility == Visibility.Visible) == single)
                throw new InvalidOperationException("Unexpected window mode.");
            Console.WriteLine(session.Document is null ? "EMPTY" : "OPEN");
            while (await Task.Run(Console.ReadLine) is { } request)
            {
                switch (request)
                {
                    case "new-window":
                        await CheckMenuAsync(window);
                        break;
                    case "change-settings":
                    {
                        var store = new ApplicationPreferencesStore();
                        var draft = store.Load();
                        var audio = draft.Preferences.RealtimeAudio with { RenderAheadMilliseconds = 307 };
                        var saved = store.Save(draft.Preferences with { RealtimeAudio = audio }, draft);
                        if (!saved.Succeeded) throw new IOException(saved.Notice?.Message);
                        break;
                    }
                    case "frozen":
                    case "reloaded":
                    {
                        var latest = new ApplicationPreferencesStore().Load().Preferences;
                        if (latest.RealtimeAudio.RenderAheadMilliseconds != 307)
                            throw new InvalidOperationException("A shared update was overwritten.");
                        if (request == "frozen")
                        {
                            if (!session.IsPlaybackActive || !session.RequiresAudioWorkerRebuild(latest))
                                throw new InvalidOperationException("Live playback lost its frozen settings.");
                            break;
                        }
                        var wait = Stopwatch.StartNew();
                        while (session.RequiresAudioWorkerRebuild(latest) || session.ActiveForegroundTask is not null)
                        {
                            if (wait.Elapsed > TimeSpan.FromSeconds(12))
                                throw new TimeoutException("Shared settings were not applied on idle.");
                            await Task.Delay(50);
                        }
                        break;
                    }
                    case "edit":
                        session.Execute(ProjectDomainEditCommands.CreateLogicalTrack("Independent edit"));
                        break;
                    case "save-tabs":
                        session.OpenAllTracks();
                        await session.SaveProjectAsync();
                        break;
                    case "check-tabs":
                        if (session.Workspaces.Count != 2 || session.ActiveWorkspace is not AllTracksWorkspaceViewModel
                            || session.Document!.History.Count != 0 || session.Document.IsModified)
                            throw new InvalidOperationException("Project-specific workspace did not reopen cleanly.");
                        break;
                    case "check-default":
                        if (session.Workspaces.Count != 1 || session.ActiveWorkspace is not TimelineWorkspaceViewModel)
                            throw new InvalidOperationException("The other project's tabs crossed over.");
                        break;
                    case "play":
                        InteractiveAudio.Require();
                        await session.StartPlaybackAsync(0);
                        break;
                    case "progress":
                        long tick = session.CurrentTick;
                        var timer = Stopwatch.StartNew();
                        while (session.CurrentTick <= tick && timer.Elapsed < TimeSpan.FromSeconds(5))
                            await Task.Delay(25);
                        if (!session.IsPlaybackActive || session.CurrentTick <= tick)
                            throw new InvalidOperationException("No playback progress: " + session.PlaybackStatusText);
                        Console.Error.WriteLine($"Playback advanced from {tick} to {session.CurrentTick}");
                        break;
                    case "audition":
                        InteractiveAudio.Require();
                        session.BeginPitchAudition(60, 1);
                        break;
                    case "release":
                        session.EndPitchAudition();
                        break;
                    case "stop":
                        session.StopPlayback();
                        break;
                    case "undo":
                        session.Undo();
                        break;
                    case "busy":
                        session.BeginTask("Probe", false, DesktopTaskLockLevel.MainWindow);
                        break;
                    case "modal":
                        System.Windows.Interop.ComponentDispatcher.PushModal();
                        break;
                    case "dismiss":
                        System.Windows.Interop.ComponentDispatcher.PopModal();
                        break;
                    case "idle":
                        session.CompleteTask(session.ActiveForegroundTask!, "Succeeded");
                        break;
                    case "minimize":
                        window.WindowState = WindowState.Minimized;
                        break;
                    case "hold":
                        // Block only this test dispatcher until the controller's
                        // request has expired. No timer race or fixed sleep.
                        Console.WriteLine("HELD");
                        if (Console.ReadLine() != "resume") throw new IOException("Missing resume.");
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        break;
                    case "state":
                        Console.WriteLine($"{session.Project?.ArrangementTracks.Count}:{session.Document?.IsModified}:{window.WindowState}");
                        continue;
                    case "close":
                        window.Close();
                        return;
                    default:
                        throw new InvalidOperationException("Unknown probe request.");
                }
                Console.WriteLine("OK");
            }
            System.Windows.Application.Current.Shutdown(2);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            System.Windows.Application.Current.Shutdown(1);
        }
    }
}
