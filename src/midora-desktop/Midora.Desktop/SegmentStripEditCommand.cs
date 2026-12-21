using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

/// <summary>
/// Frozen same-row input. Unlike ArrangementGestureEditCommand there is no
/// fallback to a different selected row, track conversion or primary selection.
/// Only the inner project command (not these snapshots) enters edit history.
/// </summary>
internal sealed class SegmentStripEditCommand : IProgressReportingProjectEditCommand
{
    private readonly SegmentEditContext _context;
    private readonly TimelineRenderSnapshot? _before;
    private readonly long _selectionRevision;
    private readonly SegmentDragPlan? _drag;
    private readonly long _rawDelta;
    private readonly long _start;
    private readonly long _length;
    private readonly MidoraId? _erase;
    private readonly SegmentStripTarget? _target;
    private readonly IProjectEditCommand? _operation;
    private readonly StripEditResult _result;
    private readonly SegmentStripCut? _cut;

    internal SegmentStripEditCommand(SegmentStripTarget target, IProjectEditCommand operation,
        StripEditResult result, SegmentStripCut? cut = null)
        : this(target.Context, target.Snapshot, target.Revision, 0, 0, null)
    {
        _target = target;
        _operation = operation;
        _result = result;
        _cut = cut;
    }

    internal SegmentStripEditCommand(SegmentDragPlan drag, long rawDelta)
    {
        _context = drag.Context;
        _before = drag.Source;
        _selectionRevision = drag.Selection?.Revision ?? -1;
        _drag = drag;
        _rawDelta = rawDelta;
    }

    private SegmentStripEditCommand(SegmentEditContext context, TimelineRenderSnapshot before,
        long selectionRevision, long start, long length, MidoraId? erase)
    {
        _context = context;
        _before = before;
        _selectionRevision = selectionRevision;
        _start = start;
        _length = length;
        _erase = erase;
    }

    internal static SegmentStripEditCommand? Create(SegmentEditContext context, TimelineRenderSnapshot source,
        long selectionRevision, long start, long requested)
    {
        source.GetSegmentPlacementInfo(0, start, out bool occupied, out long next);
        long length = SegmentEditWindow.AvailableLength(start, requested, next);
        return occupied || length == 0 ? null : new(context, source, selectionRevision, start, length, null);
    }

    internal static SegmentStripEditCommand? Erase(SegmentEditContext context, TimelineRenderSnapshot source,
        long selectionRevision, MidoraId target) => source.TryGetItem(target, out _)
        ? new(context, source, selectionRevision, 0, 0, target) : null;

    public string Name => _operation is not null ? _operation.Name : _erase.HasValue ? "Erase Segment" : _drag switch
    {
        null => "Create Segment",
        { Copy: true } => "Copy Segments",
        { Kind: TimelineItemEditKind.Move } => "Move Segments",
        _ => "Resize Segments"
    };

    internal bool ChangesMidiContent => _context.Midi && _target is not null
        && (_cut.HasValue || _result == StripEditResult.Keep);

    internal bool AffectsMidiSelection(MidoraId owner) =>
        _cut is { } split ? split.Window.SegmentId == owner : _target?.Ids.Contains(owner) == true;

    internal bool IsCurrent(WorkspaceViewModel? active, long? publication) =>
        _target is not null ? _target.IsCurrent(active, publication) :
        active is TimelineWorkspaceViewModel { IsSegment: true, IsDisposed: false, IsPresentationSuspended: false } page
        && publication == _context.Publication && ReferenceEquals(_context, page.Strip.Editing)
        && (_before is null || ReferenceEquals(_before, page.Strip.Snapshot)
            && _selectionRevision == page.Strip.Selection.Revision);

    public IPreparedProjectEdit Prepare(MidoraProject project) => Prepare(project, default, null);
    public IPreparedProjectEdit Prepare(MidoraProject project, CancellationToken token) => Prepare(project, token, null);

