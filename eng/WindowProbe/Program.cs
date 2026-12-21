using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Midora.Application;
using Midora.Audio.Bass;
using Midora.AudioDevice.Wave;
using Midora.AudioRender;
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

        if (args is ["--verify-track"]) return Verification.TrackAsync().GetAwaiter().GetResult();
        if (args is ["--verify"] or ["--verify-audio", _])
            return Verification.RunAsync(args.Length == 2 ? args[1] : null).GetAwaiter().GetResult();

        string? role = Environment.GetEnvironmentVariable(Verification.Role);
        if (Guid.TryParseExact(role, "N", out Guid check))
            return Participant.VerifyEmptyChild(check);
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) role = null;
        var app = new App();
        if (role == "participant")
        {
            app.WindowCreated += Participant.Prepare;
            app.StartupNotice += message => Console.Error.WriteLine(message);
        }
        app.InitializeComponent();
        return app.Run();
    }
}

// Test-only process. WPF creates a real HWND; no simulated mouse/keyboard input.
internal static partial class Participant
{
    // Only the isolated verifier understands this rendezvous. The actual File
    // command launches an ordinary child without any probe or project arguments.
    private static string SignalName(Guid check) => $@"Local\Midora.WindowProbe.{check:N}";

    internal static int VerifyEmptyChild(Guid check)
    {
        using var ready = EventWaitHandle.OpenExisting(SignalName(check));
        var app = new App();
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

    internal static void Prepare(MainWindow window)
    {
        Hide(window);
        _ = window.Dispatcher.InvokeAsync(() => Serve(window), DispatcherPriority.ApplicationIdle);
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

    // The runner reports the first rendering update after its preparation child
    // has exited and before the file Worker is dispatched. Hold that boundary
    // without relying on the speed of a render or a progress timer.
    private sealed class RenderBarrier : IProgress<AudioRenderTaskProgress>
    {
        public bool Reached { get; private set; }

        public void Report(AudioRenderTaskProgress value)
        {
            if (Reached || value.Status != AudioRenderTaskStatus.Rendering) return;
            Reached = true;
            Console.WriteLine("RENDERING");
            if (Console.ReadLine() != "continue-render") throw new IOException("Missing render release.");
        }
    }

    private static async Task RenderWithPeerChangesAsync(DesktopSessionController session)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "test mix.wav");
        await using var prepared = await session.PrepareAudioRenderAsync(new(
            Midora.Domain.AudioRenderMode.WholeMix, path, 0, 3840, 48_000, 500, false));
        if (!prepared.Succeeded) throw new IOException("Failed to prepare the fixture.");
        var barrier = new RenderBarrier();
        var result = await session.ExecuteAudioRenderAsync(prepared, overwriteAuthorized: false, progress: barrier);
        if (!barrier.Reached || result.Status != AudioRenderTaskStatus.Completed || result.SuccessCount != 1)
            throw new IOException($"Expected a completed mix, got {result.Status}.");
        // The fixture has TPQN=192 and one 120 BPM state: 3840 ticks = 10 s.
        WaveFileValidation.ValidateInitialReleaseFile(path, 48_000, 480_000);
    }

