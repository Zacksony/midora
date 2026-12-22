using System.Collections.Frozen;
using System.Runtime.Versioning;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.MusicClipboard;

/// <summary>Capture on the owner thread. Neither preparation nor the Cut continuation
/// re-reads the current selection, even if another editor has since taken focus.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MusicCopyRequest
{
    private readonly ProjectDocumentSession _document;
    private readonly long _revision;
    private readonly MusicEndpoint _source;
    private readonly IReadOnlySet<MidoraId> _ids;
    private readonly bool _cut, _timelineOnly, _deletionConfirmed;
    private int _started;

    internal MusicCopyRequest(ProjectDocumentSession document, MusicEndpoint source,
        IReadOnlySet<MidoraId> ids, bool cut = false, bool playing = false, bool timelineOnly = false,
        bool deletionConfirmed = false)
    {
        // WorkspaceSelection.SharedIds is persistent. Never enumerate it on the UI thread.
        if (ids is not (ITimelineInMemoryIdSet or FrozenSet<MidoraId>))
            throw new ArgumentException("Capture an immutable timeline selection.", nameof(ids));
        _revision = document.PublicationRevision;
        MusicTimelinePolicy.Copy(document, source, ids.Count, cut, playing).Require();
        _document = document;
        _source = source;
        _ids = ids;
        _cut = cut;
        _deletionConfirmed = deletionConfirmed;
        _timelineOnly = timelineOnly;
    }

    private IProjectEditCommand Delete(Kind kind) => kind switch
    {
        Kind.ConductorEvents => ProjectDomainEditCommands.DeleteConductorEvents(_ids),
        Kind.InstrumentChanges => ProjectDomainEditCommands.EditInstrumentChanges(_source.GroupOwner, _ids,
            new(InstrumentChangeOperation.Delete)),
        Kind.OpaqueMidiEvents => ProjectDomainEditCommands.DeleteOpaqueMidiEvents(_source.Owner, _ids),
        Kind.LogicalParameterLane => ProjectDomainEditCommands.DeleteLogicalParameterLane(
            _source.Owner, _source.ParameterLane, deletionConfirmed: true),
        Kind.LogicalParameterLaneContent when _source.ParameterLane == default =>
            ProjectDomainEditCommands.DeleteTimelineObjects(new(ProjectTimelineOwnerKind.LogicalSegment, _source.Owner), _ids),
        Kind.LogicalParameterLaneContent => ProjectDomainEditCommands.DeleteLogicalParameterPoints(
            _source.Owner, _source.ParameterLane, _ids),
        Kind.LogicalNotes => ProjectDomainEditCommands.DeleteLogicalNotes(_source.Owner, _ids),
        Kind.DirectMidiNotes => ProjectDomainEditCommands.DeleteDirectMidiNotes(_source.Owner, _ids),
        Kind.DirectMidiEvents => ProjectDomainEditCommands.DeleteDirectMidiEvents(_source.Owner, _ids),
        Kind.SubVoiceTimelineEvents => ProjectDomainEditCommands.DeleteTemplateEvents(
            _source.Instrument, _source.Owner, _ids),
        _ when MusicCapability.Query(kind).Adapter == MusicAdapter.ArrangementV3 =>
            MusicArrangement.Delete(_document.Project, _source, _ids, _deletionConfirmed),
        _ when MusicCapability.Query(kind).Adapter == MusicAdapter.StructureV3 =>
            MusicStructures.Delete(_source, _ids, _deletionConfirmed),
        _ => throw new NotSupportedException()
    };

    private FrozenMusicPayload Capture(CancellationToken token, IProgress<TimelineEditPreparationProgress>? progress)
    {
        using var scope = BulkEditPreparationContext.Enter(token, progress, project: _document.Project);
        // The isolated C2 desktop must not Cut content it cannot paste before C3f.
        if (_timelineOnly) return FrozenMusic.Capture(_document, _source, _ids, token, progress, _cut);
        if (MusicCapability.Query(_source.Family).Adapter == MusicAdapter.ArrangementV3)
            return ProjectObjectClipboard.FreezeArrangement(_document, _revision, _source, _ids, scope);
        if (MusicCapability.Query(_source.Family).Adapter == MusicAdapter.StructureV3)
            return ProjectObjectClipboard.FreezeStructure(_document, _revision, _source, _ids, scope);
        var writer = new MusicEventWriter(_document, _revision, scope);
        var owner = _source.Resolve(_document.Project);
        switch (_source.Family)
        {
            case Kind.ConductorEvents: return writer.Conductor(_ids, _cut);
            case Kind.OpaqueMidiEvents: return writer.Opaque(owner.Midi!, _ids);
            case Kind.LogicalParameterLane: return writer.Parameter(_source, owner.Logical!, _ids);
            case Kind.LogicalParameterLaneContent: return writer.Series(_source, owner.Logical!, _ids);
            case Kind.InstrumentChanges: return writer.Changes(_source, _ids);
            case Kind.DirectMidiEvents:
            case Kind.SubVoiceTimelineEvents:
                var groups = owner.Midi?.InstrumentChanges ?? owner.Voice!.InstrumentChanges;
                if (groups.Count != 0 && InstrumentChangeSelectionQuery.EnumerateGroups(groups, _ids, token).Any())
                {
                    if (_source.Lane != null)
                        throw new InvalidOperationException("Copy the complete group from Instrument Changes.");
                    return writer.Changes(_source, _ids);
                }
                break;
        }
        return FrozenMusic.CaptureCore(_document, _source, _ids, token, progress, _cut, false, extended: true);
    }

    internal MusicCopyReceipt Publish(MusicSlot slot, CancellationToken cancel = default,
        IProgress<TimelineEditPreparationProgress>? progress = null,
        Action<StagedProjectEdit>? prepareDeletionSelection = null, Action? sealCancellation = null)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("This copy request has already been used.");
        using var scope = BulkEditPreparationContext.Enter(cancel, progress, project: _document.Project);
        scope.Token.ThrowIfCancellationRequested();
        CheckSource();
        progress?.Report(new(TimelineEditPreparationPhase.ResolvingSelection, 0, _ids.Count));
        var preparation = scope.ProgressInRange(0, _cut ? 0.4 : 0.8);
        using FrozenMusicPayload frozen = Capture(scope.Token, preparation);
        CheckSource();
        StagedProjectEdit? deletion = null;
        try
        {
            if (_cut)
            {
                progress?.Report(new TimelineEditPreparationProgress(TimelineEditPreparationPhase.Planning, 0, 0)
                    { Detail = "Preparing cut" }.InRange(0.4, 0));
                deletion = _document.PrepareEdit(Delete(frozen.Layout.Objects?.Family ?? _source.Family), scope.Token, scope.ProgressInRange(0.4, 0.4));
                if (!deletion.Prepared.HasChanges)
                    throw new InvalidOperationException("The selection cannot be removed.");
                prepareDeletionSelection?.Invoke(deletion);
            }
            CheckSource();
            progress?.Report(new TimelineEditPreparationProgress(TimelineEditPreparationPhase.WritingStorage, 0, 0)
                { Detail = "Publishing music clipboard" }.InRange(0.8, 0));
            var publication = slot.Publish(frozen, _document, scope.Token, sealCancellation);
            // Do not report progress, run a cancellation checkpoint or touch the slot
            // again between acknowledgement and the owner-thread continuation.
            var receipt = new MusicCopyReceipt(publication, _document, _revision, deletion, cancel);
            deletion = null;
            return receipt;
        }
        finally { deletion?.Dispose(); }
    }

    private void CheckSource()
    {
        if (!_document.IsMusicRevision(_revision))
            throw new InvalidOperationException("The source project changed. Nothing was copied.");
    }
}

