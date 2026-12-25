using System.Windows;
using System.Windows.Threading;

namespace Midora.Desktop;

public partial class MainWindow
{
    private TimelineObjectListPane? ListFor(WorkspaceViewModel workspace) =>
        LaneTabHeader.Find<TimelineObjectListPane>(this, p => p.IsVisible && ReferenceEquals(p.DataContext, workspace));

    private async void OnObjectListFilterClick(object sender, RoutedEventArgs e)
    {
        if (_session.Project is not { } project || _session.ActiveWorkspace is not { } workspace ||
            workspace.ObjectList.Source is not { } source || !await PrepareForModalSurfaceAsync()) return;
        try
        {
            var dialog = new ObjectListFilterDialog(project, source) { Owner = this };
            if (ShowModalDialog(dialog) == true && ReferenceEquals(source, workspace.ObjectList.Source))
                workspace.ObjectList.ApplyFilter(dialog.Result);
        }
        catch (Exception ex) { ShowError("Filter List", ex.Message); }
        ListFor(workspace)?.Focus();
    }

    private void OnObjectListResetFilterClick(object sender, RoutedEventArgs e)
    {
        if (_session.ActiveWorkspace is not { } workspace) return;
        workspace.ObjectList.ApplyFilter(null);
        ListFor(workspace)?.Focus();
    }

    private void OnLocateInListClick(object sender, RoutedEventArgs e)
    {
        if (_session.ActiveWorkspace is { } workspace) LocateInList(workspace);
    }

    private async void LocateInList(WorkspaceViewModel workspace)
    {
        if (!ReferenceEquals(_session.ActiveWorkspace, workspace) || !TryGetTimelineObjectOwner(workspace, out var owner)) return;
        try
        {
            if (workspace.Selection.SharedIds.Count == 0)
            {
                _session.SetStatusMessage("Select an object to locate in List.");
                return;
            }
            long revision = workspace.Selection.Revision;
            var document = _session.Document;
            var publication = document?.PublicationRevision;
            workspace.ObjectList.IsVisible = true;
            await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
            if (workspace.Selection.Revision != revision || document != _session.Document ||
                document?.PublicationRevision != publication || !ReferenceEquals(_session.ActiveWorkspace, workspace) ||
                ListFor(workspace) is not { IsActive: true } pane || pane.Source?.OwnerId != owner.OwnerId) return;
            var interaction = _objectListInteractions.GetOrCreateValue(pane);
            interaction.Cancel();
            var result = await pane.LocateSelectionAsync(workspace, interaction.Cancellation.Token);
            if (result is { Filtered: true })
                _session.SetStatusMessage("The selected object is hidden by the List filter. Edit or reset the filter to see it.");
            else if (result is { Index: < 0 })
                _session.SetStatusMessage("The selection contains no object in this List.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError("Locate in List", ex.Message); }
    }
}
