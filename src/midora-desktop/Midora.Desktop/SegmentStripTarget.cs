using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

// One immutable invocation, shared by the strip's menu, shortcuts, tools and dialogs.
// Never retain a page or a visual in a prepared edit or in history.
internal sealed record SegmentStripTarget(
    SegmentEditContext Context, TimelineRenderSnapshot Snapshot, long Revision,
    CompressedMidoraIdSet Ids, MidoraId? Primary, long Cursor)
{
    internal static SegmentStripTarget? Capture(SegmentStrip strip) =>
        strip is { IsPresented: true, Editing: { } context, Snapshot: { } snapshot, EditCursorTick: long cursor }
            ? new(context, snapshot, strip.Selection.Revision, strip.Selection.SharedIds, strip.Selection.Primary, cursor)
            : null;

    internal bool IsCurrent(WorkspaceViewModel? active, long? publication) =>
        active is TimelineWorkspaceViewModel { IsSegment: true, IsDisposed: false, IsPresentationSuspended: false } page
        && Context.Publication == publication && ReferenceEquals(page.Strip.Editing, Context)
        && ReferenceEquals(page.Strip.Snapshot, Snapshot) && page.Strip.Selection.Revision == Revision
        && page.Strip.EditCursorTick == Cursor;

    internal SegmentStripCut? AtCursor() =>
        Snapshot.TryGetStripInterior(Cursor, out var id) ? AtHit(id, Cursor) : null;

    internal SegmentStripCut? AtHit(MidoraId? hit, long? snapped) =>
        hit is { } id && snapped is long tick && Snapshot.TryGetSegmentWindow(id, out var window)
        && window.Start < tick && tick < window.End ? new(window, tick) : null;

    internal SegmentStripEditCommand Split(SegmentStripCut cut)
    {
        if (AtHit(cut.Window.SegmentId, cut.Tick) != cut) throw Stale();
        return new(this, Context.Midi
            ? ProjectDomainEditCommands.SplitMidiSegment(cut.Window.SegmentId, cut.Tick)
            : ProjectDomainEditCommands.SplitSegment(cut.Window.SegmentId, cut.Tick),
            StripEditResult.Created, cut);
    }

    internal SegmentStripEditCommand Duplicate()
    {
        if (Primary is not { } primary || !Ids.Contains(primary) || !Snapshot.TryGetSegmentWindow(primary, out var window))
            throw Stale();
        long target = Cursor == 0 ? window.End : Cursor;
        return new(this, Context.Midi
            ? ProjectDomainEditCommands.DuplicateMidiSegments(Ids, primary, Context.TrackId, target)
            : ProjectDomainEditCommands.DuplicateSegments(Ids, primary, Context.TrackId, target),
            StripEditResult.Created);
    }

    internal SegmentStripEditCommand Delete() =>
        new(this, ProjectDomainEditCommands.DeleteArrangementSegments(Ids), StripEditResult.Clear);

    internal ObjectPropertiesSelectionContext Properties =>
        new(TimelineWorkspaceMode.Arrangement, false, null, Ids);

    internal SegmentStripEditCommand? UpdateProperties(IReadOnlyDictionary<string, string> edits) =>
        edits.Count == 0 ? null : Wrap(ObjectPropertiesProjection.CreateDeferredMultiSelectionEdit(Properties, edits));

    internal SegmentStripEditCommand Wrap(IProjectEditCommand command) => new(this, command, StripEditResult.Keep);

    private static InvalidOperationException Stale() =>
        new("The Segment target is no longer available. No changes were applied.");
}

internal enum StripEditResult { Keep, Clear, Created }

internal readonly record struct SegmentStripCut(SegmentEditWindow Window, long Tick)
{
    internal string Caption => $"[{Window.Start}, {Window.End}) · Tick {Tick}";
}
