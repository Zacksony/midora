using Midora.Domain;

namespace Midora.Desktop;

public sealed partial class DesktopSessionController
{
    // One live editor owns the loop, even while that editor is suspended.
    // Neither this record nor the current projection belongs to presentation persistence.
    private sealed record TimelineLoop(TimelineWorkspaceViewModel Owner, TickRange Anchor, TickRange Range);

    public bool IsLoopEnabled => _context?.Loop is not null;
    public bool CanToggleLoop => IsLoopEnabled || ActiveWorkspace is TimelineWorkspaceViewModel owner
        && SelectionLoop(owner) is not null;
    public string LoopToolTip => _context?.Loop is { } loop
        ? $"Loop: {loop.Owner.Header} · Project ticks [{loop.Range.StartTick}, {loop.Range.EndTick})"
        : "Loop Time Range";
    internal TickRange? ProjectLoopRange => _context?.Loop?.Range;

    private TimelineLoop? SelectionLoop(TimelineWorkspaceViewModel owner)
    {
        if (Project is not { } project || owner.TimeRangeStartTick is not long start
            || owner.TimeRangeEndTick is not long end || !Workspaces.Contains(owner)) return null;
        TickRange anchor = new(start, end);
        return owner.ProjectRange(project, anchor) is { } range ? new(owner, anchor, range) : null;
    }

    internal void SetLoopEnabled(bool enabled)
    {
        if (!enabled) { ApplyLoop(null); return; }
        if (ActiveWorkspace is not TimelineWorkspaceViewModel owner || SelectionLoop(owner) is not { } loop)
            throw new InvalidOperationException("Select a non-empty range inside the active timeline first.");
        ApplyLoop(loop);
    }

    private void OnTimeRangeCommitted(TimelineWorkspaceViewModel owner)
    {
        if (owner.IsDisposed || !Workspaces.Contains(owner)) return;
        if (_context?.Loop is { } loop)
        {
            if (ReferenceEquals(ActiveWorkspace, owner) && SelectionLoop(owner) is { } next)
                ApplyLoop(next);
            else if (ReferenceEquals(loop.Owner, owner))
                ApplyLoop(null);
        }
        else if (ReferenceEquals(ActiveWorkspace, owner)) Raise(nameof(CanToggleLoop));
    }

    private void ReprojectLoop()
    {
        if (_context?.Loop is not { } loop || Project is not { } project) return;
        TickRange? range = loop.Owner.ProjectRange(project, loop.Anchor);
        if (range != loop.Range)
            ApplyLoop(range is { } valid ? loop with { Range = valid } : null);
    }

    private void ApplyLoop(TimelineLoop? loop)
    {
        if (_context is not { } context) return;
        context.Loop = loop;
        // SetLoop accepts the range before a possible cold restart. Even if the
        // backend then fails, the button must still reflect the accepted range.
        try { context.Playback?.SetLoop(loop?.Range); }
        finally { NotifyLoop(); }
    }

    private void NotifyLoop()
    {
        Raise(nameof(IsLoopEnabled));
        Raise(nameof(CanToggleLoop));
        Raise(nameof(LoopToolTip));
    }
}
