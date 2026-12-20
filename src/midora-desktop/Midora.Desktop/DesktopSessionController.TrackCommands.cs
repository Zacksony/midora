using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

public sealed partial class DesktopSessionController
{
    internal IProjectEditCommand? PlanTrackDrop(TimelineWorkspaceViewModel host,
        TimelineLaneHeaderReorderEventArgs e, Func<string, bool> confirmChange)
    {
        if (Project is not { } project || Document is not { } document || e.Rows is not { } rows) return null;
        long revision = document.PublicationRevision;
        bool Current() => ReferenceEquals(Document, document) && document.PublicationRevision == revision &&
            CanEditProject && ReferenceEquals(ActiveWorkspace, host) && !host.IsDisposed &&
            (host.IsArrangement || host.ShowTracks) && ReferenceEquals(host.TrackHeaders.Rows, rows);
        var lanes = rows.ArrangementLanes;
        if (!Current() || (uint)e.SourceLane >= (uint)lanes.Count ||
            (uint)e.TargetLane >= (uint)lanes.Count) return null;
        var source = lanes[e.SourceLane];
        var target = lanes[e.TargetLane];
        if (!source.CanContainSegments || source.ObjectId is not { } id ||
            !target.CanContainSegments && target.Kind != ArrangementLaneKind.Conductor) return null;
        int from = project.ArrangementTracks.FindIndex(t => t.TrackId == id);
        if (from < 0) return null;

        if (e.MovesWholeGroup)
        {
            if (!source.IsSharedGroup || source.SharedGroupId is not { } block ||
                target.SharedGroupId == block || e.JoinsTargetGroup) return null;
            var neighbor = target.Kind == ArrangementLaneKind.Conductor
                ? lanes.FirstOrDefault(l => l.CanContainSegments && l.SharedGroupId != block) : target;
            return neighbor.ObjectId is { } other
                ? ProjectDomainEditCommands.MoveArrangementSharedGroup(block, project.ArrangementTracks[from].Kind,
                    other, target.Kind != ArrangementLaneKind.Conductor && e.InsertsAfterTarget)
                : null;
        }
        if (e.JoinsTargetGroup)
        {
            if (source.Kind != target.Kind || target.SharedGroupId == null ||
                source.SharedGroupId == target.SharedGroupId || target.ObjectId is not { } join) return null;
            if (source.Kind == ArrangementLaneKind.LogicalTrack && source.ParentId != target.ParentId)
            {
                if (project.Tracks.Find(t => t.Id == id) is not { } moving ||
                    project.EventInstruments.Find(i => i.Id == target.ParentId) is not { } definition ||
                    !confirmChange($"Move Logical Track '{TimelineWorkspaceViewModel.TrackDisplayName(project, moving)}' into the shared state group using Event Instrument '{definition.Name}' and change its binding?") ||
                    !Current()) return null;
            }
            return ProjectDomainEditCommands.MoveArrangementTrackIntoSharedGroup(id, join);
        }

        int index = 0;
        bool within = source.IsSharedGroup && !e.DetachesFromSourceGroup &&
            source.SharedGroupId == target.SharedGroupId;
        if (target.Kind != ArrangementLaneKind.Conductor)
        {
            int to = project.ArrangementTracks.FindIndex(t => t.TrackId == target.ObjectId);
            if (to < 0) return null;
            // Calculate the gap in the original order first, then remove the source.
            // In particular, leaving via one's own last edge must not skip the next track.
            index = to + (e.InsertsAfterTarget ? 1 : 0);
            if (from < index) index--;
        }
        return source.IsSharedGroup && !within
            ? ProjectDomainEditCommands.MoveArrangementTrackOutsideSharedGroup(id, index)
            : ProjectDomainEditCommands.MoveArrangementTrack(id, index);
    }
}
