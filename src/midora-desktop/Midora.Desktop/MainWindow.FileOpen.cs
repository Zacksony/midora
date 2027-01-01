using System.IO;
using System.Windows;
using System.Windows.Threading;
using Midora.Application;
using Midora.Compiler;
using Midora.Playback;

namespace Midora.Desktop;

public partial class MainWindow
{
    private readonly FileOpenWorkflow _fileOpen = new();

    internal async Task HandleInitialFileAsync(FileOpenRequest file)
    {
        var result = await RequestFileOpenAsync(() => file);
        // A second process may have won after startup preflight. Retire only our own unused window.
        if (result is FileOpenOutcome.Located or FileOpenOutcome.ForegroundDenied
            && file.Source == FileOpenSource.Startup && !_session.HasProject && CanReceiveWindowRequest())
            Close();
    }

    private async void OnOpenProjectClick(object sender, RoutedEventArgs e) =>
        await RequestFileOpenAsync(() => PickFile(FileOpenSource.ProjectPicker));

    private async void OnOpenMidiAsNewProjectClick(object sender, RoutedEventArgs e) =>
        await RequestFileOpenAsync(() => PickFile(FileOpenSource.MidiPicker));

    private FileOpenRequest? PickFile(FileOpenSource source)
    {
        if (!PrepareForModalSurface()) return null;
        bool midi = source == FileOpenSource.MidiPicker;
        FilePicker dialog = new(midi ? FilePickerPurpose.OpenMidi : FilePickerPurpose.OpenProject, PickerKind.Open)
        {
            Title = midi ? "Open MIDI as New Midora Project" : "Open Midora Project",
            Filter = midi
                ? "Standard MIDI File (*.mid;*.midi)|*.mid;*.midi|All files (*.*)|*.*"
                : "Midora Project (*.midora;*.zip)|*.midora;*.zip|Midora Package (*.midora)|*.midora|ZIP Package (*.zip)|*.zip|All files (*.*)|*.*",
        };
        return dialog.Pick(this) ? FileOpenRequest.FromWindow(source, dialog.FileName) : null;
    }

    private async Task<FileOpenOutcome> RequestFileOpenAsync(Func<FileOpenRequest?> select)
    {
        if (!CanReceiveWindowRequest() || _session.PlaybackState == PlaybackState.Stopping)
        {
            _session.SetStatusMessage("This window is busy. Try opening the file again later.", isError: true);
            return FileOpenOutcome.Busy;
        }

        try
        {
            if (!await PrepareForModalSurfaceAsync() || !CanReceiveWindowRequest()) return FileOpenOutcome.Busy;
            return await _fileOpen.RunAsync(select, CheckFileAsync, ConfirmSwitchAsync, OpenCheckedFileAsync);
        }
        catch (Exception exception)
        {
            if (IsVisible && !Dispatcher.HasShutdownStarted)
                ShowError("Open File", exception.Message);
            return FileOpenOutcome.Failed;
        }
    }

    private async Task<bool> ConfirmSwitchAsync(string title)
    {
        if (!await StopPlaybackForProjectCommandAsync(title))
            return false;
        _session.StopPitchAuditionForFileSwitch();
        return await ConfirmCloseCurrentProjectAsync();
    }

    private FileOpenOutcome ReportOccupied(ProjectInUseException occupied)
    {
        _session.Notice = occupied.Message;
        if (!occupied.Located) ShowError("Open Project", occupied.Message);
        return occupied.Located ? FileOpenOutcome.Located :
            occupied.ForegroundDenied ? FileOpenOutcome.ForegroundDenied : FileOpenOutcome.Failed;
    }

    private async Task<FileOpenOutcome?> CheckFileAsync(FileOpenRequest file)
    {
        if (file.Source == FileOpenSource.Drop && !await FinishDropAsync())
            return FileOpenOutcome.Cancelled;
        if (!WindowAvailableForFileOpen()) return FileOpenOutcome.Busy;
        var persistence = _session.Persistence;
        FileOpenOutcome? outcome = null;
        ProjectInUseException? occupied = null;
        bool success = await RunOperationAsync("Check File",
            async token => outcome = await file.CheckAsync(persistence, token),
            canCancel: false, handledException: ex => (occupied = ex as ProjectInUseException)?.Message);
        if (!WindowAvailableForFileOpen() || !ReferenceEquals(persistence, _session.Persistence))
            return FileOpenOutcome.Busy;
        if (occupied is not null) return ReportOccupied(occupied);
        if (!success) return FileOpenOutcome.Failed;
        if (outcome == FileOpenOutcome.AlreadyHere) Activate();
        return outcome;
    }

