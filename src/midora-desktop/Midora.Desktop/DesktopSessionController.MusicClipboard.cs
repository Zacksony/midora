using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

public sealed partial class DesktopSessionController
{
    // Both inputs use editor-local ticks. In particular, neither the Segment's
    // project position nor the current snap interval participates in a paste.
    internal static long MusicPasteTick(WorkspaceViewModel workspace, long? pasteHereTick = null) =>
        pasteHereTick ?? (workspace switch
        {
            TimelineWorkspaceViewModel timeline => timeline.EditCursorTick,
            InstrumentWorkspaceViewModel instrument => instrument.EditCursorTick,
            _ => null
        } ?? 0);

    // Invoked by a foreground task. Freeze the Workspace on its owning thread;
    // only immutable ID pages and the gated document go to background preparation.
    internal async Task<MusicPublication> CopyMusicAsync(MusicSlot slot, WorkspaceViewModel workspace,
        MusicEndpoint source, bool cut, TimelineObjectSelection? partition = null,
        IProgress<TimelineEditPreparationProgress>? progress = null)
    {
        var owner = new MusicEditor(this, workspace, source);
        bool notes = source.Family is Kind.DirectMidiNotes or Kind.LogicalNotes
            || source.Lane is { Shape: MusicShape.TemplateNote };
        var selected = partition is null ? owner.Ids : notes ? partition.Notes : partition.Events;
        if (partition is not null && (!ReferenceEquals(partition.Ids, owner.Ids)
            || partition.Owner.OwnerId != source.Owner
            || partition.Owner.EventInstrumentId.GetValueOrDefault() != source.Instrument))
            throw new InvalidOperationException("The selection changed after opening the menu.");
        var request = new MusicCopyRequest(owner.Document, source, selected, cut, IsPlaybackActive);
        var token = owner.Task.CancellationToken;
        using var receipt = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return request.Publish(slot, token, progress, edit =>
            {
                // Small deletions may have no typed result; the survivors here
                // are exactly the unoperated portion of the frozen selection.
                var retained = partition is null ? CompressedMidoraIdSet.Empty :
                    (notes ? partition.Events : partition.Notes).Union(partition.InstrumentMembers);
                bool homogeneous = partition is { InstrumentMembers.Count: 0 } && retained.Count != 0;
                WorkspaceTimelineSelectionSource? surviving = !homogeneous ? null
                    : notes ? partition!.EventSource : partition!.NoteSource;
                var projection = TimelineObjectSelection.MergeResult(workspace.Selection, [], retained, token,
                    surviving, homogeneous && notes ? partition!.EventQuantizeScope : null);
                owner.Attach(edit, projection);
            }, () =>
            {
                if (_uiDispatcher is null || _uiDispatcher.CheckAccess()) owner.Seal(cut);
                else _uiDispatcher.Invoke(() => owner.Seal(cut));
            });
        }, token);
        MusicPublication outcome = receipt.Complete(Document, owner.Execute);
        if (outcome.Outcome == MusicOutcome.Cut)
        {
            try { RefreshWorkspaceSelection(workspace); }
            catch (Exception ex) { return outcome with { Reason = ex }; }
        }
        return outcome;
    }

    internal async Task<ProjectEditExecution> PasteMusicAsync(MusicSlot slot, WorkspaceViewModel workspace,
        MusicEndpoint target, MusicCurrent observed, long? pasteHereTick = null,
        MidiValueTarget? templateLane = null, IProgress<TimelineEditPreparationProgress>? progress = null,
        Func<int, bool>? confirmLoss = null)
    {
        var owner = new MusicEditor(this, workspace, target);
        var request = new MusicPasteRequest(owner.Document, target, observed,
            MusicPasteTick(workspace, pasteHereTick), IsPlaybackActive, templateLane);
        var token = owner.Task.CancellationToken;
        using var paste = await Task.Run(() => request.Prepare(slot, token, progress, (edit, command) =>
        {
            var projection = ClipboardSelectionProjection.Prepare(owner.Document.Project, command,
                edit.PreparedSelection!.ResultSelectionIds, workspace.Selection, token);
            owner.Attach(edit, projection);
        }), token);
        token.ThrowIfCancellationRequested();
        if (paste.NonzeroReleaseVelocitiesLost > 0 && confirmLoss is not null && !confirmLoss(paste.NonzeroReleaseVelocitiesLost))
        {
            owner.Task.RequestCancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Paste was not confirmed.");
        }
        owner.Seal(editing: true);
        try
        {
            var result = paste.Commit(Document, owner.Execute);
            RefreshWorkspaceSelection(workspace);
            return result;
        }
        catch (Exception ex) when (owner.Committed)
        {
            throw new InvalidOperationException("Paste succeeded, but the editor could not refresh. Check the project before retrying.", ex);
        }
    }

    private sealed class MusicEditor
    {
        private readonly DesktopSessionController _session;
        private readonly WorkspaceViewModel _workspace;
        private readonly MusicEndpoint _endpoint;
        private readonly long _revision;
        internal ProjectDocumentSession Document { get; }
        internal DesktopTaskViewModel Task { get; }
        internal CompressedMidoraIdSet Ids { get; }
        internal bool Committed { get; private set; }

        internal MusicEditor(DesktopSessionController session, WorkspaceViewModel workspace, MusicEndpoint endpoint)
        {
            _session = session;
            _workspace = workspace;
            _endpoint = endpoint;
            Document = session.Document ?? throw new InvalidOperationException("No project is open.");
            Task = session.ActiveForegroundTask ?? throw new InvalidOperationException("Missing clipboard task.");
            Ids = workspace.Selection.SharedIds;
            _revision = workspace.Selection.Revision;
            Check(editing: false);
        }

        private void Check(bool editing)
        {
            bool validOwner = _workspace switch
            {
                TimelineWorkspaceViewModel { IsSegment: true } segment =>
                    _endpoint.Family is Kind.DirectMidiEvents or Kind.DirectMidiNotes or Kind.LogicalNotes
                    && segment.ObjectId == _endpoint.Owner,
                InstrumentWorkspaceViewModel instrument =>
                    _endpoint.Family == Kind.SubVoiceTimelineEvents && instrument.ObjectId == _endpoint.Instrument
                    && instrument.ActiveSubVoiceId == _endpoint.Owner,
                _ => false
            };
            if (!validOwner || !ReferenceEquals(Document, _session.Document)
                || !ReferenceEquals(Task, _session.ActiveForegroundTask)
                || !ReferenceEquals(_session.ActiveWorkspace, _workspace)
                || !_session.Workspaces.Contains(_workspace) || _workspace.Selection.Revision != _revision
                || editing && _session.IsPlaybackActive)
                throw new InvalidOperationException("The project, editor or selection changed during the clipboard operation.");
        }

        internal void Seal(bool editing)
        {
            Check(editing);
            Task.SealCancellationBeforePublication();
        }

        internal void Attach(StagedProjectEdit edit, PreparedWorkspaceSelectionProjection projection) =>
            _session._stagedWorkspaceSelectionProjections.Add(edit, new(_workspace.Selection, projection, _revision));

        internal ProjectEditExecution Execute(StagedProjectEdit edit)
        {
            Check(editing: true);
            try { return _session.ExecutePreparedPreservingWorkspaceSelection(edit, _workspace); }
            finally { Committed = edit.TransferredToHistory; }
        }
    }
}
