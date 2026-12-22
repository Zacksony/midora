using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

// Constrain actual layout, never write a transient window size into the saved preference.
public sealed class StripHeightLimit : IValueConverter, IMultiValueConverter
{
    private const double PianoReserve = TimelineLowerEditorLayout.MinimumHeight + TimelineOverviewSurface.BarHeight + 1; // piano surface, overview/scrollbar, bottom inset
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double available
            ? Math.Clamp(available - PianoReserve - 5, SegmentStrip.MinimumRowHeight, SegmentStrip.MaximumRowHeight)
            : SegmentStrip.MaximumRowHeight;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values switch
    {
        [double limit, double available, true] => Math.Clamp(
            available - 38 - 10 - PianoReserve - SegmentStrip.MinimumRowHeight, TimelineLowerEditorLayout.MinimumHeight, limit),
        [double limit, _, _] => limit,
        _ => double.PositiveInfinity
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class MainWindow
{
    private bool TryGetStripEditor(object? sender, out TimelineWorkspaceViewModel editor)
    {
        if (sender is TimelineSurface { SurfaceMode: TimelineSurfaceMode.SegmentStrip, Snapshot: { } snapshot,
                DataContext: TimelineWorkspaceViewModel { IsSegment: true, IsDisposed: false } view }
            && ReferenceEquals(_session.ActiveWorkspace, view) && !_session.IsMainWindowTaskLocked
            && ReferenceEquals(view.Strip.Snapshot, snapshot))
        {
            editor = view;
            return true;
        }
        editor = null!;
        return false;
    }

    private void OnSegmentsToggleClick(object sender, RoutedEventArgs args)
    {
        // Change only the strip's own command target. The toggle itself does not take
        // keyboard focus; a List, Tracks or Lane command context must survive this click.
        if (_region.Area == EditorArea.SegmentStrip
            && sender is System.Windows.Controls.Primitives.ToggleButton
                { IsChecked: false, DataContext: TimelineWorkspaceViewModel { IsSegment: true } editor }
            && ReferenceEquals(editor, _session.ActiveWorkspace))
            ReturnToSegmentPiano(editor);
    }

    private void OnSegmentStripViewClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Parent: FrameworkElement parent } button
            || FindVisualAncestor<Grid>(parent) is not { Name: "StripPane" } pane
            || FindDescendant<TimelineSurface>(pane, _ => true) is not { } surface
            || !TryGetStripEditor(surface, out var view)) return;
        EnterRegion(surface);
        switch (button.Tag)
        {
            case "StripIn": view.Strip.Zoom(.8); break;
            case "StripOut": view.Strip.Zoom(1.25); break;
            case "LocatePiano": view.Strip.LocatePiano(); break;
            case "LocateStrip": view.Strip.Locate(); break;
        }
        FocusCommandElement(surface);
    }

    private void OnStripPointerPositionChanged(object? sender, EventArgs args)
    {
        if (sender is TimelineSurface { DataContext: TimelineWorkspaceViewModel { Strip: { IsPresented: true } strip } } surface
            && ReferenceEquals(surface.Snapshot, strip.Snapshot))
            strip.PointerPositionText = surface.PointerPositionText;
    }

    private void OnSegmentStripRuler(object? sender, TimelineRulerEventArgs args)
    {
        if (!TryGetStripEditor(sender, out var view)) return;
        if (args.IsEditCursor) view.Strip.EditCursorTick = args.Tick;
        else RunSynchronous("Set Playback Cursor", () => _session.SetPlaybackCursor(args.Tick));
    }

    private async void OnSegmentStripItem(object? sender, TimelineItemEventArgs args)
    {
        if (!TryGetStripEditor(sender, out var view)) return;
        if (args.PreserveSelectionForPotentialCopyDrag) return;
        if (!args.IsContextRequest && sender is TimelineSurface { ToolMode: TimelineToolMode.Erase } surface)
        {
            if (_session.CanEditProject && surface.CanEdit && view.Strip.Editing is { } context &&
                SegmentStripEditCommand.Erase(context, view.Strip.Snapshot!, view.Strip.Selection.Revision,
                    args.Item.Id) is { } erase)
                await ExecuteSegmentGestureAsync(view, surface, erase);
            return;
        }
        if (args.IsDoubleClick)
        {
            OpenFromStrip(view, view.Strip.Snapshot!, args.Item.Id, args.Tick);
            return;
        }
        view.Strip.Select(args.Item.Id, args.Modifiers, args.IsContextRequest);
    }

    private async void OnStripPlacementCompleted(object? sender, TimelineSegmentPlacementEventArgs args)
    {
        if (sender is not TimelineSurface surface || !TryGetStripEditor(surface, out var page)
            || page.Strip.Editing is not { } context || args.Lane != 0 || args.EndTick <= args.StartTick) return;
        var command = SegmentStripEditCommand.Create(context, page.Strip.Snapshot!, page.Strip.Selection.Revision,
            args.StartTick, args.LengthTicks);
        if (command is not null) await ExecuteSegmentGestureAsync(page, surface, command);
    }

    private async void OnSegmentDragCompleted(object? sender, SegmentDragEventArgs args)
    {
        if (sender is not TimelineSurface { DataContext: TimelineWorkspaceViewModel page } surface
            || (args.Plan.IsLocal ? surface.SurfaceMode != TimelineSurfaceMode.PianoRoll
                : !TryGetStripEditor(surface, out _))) return;
        await ExecuteSegmentGestureAsync(page, surface, new(args.Plan, args.RawDelta));
    }

    private Task ExecuteSegmentGestureAsync(TimelineWorkspaceViewModel page, TimelineSurface surface,
        SegmentStripEditCommand command)
    {
        if (!_session.CanEditProject || !surface.CanEdit || !ReferenceEquals(page, _session.ActiveWorkspace)
            || !ReferenceEquals(surface.SegmentEditing, page.Strip.Editing)
            || !command.IsCurrent(page, _session.Document?.PublicationRevision)) return Task.CompletedTask;
        return ExecuteStagedProjectOperationAsync(command.Name, command, page, surface);
    }

    private void OnSegmentStripBackground(object? sender, TimelinePointEventArgs args)
    {
        if (!TryGetStripEditor(sender, out var view)) return;
        if (sender is TimelineSurface { ToolMode: TimelineToolMode.Select } && !args.IsDoubleClick)
        {
            var settings = view.EditorSettings;
            if (!ProjectTimelineGrid.TrySnapAbsolute(args.Tick, settings.EffectiveOperationStepTicks,
                settings.EffectiveOperationUsesBars, settings.TimeSignatureMap, 0, out long tick))
            {
                ShowError("Set Edit Cursor", "The snapped Tick exceeds the supported 64-bit range.");
                return;
            }
            view.Strip.EditCursorTick = tick;
        }
        if (args.Modifiers == ModifierKeys.None) view.Strip.Deselect();
    }

    private void OnSegmentStripSelectionStarted(object? sender, TimelineSelectionReplacementEventArgs args)
    {
        if (!TryGetStripEditor(sender, out var view)) return;
        view.Strip.Deselect();
        args.BaseSelection = view.Strip.SelectionSnapshot;
    }

    private void OnSegmentStripMarquee(object? sender, TimelineMarqueeEventArgs args)
    {
        if (TryGetStripEditor(sender, out var view)) view.Strip.Apply(args.Materialization);
    }

    private void OpenFromStrip(TimelineWorkspaceViewModel source, TimelineRenderSnapshot snapshot,
        MidoraId targetId, long? tick)
    {
        RunSynchronous("Open Segment", () =>
        {
            if (_session.NavigateFromStrip(source, snapshot, targetId, tick) is not { } target) return;
            ReturnToSegmentPiano(target);
        });
    }

    private void ReturnToSegmentPiano(TimelineWorkspaceViewModel target)
    {
        _regionHints.GetOrCreateValue(target).Region = new(EditorArea.Piano);
        ResetRegion();
        QueueRegionRecovery();
    }

    private void OnSegmentStripContextMenuOpened(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu { PlacementTarget: TimelineSurface surface } menu
            || surface.IsContextTargetPending) return;
        menu.Items.Clear();
        if (!TryGetStripEditor(surface, out var view) || SegmentStripTarget.Capture(view.Strip) is not { } target
            || surface.StripContextTick.HasValue && surface.StripContextCursor != target.Cursor)
        {
            menu.IsOpen = false;
            return;
        }
        EnterRegion(surface);
        var version = _regionVersion;
        bool CanInvoke() => version == _regionVersion && ReferenceEquals(surface, CommandElement)
            && TryGetStripEditor(surface, out var current) && ReferenceEquals(view, current)
            && target.IsCurrent(current, _session.Document?.PublicationRevision);
        MenuItem Add(string label, string gesture, Action? command, MenuItem? parent = null)
        {
            MenuItem item = new() { Header = label, InputGestureText = gesture, IsEnabled = command != null };
            SetTimelineCommandIcon(item);
            if (command != null)
                item.Click += (_, _) =>
                {
                    if (CanInvoke()) command();
                    else ShowError(label, "The Segment editor or selection changed. Reopen the menu and try again.");
                };
            (parent?.Items ?? menu.Items).Add(item);
            return item;
        }

        bool editable = _session.CanEditProject && surface.CanEdit;
        bool selected = target.Ids.Count > 0;
        var hit = surface.StripContextItemId;
        if (menu.Tag is not TimelineSelectionAction)
        {
            Add("Open Segment", "", (hit ?? target.Primary) is { } id
                ? () => OpenFromStrip(view, target.Snapshot, id, null) : null);
            menu.Items.Add(new Separator());
            var here = target.AtHit(hit, surface.StripContextSnappedTick);
            var cursor = target.AtCursor();
            Add("Split Here", "", editable && here is { } cut
                ? () => RunStripCommand(surface, target, StripAction.Split, cut) : null);
            Add("Split at Edit Cursor" + (cursor is { } at ? $" · {at.Caption}" : ""), "",
                editable && cursor is { } split
                    ? () => RunStripCommand(surface, target, StripAction.Split, split) : null);
            menu.Items.Add(new Separator());
        }
        MenuItem Music(string label, string gesture, RoutedEventHandler handler)
        {
            var item = Add(label, gesture, null);
            item.Click += handler;
            return item;
        }
        var cutItem = selected ? Music("Cut", "Ctrl+X", OnCutClick) : null;
        var copyItem = selected ? Music("Copy", "Ctrl+C", OnCopyClick) : null;
        if (menu.Tag is TimelineSelectionAction)
        {
            if (MusicContext(surface) is { } context) BindCopyItems(context, view, cutItem, copyItem);
        }
        else
        {
            var pasteItem = Music("Paste", "Ctrl+V", OnPasteClick);
            var pasteHere = surface.StripContextTick.HasValue ? Music("Paste Here", "", OnPasteClick) : null;
            BindMusicMenu(cutItem, copyItem, pasteItem, surface, pasteHere, surface.StripContextTick,
                captured: MusicContext(surface), explicitOnly: true);
            menu.Items.Add(new Separator());
        }
        if (selected)
        {
            Action? Edit(StripAction action) => editable ? () => RunStripCommand(surface, target, action) : null;
            Add("Duplicate", "Ctrl+D", Edit(StripAction.Duplicate));
            Add("Delete", "Delete", Edit(StripAction.Delete));
            menu.Items.Add(new Separator());
            var horizontal = Add("Flip Horizontal", "", null);
            horizontal.IsEnabled = editable;
            Add("Exposed Content Only", "", Edit(StripAction.FlipContent), horizontal);
            Add("Exposed Content and Segments", "", Edit(StripAction.FlipSegments), horizontal);
            Add("Flip Vertical", "", Edit(StripAction.Vertical));
            Add("Scale…", "Ctrl+Q", Edit(StripAction.Scale));
            Add("Transpose…", "Ctrl+T", Edit(StripAction.Transpose));
            Add("Batch Edit…", "Ctrl+E", Edit(StripAction.Batch));
            Add("Properties…", "Ctrl+P", Edit(StripAction.Properties));
            menu.Items.Add(new Separator());
        }
        Add("Select All", "Ctrl+A", view.Strip.SelectAll);
        Add("Deselect All", DeselectAllGesture, selected ? view.Strip.Deselect : null);
    }

    private enum StripAction { Properties, Delete, Duplicate, Split, FlipContent, FlipSegments, Vertical, Scale, Transpose, Batch }

    private static StripAction? StripShortcut(Key key) => key switch
    {
        Key.P => StripAction.Properties, Key.D => StripAction.Duplicate, Key.Delete => StripAction.Delete,
        Key.Q => StripAction.Scale, Key.T => StripAction.Transpose, Key.E => StripAction.Batch,
        _ => null
    };

    private async void RunStripCommand(TimelineSurface surface, SegmentStripTarget target,
        StripAction action, SegmentStripCut? cut = null)
    {
        bool Current() => _session.CanEditProject && surface.CanEdit && ReferenceEquals(CommandSurface, surface)
            && target.IsCurrent(_session.ActiveWorkspace, _session.Document?.PublicationRevision);
        if (!Current() || !TryGetStripEditor(surface, out var page)
            || action != StripAction.Split && target.Ids.Count == 0) return;
        try
        {
            // Same formal selection as Arrangement; the capture has already restricted it to one actual row.
            var context = new TimelineSelectionOperationContext(TimelineSelectionObjectKind.MixedSegments,
                target.Ids, StripTarget: target);
            switch (action)
            {
                case StripAction.Properties:
                    var read = await ReadSelectionInputAsync((project, token) =>
                        ObjectPropertiesProjection.ReadMultiSelection(project, target.Properties, token, SelectionReadProgress.Value));
                    if (!read.Completed) return;
                    if (!Current()) throw new InvalidOperationException("The Segment selection changed while reading its properties.");
                    ObjectPropertiesDialog dialog = new(_session, page, read.Value, target.UpdateProperties) { Owner = this };
                    ShowModalDialog(dialog);
                    break;
                case StripAction.Delete:
                    if (target.Ids.Count > 1 && MessageDialog.Show(this, $"Delete {target.Ids.Count} selected Segments?",
                        "Delete Segments", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;
                    if (!Current()) throw new InvalidOperationException("The Segment selection changed. No Segments were deleted.");
                    await ExecuteSegmentGestureAsync(page, surface, target.Delete());
                    break;
                case StripAction.Duplicate:
                    await ExecuteSegmentGestureAsync(page, surface, target.Duplicate());
                    break;
                case StripAction.Split when cut is { } position:
                    await ExecuteSegmentGestureAsync(page, surface, target.Split(position));
                    break;
                case StripAction.FlipContent or StripAction.FlipSegments:
                    await FlipSelectionHorizontalAsync(action == StripAction.FlipContent
                        ? SegmentSelectionTransformScope.ExposedContentOnly
                        : SegmentSelectionTransformScope.ExposedContentAndSegments, context);
                    break;
                case StripAction.Vertical: await FlipSelectionVerticalAsync(context); break;
                case StripAction.Scale: await ScaleSelectionAsync(context); break;
                case StripAction.Transpose: await TransposeSelectionAsync(context); break;
                case StripAction.Batch: await BatchEditSelectionAsync(context); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError("Edit Segments", ex.Message); }
    }

    private void OnSegmentStripContextMenuClosed(object sender, RoutedEventArgs args)
    {
        if (sender is ContextMenu { IsOpen: false } menu) menu.Items.Clear();
    }
}
