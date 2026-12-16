using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

public partial class MainWindow
{
    internal bool IsMusicCandidate => _independentWindows is not null;
    private readonly MusicSlot? _musicSlot;
    private MusicSlot SharedMusic => _musicSlot ?? MusicSlot.Current;
    private enum MusicAction { Copy, Cut, Paste, Clear }
    private sealed record MusicBinding(MusicCommandContext? Context, MusicCurrent? Observed = null,
        WeakReference<WorkspaceViewModel>? Editor = null, WeakReference<TimelineSurface>? Target = null);

    private Task<MusicCurrent>? _readingMusic;
    private int _recentRead;
    private void InitializeMusicClipboard()
    {
        RecentMusicProjects.Visibility = ClearMusicMenu.Visibility = Visibility.Visible;
        Activated += (_, _) => RefreshMusicState();
    }

    // One outstanding manifest read at a time. A new command never consumes an
    // activation cache. A visible menu retains just the generation it describes.
    private async Task<MusicCurrent> ReadMusicAsync()
    {
        if (_readingMusic is { IsCompleted: false } previous)
        {
            try { await previous; }
            catch (Exception) { /* Each request gets a fresh observation below. */ }
            if (_readingMusic is { IsCompleted: false } next) return await next;
        }
        _readingMusic = Task.Run(SharedMusic.Query);
        return await _readingMusic;
    }

    private async void RefreshMusicState()
    {
        try
        {
            var seen = await ReadMusicAsync();
            if (!EditMenu.IsSubmenuOpen && _readingMusic is { IsCompletedSuccessfully: true } latest
                && latest.Result.Change == seen.Change)
                // Activation must not retarget a pending Clear click after the popup closes.
                EditMenu.ToolTip = $"Music clipboard: {MusicDescription(seen)}";
        }
        catch (Exception) { /* No popup on activation. Menu and command report their own fresh errors. */ }
    }

    private void DisplayMusicState(MusicCurrent seen)
    {
        string summary = MusicDescription(seen);
        SetMusicItem(ClearMusicMenu, new(null, seen), seen.Empty ? "The music clipboard is empty." : null, summary);
        ClearMusicMenu.InputGestureText = summary;
    }

    private static string MusicDescription(MusicCurrent current)
    {
        if (current.Empty) return "Empty";
        if (current.Objects is { } markers) return $"{markers.Count} marker(s) · TPQN {markers.Tpqn}";
        if (current.Timeline is not { } data) return "Unknown content";
        string family = data.Family switch
        {
            Kind.LogicalNotes => "logical notes",
            Kind.DirectMidiNotes => "MIDI notes",
            Kind.DirectMidiEvents => "MIDI events",
            _ => data.Lane.Shape == MusicShape.TemplateNote ? "SubVoice notes" : "SubVoice events"
        };
        return $"{data.Count:N0} {family} · TPQN {data.Tpqn}";
    }

    private async void OnRecentMusicProjectsOpened(object sender, RoutedEventArgs e)
    {
        if (!IsMusicCandidate || e.OriginalSource != sender) return;
        int read = ++_recentRead;
        void Notice(string message)
        {
            RecentMusicProjects.Items.Clear();
            RecentMusicProjects.Items.Add(new MenuItem { Header = message, IsEnabled = false });
        }
        Notice("Reading recent projects…");
        try
        {
            var entries = await Task.Run(() => _recentProjects.Current);
            if (read != _recentRead || !RecentMusicProjects.IsSubmenuOpen) return;
            if (entries.Count == 0) { Notice("No recent projects"); return; }
            RecentMusicProjects.Items.Clear();
            foreach (var entry in entries)
            {
                MenuItem item = new() { Header = entry.Path.Replace("_", "__", StringComparison.Ordinal),
                    IsEnabled = entry.IsCurrentlyAvailable && CanReceiveWindowRequest() };
                item.Click += async (_, _) =>
                {
                    try { await OpenProjectFileAsync(entry.Path); }
                    catch (Exception ex) { _session.SetStatusMessage($"Open Project: {ex.Message}", isError: true); }
                };
                RecentMusicProjects.Items.Add(item);
            }
        }
        catch (Exception) { if (read == _recentRead) Notice("Cannot read recent projects"); }
    }

