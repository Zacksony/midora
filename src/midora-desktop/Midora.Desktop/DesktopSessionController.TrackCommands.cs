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
        long selection = host.TrackHeaders.SelectionVersion;
        bool Current() => ReferenceEquals(Document, document) && document.PublicationRevision == revision &&
            host.TrackHeaders.SelectionVersion == selection &&
            (e.SelectionAtPress == null || ReferenceEquals(e.SelectionAtPress, host.TrackHeaders.SelectedIds)) &&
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
        if (host.TrackHeaders.SelectedIds.Count > 1 && host.TrackHeaders.SelectedIds.Contains(id))
        {
            var batch = new TrackBatch(project, host.TrackHeaders.SelectedIds);
            TrackBatchPlan plan;
            if (e.JoinsTargetGroup)
            {
                if (target.ObjectId is not { } member) return null;
                plan = batch.Share(member);
            }
            else
            {
                bool inside = !e.ExteriorGap && target.IsSharedGroup &&
                    batch.Selected.All(r => r.Block == target.SharedGroupId);
                int gap = 0;
                if (target.Kind != ArrangementLaneKind.Conductor)
                {
                    gap = project.ArrangementTracks.FindIndex(t => t.TrackId == target.ObjectId);
                    if (gap < 0) return null;
                    if (e.InsertsAfterTarget) gap++;
                }
                plan = batch.Order(TrackOrderAction.Insert, gap, inside);
            }
            if (!plan.Changed) return null;
            string[] warnings = TrackWarnings(plan);
            if (warnings.Length != 0 && !confirmChange(string.Join("\n", warnings)
                    + "\n\nResult:\n" + string.Join("\n", plan.Summarize()))) return null;
            return Current() ? plan : null;
        }
        if (e.JoinsTargetGroup)
        {
            if (source.Kind != target.Kind || target.SharedGroupId == null ||
                source.SharedGroupId == target.SharedGroupId || target.ObjectId is not { } join) return null;
            var plan = new TrackBatch(project, [id]).Share(join);
            if (source.Kind == ArrangementLaneKind.LogicalTrack && source.ParentId != target.ParentId ||
                plan.RetiringGroups.Keys.Any(g => IsSharedGroupMuted(g) || IsSharedGroupSolo(g)))
            {
                if (!confirmChange(string.Join("\n", TrackWarnings(plan)) + "\n\n" + string.Join("\n", plan.Summarize())) ||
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
        if (source.IsSharedGroup && !within && source.SharedGroupMemberCount == 2 &&
            source.SharedGroupId is { } group && !ConfirmMonitoringRetirement(group, confirmChange)) return null;
        if (!Current()) return null;
        return source.IsSharedGroup && !within
            ? ProjectDomainEditCommands.MoveArrangementTrackOutsideSharedGroup(id, index)
            : ProjectDomainEditCommands.MoveArrangementTrack(id, index);
    }

    internal string[] TrackWarnings(TrackBatchPlan plan)
    {
        var warnings = plan.Warnings.ToList();
        foreach (var (id, members) in plan.RetiringGroups)
        {
            bool mute = IsSharedGroupMuted(id), solo = IsSharedGroupSolo(id);
            if (mute || solo)
                warnings.Add($"Clear group {(mute && solo ? "Mute and Solo" : mute ? "Mute" : "Solo")} " +
                    $"({members}). Individual track switches are not changed. Undo will not restore the group switches.");
        }
        return warnings.ToArray();
    }

    internal bool ConfirmMonitoringRetirement(MidoraId group, Func<string, bool> confirm) =>
        !IsSharedGroupMuted(group) && !IsSharedGroupSolo(group) ||
        confirm("This will clear the shared group’s Mute / Solo switches. Individual track switches are not changed. " +
            "Undo will not restore the group switches. Continue?");
}
