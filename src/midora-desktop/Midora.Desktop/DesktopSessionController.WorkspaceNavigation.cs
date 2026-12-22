using System.Windows;
using System.IO;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.Desktop;

public sealed partial class DesktopSessionController
{
    private static int? FilterIndex(IReadOnlyList<string> values, string value)
    {
        for (int index = 0; index < values.Count; index++)
            if (string.Equals(values[index], value, StringComparison.Ordinal)) return index;
        return null;
    }

    private static ProjectPresentationNavigationKeyV4 ToPresentationKey(WorkspaceKey key) =>
        key.Kind switch
        {
            WorkspaceKind.Arrangement => new(ProjectPresentationNavigationKindV4.Arrangement),
            WorkspaceKind.EventInstrumentLibrary => new(ProjectPresentationNavigationKindV4.EventInstrumentLibrary),
            WorkspaceKind.ProjectSettings => new(ProjectPresentationNavigationKindV4.ProjectSettings),
            WorkspaceKind.Diagnostics => new(ProjectPresentationNavigationKindV4.Diagnostics),
            WorkspaceKind.ConductorTrack => new(ProjectPresentationNavigationKindV4.ConductorTrack),
            WorkspaceKind.SegmentEditor when key.ObjectId is MidoraId id =>
                new(ProjectPresentationNavigationKindV4.SegmentEditor, id),
            WorkspaceKind.EventInstrumentEditor when key.ObjectId is MidoraId id =>
                new(ProjectPresentationNavigationKindV4.EventInstrumentEditor, id),
            WorkspaceKind.AllTracks => new(ProjectPresentationNavigationKindV4.AllTracks),
            _ => throw new InvalidDataException("Workspace key cannot be persisted.")
        };

    private static WorkspaceKey? FromPresentationKey(ProjectPresentationNavigationKeyV4 key) =>
        key.Kind switch
        {
            ProjectPresentationNavigationKindV4.Arrangement => WorkspaceKey.ForType(WorkspaceKind.Arrangement),
            ProjectPresentationNavigationKindV4.EventInstrumentLibrary => WorkspaceKey.ForType(WorkspaceKind.EventInstrumentLibrary),
            ProjectPresentationNavigationKindV4.ProjectSettings => WorkspaceKey.ForType(WorkspaceKind.ProjectSettings),
            ProjectPresentationNavigationKindV4.Diagnostics => WorkspaceKey.ForType(WorkspaceKind.Diagnostics),
            ProjectPresentationNavigationKindV4.ConductorTrack => WorkspaceKey.ForType(WorkspaceKind.ConductorTrack),
            ProjectPresentationNavigationKindV4.SegmentEditor when key.ObjectId is MidoraId id =>
                WorkspaceKey.ForObject(WorkspaceKind.SegmentEditor, id),
            ProjectPresentationNavigationKindV4.EventInstrumentEditor when key.ObjectId is MidoraId id =>
                WorkspaceKey.ForObject(WorkspaceKind.EventInstrumentEditor, id),
            ProjectPresentationNavigationKindV4.AllTracks => WorkspaceKey.ForType(WorkspaceKind.AllTracks),
            _ => null
        };

