using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Midora.Application;
using Midora.Domain;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Site = Midora.Desktop.MusicCommandContext.Site;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

public partial class MainWindow
{
    private MusicSlot SharedMusic { get; }
    private enum MusicAction { Copy, Cut, Paste, Clear }
    private sealed record MusicBinding(MusicCommandContext? Context, MusicCurrent? Observed = null,
        WeakReference<WorkspaceViewModel>? Editor = null, WeakReference<TimelineSurface>? Target = null,
        MusicTimingMode Mode = MusicTimingMode.PreserveBeats, long? RegionVersion = null);

    private Task<MusicCurrent>? _readingMusic;
    private int _recentRead;
    private void RefreshMusicSelectionTargets()
    {
        if (_session.ActiveWorkspace is InstrumentWorkspaceViewModel instrument
            && instrument.Selection.Primary is { } id && MusicCommandContext.StructureKind(instrument, id) != null)
            SetInstrumentStructureVisualSelection(instrument, id);
    }

    private void DispatchMusic(object sender, MusicAction action) => _ = InvokeMusicAsync(sender, action);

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
        if (current.Objects is { } objects)
        {
            var label = objects.Type == MusicType.Marker ? "marker(s)" : MusicCapability.Query(objects.Family).Scope;
            return $"{objects.RootCount} {label} · TPQN {objects.Tpqn}";
        }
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
        if (e.OriginalSource != sender) return;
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
                    await RequestFileOpenAsync(() => FileOpenRequest.FromWindow(FileOpenSource.Recent, entry.Path));
                RecentMusicProjects.Items.Add(item);
            }
        }
        catch (Exception) { if (read == _recentRead) Notice("Cannot read recent projects"); }
    }

    private void OnStructureClipboardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: not LibraryWorkspaceViewModel } control) DisableStructureClipboard(control);
    }

    private static void DisableStructureClipboard(Control control)
    {
        control.IsEnabled = false;
        control.ToolTip = MusicCommandContext.Unsupported;
        ToolTipService.SetShowOnDisabled(control, true);
    }

    private void RejectStructureClipboard() => ShowError("Music Clipboard", MusicCommandContext.Unsupported);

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
        focus is ComboBox || IsInputMethodTextTarget(focus);

    private MusicCommandContext? MusicContext(TimelineSurface? surface, bool fromList = false)
    {
        var workspace = _session.ActiveWorkspace;
        if (workspace is null) return null;
        if (surface?.SurfaceMode == TimelineSurfaceMode.SegmentStrip)
            return ReferenceEquals(surface.DataContext, workspace)
                ? MusicCommandContext.For(_session.Document, workspace, Site.SegmentStrip) : null;
        if (workspace is TimelineWorkspaceViewModel { IsArrangement: true })
            return MusicCommandContext.For(_session.Document, workspace, Site.Arrangement);
        if (workspace is TimelineWorkspaceViewModel { IsConductor: true })
            return MusicCommandContext.For(_session.Document, workspace, Site.Conductor);
        if (surface is { SurfaceMode: TimelineSurfaceMode.EventLanes } &&
            workspace is TimelineWorkspaceViewModel { IsSegment: true } segment && segment.Selection.Primary is { } primary
            && segment.Selection.SharedIds.Count == 1 && segment.GetActiveParameterLaneOption()?.LaneId == primary)
            return MusicCommandContext.For(_session.Document, workspace, Site.WholeLane, primary);
        WorkspaceTimelineSelectionSource? lane = null;
        if (!fromList && surface is not null)
        {
            if (!ReferenceEquals(workspace, surface.DataContext)) return null;
            // Independent points borrow the presented lane only from a roll or
            // list. An explicit lane must also match the presented target.
            if (surface.SurfaceMode is TimelineSurfaceMode.EventLanes or TimelineSurfaceMode.Velocity)
            {
                if (surface.SurfaceMode == TimelineSurfaceMode.EventLanes)
                {
                    if (workspace is TimelineWorkspaceViewModel midi && midi.GetActiveParameterLaneOption()?.IsOpaqueMidiLane == true)
                        return MusicCommandContext.For(_session.Document, workspace, Site.Opaque);
                }
                lane = GetTimelineSelectionSource(workspace, surface) ?? default(WorkspaceTimelineSelectionSource);
            }
        }
        var context = MusicCommandContext.Capture(_session.Document, workspace, lane);
        if (!fromList) return context;
        return workspace.ObjectList.Source?.View is { Current: true } list && context is { } selected
            ? selected with { FilterVersion = list.FilterVersion, ListVersion = list.Version } : null;
    }

    private MusicCommandContext? StructureContext(ListBox list)
    {
        var view = _session.ActiveWorkspace;
        if (!ReferenceEquals(list.DataContext, view)) return null;
        if (view is TimelineWorkspaceViewModel { IsArrangement: true } a && ReferenceEquals(list.ItemsSource, a.EventInstrumentBrowser))
            return MusicCommandContext.For(_session.Document, view, Site.Browser, a.SelectedBrowserInstrumentId);
        if (view is LibraryWorkspaceViewModel library)
            return MusicCommandContext.For(_session.Document, view, Site.Browser, library.SelectedInstrument?.Id);
        if (view is not InstrumentWorkspaceViewModel instrument) return null;
        Kind? kind = CommandRegion.StructureKind(list, instrument);
        if (kind == null) return null;
        MidoraId? id = TryGetInstrumentStructureItemId(list.SelectedItem, out var selected) ? selected : null;
        return MusicCommandContext.For(_session.Document, instrument, Site.Structure, id, kind);
    }

    private MusicCommandContext? FocusedMusicContext(DependencyObject? focus, TimelineSurface? surface)
    {
        var view = _session.ActiveWorkspace;
        var doc = _session.Document;
        if (IsTextClipboardTarget(focus) || ProjectTree.IsKeyboardFocusWithin || view == null) return null;
        return ActiveArea switch
        {
            EditorArea.Browser or EditorArea.Structure when CommandElement is ListBox list => StructureContext(list),
            EditorArea.Headers or EditorArea.SegmentTracks when !_braceTarget && HeaderHost is { } host =>
                MusicCommandContext.For(doc, host, Site.Header, host.TrackHeaders.SelectedTrackId),
            EditorArea.SegmentStrip => MusicCommandContext.For(doc, view, Site.SegmentStrip),
            EditorArea.InstrumentChanges => MusicCommandContext.For(doc, view, Site.Inst),
            EditorArea.Objects => MusicContext(null, true),
            EditorArea.ConductorList => MusicCommandContext.For(doc, view, Site.Conductor),
            EditorArea.Piano or EditorArea.Velocity or EditorArea.Events or EditorArea.Tempo
                or EditorArea.Meta or EditorArea.Arrangement => MusicContext(surface),
            _ => null
        };
    }

    private void OnStructureMusicMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { PlacementTarget: ListBox list } menu) return;
        EnterRegion(list);
        BindObjectMenu(menu, StructureContext(list));
    }

    private void BindObjectMenu(ContextMenu menu, MusicCommandContext? context)
    {
        MenuItem? Find(string title) => menu.Items.OfType<MenuItem>().FirstOrDefault(i => Equals(i.Header, title));
        if (Find("Paste") is { } paste)
            BindMusicMenu(Find("Cut"), Find("Copy"), paste, null, captured: context, explicitOnly: true);
    }

    private MenuItem? AlternativePaste(MenuItem? item)
    {
        if (item == null || (ItemsControl.ItemsControlFromItemContainer(item) ?? item.Parent as ItemsControl) is not { } parent)
            return null;
        var items = parent.Items;
        int next = items.IndexOf(item) + 1;
        if (next == 0) return null;
        if (next < items.Count && items[next] is MenuItem { Name: "MusicKeepTicks" } old)
        {
            old.Visibility = Visibility.Collapsed;
            old.Tag = null;
            old.IsEnabled = false;
            return old;
        }
        var alternative = new MenuItem { Name = "MusicKeepTicks", Header = $"{item.Header} (Keep Original Ticks)", Visibility = Visibility.Collapsed };
        alternative.Click += OnPasteClick;
        items.Insert(next, alternative);
        return alternative;
    }

    private bool ConfirmMusic(string message) => MessageDialog.Show(this, message, "Paste Music",
        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private MidoraId? PairMusicParameter(MusicParameterQuestion question)
    {
        string range = question.ActualMinimum.HasValue ? $"{question.ActualMinimum} … {question.ActualMaximum}" : "empty lane";
        var dialog = new SelectionDialog("Match Logical Parameter",
            $"Source: {question.SourceName} ({question.Type}, {range}). Choose a compatible parameter on {question.DestinationInstrument}.",
            question.Options.Select((o, index) => new SelectionDialogItem(o.Id, $"{index + 1}. {o.Name}", $"{o.Minimum} … {o.Maximum}")),
            useSingleItemWheel: true, requireChoice: true) { Owner = this };
        return ShowModalDialog(dialog) == true ? dialog.SelectedValue as MidoraId? : null;
    }

    private MusicPointPolicy? ChoosePointValues(MusicPointQuestion q)
    {
        var dialog = CreatePointPolicyDialog(q);
        dialog.Owner = this;
        return ShowModalDialog(dialog) == true ? dialog.SelectedValue as MusicPointPolicy? : null;
    }

    internal static SelectionDialog CreatePointPolicyDialog(MusicPointQuestion q)
    {
        List<SelectionDialogItem> choices = [];
        if (q.CanScale)
            choices.Add(new(MusicPointPolicy.Proportional, "Scale proportionally",
                "Use the full source and target ranges. Preserve the center between two bipolar ranges."));
        choices.Add(new(MusicPointPolicy.DropOutside, "Keep values · discard out-of-range points",
            "Keep the original time anchor, even when the first point is discarded."));
        choices.Add(new(MusicPointPolicy.Clamp, "Keep values · clamp to range",
            "Use the nearest limit for values outside the target range."));
        var dialog = new SelectionDialog("Paste Event Points",
            $"{q.Count:N0} points: {q.Source} → {q.Target}. Ranges use raw values (Pitch Bend 0…16383, CC 0…127).",
            choices, useSingleItemWheel: true, requireChoice: true)
        { Width = 580, Height = 448, MinHeight = 390, MinWidth = 466 };
        dialog.PromptArea.MaxHeight = 115;
        return dialog;
    }

    internal static string DescribePoints(MusicPointReview review) =>
        $"{review.Input.Count:N0} points from {review.Sources:N0} lane(s) → {review.Input.Target}: " +
        $"{review.Result:N0} to paste, {review.Dropped:N0} discarded, {review.Clamped:N0} clamped, " +
        $"{review.Merged:N0} merged, {review.Replaced:N0} existing points replaced, {review.Detached:N0} Inst. ungrouped.";

    private MusicPrompts MusicQuestions(Action<MusicTimingReview> summary, Action<MusicPointReview> points) => new(PairMusicParameter,
        q => ConfirmMusic($"Paste {MusicCapability.Query(q.Kind).Scope}?\n" + DescribeDependencies(q)),
        q => ConfirmMusic((q.MissingReferences == 0 ? "" : $"Unresolved references: {q.MissingReferences:N0}.\n") +
            (q.Regrouping ?? (q.Losses.HasLoss ? FormatSegmentConversionLosses(q.Losses) : "Paste with these unresolved references?"))),
        q => ConfirmMusic(DescribeTiming(q) + DescribeStructureRisks(q.Structure) +
            $"\nExtended Segments: {q.ExtendedSegments:N0}. Newly visible: {q.BecameVisible:N0}. Newly hidden: {q.BecameHidden:N0}. " +
            $"Clipping changed: {q.ClippingChanged:N0}. Lost Instrument Changes: {q.LostWrappers:N0}." +
            string.Concat(q.Examples.Take(4).Select(s => $"\n{s.Reason}: track offset {s.TrackOffset}, Segment {s.SegmentTick}, tick {s.ContentTick}")) +
            (q.Losses.HasLoss ? "\n" + FormatSegmentConversionLosses(q.Losses) : "\nPaste with these changes?")), summary,
        ChoosePointValues, r => ConfirmMusic($"From: {r.Input.Source}\n{DescribePoints(r)}" +
            (r.Warning == null ? "" : $"\n{r.Warning}") +
            (r.Examples.Count == 0 ? "" : "\n" + string.Join(" · ", r.Examples)) + "\nPaste with these changes?"), points,
        count => ConfirmMusic($"Replace {count:N0} event(s) hidden by the List filter?"));

    private static string DescribeDependencies(MusicStructureQuestion q) =>
        $"Steps replaced: {q.ReplacedSteps:N0}. External routes omitted: {q.OmittedRoutes:N0}. " +
        $"Missing references: {q.Missing.Count:N0}.\nNew dependencies: {q.NewParameters:N0} parameters, " +
        $"{q.NewEnvelopes:N0} envelopes, {q.NewFunctions:N0} functions.";

    internal static string DescribeStructureRisks(MusicStructureReview? review)
    {
        if (review is not { } r) return "";
        var lines = new List<string>();
        if (r.Expansion is { } host)
            lines.Add($"Extend {host.Name} from {host.Previous} to {host.Required} ticks? " +
                $"This affects {host.Voices:N0} existing SubVoices and {host.Tracks:N0} tracks. Loop bounds will not change.");
        if (r.ActiveTimeSources + r.PotentialTimeSources > 0)
            lines.Add($"Time-dependent mappings: {r.ActiveTimeSources:N0} active, {r.PotentialTimeSources:N0} potential. " +
                "Expressions and constants will not be rewritten. Playback may change.");
        if (r.InstantStages + r.LostPreRolls + r.LoopChanges > 0)
            lines.Add($"Envelope stages reduced to zero: {r.InstantStages:N0}. Pre-Rolls reduced to zero: {r.LostPreRolls:N0}. " +
                $"Loop membership or clipping changes: {r.LoopChanges:N0}.");
        if (r.TemplateNotes + r.TemplateEvents > 0)
            lines.Add($"Template collisions: {r.TemplateNotes:N0} notes and {r.TemplateEvents:N0} events will be removed. " +
                "Earliest notes and latest events survive. This affects every trigger.");
        if (r.MissingReferences != 0) lines.Add($"Unresolved references: {r.MissingReferences:N0}.");
        if (r.Dependencies != null) lines.Add(DescribeDependencies(r.Dependencies));
        lines.AddRange(r.Examples);
        return "\n" + string.Join("\n", lines);
    }

    private static string DescribeTiming(MusicTimingReview q) =>
        $"TPQN {q.Scale.Source} → {q.Scale.Destination}, {(q.Scale.Mode == MusicTimingMode.KeepTicks ? "original ticks" : "preserve beats")}, tick {q.Landing}. " +
        $"Minimum gates: {q.MinimumGates:N0}. Dropped notes: {q.DroppedNotes:N0}, events: {q.DroppedEvents:N0}.";

    private void OnEditMusicMenuOpened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        var focus = MusicFocus();
        PrepareEditorMenu(focus);
        BindMusicMenu(EditCut, EditCopy, EditPaste, CommandSurface,
            fromList: ActiveArea == EditorArea.Objects, text: IsTextClipboardTarget(focus) ? focus as IInputElement : null,
            captured: FocusedMusicContext(focus, CommandSurface), explicitOnly: true);
    }

    private void BindCopyItems(MusicCommandContext context, WorkspaceViewModel workspace, MenuItem? cut, MenuItem? copy,
        TimelineObjectSelection? partition = null, bool? notes = null)
    {
        if (_session.Document is not { } document) return;
        var binding = new MusicBinding(context, Editor: new(workspace), RegionVersion: _regionVersion);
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
            var binding = new MusicBinding(context, Editor: new(workspace));
            SetMusicItem(copy, binding, null);
            SetMusicItem(cut, binding,
                _session.CanEditProject ? null : "Cannot cut during playback.");
        }
        else BindCopyItems(context, workspace, cut, copy, GetCachedObjectListSelection(workspace));
    }

    private async void BindMusicMenu(MenuItem? cut, MenuItem? copy, MenuItem paste, TimelineSurface? surface,
        MenuItem? here = null, long? tick = null, bool fromList = false, IInputElement? text = null, MusicCommandContext? captured = null,
        bool explicitOnly = false, MusicEndpoint? hereTarget = null)
    {
        bool edit = ReferenceEquals(paste, EditPaste);
        var workspace = _session.ActiveWorkspace;
        long version = _regionVersion;
        var context = explicitOnly ? captured : MusicContext(surface, fromList);
        var keep = AlternativePaste(paste);
        var keepHere = AlternativePaste(here);
        var pending = new MusicBinding(context);
        string? unavailable = _session.IsForegroundTaskRunning ? "Wait for the current operation."
            : context is null ? MusicCommandContext.Unsupported : null;
        const string reading = "Reading music clipboard…";
        if (edit)
        {
            ResetMusicMenu.Visibility = Visibility.Collapsed;
            ResetMusicMenu.Tag = null;
            SetMusicItem(ClearMusicMenu, pending, reading);
            ClearMusicMenu.InputGestureText = "";
        }
        SetMusicItem(cut, pending, unavailable ?? "Reading selection…");
        SetMusicItem(copy, pending, unavailable ?? "Reading selection…");
        SetMusicItem(paste, pending, unavailable ?? reading);
        SetMusicItem(here, pending, unavailable ?? reading);
        object? copyTicket = null, cutTicket = null;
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
                var resolved = frozen.RequiresClassification ? GetCachedObjectListSelection(workspace) : null;
                if (edit && AllowsRegionSelection(workspace, Key.C) is null)
                {
                    resolved = await ReadObjectListSelectionAsync(workspace);
                    if (!ReferenceEquals(copy.Tag, pending)) return;
                    if (version == _regionVersion && frozen.Matches(_session.Document, _session.ActiveWorkspace))
                        EditDuplicate.IsEnabled = _session.CanEditProject && AllowsRegionSelection(workspace, Key.D) == true;
                }
                if (edit && (version != _regionVersion || AllowsRegionSelection(workspace, Key.C) != true))
                {
                    SetMusicItem(copy, null, MusicCommandContext.Unsupported);
                    SetMusicItem(cut, null, MusicCommandContext.Unsupported);
                }
                else if (!edit && frozen.RequiresClassification && resolved == null && workspace.Selection.SharedIds.Count != 0
                    && workspace.Selection.HomogeneousTimelineSource is null)
                {
                    var copyBinding = new MusicBinding(frozen, Editor: new(workspace), RegionVersion: version);
                    SetMusicItem(copy, copyBinding, null);
                    SetMusicItem(cut, copyBinding, _session.CanEditProject ? null : "Cannot cut during playback.");
                }
                else BindCopyItems(frozen, workspace, cut, copy, resolved);
            }
            if (!edit && unavailable != null) return;
            copyTicket = copy?.Tag;
            cutTicket = cut?.Tag;
            var current = await ReadMusicAsync();
            if (edit && ReferenceEquals(ClearMusicMenu.Tag, pending)) DisplayMusicState(current);
            if (text != null || unavailable != null || !ReferenceEquals(paste.Tag, pending) || context is not { } target) return;
            string? stripReason = null;
            if (target.Place == Site.SegmentStrip && MusicTimelinePolicy.Read(current).Allowed)
            {
                using var cancel = new CancellationTokenSource();
                void Closed(object sender, RoutedEventArgs e) => cancel.Cancel();
                paste.Unloaded += Closed;
                try
                {
                    var token = cancel.Token;
                    stripReason = (await Task.Run(() => SharedMusic.CheckStripSource(current, token), token)).Reason;
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
                catch (Exception ex) { stripReason = MusicFailure(ex); }
                finally { paste.Unloaded -= Closed; }
                if (cancel.IsCancellationRequested || !ReferenceEquals(paste.Tag, pending)) return;
            }
            void Bind(MenuItem destination, MenuItem? alternate, MusicCommandContext value)
            {
                if (version != _regionVersion || _session.Document is not { } document || !value.Matches(document, _session.ActiveWorkspace))
                {
                    SetMusicItem(destination, null, MusicCommandContext.Changed);
                    return;
                }
                var binding = new MusicBinding(value, current, new(workspace!), value.Lane.HasValue && surface != null ? new(surface) : null, RegionVersion: version);
                var problem = stripReason ?? value.Paste(document, current, _session.IsPlaybackActive, out _).Reason;
                var source = current.Objects?.Tpqn ?? current.Timeline?.Tpqn;
                var different = source != null && source != document.Project.TicksPerQuarterNote
                    && current.Objects?.Type is not (MusicType.LogicalParameterDefinition or MusicType.MappingFunction);
                var label = MusicDescription(current);
                if (MusicPointPaste.IsPointPayload(current) && value.PointLabel is { } receiver)
                    label += " → " + receiver;
                SetMusicItem(destination, binding, problem, different ? label + " · Preserve beats" : label);
                if (alternate == null || !different || !MusicTimelinePolicy.Read(current).Allowed ||
                    !MusicTimeScale.Check(current, document.Project.TicksPerQuarterNote, MusicTimingMode.KeepTicks, out _).Allowed) return;
                alternate.Visibility = Visibility.Visible;
                SetMusicItem(alternate, binding with { Mode = MusicTimingMode.KeepTicks },
                    stripReason ?? value.Paste(document, current, _session.IsPlaybackActive, out _, MusicTimingMode.KeepTicks).Reason, label);
            }
            Bind(paste, keep, target);
            if (here is not null && tick.HasValue) Bind(here, keepHere, target with { Tick = tick.Value, Fixed = hereTarget ?? target.Fixed });
        }
        catch (Exception ex)
        {
            var message = MusicFailure(ex);
            if (edit && ReferenceEquals(ClearMusicMenu.Tag, pending)
                && ex is InvalidDataException or FileNotFoundException or EndOfStreamException)
            {
                try
                {
                    var damage = await Task.Run(SharedMusic.InspectDamage);
                    if (!ReferenceEquals(ClearMusicMenu.Tag, pending)) return;
                    ResetMusicMenu.Tag = damage;
                    ResetMusicMenu.IsEnabled = !_session.IsForegroundTaskRunning && !_operationInProgress;
                    ResetMusicMenu.Visibility = Visibility.Visible;
                    message = "The music clipboard is damaged. Use Edit → Reset Damaged Music Clipboard.";
                }
                catch (Exception reason) { message = MusicFailure(reason); }
            }
            // Copy and Cut may already have been bound by selection classification.
            // Never revoke a newer menu's bindings, or the separate text commands.
            if (copyTicket is MusicBinding && ReferenceEquals(copy?.Tag, copyTicket)) SetMusicItem(copy, null, message);
            if (cutTicket is MusicBinding && ReferenceEquals(cut?.Tag, cutTicket)) SetMusicItem(cut, null, message);
            foreach (var item in new[] { cut, copy, paste, here, edit ? ClearMusicMenu : null })
                if (item != null && ReferenceEquals(item.Tag, pending)) SetMusicItem(item, null, message);
        }
    }

    internal static string MusicFailure(Exception ex) => ex switch
    {
        NotSupportedException => "This music clipboard format is not supported. Use a compatible version of Midora to replace it.",
        InvalidDataException or EndOfStreamException or FileNotFoundException =>
            "Cannot verify the music clipboard. Check Edit: if Clear Music Clipboard is enabled, copy again. " +
            "Otherwise use Reset Damaged Music Clipboard only if offered. If neither is available, preserve the files.",
        UnauthorizedAccessException or IOException { InnerException: System.ComponentModel.Win32Exception { NativeErrorCode: 5 } } =>
            "Music clipboard storage is not accessible. Check folder permissions and retry.",
        TimeoutException or IOException { InnerException: System.ComponentModel.Win32Exception { NativeErrorCode: 32 or 33 } } =>
            "The music clipboard is busy. Try again.",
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

    private async void OnResetMusicClick(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress || _session.IsForegroundTaskRunning
            || sender is not MenuItem { Tag: MusicDamage damage }) return;
        try
        {
            if (MessageDialog.Show(this,
                "The damaged music cannot be pasted. Preserve the damaged files and reset the music clipboard for all windows? " +
                "You will need to copy again. Projects and system text will not change.",
                "Reset Damaged Music Clipboard", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            if (await RunEditOperationAsync("Reset Music Clipboard", _ => Task.Run(() => SharedMusic.ResetDamage(damage)),
                canCancel: false, failureDetail: MusicFailure))
                _session.SetStatusMessage("Music clipboard reset. Damaged files were preserved. You can copy again.");
        }
        catch (Exception ex) { ShowError("Reset Music Clipboard", MusicFailure(ex)); }
        finally { RefreshMusicState(); }
    }

    private async void OnClearMusicClick(object sender, RoutedEventArgs e) =>
        await InvokeMusicAsync(sender, MusicAction.Clear);

    private async Task InvokeMusicAsync(object sender, MusicAction action, TimelineObjectSelection? partition = null, bool? subset = null,
        MusicCommandContext? direct = null, bool classifyShortcut = false)
    {
        var workspace = _session.ActiveWorkspace;
        var document = _session.Document;
        var focus = MusicFocus();
        var surface = CommandSurface;
        var item = sender as MenuItem;
        string title = action == MusicAction.Clear ? "Clear Music Clipboard" : action + " Music";
        long version = _regionVersion;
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
                bool cleared = await RunEditOperationAsync(title, async _ =>
                {
                    if (!await Task.Run(() => SharedMusic.Clear(before)))
                        throw new InvalidOperationException(MusicCommandContext.Stale);
                }, canCancel: false, failureDetail: MusicFailure);
                if (cleared) _session.SetStatusMessage("Music clipboard cleared. System text was not changed.");
                return;
            }
            var context = bound is null ? direct ?? FocusedMusicContext(focus, surface) : bound.Context;
            if (context is not { } request || workspace == null || document == null)
            {
                // A disabled shortcut (e.g. no project) isn't a rejected request.
                if (item is not null || direct.HasValue) RejectStructureClipboard();
                return;
            }
            if (bound?.RegionVersion is { } ticket && ticket != version || !request.Matches(document, workspace) ||
                bound is not null && (bound.Editor is null || !bound.Editor.TryGetTarget(out var editor) ||
                    !ReferenceEquals(editor, workspace)) ||
                bound?.Target is { } targetRef && (!targetRef.TryGetTarget(out var lane) || MusicContext(lane)?.Lane != request.Lane))
                throw new InvalidOperationException(MusicCommandContext.Changed);
            if (!PrepareForModalSurface()) return;
            bool Valid() => version == _regionVersion && request.Matches(_session.Document, _session.ActiveWorkspace)
                && (request.Place != Site.Header || !_braceTarget && ReferenceEquals(HeaderHost, workspace))
                && (request.Place != Site.SegmentStrip || ActiveArea == EditorArea.SegmentStrip)
                && (bound?.Target == null || bound.Target.TryGetTarget(out var original) && MusicContext(original)?.Lane == request.Lane);
            bool confirmCut = action == MusicAction.Cut && request.Place is Site.Structure or Site.Header or Site.Browser or Site.WholeLane;
            if (confirmCut && MessageDialog.Show(this, request.Place == Site.Header
                ? TrackCutQuestion(((TimelineWorkspaceViewModel)workspace).TrackHeaders)
                : $"Copy and then delete this {MusicCapability.Query(request.Fixed.Family).Scope} from the project?",
                "Cut Music", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            MusicTimingReview? summary = null;
            MusicPointReview? pointSummary = null;
            MusicPublication? publication = null;
            bool changed = false;
            bool empty = false;
            bool unavailable = false;
            bool success = await RunEditOperationAsync(title, async token =>
            {
                if (!Valid())
                    throw new InvalidOperationException(MusicCommandContext.Changed);
                using DispatcherCoalescingProgress<TimelineEditPreparationProgress> progress = new(
                    Dispatcher, TimeSpan.FromMilliseconds(100), value => _session.ActiveForegroundTask?.Report(
                        FormatTimelineEditPreparationProgress(value), value.IsIndeterminate ? null : value.OverallFraction));
                if (action == MusicAction.Paste)
                {
                    var task = _session.ActiveForegroundTask!;
                    var seen = bound?.Observed ?? await ReadMusicAsync().WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (!Valid()) throw new InvalidOperationException(MusicCommandContext.Changed);
                    if (seen.Empty) { empty = true; return; }
                    var mode = bound?.Mode ?? MusicTimingMode.PreserveBeats;
                    request.Paste(document, seen, _session.IsPlaybackActive, out var endpoint, mode).Require();
                    task.BeginNonemptyPaste();
                    var result = await _session.PasteMusicAsync(SharedMusic, workspace, endpoint,
                        seen, request.Tick, endpoint.PointDestination ? request.PointTemplate : request.Lane?.MidiTarget, progress, lost =>
                            MessageDialog.Show(this, $"Logical notes cannot keep {lost:N0} nonzero NoteOff velocities. Paste without them?",
                                "Paste Music", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes,
                        mode, MusicQuestions(value => summary = value, value => pointSummary = value), Valid, request);
                    changed = result.Changed;
                }
                else
                {
                    bool cut = action == MusicAction.Cut;
                    var resolved = request.RequiresClassification ? partition ?? GetCachedObjectListSelection(workspace) : null;
                    if (request.RequiresClassification && resolved is null &&
                        (request.FilterVersion != 0 || workspace.Selection.HomogeneousTimelineSource is null) && workspace.Selection.SharedIds.Count > 0)
                        resolved = await ReadObjectListSelectionAsync(workspace, token);
                    if (!Valid()) throw new InvalidOperationException(MusicCommandContext.Changed);
                    if (classifyShortcut && AllowsRegionSelection(workspace, cut ? Key.X : Key.C) != true)
                    {
                        unavailable = true;
                        return; // Mixed selections and inactive scopes have no copy shortcut.
                    }
                    request.Copy(document, workspace, cut, _session.IsPlaybackActive, out var endpoint, resolved, subset).Require();
                    publication = await _session.CopyMusicAsync(SharedMusic, workspace, endpoint, cut,
                        subset.HasValue || request.Place == Site.Inst || request.FilterVersion != 0 ? resolved : null, progress,
                        request.Single, confirmCut, Valid, request);
                }
            }, canCancel: true, failureDetail: MusicFailure,
                observePaste: action == MusicAction.Paste && bound == null);
            if (success && !unavailable)
            {
                if (empty)
                {
                    _session.SetStatusMessage("The music clipboard is empty.");
                    return;
                }
                var (message, error) = MusicCompletion(publication, changed);
                if (summary != null) message += " " + DescribeTiming(summary);
                if (pointSummary != null) message += " " + DescribePoints(pointSummary);
                if (error) ShowError(title, message);
                else _session.SetStatusMessage(message);
                if (changed && request.Place is Site.Header or Site.Structure)
                {
                    try { RefreshMusicSelectionTargets(); }
                    catch (Exception ex) { ShowError(title, $"The music was pasted, but the editor could not refresh. Check the project before retrying.\n\n{ex.Message}"); }
                }
            }
        }
        catch (Exception ex) { ShowError(title, MusicFailure(ex)); }
        finally
        {
            RefreshMusicState();
            if (version == _regionVersion && workspace is not null && action != MusicAction.Clear && !textCommand
                && !IsTextClipboardTarget(focus) && ReferenceEquals(workspace, _session.ActiveWorkspace))
                RestoreRegionLater();
        }
    }

    internal static (string Message, bool Error) MusicCompletion(MusicPublication? result, bool changed)
    {
        var problem = result switch
        {
            { Outcome: MusicOutcome.CopiedNotCut } =>
                "Music was copied, but the source was not cut. Check the original selection before deleting it.",
            { Outcome: MusicOutcome.PublicationUncertain } =>
                "The clipboard update could not be confirmed. The source was not removed. Check the clipboard before retrying.",
            { Outcome: MusicOutcome.Cut, Reason: not null } =>
                "Cut succeeded, but the editor could not refresh. Check the project before retrying.",
            { Outcome: MusicOutcome.Copied, Reason: not null } =>
                "Music was copied, but a follow-up step failed. Check the clipboard before retrying.",
            _ => null
        };
        if (problem != null)
            return (result?.Reason is { } cause ? problem + "\n\n" + MusicFailure(cause) : problem, true);
        return (result?.Outcome switch
        {
            MusicOutcome.Cut => "Cut to the music clipboard.",
            MusicOutcome.Copied => "Copied to the music clipboard.",
            _ => changed ? "Pasted music." : "No objects were added."
        }, false);
    }
}
