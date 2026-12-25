using Midora.Domain;

namespace Midora.Desktop;

public sealed partial class DesktopSessionController
{
    // One live editor owns the loop, even while that editor is suspended.
    // Neither this record nor the current projection belongs to presentation persistence.
    private sealed record TimelineLoop(TimelineWorkspaceViewModel Owner, TickRange Anchor, TickRange Range);

    public bool IsLoopEnabled => _context?.Loop is not null;
    public bool CanToggleLoop => !IsForegroundTaskRunning && !InTransportTransition && (IsLoopEnabled
        || ActiveWorkspace is TimelineWorkspaceViewModel owner && SelectionLoop(owner) is not null);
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
        if (IsForegroundTaskRunning || InTransportTransition) return;
        if (!enabled) { ApplyLoop(null); return; }
        if (ActiveWorkspace is not TimelineWorkspaceViewModel owner || SelectionLoop(owner) is not { } loop)
            throw new InvalidOperationException("Select a non-empty range inside the active timeline first.");
        ApplyLoop(loop);
    }

    private void OnTimeRangeCommitted(TimelineWorkspaceViewModel owner)
    {
        if (IsForegroundTaskRunning || InTransportTransition || owner.IsDisposed || !Workspaces.Contains(owner)) return;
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
        if (_context is not { } context || InTransportTransition) return;
        // Validation and accepting the loop are synchronous. Only a running
        // transport may need to drain and restart after the range is accepted.
        Task restart = context.Playback?.SetLoopAsync(loop?.Range) ?? Task.CompletedTask;
        context.Loop = context.Playback is { LoopRange: null } ? null : loop;
        NotifyLoop();
        if (!restart.IsCompletedSuccessfully) _ = ObserveLoopRestartAsync(context, restart);
    }

    private async Task ObserveLoopRestartAsync(ProjectContext context, Task restart)
    {
        try { await restart; }
        catch (OperationCanceledException) { } // Stopped during re-preparation.
        catch (Exception ex)
        {
            if (ReferenceEquals(context, _context))
                SetStatusMessage($"Restart loop: {ex.Message}", isError: true);
        }
    }

    private void NotifyLoop()
    {
        Raise(nameof(IsLoopEnabled));
        Raise(nameof(CanToggleLoop));
        Raise(nameof(LoopToolTip));
    }
}