    private static ProjectPresentationNavigationViewV4 ViewFor(
        ProjectPresentationNavigationKeyV4 key,
        WorkspaceViewModel workspace)
    {
        ProjectPresentationNavigationViewV4 view = new(key);
        if (workspace is LazyWorkspaceViewModel lazy && lazy.NavigationView is { } saved)
            view = saved with { Key = key };

        switch (workspace)
        {
            case TimelineWorkspaceViewModel timeline:
                view = view with
                {
                    StartTick = timeline.HorizontalAxis.Committed.Start,
                    TickSpan = timeline.HorizontalAxis.Committed.Span,
                    // Arrangement rows are tracks, not a MIDI key in the range 0..127.
                    FirstLane = timeline.IsArrangement ? null : timeline.FirstLane,
                    FirstRow = timeline.IsArrangement ? timeline.FirstLane : null,
                    LaneHeight = timeline.LaneHeight,
                    LowerEditorVisible = timeline.IsSegment ? timeline.IsLowerEditorVisible : null,
                    // A collapsed row measures zero, and an empty lane selector reports -1.
                    // Neither layout sentinel is a saved user preference.
                    LowerEditorHeight = timeline.IsSegment ? timeline.LastLowerEditorHeight
                        : timeline.IsConductor && timeline.BottomEditorRowHeight.IsAbsolute
                            ? timeline.BottomEditorRowHeight.Value : null,
                    PrimaryFilter = timeline.IsSegment && timeline.GetActiveParameterLaneOption() is not null
                        && timeline.ActiveParameterLaneIndex <= 4095 ? timeline.ActiveParameterLaneIndex : null
                };
                break;
            case InstrumentWorkspaceViewModel instrument:
                view = view with
                {
                    Page = instrument.ActiveSectionIndex,
                    SecondaryId = instrument.ActiveSubVoiceId,
                    StartTick = instrument.HorizontalAxis.Committed.Start,
                    TickSpan = instrument.HorizontalAxis.Committed.Span,
                    FirstLane = instrument.TimelineFirstLane,
                    LaneHeight = instrument.TimelineLaneHeight,
                    LowerEditorVisible = instrument.IsLowerEditorVisible,
                    LowerEditorHeight = instrument.LastLowerEditorHeight,
                    PrimaryFilter = instrument.ActiveLowerEditorIndex
                };
                break;
            case LibraryWorkspaceViewModel library:
                view = view with { SearchText = library.SearchText, SortMode = (int)library.SortMode };
                break;
            case DiagnosticsWorkspaceViewModel diagnostics:
                view = view with
                {
                    Page = diagnostics.CurrentNavigationPage > int.MaxValue
                        ? int.MaxValue : (int)diagnostics.CurrentNavigationPage,
                    SearchText = diagnostics.SearchText,
                    PrimaryFilter = FilterIndex(diagnostics.SeverityFilters, diagnostics.SeverityFilter),
                    SecondaryFilter = FilterIndex(diagnostics.StatusFilters, diagnostics.StatusFilter),
                    TertiaryFilter = FilterIndex(diagnostics.ScopeFilters, diagnostics.ScopeFilter)
                };
                break;
            case AllTracksWorkspaceViewModel allTracks:
                view = view with
                {
                    StartTick = allTracks.HorizontalAxis.Committed.Start,
                    TickSpan = allTracks.HorizontalAxis.Committed.Span,
                    FirstLane = allTracks.FirstLane,
                    LaneHeight = allTracks.LaneHeight
                };
                break;
        }
        return view;
    }

    private ProjectPresentationNavigationStateV4 CaptureWorkspaceNavigation()
    {
        List<ProjectPresentationNavigationKeyV4> tabs = [];
        List<ProjectPresentationNavigationViewV4> views = [];
        HashSet<ProjectPresentationNavigationKeyV4> known = [];
        foreach (WorkspaceViewModel workspace in Workspaces)
        {
            ProjectPresentationNavigationKeyV4 key;
            try { key = ToPresentationKey(workspace.Key); }
            catch (InvalidDataException) { continue; }
            if (known.Add(key)) tabs.Add(key);
            views.Add(ViewFor(key, workspace));
        }
        ProjectPresentationNavigationKeyV4 arrangement = new(ProjectPresentationNavigationKindV4.Arrangement);
        if (known.Add(arrangement)) tabs.Insert(0, arrangement);
        ProjectPresentationNavigationKeyV4 active = ActiveWorkspace is { } current
            ? ToPresentationKey(current.Key)
            : arrangement;
        if (!known.Contains(active)) active = arrangement;
        return new(tabs, active, views);
    }

    private const string RecoveryTitle = "Workspace Recovery";

