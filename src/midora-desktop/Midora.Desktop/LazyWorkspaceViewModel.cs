using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.Desktop;

/// <summary>
/// A persisted tab placeholder.  It is intentionally not a second editor
/// implementation: it only keeps the value-only navigation record until the
/// user activates the tab, at which point the session replaces it with the
/// real workspace VM.
/// </summary>
internal sealed class LazyWorkspaceViewModel : WorkspaceViewModel
{
    internal LazyWorkspaceViewModel(
        WorkspaceKey key,
        MidoraProject project,
        ProjectPresentationNavigationViewV4? navigationView)
        : base(key, key.Kind switch
        {
            WorkspaceKind.EventInstrumentLibrary => "Event Instrument Library",
            WorkspaceKind.ProjectSettings => "Project Settings",
            WorkspaceKind.Diagnostics => "Diagnostics",
            WorkspaceKind.ConductorTrack => "Conductor Track",
            WorkspaceKind.SegmentEditor => "Segment",
            WorkspaceKind.EventInstrumentEditor =>
                project.EventInstruments.FirstOrDefault(item => item.Id == key.ObjectId)?.Name ?? "Event Instrument",
            WorkspaceKind.AllTracks => "All Tracks",
            _ => "Workspace"
        })
    {
        NavigationView = navigationView;
        RefreshTitle(project);
    }

    internal void RefreshTitle(MidoraProject project)
    {
        // Resolve only owner metadata. Never build an editor or query its notes for a tab label.
        if (Kind == WorkspaceKind.EventInstrumentEditor)
        {
            Header = project.EventInstruments.Find(i => i.Id == ObjectId)?.Name ?? "Event Instrument";
            return;
        }
        if (Kind != WorkspaceKind.SegmentEditor) return;
        if (TimelineWorkspaceViewModel.FindSegment(project, ObjectId) is { } logical)
        {
            Header = TimelineWorkspaceViewModel.SegmentHeader(project, logical.Track, logical.Segment);
            TabIconKind = WorkspaceTabIconKind.LogicalTrack;
        }
        else if (TimelineWorkspaceViewModel.FindMidiSegment(project, ObjectId) is { } midi)
        {
            Header = TimelineWorkspaceViewModel.SegmentHeader(midi.Track, midi.Segment);
            TabIconKind = WorkspaceTabIconKind.PureMidiTrack;
        }
    }

    internal ProjectPresentationNavigationViewV4? NavigationView { get; }

    public override void Rebuild(MidoraProject project, long revision)
    {
        // Deliberately empty.  The session must materialize this placeholder
        // before it can become active or receive project-dependent state.
    }
}