    public IPreparedProjectEdit Prepare(MidoraProject project, CancellationToken token,
        IProgress<TimelineEditPreparationProgress>? progress)
    {
        token.ThrowIfCancellationRequested();
        var anchor = _drag?.Anchor ?? _cut?.Window ?? _context.Owner;
        var trackId = _context.TrackId;
        bool midi = _context.Midi;
        var selected = _drag?.Selection?.IdSet ?? (_cut is null ? _target?.Ids : null);
        int found = 0;
        bool hasOwner = false, hasAnchor = false, hasErase = false;
        long next = long.MaxValue;
        foreach (var row in TrackWindows(project))
        {
            token.ThrowIfCancellationRequested();
            if (row.Id == _context.Owner.SegmentId) hasOwner = true;
            if (row.Id == anchor.SegmentId)
                hasAnchor = row.Start == anchor.Start && row.Offset == anchor.Offset && row.Length == anchor.Length;
            if (row.Start > anchor.Start) next = Math.Min(next, row.Start);
            if (row.Id == _erase) hasErase = true;
            if (selected?.Contains(row.Id) == true)
            {
                if (!_before!.TryGetSegmentWindow(row.Id, out var old)
                    || old.Start != row.Start || old.Length != row.Length || old.Offset != row.Offset)
                    throw StaleTarget();
                found++;
            }
        }
        if (!hasOwner || !hasAnchor || next != anchor.NextStart || _erase.HasValue && !hasErase
            || selected is not null && found != selected.Count)
            throw StaleTarget();

        IProjectEditCommand command;
        if (_operation is not null)
            command = _operation;
        else if (_erase is { } target)
            command = midi ? ProjectDomainEditCommands.DeleteMidiSegments([target])
                : ProjectDomainEditCommands.DeleteSegments([target]);
        else if (_drag is null)
            command = midi ? ProjectDomainEditCommands.CreateMidiSegment(trackId, _start, _length)
                : ProjectDomainEditCommands.CreateSegment(trackId, _start, _length);
        else
        {
            var edit = _drag.Resolve(_rawDelta);
            if (!edit.IsValid || edit.Delta == 0)
                throw new InvalidOperationException("The Segment gesture has no valid destination.");
            IReadOnlyCollection<MidoraId> ids = selected is null ? [anchor.SegmentId] : selected;
            command = ArrangementGestureEditCommand.ForOneKind(ids, midi, anchor.SegmentId, anchor.Start,
                trackId, _drag.Kind, _drag.Copy, edit.Delta, _drag.Grid.Step);
        }
        return ArrangementGestureEditCommand.PrepareInner(command, project, token, progress);
    }

    private static InvalidOperationException StaleTarget() =>
        new("The track or Segment selection changed. No changes were applied.");

    private IEnumerable<(MidoraId Id, long Start, long Offset, long Length)> TrackWindows(MidoraProject project)
    {
        if (_context.Midi)
        {
            var track = project.PureMidiTracks.Find(t => t.Id == _context.TrackId) ?? throw StaleTarget();
            foreach (var item in track.Segments)
                yield return (item.Id, item.ProjectStartTick, item.ContentOffsetTick, item.LengthTicks);
        }
        else
        {
            var track = project.Tracks.Find(t => t.Id == _context.TrackId) ?? throw StaleTarget();
            foreach (var item in track.Segments)
                yield return (item.Id, item.ProjectStartTick, item.ContentOffsetTick, item.LengthTicks);
        }
    }

    internal void PublishResult(MidoraProject project, SegmentStrip strip)
    {
        if (_before is null || !strip.IsPresented) return;
        if (_erase.HasValue || _result == StripEditResult.Clear) { strip.Deselect(); return; }
        if (_drag is not null && !_drag.Copy || _operation is not null && _result == StripEditResult.Keep) return;
        // A copy can allocate thousands of child identities. Resolve only new
        // roots in this row, before the history layer captures its after-state.
        var builder = CompressedMidoraIdSet.CreateBuilder();
        MidoraId? first = null;
        foreach (var row in TrackWindows(project))
        {
            if (_before.TryGetItem(row.Id, out _)) continue;
            if (_cut is { } cut && row.Start != cut.Tick) continue;
            first ??= row.Id;
            builder.Add(row.Id);
        }
        strip.SelectCreated(builder.Build(), first, _before);
    }
}
