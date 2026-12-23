using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;

namespace Midora.Desktop;

public sealed class TrackSourceLabel : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values switch
    {
        [TrackOnionIndicators status, double width] => width < 206 ? status.ModeLabel : status.Status,
        _ => string.Empty
    };
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// The timeline and its playhead must start at the far edge of the grip.
// An unmeasured or collapsed presenter uses the surface's normal header width.
public sealed class ArrangementHeaderExtent : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [true, double header, double splitter] && header > 0 ? header + splitter : double.NaN;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class TracksWidthLimit : IMultiValueConverter, IValueConverter
{
    private const double Reserve = 360; // 300 for the timeline plus separators, chrome and scroll bar.
    private const double Minimum = TimelineWorkspaceViewModel.MinimumTracksWidth;
    private const double Maximum = TimelineWorkspaceViewModel.MaximumTracksWidth;
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values switch
    {
        [double width, GridLength list] => Math.Clamp(width - list.Value - Reserve, Minimum, Maximum),
        [double width, true] => Math.Max(240, width - Minimum - Reserve),
        _ => double.PositiveInfinity
    };
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width ? Math.Clamp(width - Reserve, Minimum, Maximum) : Maximum;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class MainWindow
{
    // The stock GridSplitter applies the preview delta even on a cancelled
    // DragCompleted. Keep the two-way binding explicit until we know the outcome.
    private void OnTrackSplitterDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is GridSplitter grip) grip.Tag = grip.DataContext;
    }

    private void OnTrackSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter { Parent: Grid grid } grip) return;
        BindingExpression? binding = grip.ResizeDirection == GridResizeDirection.Rows
            ? grid.RowDefinitions[Grid.GetRow(grip) - 1].GetBindingExpression(RowDefinition.HeightProperty)
            : grid.ColumnDefinitions[Grid.GetColumn(grip) - 1].GetBindingExpression(ColumnDefinition.WidthProperty);
        if (binding != null && !e.Canceled && ReferenceEquals(grip.Tag, grip.DataContext) &&
            ReferenceEquals(grip.DataContext, _session.ActiveWorkspace))
            binding.UpdateSource();
        grip.Tag = null;
        binding?.UpdateTarget();
    }

    private FrameworkElement? TrackHeaderHost(object sender)
    {
        if (sender is not Button { TemplatedParent: ContentPresenter { Tag: FrameworkElement host },
            DataContext: TimelineWorkspaceViewModel { IsDisposed: false } view }
            || !ReferenceEquals(view, host.DataContext) || !ReferenceEquals(view, _session.ActiveWorkspace)
            || _session.IsMainWindowTaskLocked) return null;
        return host switch
        {
            SegmentTrackHeaders when view.ShowTracks => host,
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.Arrangement } when view.IsArrangement => host,
            _ => null
        };
    }

    private void OnTrackHeaderZoomClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        switch (TrackHeaderHost(sender))
        {
            case TimelineSurface arrangement: arrangement.AdjustVerticalZoom(tag == "In"); break;
            case SegmentTrackHeaders tracks: tracks.AdjustVerticalZoom(tag == "In"); break;
        }
        e.Handled = true;
    }

    private void OnTracksScrollWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is Grid { Name: "TracksPane" } panel &&
            FindDescendant<SegmentTrackHeaders>(panel, _ => true) is { } rows)
        {
            rows.HandleWheel(e.Delta, Keyboard.Modifiers);
            e.Handled = true;
        }
    }

    private void OnSegmentTrackRequested(object sender, TrackHeaderRequest e)
    {
        if (sender is not SegmentTrackHeaders { DataContext: TimelineWorkspaceViewModel source } pane
            || !source.ShowTracks || source.IsDisposed || !ReferenceEquals(source, _session.ActiveWorkspace)
            || !ReferenceEquals(source.TrackHeaders.Rows, e.Rows) || _session.IsMainWindowTaskLocked
            || _session.Workspaces.OfType<TimelineWorkspaceViewModel>().FirstOrDefault(w => w.IsArrangement)
                is not { } arrangement) return;
        EnterRegion(pane);
        if (!ReferenceEquals(HeaderHost, source)) return;
        _braceTarget = e.Action == TrackHeaderAction.Group &&
            (uint)e.Lane < (uint)e.Rows.ArrangementLanes.Count && e.Rows.ArrangementLanes[e.Lane].IsSharedGroup;
        if (e.Action == TrackHeaderAction.Clear)
        {
            ClearArrangementTrackSelection(arrangement);
            if (e.MenuPosition is { } blank) ShowTrackMenu(pane, blank, null, null);
            return;
        }
        if ((uint)e.Lane >= (uint)e.Rows.ArrangementLanes.Count) return;
        var row = e.Rows.ArrangementLanes[e.Lane];
        bool conductor = row.Kind == ArrangementLaneKind.Conductor;
        switch (e.Action)
        {
            case TrackHeaderAction.Properties when row.CanContainSegments && row.ObjectId is { } track:
                OpenArrangementTrackProperties(row.Kind, track, single: true);
                return;
            case TrackHeaderAction.Mute:
            case TrackHeaderAction.Solo:
                ToggleMonitoring(row, e.Action == TrackHeaderAction.Mute
                    ? TimelineLaneHeaderCommand.ToggleMute : TimelineLaneHeaderCommand.ToggleSolo);
                return;
            case TrackHeaderAction.OpenChip when row.ParentId is { } parent:
                if (row.Kind == ArrangementLaneKind.LogicalTrack) _session.OpenInstrument(parent);
                else if (row.Kind == ArrangementLaneKind.PureMidiTrack && row.ObjectId is { } trackId)
                    ShowMidiRouteSettings(trackId, parent);
                return;
            case TrackHeaderAction.Group when !_braceTarget:
                SelectArrangementTrack(arrangement, row);
                break;
            case TrackHeaderAction.Select:
            case TrackHeaderAction.Toggle:
                arrangement.TrackHeaders.Click(row, e.Modifiers, e.Action == TrackHeaderAction.Select);
                arrangement.SyncHeaderSelection();
                break;
            case TrackHeaderAction.ToggleSource when row.ObjectId is { } id:
                RunSynchronous("Change onion skin source", () => _session.ToggleTrackSource(source, id));
                break;
            case TrackHeaderAction.Navigate when conductor:
                _session.OpenWorkspace(new ProjectTreeNode(ProjectTreeNodeKind.Conductor, "Conductor Track"));
                break;
            case TrackHeaderAction.Navigate when row.CanContainSegments && row.ObjectId is { } track:
                RunSynchronous("Open Segment", () =>
                {
                    if (_session.NavigateFromTracks(source, track) is not { } target) return;
                    ReturnToSegmentPiano(target);
                });
                break;
        }
        if (e.MenuPosition is { } at)
            ShowTrackMenu(pane, at, row, e.Action == TrackHeaderAction.Group ? row.SharedGroupId : null);
    }
}
