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
    private readonly MusicCurrent _observed;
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
        _observed = observed;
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
        var allocation = (data as MusicMarkerStaging)?.Plan(_document.Project.NextStableId);
        var command = data switch
        {
            MusicMarkerStaging markers => new PasteCommand(
                ProjectDomainEditCommands.PasteConductorEventsClipboard(markers, _tick, preserveMarkerText: true),
                new(Kind.ConductorEvents), new()),
            MusicTimelineStaging timeline => Command(timeline, scope.Token),
            _ => throw new NotSupportedException()
        };
        var edit = _document.PrepareEdit(command, scope.Token, scope.ProgressInRange(0.2, 0.77));
        try
        {
            var result = MusicPasteResult.Resolve(edit, MusicCapability.Query(command.PasteTarget.Kind).Effect);
            if (allocation is { } plan)
            {
                int key = 0;
                foreach (var id in result.Ids)
                {
                    if ((key & 255) == 0) scope.Token.ThrowIfCancellationRequested();
                    if (id != plan.Resolve(++key)) throw new InvalidOperationException("Unexpected marker ID.");
                }
                if (key != ((MusicMarkerStaging)data).Count)
                    throw new InvalidOperationException("Incomplete marker selection.");
            }
            // A fully colliding timeline paste still projects its empty survivor
            // set, even though it publishes no edit and creates no history.
            if (edit.PreparedSelection != null) prepareSelection?.Invoke(edit, command);
            scope.Checkpoint(1, 1, TimelineEditPreparationPhase.Ready);
            CheckDestination();
            return new(_document, edit, result, (data as MusicTimelineStaging)?.NonzeroReleaseVelocitiesLost ?? 0, cancel);
        }
        catch { edit.Dispose(); throw; }
    }

    private MusicStaging ReadGeneration(MusicSlot slot, CancellationToken token)
    {
        using var read = slot.Acquire(_observed);
        return _target == MusicEndpoint.Markers
            ? read.StageMarkers(_document, _target, _tick, token)
            : read.Stage(_document, _target, _tick, token);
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

internal readonly record struct MusicPasteResult(MusicPasteEffect Effect, IReadOnlyList<MidoraId> Ids)
{
    internal static MusicPasteResult Resolve(StagedProjectEdit edit, MusicPasteEffect expected,
        IReadOnlyList<MidoraId>? roots = null)
    {
        var timeline = edit.PreparedSelection;
        if (expected == MusicPasteEffect.Survivors && timeline is null)
            throw new InvalidOperationException("The timeline paste did not produce a selection.");
        if (!edit.Prepared.HasChanges) return new(MusicPasteEffect.Unchanged, []);
        return expected switch
        {
            MusicPasteEffect.Survivors when roots is null => new(expected, timeline!.ResultSelectionIds),
            MusicPasteEffect.NewRoots when roots is { Count: > 0 } && timeline is null => new(expected, roots),
            MusicPasteEffect.RetainOwner when roots is { Count: 1 } && timeline is null => new(expected, roots),
            _ => throw new InvalidOperationException("The prepared edit does not match its music paste result.")
        };
    }
}

internal sealed class PreparedMusicPaste(ProjectDocumentSession document, StagedProjectEdit edit,
    MusicPasteResult result, int nonzeroReleaseVelocitiesLost, CancellationToken cancellation) : IDisposable
{
    private StagedProjectEdit? _edit = edit;
    internal int NonzeroReleaseVelocitiesLost => nonzeroReleaseVelocitiesLost;
    internal MusicPasteEffect Effect => result.Effect;
    internal IReadOnlyList<MidoraId> ResultIds => _edit != null
        ? result.Ids : throw new ObjectDisposedException(nameof(PreparedMusicPaste));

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
