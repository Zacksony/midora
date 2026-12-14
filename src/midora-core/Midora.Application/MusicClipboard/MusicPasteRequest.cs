using System.Runtime.Versioning;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.MusicClipboard;

/// <summary>Tick is already in the target's coordinate system. Change is the
/// version seen at invocation; only acquiring a lease pins the actual bytes.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MusicPasteRequest
{
    private readonly ProjectDocumentSession _document;
    private readonly long _revision;
    private readonly MusicEndpoint _target;
    private readonly long _tick;
    private readonly Guid _change;
    private readonly MidiValueTarget? _templateLane;
    private int _started;

    internal MusicPasteRequest(ProjectDocumentSession document, MusicEndpoint target, MusicCurrent observed,
        long tick, bool playing = false, MidiValueTarget? templateLane = null)
    {
        _revision = document.PublicationRevision;
        if (templateLane is { } lane)
        {
            MusicLane requested = MusicLane.From(lane);
            if (target.Family != Kind.SubVoiceTimelineEvents || target.Lane is { } endpoint && endpoint != requested)
                throw new InvalidOperationException("The selected event target does not match the SubVoice lane.");
            target = target with { Lane = requested };
        }
        MusicTimelinePolicy.Paste(document, target, observed, tick, playing).Require();
        _document = document;
        _target = target;
        _templateLane = templateLane;
        _tick = tick;
        _change = observed.Change;
    }

    internal PreparedMusicPaste Prepare(MusicSlot slot, CancellationToken cancel = default,
        IProgress<TimelineEditPreparationProgress>? progress = null,
        Action<StagedProjectEdit, IProjectClipboardPasteCommand>? prepareSelection = null)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("This paste request has already been used.");
        using var scope = BulkEditPreparationContext.Enter(cancel, progress, project: _document.Project);
        scope.Token.ThrowIfCancellationRequested();
        CheckDestination();
        progress?.Report(new(TimelineEditPreparationPhase.ReadingSelection, 0, 0)
            { Detail = "Verifying music clipboard" });
        using var data = ReadGeneration(slot, scope.Token);
        CheckDestination();
        var command = Command(data, scope.Token);
        var edit = _document.PrepareEdit(command, scope.Token, scope.ProgressInRange(0.2, 0.77));
        try
        {
            if (edit.PreparedSelection is null)
                throw new InvalidOperationException("The paste did not produce a selection.");
            prepareSelection?.Invoke(edit, command);
            scope.Checkpoint(1, 1, TimelineEditPreparationPhase.Ready);
            CheckDestination();
            return new(_document, edit, data.NonzeroReleaseVelocitiesLost, cancel);
        }
        catch { edit.Dispose(); throw; }
    }

    private MusicTimelineStaging ReadGeneration(MusicSlot slot, CancellationToken token)
    {
        using var read = slot.Acquire(_change);
        return read.Stage(_document, _target, _tick, token);
    }

    private void CheckDestination()
    {
        if (!_document.IsMusicRevision(_revision))
            throw new InvalidOperationException("The destination project changed. Nothing was pasted.");
    }

    private PasteCommand Command(MusicTimelineStaging data, CancellationToken cancel)
    {
        var kind = data.Descriptor.Family;
        var owner = _target.Owner;
        switch (_target.Family)
        {
            case Kind.DirectMidiNotes:
                return new(ProjectDomainEditCommands.PasteDirectMidiNoteClipboard(data.DirectNotes, owner, _tick),
                    new(kind, owner, TargetIsDirectMidi: true), new(OnlyNotes: true));
            case Kind.LogicalNotes:
                return new(ProjectDomainEditCommands.PasteLogicalNoteClipboard(data.LogicalNotes, owner, _tick),
                    new(kind, owner), new(OnlyNotes: true));
            case Kind.DirectMidiEvents:
                var events = data.DirectEvents;
                return new(ProjectDomainEditCommands.PasteDirectMidiEventClipboard(events, owner, _tick),
                    new(kind, owner, TargetIsDirectMidi: true), ProjectObjectClipboard.DescribePasteSelection(
                        new DirectMidiEventClipboardData(events), null, cancel));
            case Kind.SubVoiceTimelineEvents:
                var template = data.TemplateEvents;
                return new(ProjectDomainEditCommands.PasteTemplateValues(template, _target.Instrument, owner,
                    _tick, localSourceInstrument: null), new(kind, _target.Instrument, owner, MidiTarget: _templateLane),
                    ProjectObjectClipboard.DescribeTemplateSelection(template, _templateLane, cancel));
            default: throw new NotSupportedException();
        }
    }

    // Each supported append consumes its inputs completely during Prepare. Only
    // the resulting owner roots, collision deltas and actual survivor IDs escape.
    private sealed class PasteCommand(IProjectEditCommand append, ProjectClipboardPasteTarget target,
        ProjectClipboardPasteSelectionKinds selection) : IProjectClipboardPasteCommand
    {
        public string Name => append.Name;
        public ProjectClipboardPasteTarget PasteTarget => target;
        public ProjectClipboardPasteSelectionKinds GetPasteSelectionKinds(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return selection;
        }
        public IPreparedProjectEdit Prepare(MidoraProject project) => append.Prepare(project);
    }
}

internal sealed class PreparedMusicPaste(ProjectDocumentSession document, StagedProjectEdit edit,
    int nonzeroReleaseVelocitiesLost, CancellationToken cancellation) : IDisposable
{
    private StagedProjectEdit? _edit = edit;
    internal int NonzeroReleaseVelocitiesLost => nonzeroReleaseVelocitiesLost;
    internal IReadOnlyList<MidoraId> ResultIds => (_edit ??
        throw new ObjectDisposedException(nameof(PreparedMusicPaste))).PreparedSelection!.ResultSelectionIds;

    internal ProjectEditExecution Commit(ProjectDocumentSession? current,
        Func<StagedProjectEdit, ProjectEditExecution>? execute = null)
    {
        using var staged = Interlocked.Exchange(ref _edit, null)
            ?? throw new ObjectDisposedException(nameof(PreparedMusicPaste));
        cancellation.ThrowIfCancellationRequested();
        if (!ReferenceEquals(document, current) || !document.IsMusicRevision(staged.ExpectedPublicationRevision))
            throw new InvalidOperationException("The destination project was closed or changed. Nothing was pasted.");
        return execute is null ? document.ExecutePrepared(staged) : execute(staged);
    }

    public void Dispose() => Interlocked.Exchange(ref _edit, null)?.Dispose();
}
