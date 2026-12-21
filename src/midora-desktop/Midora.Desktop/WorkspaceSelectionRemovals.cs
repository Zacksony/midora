using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;

namespace Midora.Desktop;

/// <summary>
/// Keep an existing selection, including unedited kinds and off-screen IDs.
/// This is not a result selection: an untouched occupant must never be added.
/// </summary>
internal sealed class WorkspaceSelectionRemovals : TimelineRemovalCapture
{
    private readonly WorkspaceSelection _selection;
    private WorkspaceSelectionRemovals[]? _siblings;
    private Dictionary<MidoraId, WorkspaceSelectionRemovals>? _byOwner;
    private CompressedMidoraIdSet _remaining;
    private CompressedMidoraIdSet.RemovalBuilder? _removed;
    private PreparedWorkspaceSelectionProjection? _projection;

    internal WorkspaceSelectionRemovals(WorkspaceSelection selection)
    {
        _selection = selection;
        Revision = selection.Revision;
        _remaining = selection.SharedIds;
    }

    // Each Segment has at most one open page. Only include pages whose
    // contents can actually change. An inactive page may still own a selection.
    internal static WorkspaceSelectionRemovals? ForStrip(SegmentStripEditCommand edit,
        WorkspaceViewModel[] pages)
    {
        WorkspaceSelectionRemovals? first = null;
        List<WorkspaceSelectionRemovals>? others = null;
        MidoraId firstOwner = default;
        foreach (var page in pages)
        {
            if (page is not TimelineWorkspaceViewModel { IsSegment: true, IsDisposed: false, ObjectId: { } id }
                || page.Selection.Ids.Count == 0 || !edit.AffectsMidiSelection(id)) continue;
            if (first is null)
            {
                first = new(page.Selection);
                firstOwner = id;
            }
            else
            {
                var item = new WorkspaceSelectionRemovals(page.Selection);
                (others ??= []).Add(item);
                (first._byOwner ??= new() { [firstOwner] = first }).Add(id, item);
            }
        }
        if (others is not null) first!._siblings = others.ToArray();
        return first;
    }

    private long Revision { get; }
    internal bool IsCurrent => _selection.Revision == Revision
        && (_siblings is null || _siblings.All(static item => item.IsCurrent));

    // Streaming receipts already know their owner. Avoid broadcasting every
    // discarded note to every open Segment when several are being transformed.
    protected override void Record(MidoraId owner, MidoraId id)
    {
        if (_byOwner is null) Remove(id);
        else if (_byOwner.TryGetValue(owner, out var target)) target.Remove(id);
    }

    private void Remove(MidoraId id) => (_removed ??= new(_remaining)).Remove(id);

    protected override void Record(MidoraId id)
    {
        Remove(id);
        if (_siblings is not null)
            foreach (var sibling in _siblings) sibling.Remove(id);
    }

    internal override void Prepare(CancellationToken cancellationToken)
    {
        if (_siblings is not null)
            foreach (var sibling in _siblings) sibling.Prepare(cancellationToken);
        if (_removed is null) return;
        if (_selection.Revision != Revision)
            throw new InvalidOperationException("The selection changed while the edit was being prepared.");
        // Large root swaps finish here on the planning thread. A small edit
        // can first discard invalid keys, then resolve occupied keys at Apply.
        var retained = _removed.Build(cancellationToken);
        _removed = null;
        if (ReferenceEquals(retained, _remaining)) return;
        _remaining = retained;
        _projection = _selection.PrepareRetained(retained);
    }

    internal override void Publish()
    {
        if (_projection is not null) _selection.AdoptPrepared(_projection);
        if (_siblings is not null)
            foreach (var sibling in _siblings) sibling.Publish();
    }
}