    private static async void Serve(MainWindow window)
    {
        try
        {
            var session = (DesktopSessionController)window.DataContext;
            while (session.ActiveForegroundTask is not null)
                await Task.Delay(20);
            if (!window.IsVisible || window.NewWindowMenuItem.Visibility != Visibility.Visible ||
                window.ClearMusicMenu.Visibility != Visibility.Visible || window.RecentMusicProjects.Visibility != Visibility.Visible)
                throw new InvalidOperationException("The desktop entry is missing multi-instance commands.");
            int applied = 0;
            session.PropertyChanged += (_, change) =>
            {
                // Raised once by ApplyApplicationPreferencesAsync, not by the disk writer.
                if (change.PropertyName == nameof(session.ShowEventLaneLines)) applied++;
            };
            var presets = new BatchEditPresetStore();
            BatchEditPresetInfo? preset = null;
            (long Starts, int ProcessId, long StartedUtc)? worker = null;
            Console.WriteLine(session.Document is null ? "EMPTY" : "OPEN");
            while (await Task.Run(Console.ReadLine) is { } request)
            {
                switch (request)
                {
                    case "strip-source":
                    case "strip-target":
                    case "strip-paste":
                    case "strip-history":
                    case "strip-reopen":
                        await StripAsync(window, session, request);
                        break;
                    case "cancel-close":
                    {
                        var current = session.Document ?? throw new InvalidOperationException("No document.");
                        if (!current.IsModified) throw new InvalidOperationException("Expected an unsaved edit.");
                        // Run only in this window's nested dialog frame. No desktop input or other HWNDs.
                        bool cancelled = false;
                        var prompt = window.Dispatcher.InvokeAsync(() =>
                        {
                            var dialog = window.OwnedWindows.OfType<MessageDialog>().Single();
                            var button = dialog.ButtonPanel.Children.OfType<System.Windows.Controls.Button>()
                                .Single(b => b.IsCancel && b.Content is "Cancel");
                            cancelled = dialog.Title == "Unsaved Project Changes";
                            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, button));
                        }, DispatcherPriority.Background);
                        window.Close();
                        await prompt;
                        if (!cancelled || !window.IsVisible || !ReferenceEquals(session.Document, current)
                            || !current.IsModified || session.ActiveForegroundTask is not null)
                            throw new InvalidOperationException("Cancel retired a live document.");
                        break;
                    }
                    case "recent-clear":
                        if (new RecentProjectsService(new RecentProjectsStore()).Clear().Status != RecentProjectsUpdateStatus.Applied)
                            throw new IOException("Could not clear Recent.");
                        break;
                    case "recent-count":
                        Console.WriteLine(new RecentProjectsService(new RecentProjectsStore()).Current.Count);
                        continue;
                    case "new-window":
                        await CheckMenuAsync(window);
                        break;
                    case "preset-write":
                        preset = presets.Save(new(1, "Shared", BatchEditPresetKind.Note, "+4", "", "", "", ""));
                        break;
                    case "preset-load":
                        preset = presets.Load(BatchEditPresetKind.Note).Single();
                        break;
                    case "preset-replace":
                        presets.Delete(preset!);
                        preset = presets.Save(preset!.Preset);
                        break;
                    case "preset-stale":
                        try { presets.Delete(preset!); }
                        catch (IOException) when (presets.Load(BatchEditPresetKind.Note).Count == 1) { break; }
                        throw new InvalidDataException("Stale preset delete succeeded.");
                    case "observe-worker":
                    case "same-worker":
                    case "next-worker":
                    {
                        InteractiveAudio.Require();
                        _ = AudioWorkerProcessGroup.CaptureResources();
                        var current = AudioWorkerProcessGroup.ObserveSingleWorker();
                        if (request == "same-worker" && worker != current ||
                            request == "next-worker" && (worker is not { } previous ||
                                current.Starts != previous.Starts + 1 || current.StartedUtc == previous.StartedUtc))
                            throw new InvalidOperationException($"Unexpected Worker transition: {worker} -> {current}.");
                        worker = current;
                        Console.WriteLine($"{current.Starts}:{current.ProcessId}:{current.StartedUtc}");
                        continue;
                    }
                    case "render-mix":
                    {
                        InteractiveAudio.Require();
                        if (worker is not { } before) throw new InvalidOperationException("No prior Worker.");
                        session.BeginTask("Render Audio", true, DesktopTaskLockLevel.FullApplication);
                        await RenderWithPeerChangesAsync(session);
                        _ = AudioWorkerProcessGroup.CaptureResources();
                        var after = AudioWorkerProcessGroup.ObserveSingleWorker();
                        if (after != (before.Starts + 2, before.ProcessId, before.StartedUtc))
                            throw new IOException($"Unexpected file Worker lifecycle: {before} -> {after}.");
                        worker = after;
                        break;
                    }
                    case "render-busy":
                        session.BeginTask("Audio Rendering", true, DesktopTaskLockLevel.FullApplication);
                        break;
                    case "watch":
                        applied = 0;
                        break;
                    case "change-settings":
                    case "render-settings":
                    case "appearance":
                    {
                        var store = new ApplicationPreferencesStore();
                        int[] values = request switch
                        {
                            "appearance" => [0],
                            "render-settings" => [211, 212, 213],
                            _ => [305, 306, 307]
                        };
                        foreach (int value in values)
                        {
                            var draft = store.Load();
                            var current = draft.Preferences;
                            var next = value == 0
                                ? current with { Appearance = current.Appearance with
                                    { ShowEventLaneLines = !current.Appearance.ShowEventLaneLines } }
                                : current with { RealtimeAudio = current.RealtimeAudio with
                                    { RenderAheadMilliseconds = value } };
                            var saved = store.Save(next, draft);
                            if (!saved.Succeeded) throw new IOException(saved.Notice?.Message);
                        }
                        break;
                    }
                    case "frozen":
                    case "frozen-render":
                    case "frozen-preview":
                    case "reloaded":
                    case "reloaded-render":
                    case "appearance-applied":
                    {
                        var latest = new ApplicationPreferencesStore().Load().Preferences;
                        bool ui = request == "appearance-applied";
                        if (!ui && latest.RealtimeAudio.RenderAheadMilliseconds != (request.EndsWith("-render") ? 213 : 307))
                            throw new InvalidOperationException("A shared update was overwritten.");
                        if (request.StartsWith("frozen", StringComparison.Ordinal))
                        {
                            if (session.CanReceiveSharedSettings || applied != 0 ||
                                request == "frozen" && !session.IsPlaybackActive ||
                                !session.RequiresAudioWorkerRebuild(latest))
                                throw new InvalidOperationException("Task lost its frozen settings.");
                            break;
                        }
                        var wait = Stopwatch.StartNew();
                        while (session.RequiresAudioWorkerRebuild(latest) || session.ActiveForegroundTask is not null
                            || session.ShowEventLaneLines != latest.Appearance.ShowEventLaneLines)
                        {
                            if (wait.Elapsed > TimeSpan.FromSeconds(12))
                                throw new TimeoutException("Shared settings were not applied on idle.");
                            await Task.Delay(50);
                        }
                        if (applied != 1) throw new InvalidDataException($"Expected one application, saw {applied}.");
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
                    case "fail-preparation":
                    {
                        InteractiveAudio.Require();
                        // Reject before device start, but exercise the real pending-compile and task unwinding paths.
                        bool deferred = false;
                        void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
                        {
                            if (change.PropertyName == nameof(session.CanPlayback) && !session.IsPlaybackActive &&
                                !session.CanReceiveSharedSettings) deferred = true;
                        }
                        if (!session.CanReceiveSharedSettings) throw new InvalidOperationException("Window not idle.");
                        session.PropertyChanged += Observe;
                        try
                        {
                            await session.StartPlaybackAsync(-1);
                            throw new InvalidOperationException("Negative playback cursor accepted.");
                        }
                        catch (ArgumentOutOfRangeException error) when (error.ParamName == "cursorTick") { }
                        finally { session.PropertyChanged -= Observe; }
                        if (!deferred || !session.CanReceiveSharedSettings || session.IsPlaybackActive)
                            throw new InvalidOperationException("Preparation did not restore settings admission.");
                        break;
                    }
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
