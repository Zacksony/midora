using System.IO;
using System.Windows;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Audio.Bass;
using Midora.Common;

namespace Midora.Desktop;

public partial class App : System.Windows.Application
{
    private SingleApplicationInstanceCoordinator? _instance;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DesktopWindowLaunch? _independentWindows;

    public App() { }

    // Only the isolated development host uses this entry point. The normal
    // application keeps forwarding until the complete clipboard rollout.
    internal App(DesktopWindowLaunch independentWindows) =>
        _independentWindows = independentWindows ?? throw new ArgumentNullException(nameof(independentWindows));

    static App()
    {
        System.Windows.Controls.ToolTipService.InitialShowDelayProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(250));
        System.Windows.Controls.ToolTipService.InitialShowDelayProperty.OverrideMetadata(
            typeof(FrameworkContentElement),
            new FrameworkPropertyMetadata(250));
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        _ = MidoraWindowsApplicationIdentity.TryApplyToCurrentProcess();
        base.OnStartup(e);
        try
        {
            MidoraProgramData.EnsureReadyAndProbe();
            ApplicationStartupRequest request = new(
                Path.GetFullPath(Environment.CurrentDirectory),
                e.Args);
            CancellationToken lifetime = _lifetime.Token;
            if (_independentWindows is null)
            {
                ApplicationInstanceStartResult result =
                    await SingleApplicationInstanceCoordinator.StartOrForwardAsync(
                        "Midora.Portable." + MidoraProgramData.Current.SingleInstanceScope,
                        request, cancellationToken: lifetime);
                if (result.ShouldExit)
                {
                    Shutdown();
                    return;
                }
                _instance = result.PrimaryInstance
                    ?? throw new InvalidOperationException("The primary Midora instance was not created.");
            }
            else if (DesktopWindowLaunch.ResolveProject(request) is { } project)
            {
                // A locator-only process has no window or preferences to retire.
                // The real open below still needs its own claims if this check succeeds.
                try { await ProjectWindowActivation.CheckAvailabilityAsync(project, lifetime); }
                catch (ProjectInUseException occupied)
                {
                    if (!occupied.Located)
                        ReportStartupNotice(occupied.Message, "Open Project", MessageBoxImage.Information);
                    Shutdown(occupied.Located || occupied.ForegroundDenied ? 0 : 1);
                    return;
                }
            }

            MusicSlot.Current.EnsureStorageReady();
            _ = Task.Run(() => MusicSlot.Current.MaintainAfterStartupAsync(lifetime));

            ApplicationPreferences startupPreferences =
                new ApplicationPreferencesStore().Load().Preferences;
            _ = ApplicationSessionStorageCleanup.ClearInactiveSessions(startupPreferences);

            MainWindow window = new(_independentWindows);
            MainWindow = window;
            window.Closed += OnMainWindowClosed;
            WindowCreated?.Invoke(window);
            window.Show();
            await window.HandleInitialRequestAsync(request);
            if (_instance is not null && !lifetime.IsCancellationRequested)
                _ = ReceiveStartupRequestsAsync(_instance, window, lifetime);
        }
        catch (Exception exception)
        {
            ReportStartupNotice($"Midora could not start.\n\n{exception.Message}",
                "Midora Startup Failed", MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal event Action<MainWindow>? WindowCreated;
    internal event Action<string>? StartupNotice;

    // Explicit shutdown keeps the dispatcher alive until the window releases
    // its claims, playback host and settings; locator-only launches exit above.
    private async void OnMainWindowClosed(object? sender, EventArgs e)
    {
        _lifetime.Cancel();
        try
        {
            await ((MainWindow)sender!).ShutdownCleanup;
        }
        catch (Exception exception)
        {
            ReportStartupNotice($"Could not finish closing the project.\n\n{exception.Message}",
                "Close Project", MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        Shutdown();
    }

    private void ReportStartupNotice(string message, string title, MessageBoxImage image)
    {
        if (StartupNotice is { } report) report(message);
        else MessageDialog.Show(message, title, MessageBoxButton.OK, image);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _lifetime.Cancel();
            // The pipe listener never captures the UI context. OnExit cannot
            // await a dispatcher continuation after shutdown has started.
            _instance?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            _lifetime.Dispose();
            AudioWorkerProcessGroup.Shutdown();
            base.OnExit(e);
        }
    }

    private static async Task ReceiveStartupRequestsAsync(
        SingleApplicationInstanceCoordinator instance,
        MainWindow window,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (ApplicationStartupRequest request in
                instance.ReadAllAsync(cancellationToken))
            {
                await window.Dispatcher.InvokeAsync(async () =>
                {
                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = WindowState.Normal;
                    }
                    window.Activate();
                    await window.HandleStartupRequestAsync(request);
                }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task.Unwrap();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
