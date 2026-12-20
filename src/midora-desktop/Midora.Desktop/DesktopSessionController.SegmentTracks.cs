using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

public sealed partial class DesktopSessionController
{
    private TrackHeaderState _trackHeaders = new();

    internal readonly record struct SegmentDestination(MidoraId Id, long? LocalTick);

    // Track storage order need not be chronological. Only examine interval metadata.
    internal static SegmentDestination? FindTrackDestination(MidoraProject project, MidoraId track, long tick)
    {
        if (tick < 0) return null;
        SegmentDestination? best = null;
        long distance = long.MaxValue;
        bool preceding = false;
        bool Consider(MidoraId id, long start, long length, long offset)
        {
            if (start < 0 || offset < 0 || length <= 0 || length > long.MaxValue - start
                || length > long.MaxValue - offset) return false;
            long end = start + length;
            if (tick >= start && tick < end)
            {
                best = new(id, offset + (tick - start));
                return true;
            }
            bool before = end <= tick;
            long gap = before ? tick - end : start - tick;
            if (best is null || gap < distance || gap == distance && before && !preceding)
            {
                distance = gap;
                preceding = before;
                best = new(id, null);
            }
            return false;
        }

        foreach (var logical in project.Tracks)
        {
            if (logical.Id != track) continue;
            foreach (var segment in logical.Segments)
                if (Consider(segment.Id, segment.ProjectStartTick, segment.LengthTicks, segment.ContentOffsetTick)) break;
            return best;
        }
        foreach (var midi in project.PureMidiTracks)
        {
            if (midi.Id != track) continue;
            foreach (var segment in midi.Segments)
                if (Consider(segment.Id, segment.ProjectStartTick, segment.LengthTicks, segment.ContentOffsetTick)) break;
            return best;
        }
        return best;
    }

    internal TimelineWorkspaceViewModel? NavigateFromTracks(TimelineWorkspaceViewModel source, MidoraId track)
    {
        if (!ReferenceEquals(source, ActiveWorkspace) || !source.IsSegment || source.IsDisposed
            || Project is not { } project || source.ObjectId is not MidoraId segmentId) return null;
        long? start = ProjectSegmentIndex.FindLogical(project, segmentId)?.Segment.ProjectStartTick
            ?? ProjectSegmentIndex.FindMidi(project, segmentId)?.Segment.ProjectStartTick;
        if (start is null) return null;
        long tick = source.EditCursorTick is { } local ? source.ToProjectTick(project, local)
            : Workspaces.OfType<TimelineWorkspaceViewModel>().FirstOrDefault(w => w.IsArrangement)?.EditCursorTick
                ?? start.Value;
        if (FindTrackDestination(project, track, tick) is not { } result) return null;
        return ActivateSegmentDestination(source, track, result, SegmentReveal.Tracks);
    }

    internal TimelineWorkspaceViewModel? NavigateFromStrip(TimelineWorkspaceViewModel source,
        TimelineRenderSnapshot snapshot, MidoraId targetId, long? tick)
    {
        if (Project is not { } project || !ReferenceEquals(ActiveWorkspace, source)
            || !ReferenceEquals(source.Strip.Snapshot, snapshot) || source.TracksOwnerId is not { } track
            || !snapshot.TryGetItem(targetId, out var item)
            || tick.HasValue && (tick.Value < item.StartTick || tick.Value >= item.EndTick)) return null;

        if (TimelineWorkspaceViewModel.FindSegment(project, targetId) is { } logical && logical.Track.Id == track)
            return Open(logical.Segment.ProjectStartTick, logical.Segment.LengthTicks, logical.Segment.ContentOffsetTick);
        if (TimelineWorkspaceViewModel.FindMidiSegment(project, targetId) is { } midi && midi.Track.Id == track)
            return Open(midi.Segment.ProjectStartTick, midi.Segment.LengthTicks, midi.Segment.ContentOffsetTick);
        return null;

        TimelineWorkspaceViewModel? Open(long start, long length, long offset)
        {
            if (start != item.StartTick || length != item.Length) return null;
            long? local = tick is long position ? checked(offset + (position - start)) : null;
            return ActivateSegmentDestination(source, track, new(targetId, local),
                tick.HasValue && targetId != source.ObjectId ? SegmentReveal.Strip : SegmentReveal.None);
        }
    }

    private enum SegmentReveal { None, Tracks, Strip }

    private TimelineWorkspaceViewModel? ActivateSegmentDestination(TimelineWorkspaceViewModel source,
        MidoraId track, SegmentDestination result, SegmentReveal reveal)
    {
        var document = Document;
        var revision = document?.PublicationRevision;
        var target = GetSegmentEditor(result.Id);
        bool Current(WorkspaceViewModel expected) => ReferenceEquals(expected, ActiveWorkspace)
            && !expected.IsDisposed && ReferenceEquals(document, Document) && document?.PublicationRevision == revision
            && target.TracksOwnerId == track && !target.IsDisposed && Workspaces.Contains(target);
        if (!Current(source)) return null;
        // Resume applies the current shared zoom. Do not post deferred viewport writes.
        ActiveWorkspace = target;
        if (!Current(target)) return null;
        if (reveal == SegmentReveal.Tracks) target.RevealTracks();
        if (result.LocalTick is long position && Current(target))
        {
            target.EditCursorTick = position;
            if (Current(target) && target.EditCursorTick == position)
            {
                target.CenterViewportOnTick(position);
                // Locate needs the destination's final piano viewport, not the one
                // restored from a previous visit. Keep its independent strip zoom.
                if (reveal == SegmentReveal.Strip && Current(target))
                {
                    target.Strip.Expanded = true;
                    if (Current(target)) target.Strip.Locate();
                }
            }
        }
        return Current(target) ? target : null;
    }

    internal void ToggleTrackSource(TimelineWorkspaceViewModel workspace, MidoraId source)
    {
        if (!ReferenceEquals(ActiveWorkspace, workspace) || !workspace.IsSegment || workspace.IsDisposed
            || GetOnionControls(workspace) is not { } state || source == state.TargetId
            || _trackHeaders.Rows is not { } rows || !rows.ArrangementLanes.Any(row =>
                row.ObjectId == source && row.Kind is ArrangementLaneKind.LogicalTrack or ArrangementLaneKind.PureMidiTrack))
            return;
        var selected = state.Sources.ToList();
        if (!selected.Remove(source)) selected.Add(source);
        SetCustomOnionSources(workspace, selected);
    }
}
