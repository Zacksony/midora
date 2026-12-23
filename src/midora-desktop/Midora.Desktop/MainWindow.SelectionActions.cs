using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;

namespace Midora.Desktop;

public partial class MainWindow
{
    private const string DeselectAllGesture = "Ctrl+Shift+A";

    private bool CanUseSelectionCommands() =>
        !_session.IsMainWindowTaskLocked && IsEnabled && Mouse.Captured is null && !IsTransientInputSurfaceOpen()
        && !System.Windows.Interop.ComponentDispatcher.IsThreadModal;

    private bool TryDeselectAllShortcut(Key key, ModifierKeys modifiers, bool repeat, DependencyObject? focus)
    {
        if (key != Key.A || modifiers != (ModifierKeys.Control | ModifierKeys.Shift) || repeat
            || IsSelectionToolsInputBlocked(focus) || !CanUseSelectionCommands()
            || ActiveArea is not (EditorArea.Headers or EditorArea.SegmentTracks or EditorArea.SegmentStrip or EditorArea.Arrangement or EditorArea.Piano or EditorArea.Velocity
                or EditorArea.Events or EditorArea.InstrumentChanges or EditorArea.Objects
                or EditorArea.Tempo or EditorArea.Meta or EditorArea.ConductorList)
            || _session.ActiveWorkspace is not { } workspace)
            return false;
        if (HeaderRegion)
        {
            SelectAllTrackHeaders(false);
            return true;
        }
        if (ActiveArea == EditorArea.SegmentStrip && workspace is TimelineWorkspaceViewModel segment)
        {
            segment.Strip.Deselect();
            return true;
        }
        if (workspace.Selection.Ids.Count == 0)
            return false;

        // Unlike editing commands, Deselect All is not limited to one type or the visible lane.
        DeselectTimelineObjects(workspace);
        return true;
    }

    private void DeselectTimelineObjects(WorkspaceViewModel workspace)
    {
        if (!ReferenceEquals(workspace, _session.ActiveWorkspace)) return;
        if (ActiveArea == EditorArea.Objects && workspace.ObjectList.HasFilter)
        {
            if (CommandElement is TimelineObjectListPane pane)
                _ = SelectObjectListRangeAsync(pane, new(-1, -1, ModifierKeys.None, null));
            return;
        }
        workspace.Selection.Clear();
        if (ActiveArea == EditorArea.InstrumentChanges) ClearTimelineCommandTargets();
        _session.RefreshWorkspaceSelection(workspace);
    }

    private static bool IsSelectionToolsInputBlocked(DependencyObject? focus)
    {
        if (IsTextClipboardTarget(focus)) return true;
        for (var node = focus; node != null; node = GetUiParent(node))
            if (node is ComboBox or MenuBase or MenuItem or Popup) return true;
        return false;
    }

