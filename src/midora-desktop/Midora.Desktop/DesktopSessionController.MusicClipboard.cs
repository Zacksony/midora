using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

internal sealed record MusicPrompts(Func<MusicParameterQuestion, MidoraId?> Parameter,
    Func<MusicStructureQuestion, bool> Structure, Func<MusicArrangementQuestion, bool> Arrangement,
    Func<MusicTimingReview, bool> Timing, Action<MusicTimingReview>? Summary = null,
    Func<MusicPointQuestion, MusicPointPolicy?>? Values = null, Func<MusicPointReview, bool>? ConfirmPoints = null,
    Action<MusicPointReview>? PointSummary = null, Func<int, bool>? ConfirmHidden = null);

public sealed partial class DesktopSessionController
{
    private bool _retainMusicRootSelection;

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
        IProgress<TimelineEditPreparationProgress>? progress = null, MidoraId? single = null,
        bool deletionConfirmed = false, Func<bool>? validate = null, MusicCommandContext? origin = null)
    {
        var owner = new MusicEditor(this, workspace, source, validate, origin);
        if (owner.IsStrip && (single.HasValue || partition != null || source.Owner != owner.StripTarget!.Primary))
            throw new InvalidOperationException(MusicCommandContext.Changed);
        if (origin is { Place: MusicCommandContext.Site.Header } && single != source.Owner)
            throw new InvalidOperationException(MusicCommandContext.Changed);
        bool notes = source.Family is Kind.DirectMidiNotes or Kind.LogicalNotes
            || source.Lane is { Shape: MusicShape.TemplateNote };
        bool groups = source.Family == Kind.InstrumentChanges;
        var selected = single.HasValue ? CompressedMidoraIdSet.Create([single.Value])
            : partition is null ? owner.Ids : groups ? partition.InstrumentMembers : notes ? partition.Notes : partition.Events;
        if (partition is not null && (!ReferenceEquals(partition.AllIds, owner.Ids)
            || partition.Owner.OwnerId != source.Owner
            || partition.Owner.EventInstrumentId.GetValueOrDefault() != source.Instrument))
            throw new InvalidOperationException("The selection changed after opening the menu.");
        var request = new MusicCopyRequest(owner.Document, source, selected, cut, IsPlaybackActive, deletionConfirmed: deletionConfirmed);
        var token = owner.Task.CancellationToken;
        using var receipt = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return request.Publish(slot, token, progress, edit =>
            {
                if (owner.IsStrip || source.Family is Kind.LogicalTrack or Kind.PureMidiTrack or Kind.EventInstrument)
                {
                    owner.AttachRoots(edit, [], token);
                    return;
                }
                // Small deletions may have no typed result; the survivors here
                // are exactly the unoperated portion of the frozen selection.
                var retained = partition == null ? CompressedMidoraIdSet.Empty : partition.AllIds.Except(selected);
                bool homogeneous = partition is { InstrumentMembers.Count: 0, Hidden.Count: 0 } && retained.Count != 0;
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
        if (outcome.Outcome == MusicOutcome.Cut && !owner.IsTrack && !owner.IsStrip)
        {
            try { RefreshWorkspaceSelection(workspace); }
            catch (Exception ex) { return outcome with { Reason = ex }; }
        }
        return outcome;
    }

    internal async Task<ProjectEditExecution> PasteMusicAsync(MusicSlot slot, WorkspaceViewModel workspace,
        MusicEndpoint target, MusicCurrent observed, long? pasteHereTick = null,
        MidiValueTarget? templateLane = null, IProgress<TimelineEditPreparationProgress>? progress = null,
        Func<int, bool>? confirmLoss = null, MusicTimingMode mode = MusicTimingMode.PreserveBeats,
        MusicPrompts? prompts = null, Func<bool>? validate = null, MusicCommandContext? origin = null)
    {
        var owner = new MusicEditor(this, workspace, target, validate, origin);
        if (owner.IsStrip && (target != origin!.Value.Fixed || pasteHereTick != origin.Value.Tick))
            throw new InvalidOperationException(MusicCommandContext.Changed);
        var request = new MusicPasteRequest(owner.Document, target, observed,
            MusicPasteTick(workspace, pasteHereTick), IsPlaybackActive, templateLane, mode);
        var token = owner.Task.CancellationToken;
        FilteredListEdit? filtered = null;
        var before = owner.Ids;
        if (origin is { FilterVersion: > 0 } list && target.Owner != default && list.Owner.OwnerId == target.Owner)
        {
            if (workspace.ObjectList.Source?.View is not { Current: true } view || view.FilterVersion != list.FilterVersion)
                throw new InvalidOperationException(MusicCommandContext.Changed);
            await view.PrepareAsync(token);
            before = await view.IntersectAsync(owner.Ids, token);
            filtered = new(view, CompressedMidoraIdSet.Empty, owner.Ids.Except(before));
            owner.Check(true);
            filtered.Validate();
        }
        T Review<T>(Func<T> ask, Func<T, bool> accepted)
        {
            T OnEditor()
            {
                token.ThrowIfCancellationRequested();
                owner.Check(true);
                using var suspended = owner.Task.SuspendForConfirmation();
                var answer = ask();
                owner.Check(true);
                if (!accepted(answer)) owner.Task.RequestCancel();
                token.ThrowIfCancellationRequested();
                return answer;
            }
            return _uiDispatcher is null || _uiDispatcher.CheckAccess() ? OnEditor() : _uiDispatcher.Invoke(OnEditor);
        }
        using var paste = await Task.Run(() => request.Prepare(slot, token, progress, (edit, command) =>
        {
            if (owner.IsStrip)
            {
                owner.AttachStrip(edit, edit.PreparedSelection!.ResultSelectionIds, token);
                return;
            }
            var projection = filtered is { Remaining.Count: > 0 }
                ? TimelineObjectSelection.MergeResult(workspace.Selection, edit.PreparedSelection!.ResultSelectionIds,
                    filtered.Remaining, token)
                : ClipboardSelectionProjection.Prepare(owner.Document.Project, command,
                    edit.PreparedSelection!.ResultSelectionIds, workspace.Selection, token);
            owner.Attach(edit, projection);
        }, chooseParameter: prompts == null ? null : question => Review(() => prompts.Parameter(question), value => value.HasValue),
            originalSelection: target.Family == Kind.InstrumentChanges ? before : null,
            confirmStructure: prompts == null ? null : question => Review(() => prompts.Structure(question), ok => ok),
            confirmArrangement: prompts == null ? null : question => Review(() => prompts.Arrangement(question), ok => ok),
            confirmTiming: prompts == null ? null : question => Review(() => prompts.Timing(question), ok => ok),
            prepareRoots: (edit, result) => owner.AttachRoots(edit, result.Ids, token),
            chooseValues: prompts?.Values is not { } choose ? null : q => Review(() => choose(q), value => value.HasValue),
            confirmPoints: prompts?.ConfirmPoints is not { } confirm ? null : q => Review(() => confirm(
                filtered is { HiddenReplacements: > 0 } ? q with
                { Warning = $"{q.Warning}\n{filtered.HiddenReplacements:N0} replacement(s) are hidden by the List filter.".Trim() } : q), ok => ok),
            removals: filtered), token);
        token.ThrowIfCancellationRequested();
        if (filtered is { HiddenReplacements: > 0 } && paste.PointReview?.NeedsConfirmation != true)
        {
            if (prompts?.ConfirmHidden is not { } ask) throw new InvalidOperationException("Review hidden events before pasting.");
            Review(() => ask(filtered.HiddenReplacements), ok => ok);
        }
        filtered?.Validate();
        if (paste.Timing is { } timing) prompts?.Summary?.Invoke(timing);
        if (paste.PointReview is { } points) prompts?.PointSummary?.Invoke(points);
        if (paste.NonzeroReleaseVelocitiesLost > 0 && confirmLoss is not null)
            Review(() => confirmLoss(paste.NonzeroReleaseVelocitiesLost), ok => ok);
        if (owner.IsStrip) await Task.Run(paste.VerifyPublication, token);
        owner.Seal(editing: true);
        try
        {
            owner.Task.Report("Committing music…", 0.98);
            var result = paste.Commit(Document, owner.Execute);
            owner.Task.Report("Refreshing editor…", 0.99);
            if (!owner.IsTrack && !owner.IsStrip) RefreshWorkspaceSelection(workspace);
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

        private readonly Func<bool>? _validate;
        private readonly MusicCommandContext? _origin;
        internal bool IsTrack => _endpoint.Family is Kind.LogicalTrack or Kind.PureMidiTrack;
        internal SegmentStripTarget? StripTarget { get; }
        internal bool IsStrip => StripTarget != null;
        internal MusicEditor(DesktopSessionController session, WorkspaceViewModel workspace, MusicEndpoint endpoint,
            Func<bool>? validate, MusicCommandContext? origin)
        {
            _origin = origin;
            _validate = validate;
            _session = session;
            _session._retainMusicRootSelection = true;
            _workspace = workspace;
            _endpoint = endpoint;
            Document = session.Document ?? throw new InvalidOperationException("No project is open.");
            Task = session.ActiveForegroundTask ?? throw new InvalidOperationException("Missing clipboard task.");
            if (endpoint.StripTrack != default || origin is { Place: MusicCommandContext.Site.SegmentStrip })
            {
                if (workspace is not TimelineWorkspaceViewModel { IsSegment: true } page ||
                    origin is not { Place: MusicCommandContext.Site.SegmentStrip } strip ||
                    (endpoint with { Owner = strip.Fixed.Owner }) != strip.Fixed ||
                    SegmentStripTarget.Capture(page.Strip) is not { } invocation)
                    throw new InvalidOperationException(MusicCommandContext.Changed);
                StripTarget = invocation;
            }
            Ids = StripTarget?.Ids ?? workspace.Selection.SharedIds;
            _revision = StripTarget?.Revision ?? workspace.Selection.Revision;
            Check(editing: false);
        }

        internal void Check(bool editing)
        {
            bool validOwner = StripTarget is { } strip
                ? strip.IsCurrent(_workspace, Document.PublicationRevision) && _origin!.Value.Matches(Document, _workspace)
                : _workspace switch
            {
                TimelineWorkspaceViewModel { IsSegment: true, ShowTracks: true } when IsTrack =>
                    _validate != null && _origin is { Place: MusicCommandContext.Site.Header } header &&
                    header.Fixed == _endpoint && header.Matches(Document, _workspace),
                TimelineWorkspaceViewModel { IsArrangement: true } =>
                    _endpoint.Family is Kind.Segments or Kind.MidiSegments or Kind.ArrangementSegments
                        or Kind.LogicalTrack or Kind.PureMidiTrack or Kind.EventInstrument,
                LibraryWorkspaceViewModel => _endpoint.Family == Kind.EventInstrument,
                TimelineWorkspaceViewModel { IsConductor: true } => _endpoint == MusicEndpoint.Conductor,
                TimelineWorkspaceViewModel { IsSegment: true } segment =>
                    _endpoint.Family is Kind.DirectMidiEvents or Kind.DirectMidiNotes or Kind.LogicalNotes
                        or Kind.InstrumentChanges or Kind.LogicalParameterLane or Kind.LogicalParameterLaneContent or Kind.OpaqueMidiEvents
                    && segment.ObjectId == _endpoint.Owner && _endpoint.Instrument == default,
                InstrumentWorkspaceViewModel instrument => instrument.ObjectId == _endpoint.Instrument
                    && (_endpoint.Family is Kind.SubVoiceTimelineEvents or Kind.InstrumentChanges or Kind.ValueCurveContent
                        ? instrument.ActiveSubVoiceId == _endpoint.Owner
                        : MusicCapability.Query(_endpoint.Family).Adapter == MusicAdapter.StructureV3),
                _ => false
            };
            if (!validOwner || _validate?.Invoke() == false || !ReferenceEquals(Document, _session.Document)
                || !ReferenceEquals(Task, _session.ActiveForegroundTask)
                || !ReferenceEquals(_session.ActiveWorkspace, _workspace)
                || !_session.Workspaces.Contains(_workspace) || !IsStrip && _workspace.Selection.Revision != _revision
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

        internal void AttachStrip(StagedProjectEdit edit, IEnumerable<MidoraId> roots, CancellationToken token)
        {
            var builder = CompressedMidoraIdSet.CreateBuilder();
            MidoraId? first = null;
            int count = 0;
            foreach (var root in roots)
            {
                if ((count++ & 255) == 0) token.ThrowIfCancellationRequested();
                first ??= root;
                builder.Add(root);
            }
            var ids = builder.Build();
            var page = (TimelineWorkspaceViewModel)_workspace;
            var before = StripTarget!.Snapshot;
            _session._stagedWorkspaceSelectionProjections.Add(edit, new(null, null, SelectRoot: () =>
            {
                if (page.IsDisposed || !ReferenceEquals(_session.ActiveWorkspace, page) || !page.Strip.IsPresented) return;
                if (ids.Count == 0) page.Strip.Deselect();
                else page.Strip.SelectCreated(ids, first, before);
            }));
        }

        internal void AttachRoots(StagedProjectEdit edit, IReadOnlyList<MidoraId> roots, CancellationToken token)
        {
            if (IsStrip)
            {
                AttachStrip(edit, roots, token);
                return;
            }
            // Track headers and the browser are independent selections, never
            // insert their IDs into the set of selected Arrangement Segments.
            bool header = _endpoint.Family is Kind.LogicalTrack or Kind.PureMidiTrack;
            if (!header && _endpoint.Family != Kind.EventInstrument)
            {
                Attach(edit, _workspace.Selection.PrepareProjection(roots, null, null, token));
                return;
            }
            MidoraId? id = roots.Count == 0 ? null : roots[0];
            _session._stagedWorkspaceSelectionProjections.Add(edit, new(_workspace.Selection, null, _revision, () =>
            {
                if (_workspace is TimelineWorkspaceViewModel arrangement)
                {
                    if (header)
                    {
                        var editor = _session.Workspaces.OfType<TimelineWorkspaceViewModel>().First(w => w.IsArrangement);
                        editor.SelectedArrangementTrackId = id;
                        editor.IsConductorTrackSelected = false;
                    }
                    else arrangement.SelectedBrowserInstrumentId = id;
                }
                else if (_workspace is LibraryWorkspaceViewModel library)
                    library.SelectedInstrument = library.Instruments.FirstOrDefault(i => i.Id == id);
            }));
        }

        internal ProjectEditExecution Execute(StagedProjectEdit edit)
        {
            Check(editing: true);
            try { return _session.ExecutePreparedPreservingWorkspaceSelection(edit, _workspace); }
            finally { Committed = edit.TransferredToHistory; }
        }
    }
}