/// <summary>Owner-thread continuation. Discarding this receipt never deletes source data.</summary>
internal sealed class MusicCopyReceipt(MusicPublication publication, ProjectDocumentSession source, long revision,
    StagedProjectEdit? deletion, CancellationToken cancellation) : IDisposable
{
    private StagedProjectEdit? _deletion = deletion;
    private int _finished;

    internal MusicPublication Complete(ProjectDocumentSession? current,
        Func<StagedProjectEdit, ProjectEditExecution>? execute = null)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0)
            throw new InvalidOperationException("This clipboard publication has already been handled.");
        using var edit = Interlocked.Exchange(ref _deletion, null);
        if (edit is null || publication.Outcome != MusicOutcome.Copied) return publication;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!ReferenceEquals(source, current) || !source.IsMusicRevision(revision))
                throw new InvalidOperationException("The source project was closed or changed after copying.");
            ProjectEditExecution result = execute is null ? source.ExecutePrepared(edit) : execute(edit);
            if (!result.Changed) throw new InvalidOperationException("Nothing was removed.");
            return publication with { Outcome = MusicOutcome.Cut };
        }
        catch (Exception ex)
        {
            // A refresh/observer failure after the document has taken ownership
            // is not a failed deletion. Keep the warning and the true outcome.
            return publication with
            {
                Outcome = edit.TransferredToHistory ? MusicOutcome.Cut : MusicOutcome.CopiedNotCut,
                Reason = ex
            };
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _finished, 1);
        Interlocked.Exchange(ref _deletion, null)?.Dispose();
    }
}
