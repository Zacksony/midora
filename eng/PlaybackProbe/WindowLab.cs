using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Desktop;
using static Sample;
class LabApp : App
{
    protected override void OnStartup(StartupEventArgs e) { }
}
static class WindowLab
{
    public static void Run(string suite, int round)
    {
        InteractiveDesktop.Require(); InteractiveAudio.Require();
        var app = new LabApp();
        // App.xaml's generated loader requires an exact Midora.App instance.
        // Use its actual four dictionaries without executing startup / single-instance handling.
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        foreach (var f in new[] { "Palette", "FluentSystemIcons", "WindowControlIcons", "Controls" })
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri($"/Midora.Desktop.Presentation;component/Themes/{f}.xaml", UriKind.Relative)));
        app.Resources["BooleanToVisibility"] = new BooleanToVisibilityConverter();
        app.Resources["TaskProgressBar"] = new Style(typeof(ProgressBar));
        int exit = 0;
        app.DispatcherUnhandledException += (_, e) => { Log(new { test = "failure", fatal = e.Exception.ToString() }); e.Handled = true; exit = 2; app.Shutdown(2); };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await Test(suite, round); }
            catch (Exception ex) { exit = 1; Log(new { test = "failure", error = ex.ToString() }); }
            finally { app.Shutdown(exit); }
        });
        app.Run();
        Require(exit == 0, "Window measurement failed");
    }
    public static async Task Test(string suite, int round)
    {
        MidoraProgramData.EnsureReadyAndProbe();
        var pref = ApplicationPreferences.Default with { SoundFonts = [new(Font(), true, new SoundFontTarget(0, 0, 0))], Playback = new(-90, true, StopCursorBehavior.ReturnToPlaybackStart) };
        var store = new ApplicationPreferencesStore();
        var saved = store.Save(pref, store.Load());
        if (!saved.Succeeded || store.Load().Preferences.Playback.MasterVolumeDecibels != -90) throw new Exception("isolated prefs " + saved.Notice);
        MusicSlot.Current.EnsureStorageReady();
        var w = new MainWindow(MusicSlot.Current, (o, title, body) => CheckHealth(false, title, body));
        var sess = (DesktopSessionController)w.DataContext;
        w.Width = 1440; w.Height = 860; w.WindowState = WindowState.Normal;
        w.Show(); await Task.Delay(600);
        Log(new { test = "host", tier = RenderCapability.Tier >> 16, dpi = VisualTreeHelper.GetDpi(w).DpiScaleX, animation = SystemParameters.ToolTipPopupAnimation.ToString(), shadow = SystemParameters.DropShadow, mode = RenderOptions.ProcessRenderMode.ToString(), sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight });
        try
        {
            await WindowCases.Run(suite, round, w, sess);
        }
        finally
        {
            if (sess.IsPlaybackActive) sess.StopPlayback();
            if (sess.HasProject) await sess.CloseProjectAsync();
            typeof(MainWindow).GetField("_closeApproved", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(w, true);
            w.Close();
            await w.ShutdownCleanup;
        }
    }
}
