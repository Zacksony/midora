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
    private CompressedMidoraIdSet _remaining;
    private CompressedMidoraIdSet.RemovalBuilder? _removed;
    private PreparedWorkspaceSelectionProjection? _projection;

    internal WorkspaceSelectionRemovals(WorkspaceSelection selection)
    {
        _selection = selection;
        Revision = selection.Revision;
        _remaining = selection.SharedIds;
    }

    internal long Revision { get; }

    protected override void Record(MidoraId id)
    {
        (_removed ??= new(_remaining)).Remove(id);
    }

    internal override void Prepare(CancellationToken cancellationToken)
    {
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
    }
}