    private void OnToggleSelectionToolsClick(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is Button button && ReferenceEquals(button.DataContext, _session.ActiveWorkspace))
            TryToggleSelectionTools();
    }

    private bool TryToggleSelectionTools()
    {
        if (!CanUseSelectionCommands()
            || _session.ActiveWorkspace is not { } workspace
            || CommandElement is not ISelectionToolTarget target || !target.HasSelectionToolTarget
            || ActiveArea is EditorArea.Headers or EditorArea.AllTracks)
            return false;
        if (CommandElement is TimelineSurface surface && ActiveArea is EditorArea.Events
            && workspace.Selection.HomogeneousTimelineSource is { } source
            && !IsTimelineSelectionSourceCompatible(workspace, surface, source)) return false;
        return workspace.SelectionTools.Toggle(target.SelectionToolToken);
    }

    private void OnSelectionCommandSurfaceLoaded(object sender, RoutedEventArgs args)
    {
        // Loaded is direct, not bubbling. Wire the event canvases themselves:
        // their render metrics describe visible points, not the selected lanes.
        var surface = (TimelineSurface)sender;
        surface.SelectionActionAvailabilityProvider = ReadSelectionActionAvailabilityAsync;
        surface.InvalidateVisual();
    }

    private async Task<IReadOnlySet<TimelineSelectionAction>> ReadSelectionActionAvailabilityAsync(TimelineSurface surface, CancellationToken token)
    {
        HashSet<TimelineSelectionAction> result = [];
        if (surface.DataContext is not WorkspaceViewModel workspace || !ReferenceEquals(workspace, _session.ActiveWorkspace)) return result;
        if (workspace.Selection.Ids.Count > 0) result.Add(TimelineSelectionAction.DeselectAll);
        ContextMenu menu = new() { PlacementTarget = surface, Tag = TimelineSelectionAction.Properties };
        if (workspace.Selection.Ids.Count > 1 && workspace.Selection.HomogeneousTimelineSource is null && TryGetTimelineObjectOwner(workspace, out _))
            await PopulateObjectListMenuAsync(menu, workspace, requireOpen: false, cancellationToken: token);
        else
        {
            var priorSurface = _lastTimelineCommandSurface;
            var priorOperation = _timelineSelectionOperationContext;
            var priorQuantize = _timelineQuantizeOperationContext;
            try { OnTimelineContextMenuOpened(menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu)); }
            finally
            { _lastTimelineCommandSurface = priorSurface; _timelineSelectionOperationContext = priorOperation; _timelineQuantizeOperationContext = priorQuantize; }
        }
        token.ThrowIfCancellationRequested();
        Collect(menu.Items, true);
        return result;
        void Collect(ItemCollection items, bool parentEnabled)
        {
            foreach (var item in items.OfType<MenuItem>())
            {
                if (!parentEnabled || !item.IsEnabled) continue;
                string label = (item.Header as string ?? "").TrimEnd('…', '.');
                foreach (var action in TimelineSelectionActions.All)
                    if (label == action.Label || action.Action == TimelineSelectionAction.Delete && label == "Delete All Selected") result.Add(action.Action);
                Collect(item.Items, true);
            }
        }
    }
    private void SetTimelineCommandIcon(MenuItem item)
    {
        string text = (item.Header as string ?? "").TrimEnd('…', '.');
        foreach (var descriptor in TimelineSelectionActions.All)
        {
            if (text != descriptor.Label && !(descriptor.Action == TimelineSelectionAction.Delete && text == "Delete All Selected")) continue;
            FluentIcon icon = new() { Width = 16, Height = 16 };
            icon.SetResourceReference(FluentIcon.DataProperty, "Fluent." + descriptor.Icon);
            item.Icon = icon;
            return;
        }
    }

    private async void OnSelectionActionRequested(object? sender, TimelineSelectionActionEventArgs args)
    {
        args.Handled = true;
        if (args.OriginalSource is not TimelineSurface surface || surface.DataContext is not WorkspaceViewModel workspace
            || !ReferenceEquals(_session.ActiveWorkspace, workspace)) return;
        EnterRegion(surface);
        bool strip = surface.SurfaceMode == TimelineSurfaceMode.SegmentStrip;
        long version = _regionVersion;
        long Revision() => strip && workspace is TimelineWorkspaceViewModel page
            ? page.Strip.Selection.Revision : workspace.Selection.Revision;
        var selectionRevision = Revision();
        var source = surface.Snapshot;
        ContextMenu menu = new() { PlacementTarget = surface, Placement = PlacementMode.RelativePoint,
            HorizontalOffset = args.Position.X, VerticalOffset = args.Position.Y, Tag = args.Action };
        menu.SetResourceReference(StyleProperty, typeof(ContextMenu));
        _lastTimelineCommandSurface = surface;
        try
        {
            if (args.Action == TimelineSelectionAction.DeselectAll)
            {
                if (strip && workspace is TimelineWorkspaceViewModel page) page.Strip.Deselect();
                else OnDeselectAllTimelineObjectsClick(surface, args);
                surface.Focus();
                return;
            }
            bool mixed = workspace.Selection.Ids.Count > 1 && workspace.Selection.HomogeneousTimelineSource is null
                && TryGetTimelineObjectOwner(workspace, out _);
            if (strip) OnSegmentStripContextMenuOpened(menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            else if (mixed)
            {
                menu.Items.Add(new MenuItem { Header = "Reading selection…", IsEnabled = false });
                menu.IsOpen = true;
                await PopulateObjectListMenuAsync(menu, workspace);
                if (!menu.IsOpen) return;
            }
            else OnTimelineContextMenuOpened(menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            if (version != _regionVersion || Revision() != selectionRevision || !ReferenceEquals(surface.Snapshot, source)
                || !ReferenceEquals(_session.ActiveWorkspace, workspace)) { menu.IsOpen = false; return; }
            string label = TimelineSelectionActions.All[(int)args.Action].Label;
            if (args.Action == TimelineSelectionAction.Delete
                && menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Header, "Delete All Selected")) is { } deleteAll)
            {
                menu.IsOpen = false;
                if (deleteAll.IsEnabled) deleteAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, deleteAll));
                return;
            }
            FilterSelectionActionMenu(menu.Items, label);
            MenuItem[] targets = menu.Items.OfType<MenuItem>().ToArray();
            if (targets.Length == 1 && targets[0].Items.Count == 0 && targets[0].IsEnabled)
            {
                menu.IsOpen = false;
                targets[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, targets[0]));
            }
            else if (targets.Length != 0)
            {
                menu.Closed += (_, _) => { if (version == _regionVersion) RestoreRegionLater(); };
                menu.IsOpen = true;
            }
            else
            {
                menu.IsOpen = false;
                ShowError("Selection action", $"{label} is not available for the current selection.");
            }
        }
        catch (OperationCanceledException) { menu.IsOpen = false; }
        catch (Exception ex) { menu.IsOpen = false; ShowError("Selection action", ex.Message); }
    }

    internal static void FilterSelectionActionMenu(ItemCollection items, string label)
    {
        foreach (object child in items.Cast<object>().ToArray())
        {
            if (child is not MenuItem item) { items.Remove(child); continue; }
            string header = (item.Header as string ?? "").TrimEnd('…', '.');
            if (header == label) continue;
            if (header.StartsWith("For ", StringComparison.Ordinal))
            {
                FilterSelectionActionMenu(item.Items, label);
                if (item.Items.Count != 0) continue;
            }
            items.Remove(item);
        }
    }
}
