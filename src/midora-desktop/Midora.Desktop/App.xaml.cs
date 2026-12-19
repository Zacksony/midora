using System.IO;
using System.Windows;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Audio.Bass;
using Midora.Common;

namespace Midora.Desktop;

public partial class App : System.Windows.Application
{
    private readonly CancellationTokenSource _lifetime = new();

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
            FileOpenRequest? file;
            try { file = await DesktopWindowLaunch.PrepareStartupAsync(request, lifetime); }
            catch (ProjectInUseException occupied)
            {
                if (!occupied.Located)
                    ReportStartupNotice(occupied.Message, "Open Project", MessageBoxImage.Information);
                Shutdown(occupied.Located || occupied.ForegroundDenied ? 0 : 1);
                return;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                or NotSupportedException)
            {
                ReportStartupNotice(ex.Message, "Open File", MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            MusicSlot.Current.EnsureStorageReady();
            _ = Task.Run(() => MusicSlot.Current.MaintainAfterStartupAsync(lifetime));

            ApplicationPreferences startupPreferences =
                new ApplicationPreferencesStore().Load().Preferences;
            _ = ApplicationSessionStorageCleanup.ClearInactiveSessions(startupPreferences);

            MainWindow window = new();
            MainWindow = window;
            window.Closed += OnMainWindowClosed;
            WindowCreated?.Invoke(window);
            window.Show();
            if (file is not null)
                await window.HandleInitialFileAsync(file);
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
        }
        finally
        {
            _lifetime.Dispose();
            AudioWorkerProcessGroup.Shutdown();
            base.OnExit(e);
        }
    }
}