    private void ReportPresentationRecovery(IReadOnlyList<MidoraPackageDiagnosticV1> diagnostics)
    {
        var recovery = diagnostics.FirstOrDefault(item => item.Code is
            "MIDORA-PERSIST-PRESENTATION-RECOVERED" or "MIDORA-PERSIST-PRESENTATION-SECTION-RECOVERED");
        if (recovery is null) return;

        var sections = recovery.RecoveredPresentationSections;
        bool resetAll = recovery.Code == "MIDORA-PERSIST-PRESENTATION-RECOVERED";
        string summary = "Workspace warning: " + (resetAll switch
        {
            true => "Saved view settings could not be read. Using defaults.",
            _ when sections.Contains("workspaceNavigation") => "The tab list was invalid. Only Arrangement was opened.",
            _ when sections.Contains("workspaceNavigation.activeTab") => "The active tab was unavailable. Switched to Arrangement.",
            _ => "Some saved tabs or view settings could not be restored."
        });
        List<string> reasons = [];
        if (resetAll)
            reasons.Add("The saved view data is missing, damaged or incompatible. All view settings were reset.");
        foreach (string section in sections)
        {
            reasons.Add(section switch
            {
                "workspaceNavigation" => "The saved tab list was incomplete or invalid. Only Arrangement was opened.",
                "workspaceNavigation.tabs" => "Unavailable, invalid or duplicate tabs were skipped, or the tab order was corrected.",
                "workspaceNavigation.activeTab" => "The active tab was unavailable. Arrangement was opened instead.",
                "workspaceNavigation.views" => "Some tab positions or page settings were invalid or had no matching tab.",
                "workspaceState.profiles" => "Editor profiles were reset.",
                "workspaceState.views" => "Local editor views were reset.",
                "workspaceState.lanes" => "Event lane settings were reset.",
                "workspaceState.monitoring" => "Mute and solo settings were reset.",
                "trackSidebars" => "Track sidebars were reset to visible at the default width.",
                "segmentStrips" => "Segments panels were reset to collapsed with no remembered position.",
                "workspaceState" => "Editor and monitoring settings were reset.",
                "onionAndAllTracks" => "Some onion skin or All Tracks settings could not be restored.",
                _ => "Some saved view settings were not available."
            });
        }
        _workspaceRecoveryDetails = string.Join(Environment.NewLine, reasons.Select(reason => "• " + reason))
            + Environment.NewLine + Environment.NewLine
            + "This warning concerns view settings, not music. Opening the project did not change the original file.";
        if (StatusMessage is { } current &&
            (StatusMessageIsError || !current.StartsWith(AudioCacheWarningPrefix, StringComparison.Ordinal)))
        {
            PublishStatusMessage(current, StatusMessageIsError, StatusMessageDetails, StatusMessageDetailsTitle ?? "Open Project");
            return;
        }
        string details = StatusMessage is { } cacheWarning
            ? $"{_workspaceRecoveryDetails}\n\n{cacheWarning}" : _workspaceRecoveryDetails;
        PublishStatusMessage(summary, isError: false, details: details,
            detailsTitle: RecoveryTitle, includeRecovery: false);
    }

