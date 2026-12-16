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
    private readonly bool _cut;
    private int _started;

    internal MusicCopyRequest(ProjectDocumentSession document, MusicEndpoint source,
        IReadOnlySet<MidoraId> ids, bool cut = false, bool playing = false)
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
    }

    private IProjectEditCommand Delete() => _source.Family switch
    {
        Kind.ConductorEvents => ProjectDomainEditCommands.DeleteConductorEvents(_ids),
        Kind.LogicalNotes => ProjectDomainEditCommands.DeleteLogicalNotes(_source.Owner, _ids),
        Kind.DirectMidiNotes => ProjectDomainEditCommands.DeleteDirectMidiNotes(_source.Owner, _ids),
        Kind.DirectMidiEvents => ProjectDomainEditCommands.DeleteDirectMidiEvents(_source.Owner, _ids),
        Kind.SubVoiceTimelineEvents => ProjectDomainEditCommands.DeleteTemplateEvents(
            _source.Instrument, _source.Owner, _ids),
        _ => throw new NotSupportedException()
    };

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
        using FrozenMusicPayload frozen = _source == MusicEndpoint.Markers
            ? FrozenMarkers.Capture(_document, _ids, scope.Token, preparation)
            : FrozenMusic.Capture(_document, _source, _ids, scope.Token, preparation, _cut);
        CheckSource();
        StagedProjectEdit? deletion = null;
        try
        {
            if (_cut)
            {
                progress?.Report(new TimelineEditPreparationProgress(TimelineEditPreparationPhase.Planning, 0, 0)
                    { Detail = "Preparing cut" }.InRange(0.4, 0));
                deletion = _document.PrepareEdit(Delete(), scope.Token, scope.ProgressInRange(0.4, 0.4));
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