    private async Task<FileOpenOutcome> OpenCheckedFileAsync(FileOpenRequest file)
    {
        var previous = _session.Persistence;
        IReadOnlyDictionary<byte, byte>? portMap = null;
        IReadOnlyList<MidiProjectImportDiagnostic>? diagnostics = null;
        Exception? audioFailure = null;
        Exception? handoffWarning = null;
        bool midi = file.Kind == FileOpenKind.Midi;
        using var source = midi ? new MidiProjectImportService.MidiImportFile(file.FullPath) : null;
        while (true)
        {
            if (!WindowAvailableForFileOpen() || !await RefreshSharedSettingsAsync()
                || !WindowAvailableForFileOpen() || !ReferenceEquals(previous, _session.Persistence))
                return FileOpenOutcome.Failed;

            ProjectInUseException? occupied = null;
            MidiImportPortMappingRequiredException? review = null;
            bool cancelled = false;
            bool success = await RunOperationAsync(file.Title, async token =>
            {
                var task = _session.ActiveForegroundTask!;
                try
                {
                    using var progress = midi ? new DispatcherCoalescingProgress<MidiProjectImportProgress>(
                        Dispatcher, TimeSpan.FromMilliseconds(100),
                        value => _session.ReportTask(task, FormatMidiImportProgress(value), value.Fraction)) : null;
                    diagnostics = await file.OpenAsync(_session, token, portMap, progress, source);
                }
                catch (Exception ex) when (_session.Persistence is not null
                    && !ReferenceEquals(previous, _session.Persistence))
                {
                    // Ownership already changed. A failure retiring the old context cannot undo that.
                    handoffWarning = ex;
                }
                finally { cancelled = token.IsCancellationRequested; }

                task.SetCancellationAvailable(false);
                audioFailure = await InitializeAudioWorkerForActiveProjectAsync(CancellationToken.None);
            }, canCancel: midi, handledException: exception =>
            {
                if (exception is ProjectInUseException conflict)
                    return (occupied = conflict).Message;
                if (exception is not MidiImportPortMappingRequiredException mapping) return null;
                review = mapping;
                return "MIDI Port mapping review is required before import can continue.";
            });
            if (success) break;
            if (occupied is not null) return ReportOccupied(occupied);
            if (review is null) return cancelled ? FileOpenOutcome.Cancelled : FileOpenOutcome.Failed;
            if (!WindowAvailableForFileOpen()) return FileOpenOutcome.Busy;
            MidiPortMappingDialog dialog = new(review) { Owner = this };
            if (ShowModalDialog(dialog) != true) return FileOpenOutcome.Cancelled;
            portMap = dialog.Result;
            if (portMap is null) return FileOpenOutcome.Cancelled;
        }

        if (!midi) RecordRecentProject(file.FullPath);
        if (!midi && _session.MonitoringRestoreNotice is { } notice)
            MessageDialog.Show(this, notice, "Track Monitoring", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (diagnostics is { Count: > 0 })
        {
            int warningCount = diagnostics.Count(value => value.Severity == DiagnosticSeverity.Warning);
            int informationCount = diagnostics.Count(value => value.Severity == DiagnosticSeverity.Info);
            string report = BuildMidiImportReport(diagnostics);
            _session.SetStatusMessage(
                $"MIDI import completed with {warningCount} warning(s) and {informationCount} information notice(s).",
                isError: false,
                details: report,
                detailsTitle: "MIDI Import Report");
            ShowMidiImportReport(report);
        }
        if (handoffWarning is not null)
        {
            var detail = $"The project was opened, but setup or cleanup was incomplete.\n\n{handoffWarning.Message}";
            if (audioFailure is not null)
                detail += $"\n\nAudio Worker setup failed: {audioFailure.Message}\nPlayback will retry initialization.";
            ShowError(file.Title, detail);
        }
        else ReportAudioWorkerInitializationFailure(audioFailure);
        if (midi)
        {
            var workspace = _session.ActiveWorkspace;
            long input = InputVersion;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (input == InputVersion && ReferenceEquals(workspace, _session.ActiveWorkspace)
                    && CanReceiveWindowRequest() && !IsTextEditingFocus() && !IsTransientInputSurfaceOpen())
                    RestorePlaybackShortcutFocus();
            }));
        }
        return handoffWarning is null && audioFailure is null ? FileOpenOutcome.Opened : FileOpenOutcome.OpenedWithWarning;
    }
}