    private void RestoreWorkspaceNavigation(ProjectContext context)
    {
        if (Project is not { } project) return;
        ProjectPresentationNavigationStateV4 state =
            context.Persistence.Presentation.Current.Navigation
            ?? ProjectPresentationNavigationStateV4.Empty;

        List<(WorkspaceKey Key, ProjectPresentationNavigationViewV4? View)> requested = [];
        // At the 4096-tab limit, do not search every other tab or view
        // for each cold descriptor. The file's tab vector still owns order.
        HashSet<WorkspaceKey> keys = [];
        var views = new Dictionary<ProjectPresentationNavigationKeyV4, ProjectPresentationNavigationViewV4>();
        foreach (var view in state.Views) views.TryAdd(view.Key, view);
        bool invalid = false;
        foreach (ProjectPresentationNavigationKeyV4 presentationKey in state.Tabs)
        {
            WorkspaceKey? key = FromPresentationKey(presentationKey);
            if (key is null) { invalid = true; continue; }
            if (keys.Add(key.Value)) requested.Add((key.Value, views.GetValueOrDefault(presentationKey)));
        }
        WorkspaceKey arrangementKey = WorkspaceKey.ForType(WorkspaceKind.Arrangement);
        if (keys.Add(arrangementKey))
        {
            requested.Insert(0, (arrangementKey, null));
            invalid = true;
        }

        ProjectPresentationNavigationKeyV4 activePresentation = state.ActiveTab;
        WorkspaceKey? activeKey = FromPresentationKey(activePresentation);
        if (activeKey is null || !keys.Contains(activeKey.Value))
        {
            activeKey = arrangementKey;
            invalid = true;
        }

        WorkspaceViewModel? arrangement = Workspaces.FirstOrDefault(item => item.Key == arrangementKey);
        if (arrangement is null)
        {
            arrangement = CreateWorkspaceForKey(arrangementKey);
            Workspaces.Insert(0, arrangement);
        }
        List<WorkspaceViewModel> restored = [arrangement];
        foreach ((WorkspaceKey key, ProjectPresentationNavigationViewV4? view) in requested)
        {
            if (key == arrangementKey) continue;
            if (key == activeKey.Value)
            {
                WorkspaceViewModel materialized = Workspaces.FirstOrDefault(item => item.Key == key
                    && item is not LazyWorkspaceViewModel) ?? CreateWorkspaceForKey(key);
                ApplyNavigationView(materialized, view);
                restored.Add(materialized);
            }
            else
            {
                WorkspaceViewModel placeholder = Workspaces.FirstOrDefault(item => item.Key == key
                    && item is LazyWorkspaceViewModel) ?? new LazyWorkspaceViewModel(key, project, view);
                restored.Add(placeholder);
            }
        }

        foreach (WorkspaceViewModel workspace in Workspaces.ToArray())
        {
            if (restored.Contains(workspace)) continue;
            workspace.Dispose();
        }
        // Avoid copying each prefix of a potentially 4096-tab directory.
        // Publish the actual live editors once, even on notification failure.
        _restoringWorkspaceRoster = true;
        try
        {
            Workspaces.Clear();
            foreach (WorkspaceViewModel workspace in restored) Workspaces.Add(workspace);
        }
        finally
        {
            _restoringWorkspaceRoster = false;
            PublishWorkspaceRoster();
        }
        RefreshOnionPresentations();

        ApplyNavigationView(arrangement, requested.First(item => item.Key == arrangementKey).View);
        WorkspaceViewModel active = restored.FirstOrDefault(item => item.Key == activeKey.Value) ?? arrangement;
        ActiveWorkspace = active;
        if (invalid)
            SetStatusMessage("Some saved workspace tabs were unavailable and were restored to Arrangement.");
    }

    private WorkspaceViewModel CreateWorkspaceForKey(WorkspaceKey key)
    {
        WorkspaceViewModel workspace = key.Kind switch
        {
            WorkspaceKind.Arrangement => new TimelineWorkspaceViewModel(key, "Arrangement", TimelineWorkspaceMode.Arrangement, ArrangementEditorSettings),
            WorkspaceKind.EventInstrumentLibrary => new LibraryWorkspaceViewModel(),
            WorkspaceKind.ProjectSettings => new SettingsWorkspaceViewModel(),
            WorkspaceKind.Diagnostics => new DiagnosticsWorkspaceViewModel(),
            WorkspaceKind.ConductorTrack => new TimelineWorkspaceViewModel(key, "Conductor Track", TimelineWorkspaceMode.Conductor, ArrangementEditorSettings),
            WorkspaceKind.SegmentEditor when key.ObjectId is MidoraId segmentId => new TimelineWorkspaceViewModel(key, "Segment", TimelineWorkspaceMode.Segment),
            WorkspaceKind.EventInstrumentEditor when key.ObjectId is MidoraId instrumentId => new InstrumentWorkspaceViewModel(
                instrumentId,
                Project?.EventInstruments.FirstOrDefault(item => item.Id == instrumentId)?.Name ?? "Event Instrument"),
            WorkspaceKind.AllTracks => new AllTracksWorkspaceViewModel(mode =>
            {
                if (Persistence is { } persistence)
                    persistence.Presentation.Replace(persistence.Presentation.Current with { AllTracksMode = mode });
            }),
            _ => throw new InvalidDataException("Workspace navigation key cannot be materialized.")
        };
        if (workspace is TimelineWorkspaceViewModel { IsSegment: true } or InstrumentWorkspaceViewModel)
            workspace.EditorState = new(workspace, EditorStates);
        PrepareWorkspaceRuntimeState(workspace);
        workspace.Rebuild(Project!, _revision);
        workspace.PresentationDocumentRevision = Document?.PublicationRevision ?? -1;
        if (workspace is TimelineWorkspaceViewModel timeline) timeline.UpdatePlaybackCursor(Project!, CurrentTick);
        if (workspace is DiagnosticsWorkspaceViewModel diagnostics)
        {
            diagnostics.Replace(CompilerDiagnostics);
            diagnostics.SetScope(_diagnosticScopeWorkspace);
        }
        return workspace;
    }

