using System.Windows;
using Midora.Application;
using Midora.Domain;

namespace Midora.Desktop;

public partial class MainWindow
{
    private HeaderTicket CaptureTrackEdit()
    {
        if (HeaderHost is not { } host || _session.Document is not { } doc || !_session.CanEditProject)
            throw new InvalidOperationException("The tracks are no longer editable.");
        return new(doc.MusicSessionId, doc.PublicationRevision, host.Key,
            _regionVersion, host.TrackHeaders.SelectionVersion, null, null, RequiresEdit: true);
    }

    private void CheckTrackEdit(HeaderTicket ticket)
    {
        if (!IsCurrentHeader(ticket))
            throw new InvalidOperationException("The project, active view or selected tracks changed. Please try again.");
    }

    private TrackBatch SelectedTracks() =>
        new(_session.Project!, HeaderHost!.TrackHeaders.SelectedIds);

    private string[] TrackWarnings(TrackBatchPlan plan) => _session.TrackWarnings(plan);

    private string TrackCutQuestion(TrackHeaderState headers)
    {
        var batch = new TrackBatch(_session.Project!, headers.SelectedIds);
        return DeleteTrackReview(batch, batch.Delete(), true);
    }

    private string DeleteTrackReview(TrackBatch batch, TrackBatchPlan plan, bool cut) =>
        string.Join("\n", new[] { $"{(cut ? "Copy and then delete" : "Delete")} {batch.Selected.Count:N0} track(s) " +
            $"and all of their Segments?\n" }
            .Concat(batch.Selected.Select(batch.Describe)).Concat(TrackWarnings(plan)));

    private void ApplyHeaderPlan(TrackBatchPlan plan, HeaderTicket ticket, string? review = null)
    {
        if (!plan.Changed) return;
        CheckTrackEdit(ticket);
        string[] warnings = TrackWarnings(plan);
        if (review == null && warnings.Length > 0)
            review = string.Join("\n", warnings) + "\n\nResult:\n" + string.Join("\n", plan.Summarize());
        if (review != null && MessageDialog.Show(this, review, plan.Name, MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        CheckTrackEdit(ticket);
        StartWorkspaceEdit(plan);
    }

    private void DeleteSelectedTracks() => RunSynchronous("Delete Tracks", () =>
    {
        var ticket = CaptureTrackEdit();
        var batch = SelectedTracks();
        var plan = batch.Delete();
        ApplyHeaderPlan(plan, ticket, DeleteTrackReview(batch, plan, false));
    });

    private void SortTracks(TrackOrderAction action) => RunSynchronous("Move Tracks", () =>
    {
        var ticket = CaptureTrackEdit();
        ApplyHeaderPlan(SelectedTracks().Order(action), ticket);
    });

    private void ShareSelectedTracks() => RunSynchronous("Share State", () =>
    {
        var ticket = CaptureTrackEdit();
        var batch = SelectedTracks();
        bool logical = batch.Selected[0].Logical;
        bool single = batch.Selected.Count == 1;
        var options = batch.All.Where(r => r.Logical == logical && r.Group != null &&
            (!single || r.Group != batch.Selected[0].Group))
            .Select(r => new SelectionDialogItem(r.Id, batch.Describe(r), r.Binding)).ToArray();
        if (options.Length == 0) throw new InvalidOperationException("There is no other compatible group to join.");
        SelectionDialog dialog = new(logical ? "Share Instrument State" : "Share MIDI Channel",
            "Choose the track whose state the selected tracks will share.",
            options, HeaderHost!.TrackHeaders.SelectedTrackId, useSingleItemWheel: true) { Owner = this };
        if (ShowModalDialog(dialog) == true && dialog.SelectedValue is MidoraId target)
            ApplyHeaderPlan(batch.Share(target), ticket);
    });

    private void MonitorTracks(bool mute, bool on) => RunSynchronous("Track Monitoring", () =>
        _session.SetTracksMonitoringState(HeaderHost!.TrackHeaders.SelectedIds, on, isSolo: !mute));

    private void DuplicateSelectedTracks(TrackCopyPlacement placement) =>
        RunSynchronous("Duplicate Tracks", () =>
            StartWorkspaceEdit(ProjectDomainEditCommands.DuplicateTracks(SelectedTracks(), placement)));
}
