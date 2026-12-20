using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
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
            default: view.Strip.Locate(); break;
        }
        FocusCommandElement(surface);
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
        if (!TryGetStripEditor(surface, out var view)) { menu.IsOpen = false; return; }
        EnterRegion(surface);
        var strip = view.Strip;
        var snapshot = strip.Snapshot!;
        var version = _regionVersion;
        var revision = strip.Selection.Revision;
        var publication = _session.Document?.PublicationRevision;
        var target = surface.StripContextItemId ?? strip.Selection.Primary;

        void Add(string label, string gesture, Action? command)
        {
            MenuItem item = new() { Header = label, InputGestureText = gesture, IsEnabled = command != null };
            SetTimelineCommandIcon(item);
            if (command != null)
            {
                item.Click += (_, _) =>
                {
                    if (version != _regionVersion || !ReferenceEquals(surface, CommandElement)
                        || !TryGetStripEditor(surface, out var current) || !ReferenceEquals(view, current)
                        || !ReferenceEquals(snapshot, strip.Snapshot) || strip.Selection.Revision != revision
                        || publication != _session.Document?.PublicationRevision) return;
                    command();
                };
            }
            menu.Items.Add(item);
        }

        Add("Open Segment", "", target is { } id ? () => OpenFromStrip(view, snapshot, id, null) : null);
        menu.Items.Add(new Separator());
        Add("Select All", "Ctrl+A", strip.SelectAll);
        Add("Deselect All", DeselectAllGesture, strip.Selection.Ids.Count > 0 ? strip.Deselect : null);
    }

    private void OnSegmentStripContextMenuClosed(object sender, RoutedEventArgs args)
    {
        if (sender is ContextMenu { IsOpen: false } menu) menu.Items.Clear();
    }
}