    private void ApplyNavigationView(
        WorkspaceViewModel workspace,
        ProjectPresentationNavigationViewV4? view)
    {
        if (view is null) return;
        switch (workspace)
        {
            case TimelineWorkspaceViewModel timeline:
                bool useTabProfile = !timeline.IsSegment || timeline.EditorState?.BoundRememberedProfile != true;
                if (view.StartTick is long start) timeline.StartTick = start;
                if (useTabProfile && view.TickSpan is long span) timeline.TickSpan = span;
                if ((timeline.IsArrangement ? view.FirstRow ?? view.FirstLane : view.FirstLane) is int lane)
                    timeline.FirstLane = lane;
                if (useTabProfile && view.LaneHeight is double height) timeline.LaneHeight = height;
                if (useTabProfile && view.LowerEditorVisible is bool visible && timeline.IsSegment) timeline.IsLowerEditorVisible = visible;
                if (useTabProfile && view.LowerEditorHeight is double lower)
                {
                    if (timeline.IsConductor) timeline.BottomEditorRowHeight = new GridLength(lower);
                    else if (timeline.IsSegment) timeline.RestoreLowerEditorHeight(Math.Clamp(
                        lower, TimelineLowerEditorLayout.MinimumHeight, TimelineLowerEditorLayout.MaximumHeight));
                }
                if (view.PrimaryFilter is int activeLane && timeline.IsSegment && activeLane < timeline.ParameterLaneOptions.Count)
                    timeline.ActiveParameterLaneIndex = activeLane;
                break;
            case InstrumentWorkspaceViewModel instrument:
                if (view.Page is int page) instrument.ActiveSectionIndex = page;
                if (view.SecondaryId is MidoraId voiceId && Project is { } project)
                    instrument.RestoreActiveSubVoice(voiceId, project, _revision);
                if (view.StartTick is long startTick) instrument.TimelineStartTick = startTick;
                if (view.TickSpan is long tickSpan) instrument.TimelineTickSpan = tickSpan;
                if (view.FirstLane is int firstLane) instrument.TimelineFirstLane = firstLane;
                if (view.LaneHeight is double laneHeight) instrument.TimelineLaneHeight = laneHeight;
                if (view.LowerEditorVisible is bool lowerVisible) instrument.IsLowerEditorVisible = lowerVisible;
                if (view.LowerEditorHeight is double lowerHeight)
                    instrument.RestoreLowerEditorHeight(Math.Clamp(
                        lowerHeight, TimelineLowerEditorLayout.MinimumHeight, TimelineLowerEditorLayout.MaximumHeight));
                if (view.PrimaryFilter is int editor) instrument.ActiveLowerEditorIndex = editor;
                break;
            case LibraryWorkspaceViewModel library:
                library.RestoreNavigationState(view.SearchText, view.SortMode);
                break;
            case DiagnosticsWorkspaceViewModel diagnostics:
                diagnostics.RestoreNavigationState(
                    view.SearchText,
                    view.PrimaryFilter,
                    view.SecondaryFilter,
                    view.TertiaryFilter,
                    view.Page);
                break;
            case AllTracksWorkspaceViewModel allTracks:
                if (view.StartTick is long allStart) allTracks.StartTick = allStart;
                if (view.TickSpan is long allSpan) allTracks.TickSpan = allSpan;
                if (view.FirstLane is int allLane) allTracks.FirstLane = allLane;
                if (view.LaneHeight is double allHeight) allTracks.RestoreVerticalView(allLaneOrZero(view.FirstLane), allHeight);
                break;
        }

        static int allLaneOrZero(int? lane) => lane ?? 0;
    }

    private void MaterializeLazyWorkspace(LazyWorkspaceViewModel lazy)
    {
        if (!Workspaces.Contains(lazy) || Project is null) return;
        int index = Workspaces.IndexOf(lazy);
        WorkspaceViewModel materialized = CreateWorkspaceForKey(lazy.Key);
        ApplyNavigationView(materialized, lazy.NavigationView);
        Workspaces[index] = materialized;
        lazy.Dispose();
        RefreshOnionPresentations();
    }
}
