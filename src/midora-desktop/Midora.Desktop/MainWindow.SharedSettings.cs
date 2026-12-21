using System.IO;
using System.Windows.Threading;
using Midora.Application;
using Midora.Common.Coordination;

namespace Midora.Desktop;

public partial class MainWindow
{
    private readonly DispatcherTimer _settingsRefresh = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromSeconds(2) };
    private DesktopUiPreferences _desktopBaseline = DesktopUiPreferences.Default;
    private string? _appliedRevision;
    private StorageIdentity? _catalogFile;
    private bool _pollingSettings;
    private bool _settingsClosed;
    private string? _lastSharedError;
    private long _auditionRequest;

    private void StartSettingsRefresh()
    {
        _settingsRefresh.Tick += CheckSharedSettings;
        _settingsRefresh.Start();
    }

    private void StopSettingsRefresh()
    {
        _settingsClosed = true;
        _settingsRefresh.Stop();
        _settingsRefresh.Tick -= CheckSharedSettings;
    }

    private bool CanReceiveSettings => !_settingsClosed && !_operationInProgress && !_closeRequestInProgress
        && IsEnabled && OwnedWindows.Count == 0 && _session.CanReceiveSharedSettings;

    // This is a wake-up hint only. A delayed background read is never applied directly.
    private async void CheckSharedSettings(object? sender, EventArgs e)
    {
        if (_pollingSettings || !IsVisible || !CanReceiveSettings || System.Windows.Input.Mouse.Captured is not null) return;
        _pollingSettings = true;
        try
        {
            var (snapshot, catalog) = await Task.Run(() =>
                (_preferenceStore.ReadCurrent(), ObserveCatalog()));
            if (!CanReceiveSettings || System.Windows.Input.Mouse.Captured is not null) return;
            if (snapshot.Notice is not null || snapshot.Revision != _appliedRevision)
                await ApplyLatestSettingsAsync(background: true);
            if (CanReceiveSettings && catalog != _catalogFile)
            {
                var loaded = await Task.Run(() => new InstrumentCatalogStore(_instrumentCatalogStore.FilePath).Load());
                if (!CanReceiveSettings || catalog != ObserveCatalog()) return;
                ApplyCatalogSnapshot(loaded, reportNoticeInStatus: true);
                _catalogFile = catalog;
            }
        }
        catch (Exception ex)
        {
            if (!_settingsClosed) ReportSharedError(ex.Message);
        }
        finally { _pollingSettings = false; }
    }

    private StorageIdentity? ObserveCatalog()
    {
        if (!File.Exists(_instrumentCatalogStore.FilePath)) return null;
        return WindowsStorageIdentity.Observe(_instrumentCatalogStore.FilePath).File;
    }

    private void ReportSharedError(string message)
    {
        if (_lastSharedError == message) return;
        _lastSharedError = message;
        _session.SetStatusMessage("Shared settings: " + message, isError: true);
    }

    private Task<bool> RefreshSharedSettingsAsync() => TryRefreshSettingsAsync(background: false);

    private async Task<bool> TryRefreshSettingsAsync(bool background)
    {
        try { return await ApplyLatestSettingsAsync(background); }
        catch (Exception ex)
        {
            if (!_settingsClosed)
            {
                if (background) ReportSharedError(ex.Message);
                else ShowError("Apply Shared Settings", ex.Message);
            }
            return false;
        }
    }

    // Recheck before the first note, not on each pitch update of a held gesture.
    // Preparing a replacement worker can outlast the original key press.
    private async void BeginAudition(string title, Action start, bool editingGesture = false)
    {
        long request = ++_auditionRequest;
        if (CanReceiveSettings && !await TryRefreshSettingsAsync(background: editingGesture)) return;
        if (_settingsClosed || request != _auditionRequest || _operationInProgress) return;
        // Audition while drawing/moving a note is incidental. It can be
        // requested on each pitch change while the editor holds capture.
        RunSynchronous(title, start, reportInline: editingGesture);
    }

    private void EndAudition(string title, Action stop, bool editingGesture = false)
    {
        _auditionRequest++;
        RunSynchronous(title, stop, reportInline: editingGesture);
    }

    private async Task<bool> ApplyLatestSettingsAsync(bool background)
    {
        if (!CanReceiveSettings) return false;
        var latest = _preferenceStore.ReadCurrent();
        if (latest.Notice is not null || latest.Revision is null && _appliedRevision is not null)
        {
            ReportSharedError(latest.Notice?.Message ?? "The preferences file was removed. Keeping the current settings.");
            return true;
        }

        if (_appliedRevision == latest.Revision) return true;
        // The local window geometry and editor state belong to this window. Only
        // explicit user changes to them are merged by SaveDesktopPreferences.
        var next = latest.Preferences with { DesktopUi = _preferences.DesktopUi };
        bool audioChanged = _session.RequiresAudioWorkerRebuild(next);
        bool refreshCatalog = !_preferences.SoundFonts.SequenceEqual(next.SoundFonts);
        _preferences = next;
        _appliedRevision = latest.Revision;
        _lastSharedError = null;
        if (refreshCatalog) RefreshInstrumentCatalogResolver();
        if (audioChanged)
            return await RunOperationAsync("Applying Shared Settings",
                token => _session.ApplyApplicationPreferencesAsync(next, token),
                canCancel: false, lockLevel: DesktopTaskLockLevel.FullApplication, background: background);
        await _session.ApplyApplicationPreferencesAsync(next);
        return true;
    }
}
