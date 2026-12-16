using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

// A menu may outlive the active tab. Do not retain the document, its selection pages,
// or any lease on the shared generation while the menu is visible.
internal readonly record struct MusicCommandContext(Guid Session, long Publication, long Selection,
    TimelineObjectOwner Owner, long Tick, WorkspaceTimelineSelectionSource? Lane = null)
{
    internal const string Unsupported = "This candidate only shares Segment notes, MIDI channel events and SubVoice notes or events.";
    internal const string Changed = "The editor or selection changed. Open the menu again.";
    internal const string Mixed = "Copy or cut notes and events separately from the selection menu.";
    internal const string Stale = "The music clipboard changed in another window. Check the new content and retry.";

    internal static MusicCommandContext? Capture(ProjectDocumentSession? document, WorkspaceViewModel? workspace,
        WorkspaceTimelineSelectionSource? lane = null, long? here = null)
    {
        if (document is null || workspace is not { IsDisposed: false } || workspace is InstrumentWorkspaceViewModel { ActiveSectionIndex: not 1 }
            || !MainWindow.TryGetTimelineObjectOwner(workspace, out var owner)) return null;
        return new(document.MusicSessionId, document.PublicationRevision, workspace.Selection.Revision,
            owner, DesktopSessionController.MusicPasteTick(workspace, here), lane);
    }

    internal bool Matches(ProjectDocumentSession? doc, WorkspaceViewModel? workspace) =>
        Capture(doc, workspace, Lane, Tick) == this;

    private MusicEndpoint Endpoint(bool notes, MusicLane? lane = null) => Owner.Kind switch
    {
        ProjectTimelineOwnerKind.DirectMidiSegment => new(notes ? Kind.DirectMidiNotes : Kind.DirectMidiEvents, Owner.OwnerId, Lane: lane),
        ProjectTimelineOwnerKind.LogicalSegment when notes => new(Kind.LogicalNotes, Owner.OwnerId),
        ProjectTimelineOwnerKind.SubVoice => new(Kind.SubVoiceTimelineEvents, Owner.OwnerId, Owner.EventInstrumentId.GetValueOrDefault(),
            notes ? new MusicLane(MusicShape.TemplateNote) : lane),
        _ => default
    };

    internal MusicDecision Copy(ProjectDocumentSession document, WorkspaceViewModel workspace, bool cut, bool playing,
        out MusicEndpoint source, TimelineObjectSelection? resolved = null, bool? subset = null)
    {
        source = default;
        if (!Matches(document, workspace)) return new(Changed);
        int count = workspace.Selection.SharedIds.Count;
        bool notes;
        if (count == 0) return new("Select notes or events first.");
        if (resolved is not null)
        {
            if (resolved.Owner != Owner || !ReferenceEquals(resolved.Ids, workspace.Selection.SharedIds)) return new(Changed);
            if (subset is null && resolved.IsMixed) return new(Mixed);
            notes = subset ?? resolved.Notes.Count != 0;
            if (!notes && (resolved.ContainsOpaque || resolved.Events.Count == 0)) return new(Unsupported);
            count = notes ? resolved.Notes.Count : resolved.Events.Count;
        }
        else
        {
            var kind = workspace.Selection.HomogeneousTimelineSource?.Kind;
            notes = kind is WorkspaceTimelineSelectionKind.LogicalNote or WorkspaceTimelineSelectionKind.DirectMidiNote
                or WorkspaceTimelineSelectionKind.TemplateNote;
            if (!notes && kind is not (WorkspaceTimelineSelectionKind.DirectMidiEventPoint or WorkspaceTimelineSelectionKind.SubVoiceEventPoint))
                return new(Unsupported);
        }
        source = Endpoint(notes);
        return source == default ? new(Unsupported) : MusicTimelinePolicy.Copy(document, source, count, cut, playing);
    }

    internal MusicDecision Paste(ProjectDocumentSession document, MusicCurrent current, bool playing, out MusicEndpoint target)
    {
        target = default;
        if (document.MusicSessionId != Session || document.PublicationRevision != Publication) return new(Changed);
        var read = MusicTimelinePolicy.Read(current);
        if (!read.Allowed) return read;
        if (current.Timeline is not { } timeline) return new("This selection requires the Conductor.");
        var shape = timeline.Lane.Shape;
        bool notes = shape is MusicShape.Direct or MusicShape.Logical or MusicShape.TemplateNote;
        MusicLane? lane = null;
        if (Lane is { } explicitTarget)
        {
            switch (explicitTarget.Kind)
            {
                case WorkspaceTimelineSelectionKind.DirectMidiEventPoint when explicitTarget.DirectMidiEventKind is { } kind:
                    lane = MusicLane.From(new DirectMidiLaneKey(kind, explicitTarget.DirectMidiData1));
                    break;
                case WorkspaceTimelineSelectionKind.SubVoiceEventPoint when explicitTarget.MidiTarget is { } midi:
                    lane = MusicLane.From(midi);
                    break;
                case WorkspaceTimelineSelectionKind.DirectMidiNote or WorkspaceTimelineSelectionKind.LogicalNote
                    or WorkspaceTimelineSelectionKind.TemplateNote:
                    break;
                default: return new(Unsupported);
            }
            if (notes == lane.HasValue) return new("Choose the matching event lane or the note editor.");
        }
        target = Endpoint(notes, lane);
        return target == default ? new(Unsupported) : MusicTimelinePolicy.Paste(document, target, current, Tick, playing);
    }
}