    private void OnStructureClipboardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Control control) DisableStructureClipboard(control);
    }

    private void DisableStructureClipboard(Control control)
    {
        if (!IsMusicCandidate) return;
        control.IsEnabled = false;
        control.ToolTip = MusicCommandContext.Unsupported;
        ToolTipService.SetShowOnDisabled(control, true);
    }

    private void RejectStructureClipboard() =>
        _session.SetStatusMessage(MusicCommandContext.Unsupported, isError: true);

    private static void SetMusicItem(MenuItem? item, MusicBinding? binding, string? problem, string? tip = null)
    {
        if (item is null) return;
        item.Tag = binding;
        item.IsEnabled = problem is null;
        item.ToolTip = problem ?? tip;
        ToolTipService.SetShowOnDisabled(item, true);
    }

    private DependencyObject? MusicFocus() => MainMenu.IsKeyboardFocusWithin
        ? FocusManager.GetFocusedElement(this) as DependencyObject
        : Keyboard.FocusedElement as DependencyObject;

    private static bool IsTextClipboardTarget(DependencyObject? focus) =>
        focus is TextBoxBase or PasswordBox or ComboBox || FindVisualAncestor<MappingFunctionCodeEditor>(focus) != null;

    private TimelineSurface? MusicSurface(WorkspaceViewModel? workspace, DependencyObject? focus)
    {
        var candidate = FindVisualAncestor<TimelineSurface>(focus) ?? _lastTimelineCommandSurface;
        return candidate is { IsVisible: true } && ReferenceEquals(candidate.DataContext, workspace) ? candidate : null;
    }

    private MusicCommandContext? MusicContext(TimelineSurface? surface, bool fromList = false)
    {
        var workspace = _session.ActiveWorkspace;
        if (workspace is null) return null;
        WorkspaceTimelineSelectionSource? lane = null;
        if (!fromList && surface is not null)
        {
            if (!ReferenceEquals(workspace, surface.DataContext)) return null;
            // Piano rolls and the list can retain the payload's original event targets.
            // Explicit event / velocity lanes are constrained to the displayed target.
            if (surface.SurfaceMode is TimelineSurfaceMode.EventLanes or TimelineSurfaceMode.Velocity)
                lane = GetTimelineSelectionSource(workspace, surface) ?? default(WorkspaceTimelineSelectionSource);
        }
        return MusicCommandContext.Capture(_session.Document, workspace, lane);
    }

    private static bool IsStructureFocus(DependencyObject? focus) =>
        FindVisualAncestor<InstrumentChangeLane>(focus) is not null ||
        FindVisualAncestor<TimelineObjectListPane>(focus) is null && FindVisualAncestor<ListBox>(focus) is not null;

    private void OnEditMusicMenuOpened(object sender, RoutedEventArgs e)
    {
        if (!IsMusicCandidate || e.OriginalSource != sender) return;
        var focus = MusicFocus();
        IInputElement? text = IsTextClipboardTarget(focus) ? focus as IInputElement : null;
        BindMusicMenu(EditCut, EditCopy, EditPaste, MusicSurface(_session.ActiveWorkspace, focus),
            fromList: FindVisualAncestor<TimelineObjectListPane>(focus) != null, text: text,
            structure: IsStructureFocus(focus) || ProjectTree.IsKeyboardFocusWithin);
    }

    private void BindCopyItems(MusicCommandContext context, WorkspaceViewModel workspace, MenuItem? cut, MenuItem? copy,
        TimelineObjectSelection? partition = null, bool? notes = null)
    {
        if (_session.Document is not { } document) return;
        var binding = new MusicBinding(context, Editor: new(workspace));
        SetMusicItem(cut, binding, context.Copy(document, workspace, true, _session.IsPlaybackActive, out _, partition, notes).Reason);
        SetMusicItem(copy, binding, context.Copy(document, workspace, false, _session.IsPlaybackActive, out _, partition, notes).Reason);
    }

    private void PrepareFloatingCopy(TimelineSurface surface, MenuItem? cut, MenuItem? copy)
    {
        if (MusicContext(surface) is not { } context || _session.ActiveWorkspace is not { } workspace)
        {
            SetMusicItem(cut, null, MusicCommandContext.Unsupported);
            SetMusicItem(copy, null, MusicCommandContext.Unsupported);
            return;
        }
        if (workspace.Selection.HomogeneousTimelineSource is null && GetCachedObjectListSelection(workspace) is null)
        {
            // Availability queries for the floating toolbar must never issue disk I/O.
            // The exact single-object kind is resolved on execution if not cached.
            bool unsupported = context.Lane is { Kind: WorkspaceTimelineSelectionKind.LogicalParameterPoint or WorkspaceTimelineSelectionKind.ArrangementSegment };
            var binding = new MusicBinding(context, Editor: new(workspace));
            SetMusicItem(copy, binding, unsupported ? MusicCommandContext.Unsupported : null);
            SetMusicItem(cut, binding, unsupported ? MusicCommandContext.Unsupported :
                _session.CanEditProject ? null : "Cannot cut during playback.");
        }
        else BindCopyItems(context, workspace, cut, copy, GetCachedObjectListSelection(workspace));
    }

    private async void BindMusicMenu(MenuItem? cut, MenuItem? copy, MenuItem paste, TimelineSurface? surface,
        MenuItem? here = null, long? tick = null, bool fromList = false, IInputElement? text = null, bool structure = false)
    {
        bool edit = ReferenceEquals(paste, EditPaste);
        var workspace = _session.ActiveWorkspace;
        var context = structure ? null : MusicContext(surface, fromList);
        var pending = new MusicBinding(context);
        string? unavailable = _session.IsForegroundTaskRunning ? "Wait for the current operation."
            : context is null ? MusicCommandContext.Unsupported : null;
        const string reading = "Reading music clipboard…";
        if (edit)
        {
            SetMusicItem(ClearMusicMenu, pending, reading);
            ClearMusicMenu.InputGestureText = "";
        }
        SetMusicItem(cut, pending, unavailable ?? "Reading selection…");
        SetMusicItem(copy, pending, unavailable ?? "Reading selection…");
        SetMusicItem(paste, pending, unavailable ?? reading);
        SetMusicItem(here, pending, unavailable ?? reading);
        try
        {
            if (text is not null)
            {
                TextCommand(EditCut, ApplicationCommands.Cut);
                TextCommand(EditCopy, ApplicationCommands.Copy);
                TextCommand(EditPaste, ApplicationCommands.Paste);
                void TextCommand(MenuItem item, RoutedCommand command)
                {
                    item.Tag = new WeakReference<IInputElement>(text);
                    item.ToolTip = null;
                    item.IsEnabled = command.CanExecute(null, text);
                }
            }
            else if (copy is not null && workspace != null && context is { } frozen && unavailable is null)
            {
                var resolved = GetCachedObjectListSelection(workspace);
                if (resolved == null && workspace.Selection.SharedIds.Count != 0 && workspace.Selection.HomogeneousTimelineSource is null)
                    resolved = await ReadObjectListSelectionAsync(workspace);
                if (!ReferenceEquals(paste.Tag, pending)) return;
                if (frozen.Matches(_session.Document, _session.ActiveWorkspace))
                    BindCopyItems(frozen, workspace, cut, copy, resolved);
            }
            if (!edit && unavailable != null) return;
            var current = await ReadMusicAsync();
            if (edit && ReferenceEquals(ClearMusicMenu.Tag, pending)) DisplayMusicState(current);
            if (text != null || unavailable != null || !ReferenceEquals(paste.Tag, pending) || context is not { } target) return;
            void Bind(MenuItem destination, MusicCommandContext value)
            {
                string? problem = value.Matches(_session.Document, _session.ActiveWorkspace)
                    ? value.Paste(_session.Document!, current, _session.IsPlaybackActive, out _).Reason
                    : MusicCommandContext.Changed;
                SetMusicItem(destination, new(value, current, new(workspace!),
                    value.Lane.HasValue && surface != null ? new(surface) : null), problem, MusicDescription(current));
            }
            Bind(paste, target);
            if (here is not null && tick.HasValue) Bind(here, target with { Tick = tick.Value });
        }
        catch (Exception ex)
        {
            var message = MusicFailure(ex);
            foreach (var item in new[] { cut, copy, paste, here, edit ? ClearMusicMenu : null })
                if (item != null && ReferenceEquals(item.Tag, pending)) SetMusicItem(item, null, message);
        }
    }

    internal static string MusicFailure(Exception ex) => ex switch
    {
        InvalidDataException or EndOfStreamException or NotSupportedException =>
            "Music clipboard data is damaged or incompatible. Copy again with the same version of Midora.",
        UnauthorizedAccessException => "Music clipboard storage is not accessible. Check folder permissions and retry.",
        TimeoutException => "The music clipboard is busy. Try again.",
        IOException io when (io.HResult & 0xffff) is 39 or 112 || io.Message.Contains("space", StringComparison.OrdinalIgnoreCase) =>
            "Not enough free space or music clipboard budget. Free space or finish other transfers and retry.",
        IOException io when io.Message.Contains("busy", StringComparison.OrdinalIgnoreCase)
            || io.Message.Contains("active", StringComparison.OrdinalIgnoreCase) =>
            "The music clipboard is busy. Try again.",
        IOException => "Could not access the music clipboard. Check available storage and try again.",
        InvalidOperationException invalid => invalid.Message,
        OverflowException or ArgumentOutOfRangeException => "The selection exceeds the destination or transfer limits.",
        _ => "Could not complete the music clipboard operation. Check the selection and try again."
    };

    private async void OnClearMusicClick(object sender, RoutedEventArgs e) =>
        await InvokeMusicAsync(sender, MusicAction.Clear);

    private async Task InvokeMusicAsync(object sender, MusicAction action, TimelineObjectSelection? partition = null, bool? subset = null)
    {
        if (!IsMusicCandidate) return;
        var workspace = _session.ActiveWorkspace;
        var document = _session.Document;
        var focus = MusicFocus();
        var surface = MusicSurface(workspace, focus);
        var item = sender as MenuItem;
        bool textCommand = item?.Tag is WeakReference<IInputElement>;
        using var restoreList = textCommand ? null : PreserveObjectListCommandFocus();
        try
        {
            if (item?.Tag is WeakReference<IInputElement> text)
            {
                if (text.TryGetTarget(out var target))
                {
                    var command = action == MusicAction.Copy ? ApplicationCommands.Copy :
                        action == MusicAction.Cut ? ApplicationCommands.Cut : ApplicationCommands.Paste;
                    if (command.CanExecute(null, target)) command.Execute(null, target);
                }
                return;
            }
            if (_session.IsForegroundTaskRunning || _operationInProgress) return;
            var bound = item?.Tag as MusicBinding;
            if (item is not null && (bound is null || action == MusicAction.Paste && bound.Observed is null))
                throw new InvalidOperationException(MusicCommandContext.Changed);
            if (action == MusicAction.Clear)
            {
                if (bound?.Observed is not { Empty: false } before) return;
                bool cleared = await RunOperationAsync("Clear Music Clipboard", async _ =>
                {
                    if (!await Task.Run(() => SharedMusic.Clear(before)))
                        throw new InvalidOperationException(MusicCommandContext.Stale);
                }, canCancel: false, handledException: MusicFailure);
                if (cleared) _session.SetStatusMessage("Music clipboard cleared. System text was not changed.");
                return;
            }
            var context = bound is null ? MusicContext(surface, FindVisualAncestor<TimelineObjectListPane>(focus) != null) : bound.Context;
            if (context is not { } request || workspace == null || document == null ||
                bound is null && (IsStructureFocus(focus) || ProjectTree.IsKeyboardFocusWithin))
            { RejectStructureClipboard(); return; }
            if (!request.Matches(document, workspace) ||
                bound is not null && (bound.Editor is null || !bound.Editor.TryGetTarget(out var editor) ||
                    !ReferenceEquals(editor, workspace)) ||
                bound?.Target is { } targetRef && (!targetRef.TryGetTarget(out var lane) || MusicContext(lane)?.Lane != request.Lane))
                throw new InvalidOperationException(MusicCommandContext.Changed);
            if (!PrepareForModalSurface()) return;
            MusicPublication? publication = null;
            bool changed = false;
            string title = action + " Music";
            bool success = await RunOperationAsync(title, async token =>
            {
                if (!request.Matches(_session.Document, _session.ActiveWorkspace))
                    throw new InvalidOperationException(MusicCommandContext.Changed);
                using DispatcherCoalescingProgress<TimelineEditPreparationProgress> progress = new(
                    Dispatcher, TimeSpan.FromMilliseconds(100), value => _session.ActiveForegroundTask?.Report(
                        FormatTimelineEditPreparationProgress(value), value.IsIndeterminate ? null : value.OverallFraction));
                if (action == MusicAction.Paste)
                {
                    var seen = bound?.Observed ?? await ReadMusicAsync();
                    token.ThrowIfCancellationRequested();
                    request.Paste(document, seen, _session.IsPlaybackActive, out var endpoint).Require();
                    var result = await _session.PasteMusicAsync(SharedMusic, workspace, endpoint,
                        seen, request.Tick, request.Lane?.MidiTarget, progress, lost =>
                            MessageDialog.Show(this, $"Logical notes cannot keep {lost:N0} nonzero NoteOff velocities. Paste without them?",
                                "Paste Music", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
                    changed = result.Changed;
                }
                else
                {
                    bool cut = action == MusicAction.Cut;
                    var resolved = partition ?? GetCachedObjectListSelection(workspace);
                    if (resolved is null && workspace.Selection.HomogeneousTimelineSource is null && workspace.Selection.SharedIds.Count > 0)
                        resolved = await ReadObjectListSelectionAsync(workspace, token);
                    request.Copy(document, workspace, cut, _session.IsPlaybackActive, out var endpoint, resolved, subset).Require();
                    publication = await _session.CopyMusicAsync(SharedMusic, workspace, endpoint, cut,
                        subset.HasValue ? resolved : null, progress);
                }
            }, canCancel: true, handledException: MusicFailure);
            if (success)
            {
                var message = publication switch
                {
                    { Outcome: MusicOutcome.CopiedNotCut } => "Copied, but the source was not cut. Check the original selection.",
                    { Outcome: MusicOutcome.PublicationUncertain } => "Copy could not be confirmed. The source was not cut. Check the clipboard before retrying.",
                    { Outcome: MusicOutcome.Cut, Reason: not null } => "Cut succeeded, but the editor could not refresh. Check the source before retrying.",
                    { Outcome: MusicOutcome.Cut } => "Cut to the music clipboard.",
                    { Outcome: MusicOutcome.Copied } => "Copied to the music clipboard.",
                    _ => changed ? "Pasted music." : "No objects were added."
                };
                _session.SetStatusMessage(message, isError: publication is { Reason: not null }
                    or { Outcome: MusicOutcome.CopiedNotCut or MusicOutcome.PublicationUncertain });
            }
        }
        catch (Exception ex) { _session.SetStatusMessage(MusicFailure(ex), isError: true); }
        finally
        {
            RefreshMusicState();
            if (workspace is not null && action != MusicAction.Clear && !textCommand && !IsTextClipboardTarget(focus)
                && ReferenceEquals(workspace, _session.ActiveWorkspace))
                RestoreModalCommandFocus(workspace, surface);
        }
    }
}
