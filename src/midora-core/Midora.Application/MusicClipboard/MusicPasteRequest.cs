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
    private readonly MusicTimingMode? _mode;
    private int _started;

    internal MusicPasteRequest(ProjectDocumentSession document, MusicEndpoint target, MusicCurrent observed,
        long tick, bool playing = false, MidiValueTarget? templateLane = null,
        MusicTimingMode? mode = MusicTimingMode.PreserveBeats)
    {
        _revision = document.PublicationRevision;
        if (templateLane is { } lane)
        {
            MusicLane requested = MusicLane.From(lane);
            var field = MusicComponents.From(lane);
            if (target.Family != Kind.SubVoiceTimelineEvents || target.Lane is { } endpoint && endpoint != requested
                || target.Component != MusicComponent.None && target.Component != field)
                throw new InvalidOperationException("The selected event target does not match the SubVoice lane.");
            target = target with { Lane = requested, Component = target.PointDestination ? field : MusicComponent.None };
        }
        MusicTimelinePolicy.Paste(document, target, observed, tick, playing, mode).Require();
        _mode = mode;
        _document = document;
        _target = target;
        _templateLane = templateLane;
        _tick = tick;
        _observed = observed;
    }

    internal PreparedMusicPaste Prepare(MusicSlot slot, CancellationToken cancel = default,
        IProgress<TimelineEditPreparationProgress>? progress = null,
        Action<StagedProjectEdit, IProjectClipboardPasteCommand>? prepareSelection = null,
        Func<MusicParameterQuestion, MidoraId?>? chooseParameter = null,
        IReadOnlySet<MidoraId>? originalSelection = null,
        Func<MusicStructureQuestion, bool>? confirmStructure = null,
        Func<MusicArrangementQuestion, bool>? confirmArrangement = null,
        Func<MusicTimingReview, bool>? confirmTiming = null,
        Action<StagedProjectEdit, MusicPasteResult>? prepareRoots = null,
        Func<MusicPointQuestion, MusicPointPolicy?>? chooseValues = null,
        Func<MusicPointReview, bool>? confirmPoints = null, TimelineRemovalCapture? removals = null)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("This paste request has already been used.");
        using var scope = BulkEditPreparationContext.Enter(cancel, progress, project: _document.Project);
        scope.Token.ThrowIfCancellationRequested();
        CheckDestination();
        progress?.Report(new(TimelineEditPreparationPhase.ReadingSelection, 0, 0)
            { Detail = "Verifying music clipboard" });
        if (_target.StripTrack != default) slot.CheckStripSource(_observed, scope.Token).Require();
        using var data = ReadGeneration(slot, scope.Token);
        CheckDestination();
        if (_target.StripTrack != default &&
            data is not MusicStructureStaging { Arrangement: { Whole: false, Tracks: [{ Offset: 0 }] } })
            throw new InvalidOperationException(MusicArrangement.StripOnly);
        var allocation = (data as MusicMarkerStaging)?.Plan(_document.Project.NextStableId);
        MidoraId[]? roots = data is MusicEventStaging { Descriptor.Type: MusicType.ParameterLane }
            ? [new(_document.Project.NextStableId)] : null;
        if (data is MusicStructureStaging { Arrangement: { } bundle })
            roots = bundle.Whole ? new MidoraId[bundle.Tracks.Length] : null;
        else if (data is MusicStructureStaging && _target.Family != Kind.ValueCurveContent) roots = new MidoraId[1];
        var timing = data.Timing;
        using var capture = timing != null && data is MusicStructureStaging ? ClipboardCaptureScope.Enter() : null;
        var points = _target.PointDestination
            ? new MusicPointPaste(_document.Project, _target, _tick, data, scope, chooseValues) : null;
        if (points != null) CheckDestination();
        var command = points != null ? PointCommand(points) : data switch
        {
            MusicMarkerStaging markers => new PasteCommand(
                ProjectDomainEditCommands.PasteConductorEventsClipboard(markers, _tick, preserveMarkerText: true),
                new(Kind.ConductorEvents), new()),
            MusicStructureStaging { Arrangement: { } arrangement } => new PasteCommand(
                ProjectDomainEditCommands.PasteMusicArrangement(_document.Project,
                    timing?.Arrangement(arrangement, _document.Project, _target, scope) ?? arrangement, _target,
                    _observed.IsLocal(_document), _tick, roots, chooseParameter, confirmArrangement, scope, timing),
                new(_observed.Objects!.Value.Family, _target.Owner), new()),
            MusicStructureStaging structure => StructureCommand(
                timing?.Structure(structure.Root, scope,
                    ProjectDomainEditCommands.MusicStepDestinationEnabled(_document.Project, _target)) ?? structure.Root,
                roots, confirmStructure, timing),
            MusicEventStaging events => EventCommand(events, scope.Token, chooseParameter, originalSelection),
            MusicTimelineStaging timeline => Command(timeline, scope.Token),
            _ => throw new NotSupportedException()
        };
        scope.Token.ThrowIfCancellationRequested();
        CheckDestination();
        // A Segment conversion must be reviewed before building a detached
        // project root. Standalone edits use the actual collision survivor IDs.
        MusicTimingReview? review = data is MusicStructureStaging ? timing?.Snapshot() : null;
        if (review != null) Confirm(review);
        CheckStripGeneration(slot);
        double prepared = capture != null && timing!.Scale.Mode == MusicTimingMode.PreserveBeats ? 0.35 : 0.2;
        var edit = _document.PrepareEdit(command, scope.Token, scope.ProgressInRange(prepared, 0.97 - prepared), removals);
        try
        {
            removals?.Prepare(scope.Token);
            var result = MusicPasteResult.Resolve(edit, MusicCapability.Query(command.PasteTarget.Kind).Effect, roots);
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
            if (timing != null && review == null)
            {
                // Reduced TPQN and value policies share the same survivor set for
                // points. Only the point review can distinguish a drop from a merge.
                review = points == null ? timing.Review(data, result) : timing.Snapshot();
                Confirm(review);
            }
            var impact = points?.Review(result.Ids.Count);
            if (impact is { NeedsConfirmation: true })
            {
                scope.Token.ThrowIfCancellationRequested();
                CheckDestination();
                if (confirmPoints == null) throw new InvalidOperationException("Review the destination and point changes before pasting.");
                if (!confirmPoints(impact)) throw new OperationCanceledException("Point paste cancelled.", scope.Token);
                scope.Token.ThrowIfCancellationRequested();
                CheckDestination();
            }
            if (edit.PreparedSelection != null) prepareSelection?.Invoke(edit, command);
            else if (result.Effect != MusicPasteEffect.Unchanged) prepareRoots?.Invoke(edit, result);
            scope.Checkpoint(1, 1, TimelineEditPreparationPhase.Ready);
            CheckDestination();
            return new(_document, edit, result, timing == null ? (data as MusicTimelineStaging)?.NonzeroReleaseVelocitiesLost ?? 0 : 0,
                cancel, review, _target.StripTrack == default ? null : () => CheckStripGeneration(slot))
                { PointReview = impact };
        }
        catch { edit.Dispose(); throw; }

        void Confirm(MusicTimingReview summary)
        {
            if (!summary.NeedsConfirmation) return;
            scope.Token.ThrowIfCancellationRequested();
            CheckDestination();
            if (confirmTiming == null) throw new InvalidOperationException("Review timing and data losses before pasting.");
            if (!confirmTiming(summary)) throw new OperationCanceledException("Timing conversion cancelled.", scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            CheckDestination();
        }
    }

    private void CheckStripGeneration(MusicSlot slot)
    {
        if (_target.StripTrack != default && slot.Query() != _observed)
            throw new InvalidOperationException("The music clipboard changed. Retry paste.");
    }

    private MusicStaging ReadGeneration(MusicSlot slot, CancellationToken token)
    {
        using var read = slot.Acquire(_observed);
        return _observed.Objects?.Type switch
        {
            null => read.Stage(_document, _target, _tick, token, mode: _mode),
            MusicType.Marker => read.StageMarkers(_document, _target, _tick, token, mode: _mode),
            _ when _observed.Objects is { IsStructure: true } => read.StageStructure(_document, _target, _tick, token, mode: _mode),
            _ => read.StageEvents(_document, _target, _tick, token, mode: _mode)
        };
    }

    private void CheckDestination()
    {
        if (!_document.IsMusicRevision(_revision))
            throw new InvalidOperationException("The destination project changed. Nothing was pasted.");
    }

    private PasteCommand StructureCommand(MusicStructure root, MidoraId[]? roots, Func<MusicStructureQuestion, bool>? confirm,
        MusicProjection? timing)
    {
        var info = _observed.Objects!.Value;
        bool local = _observed.IsLocal(_document);
        if (root.Curve is { } curve)
        {
            return new(ProjectDomainEditCommands.PasteCurveValues(curve.Target, curve.Points,
                _target.Instrument, _target.Owner, _target.Curve, _tick, local ? curve.SourceEventInstrumentId : null),
                new(info.Family, _target.Instrument, _target.Owner, MidiTarget: curve.Target),
                new(OnlyEventPoints: true, MidiTarget: curve.Target));
        }
        var plan = ProjectDomainEditCommands.PlanMusicStructure(_document.Project, root, info, _target, local, confirm, timing);
        return new(ProjectDomainEditCommands.PasteMusicStructure(root, _target, plan, roots!),
            new(info.Family, _target.Instrument, _target.Owner), new());
    }

    private PasteCommand PointCommand(MusicPointPaste points)
    {
        var owner = _target.Owner;
        var kind = _target.Family;
        if (kind == Kind.LogicalParameterLaneContent)
            return new(ProjectDomainEditCommands.AppendBoundedLogicalParameterPoints(owner, _target.ParameterLane,
                points.ParameterValues(), points), new(kind, owner, _target.ParameterLane), new(OnlyEventPoints: true));
        if (kind == Kind.SubVoiceTimelineEvents)
            return new(ProjectDomainEditCommands.AppendBoundedTemplateEventPoints(_target.Instrument, owner,
                points.TemplateValues(), points), new(kind, _target.Instrument, owner, MidiTarget: _templateLane),
                new(OnlyEventPoints: true, MidiTarget: _templateLane));
        var lane = _target.Lane!.Value;
        var channel = MusicTimelineStaging.Channel(new(0, 0, 0, 0, lane.Shape, lane.Number, 0));
        return new(ProjectDomainEditCommands.PasteChannelPoints(owner, points),
            new(kind, owner, TargetIsDirectMidi: true),
            new(OnlyEventPoints: true, DirectMidiEventKind: channel.Kind, DirectMidiData1: lane.Number));
    }

    private PasteCommand EventCommand(MusicEventStaging events, CancellationToken token,
        Func<MusicParameterQuestion, MidoraId?>? chooseParameter, IReadOnlySet<MidoraId>? originalSelection)
    {
        var kind = events.Descriptor.Family;
        var owner = _target.Owner;
        switch (kind)
        {
            case Kind.ConductorEvents:
                return new(ProjectDomainEditCommands.PasteConductorEventsClipboard(events, _tick, preserveMarkerText: true),
                    new(kind), new());
            case Kind.DirectMidiEvents:
                var channels = events.Channels;
                return new(ProjectDomainEditCommands.PasteDirectMidiEventClipboard(channels, owner, _tick,
                    preserveRawNotes: events.Timing != null, projection: events.ReducedMidi),
                    new(kind, owner, TargetIsDirectMidi: true), ProjectObjectClipboard.DescribePasteSelection(
                        new DirectMidiEventClipboardData(channels), null, token));
            case Kind.OpaqueMidiEvents:
                return new(events.PasteOpaque(owner, _tick, token), new(kind, owner, TargetIsDirectMidi: true), new());
            case Kind.InstrumentChanges:
                var group = _target.GroupOwner;
                return new(ProjectDomainEditCommands.AppendInstrumentChanges(group, events.Changes(_tick, token), originalSelection),
                    new(kind, owner, group.InstrumentId, group.IsDirectMidi), new(OnlyEventPoints: true));
            case Kind.LogicalParameterLane:
            case Kind.LogicalParameterLaneContent:
                var bindings = new MusicParameterBindings(_observed.IsLocal(_document), chooseParameter);
                var parameter = bindings.Resolve(_document.Project, _target, events, token);
                if (kind == Kind.LogicalParameterLane)
                    return new(ProjectDomainEditCommands.PasteLogicalParameterLaneClipboard(
                        new(parameter, events.Points), owner, _tick), new(kind, owner), new());
                return new(ProjectDomainEditCommands.PasteLogicalParameterLaneContentClipboard(
                    new(parameter, events.Points), owner, _target.ParameterLane, _tick),
                    new(kind, owner, _target.ParameterLane), new(OnlyEventPoints: true));
            default: throw new NotSupportedException();
        }
    }

    private PasteCommand Command(MusicTimelineStaging data, CancellationToken cancel)
    {
        var kind = data.Descriptor.Family;
        var owner = _target.Owner;
        switch (_target.Family)
        {
            case Kind.DirectMidiNotes:
                return new(ProjectDomainEditCommands.PasteDirectMidiNoteClipboard(data.DirectNotes, owner, _tick, data.ReducedMidi),
                    new(kind, owner, TargetIsDirectMidi: true), new(OnlyNotes: true));
            case Kind.LogicalNotes:
                return new(ProjectDomainEditCommands.PasteLogicalNoteClipboard(data.LogicalNotes, owner, _tick),
                    new(kind, owner), new(OnlyNotes: true));
            case Kind.DirectMidiEvents:
                var events = data.DirectEvents;
                return new(ProjectDomainEditCommands.PasteDirectMidiEventClipboard(events, owner, _tick, projection: data.ReducedMidi),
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
    MusicPasteResult result, int nonzeroReleaseVelocitiesLost, CancellationToken cancellation, MusicTimingReview? timing = null,
    Action? verifyGeneration = null) : IDisposable
{
    private StagedProjectEdit? _edit = edit;
    // The last fresh read is the linearization point of this immutable paste.
    // Never hold the cross-process gate over dispatcher work or history commit.
    // UI callers preflight it on the task thread, direct callers check in Commit.
    private Action? _verifyGeneration = verifyGeneration;
    internal void VerifyPublication()
    {
        cancellation.ThrowIfCancellationRequested();
        _verifyGeneration?.Invoke();
        _verifyGeneration = null;
    }

    internal int NonzeroReleaseVelocitiesLost => nonzeroReleaseVelocitiesLost;
    internal MusicTimingReview? Timing => timing;
    internal MusicPointReview? PointReview { get; init; }
    internal MusicPasteEffect Effect => result.Effect;
    internal IReadOnlyList<MidoraId> ResultIds => _edit != null
        ? result.Ids : throw new ObjectDisposedException(nameof(PreparedMusicPaste));

    internal ProjectEditExecution Commit(ProjectDocumentSession? current,
        Func<StagedProjectEdit, ProjectEditExecution>? execute = null)
    {
        using var staged = Interlocked.Exchange(ref _edit, null)
            ?? throw new ObjectDisposedException(nameof(PreparedMusicPaste));
        VerifyPublication();
        if (!ReferenceEquals(document, current) || !document.IsMusicRevision(staged.ExpectedPublicationRevision))
            throw new InvalidOperationException("The destination project was closed or changed. Nothing was pasted.");
        return execute is null ? document.ExecutePrepared(staged) : execute(staged);
    }

    public void Dispose() => Interlocked.Exchange(ref _edit, null)?.Dispose();
}
