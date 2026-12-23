using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

public partial class MainWindow
{
    // A menu must never retain a music snapshot or fall back to a different row.
    // The workspace and command region are both needed: multiple Segment tabs share
    // the same track selection, but they are not interchangeable command sources.
    private readonly record struct HeaderTicket(Guid Session, long Publication, WorkspaceKey Host,
        long Region, long Selection, ArrangementLaneDescriptor? Row, MidoraId? Group, bool RequiresEdit = false);
    private HeaderTicket? _executingHeader;
    private MidoraId? _arrangementSharedGroupContextId => _executingHeader?.Group;
    private bool _braceTarget;
    private bool HeaderRegion => ActiveArea is EditorArea.Headers or EditorArea.SegmentTracks;
    private TimelineWorkspaceViewModel? HeaderHost => CommandElement switch
    {
        TimelineSurface { DataContext: TimelineWorkspaceViewModel { IsArrangement: true } view }
            when ActiveArea == EditorArea.Headers => view,
        SegmentTrackHeaders { DataContext: TimelineWorkspaceViewModel { ShowTracks: true } view } pane
            when ActiveArea == EditorArea.SegmentTracks && ReferenceEquals(pane.Rows, view.TrackHeaders.Rows) => view,
        _ => null
    };

    private bool IsCurrentHeader(HeaderTicket ticket) =>
        _session.Document is { } document && !_session.IsMainWindowTaskLocked
        && (!ticket.RequiresEdit || _session.CanEditProject)
        && document.MusicSessionId == ticket.Session && document.PublicationRevision == ticket.Publication
        && _regionVersion == ticket.Region && HeaderHost is { } host && host.Key == ticket.Host
        && host.TrackHeaders.SelectionVersion == ticket.Selection
        && (ticket.Row is not { } row || (host.TrackHeaders.Rows is { } rows
            && (uint)row.Lane < (uint)rows.ArrangementLanes.Count && rows.ArrangementLanes[row.Lane] == row));

    private bool TryGetArrangementHeaderContext(out ArrangementLaneDescriptor descriptor)
    {
        descriptor = default;
        if (_executingHeader is { } command)
        {
            if (command.Row is not { } row || !IsCurrentHeader(command)) return false;
            descriptor = row;
            return true;
        }
        return TrySelectedTrack(out descriptor);
    }

    private bool TrySelectedTrack(out ArrangementLaneDescriptor row)
    {
        row = default;
        if (_braceTarget || HeaderHost?.TrackHeaders is not
            { SelectedTrackId: { } id, ConductorSelected: false, Rows: { } rows }) return false;
        row = rows.ArrangementLanes.FirstOrDefault(item => item.ObjectId == id);
        return row.Kind is ArrangementLaneKind.LogicalTrack or ArrangementLaneKind.PureMidiTrack;
    }

    private void InvokeHeader(HeaderTicket ticket, Action action)
    {
        if (!IsCurrentHeader(ticket)) return;
        var previous = _executingHeader;
        _executingHeader = ticket;
        try { action(); }
        finally { _executingHeader = previous; }
    }

    private void ShowTrackMenu(SegmentTrackHeaders pane, Point at, ArrangementLaneDescriptor? row, MidoraId? group)
    {
        if (!pane.IsVisible || !pane.IsLoaded) return;
        var menu = new ContextMenu
        {
            PlacementTarget = pane, Placement = PlacementMode.RelativePoint,
            HorizontalOffset = at.X, VerticalOffset = at.Y
        };
        menu.SetResourceReference(StyleProperty, typeof(ContextMenu));
        PopulateTrackHeaderMenu(menu, row, group);
        if (!menu.HasItems) return;
        pane.HighlightContextGroup(group);
        menu.Closed += (_, _) =>
        {
            pane.HighlightContextGroup(null);
            if (ReferenceEquals(CommandElement, pane)) RestoreRegionLater();
        };
        menu.IsOpen = true;
    }

    private (MidoraId? Above, MidoraId? Below) SharedGroupNeighbors(MidoraId groupId)
    {
        if (_session.Project is not { } project || HeaderHost?.TrackHeaders.Rows is not { } rows)
            return default;
        // The projection knows the contiguous boundaries. Resolve them against the
        // formal order by identity: headers can include Conductor and damaged rows.
        var order = project.ArrangementTracks;
        foreach (var row in rows.ArrangementLanes)
        {
            if (row.SharedGroupId != groupId || !row.IsSharedGroupStart) continue;
            int first = order.FindIndex(t => t.TrackId == row.ObjectId);
            int last = first + row.SharedGroupMemberCount - 1;
            if (first < 0 || last <= first || last >= order.Count) return default;
            for (int i = first; i <= last; i++)
            {
                int lane = row.Lane + (i - first);
                if (lane >= rows.ArrangementLanes.Count ||
                    rows.ArrangementLanes[lane].SharedGroupId != groupId ||
                    rows.ArrangementLanes[lane].ObjectId != order[i].TrackId)
                    return default;
            }
            return (first > 0 ? order[first - 1].TrackId : null,
                last + 1 < order.Count ? order[last + 1].TrackId : null);
        }
        return default;
    }

    private ContextMenu? BuildAddTrackMenu(Button button)
    {
        if (!_session.CanEditProject || TrackHeaderHost(button) is not { } host) return null;
        EnterRegion(host, host is TimelineSurface);
        if (!ReferenceEquals(CommandElement, host)) return null;
        _braceTarget = false;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        menu.SetResourceReference(StyleProperty, typeof(ContextMenu));
        PopulateHeaderCommands(menu, null, null, addOnly: true);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(CommandElement, host)) RestoreRegionLater();
        };
        return menu.HasItems ? menu : null;
    }

    private void PopulateTrackHeaderMenu(ContextMenu menu, ArrangementLaneDescriptor? target, MidoraId? group) =>
        PopulateHeaderCommands(menu, target, group, addOnly: false);

    private void PopulateHeaderCommands(ContextMenu menu, ArrangementLaneDescriptor? target, MidoraId? group, bool addOnly)
    {
        if (HeaderHost is not { } view || _session.Document is not { } document) return;
        var ticket = new HeaderTicket(document.MusicSessionId, document.PublicationRevision, view.Key,
            _regionVersion, view.TrackHeaders.SelectionVersion, target, group);
        if (!IsCurrentHeader(ticket)) return;
        var surface = CommandSurface;
        MenuItem Add(string header, RoutedEventHandler handler, string? gesture = null, bool enabled = true,
            bool requiresEdit = true)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture ?? string.Empty, IsEnabled = enabled };
            var command = ticket with { RequiresEdit = requiresEdit };
            item.Click += (sender, e) => InvokeHeader(command, () => handler(sender, e));
            SetTimelineCommandIcon(item);
            menu.Items.Add(item);
            return item;
        }
        void Separator() => menu.Items.Add(new Separator());

        if (target is not { } header)
        {
            Add("New Logical Track", OnNewTrackClick, enabled: _session.CanEditProject);
            Add("New Logical Track with Instrument…", OnNewTrackWithInstrumentClick,
                enabled: _session.CanEditProject);
            if (addOnly) Separator();
            Add("New MIDI Track…", OnNewRawMidiTrackClick, enabled: _session.CanEditProject);
            if (addOnly) return;
            BindMusicMenu(null, null, Add("Paste", OnPasteClick, "Ctrl+V"), surface,
                captured: MusicCommandContext.For(_session.Document, _session.ActiveWorkspace, MusicCommandContext.Site.Header), explicitOnly: true);
            return;
        }
        if (header.Kind is ArrangementLaneKind.DamagedEventInstrument
            or ArrangementLaneKind.DamagedMidiChannelRoot
            or ArrangementLaneKind.DamagedLogicalTrack
            or ArrangementLaneKind.DamagedPureMidiTrack)
        {
            Add(
                "Delete damaged placeholder…",
                OnArrangementHeaderDeleteClick,
                enabled: _session.CanEditProject);
            return;
        }
        bool editable = _session.CanEditProject && header.Kind != ArrangementLaneKind.Conductor;
        if (group is MidoraId groupId)
        {
            if (header.SharedGroupMemberCount > 1)
            {
                MenuItem muteGroup = Add(
                    "Mute Shared Group",
                    OnArrangementSharedGroupMuteClick,
                    requiresEdit: false);
                muteGroup.IsCheckable = true;
                muteGroup.IsChecked = _session.IsSharedGroupMuted(groupId);
                MenuItem soloGroup = Add(
                    "Solo Shared Group",
                    OnArrangementSharedGroupSoloClick,
                    requiresEdit: false);
                soloGroup.IsCheckable = true;
                soloGroup.IsChecked = _session.IsSharedGroupSolo(groupId);
            }
            if (header.Kind == ArrangementLaneKind.LogicalTrack)
            {
                Add(
                    "Change Event Instrument for Shared Group…",
                    OnArrangementSharedGroupInstrumentClick,
                    enabled: editable && _session.Project?.EventInstruments.Count > 0);
            }
            else if (header.Kind == ArrangementLaneKind.PureMidiTrack)
            {
                Add("MIDI Channel Settings…", OnArrangementSharedRootSettingsClick, enabled: editable);
            }
            if (header.IsSharedGroup)
            {
                var (above, below) = SharedGroupNeighbors(groupId);
                Add("Move Shared Group Up", OnArrangementSharedGroupMoveUpClick,
                    enabled: editable && above.HasValue);
                Add("Move Shared Group Down", OnArrangementSharedGroupMoveDownClick,
                    enabled: editable && below.HasValue);
                Add(
                    "Make All Tracks Independent",
                    OnArrangementSharedGroupMakeIndependentClick,
                    enabled: editable);
            }
            if (header.IsSharedGroup) return;
            Separator();
        }
        if (header.Kind != ArrangementLaneKind.Conductor && view.TrackHeaders.SelectedIds.Count > 1 &&
            header.ObjectId is { } hit && view.TrackHeaders.SelectedIds.Contains(hit))
        {
            var selected = view.TrackHeaders.SelectedIds;
            var tracks = view.TrackHeaders.Rows!.ArrangementLanes
                .Where(r => r.ObjectId is { } id && selected.Contains(id)).ToArray();
            bool logical = tracks.All(t => t.Kind == ArrangementLaneKind.LogicalTrack);
            bool midi = tracks.All(t => t.Kind == ArrangementLaneKind.PureMidiTrack);
            Add("Properties…", OnArrangementTrackPropertiesClick, "Ctrl+P", editable);
            if (logical || midi)
                Add(logical ? "Share Instrument State With…" : "Share MIDI Channel With…",
                    (_, _) => ShareSelectedTracks(), enabled: editable && (midi ||
                        _session.Project!.Tracks.Any(t => t.EventInstrumentUsageId.HasValue)));
            else
            {
                var share = Add("Share State With…", (_, _) => { }, enabled: false);
                share.ToolTip = "Select only logical tracks or only MIDI tracks to share state.";
                ToolTipService.SetShowOnDisabled(share, true);
            }
            Separator();
            Add("Mute Selected Tracks", (_, _) => MonitorTracks(true, true), requiresEdit: false);
            Add("Unmute Selected Tracks", (_, _) => MonitorTracks(true, false), requiresEdit: false);
            Add("Solo Selected Tracks", (_, _) => MonitorTracks(false, true), requiresEdit: false);
            Add("Unsolo Selected Tracks", (_, _) => MonitorTracks(false, false), requiresEdit: false);
            Separator();
            var cut = Add("Cut", OnCutClick, "Ctrl+X", editable);
            var copy = Add("Copy", OnCopyClick, "Ctrl+C", requiresEdit: false);
            var paste = Add("Paste", OnPasteClick, "Ctrl+V", enabled: false);
            BindMusicMenu(cut, copy, paste, surface, captured: MusicCommandContext.For(document,
                view, MusicCommandContext.Site.Header, view.TrackHeaders.SelectedTrackId), explicitOnly: true);
            Add("Duplicate Nearby", OnArrangementHeaderDuplicateClick, "Ctrl+D", editable);
            Add("Duplicate Together", (_, _) => DuplicateSelectedTracks(TrackCopyPlacement.Together), enabled: editable);
            if (logical && tracks.All(t => t.ParentId.HasValue))
                Add("Duplicate and Share State", OnArrangementHeaderDuplicateAndShareStateClick, enabled: editable);
            Separator();
            Add("Move Up", (_, _) => SortTracks(TrackOrderAction.Up), enabled: editable);
            Add("Move Down", (_, _) => SortTracks(TrackOrderAction.Down), enabled: editable);
            Add("Reverse Track Order", (_, _) => SortTracks(TrackOrderAction.Reverse), enabled: editable);
            Separator();
            Add("Select All Tracks", (_, _) => SelectAllTrackHeaders(true), "Ctrl+A", requiresEdit: false);
            Add("Deselect All", (_, _) => SelectAllTrackHeaders(false), "Ctrl+Shift+A", requiresEdit: false);
            Add("Delete…", OnArrangementHeaderDeleteClick, "Del", editable);
            return;
        }
        if (header.Kind == ArrangementLaneKind.Conductor)
            Add("Open", OnArrangementHeaderOpenClick, requiresEdit: false);
        if (header.Kind != ArrangementLaneKind.Conductor)
            Add("Rename…", OnArrangementHeaderRenameClick, "F2", editable);
        if (header.Kind is ArrangementLaneKind.LogicalTrack
            or ArrangementLaneKind.PureMidiTrack)
        {
            Add(
                "Properties…",
                OnArrangementTrackPropertiesClick,
                "Ctrl+P",
                editable);
        }
        if (header.Kind == ArrangementLaneKind.LogicalTrack)
        {
            Add("Edit Event Instrument…", OnArrangementHeaderEditEventInstrumentClick,
                enabled: header.ParentId.HasValue, requiresEdit: false);
            Add("Change Event Instrument…", OnTrackHeaderBindClick,
                enabled: editable && _session.Project?.EventInstruments.Count > 0);
            Add("Share Instrument State With…", (_, _) => ShareSelectedTracks(),
                enabled: editable && _session.Project?.Tracks.Any(t =>
                    t.Id != header.ObjectId && t.EventInstrumentUsageId.HasValue) == true);
            Add("Make Independent", OnTrackMakeIndependentClick,
                enabled: editable && header.IsSharedGroup);
        }
        if (header.Kind == ArrangementLaneKind.PureMidiTrack)
        {
            Add("Share MIDI Channel With…", (_, _) => ShareSelectedTracks(),
                enabled: editable && _session.Project?.PureMidiTracks.Count > 1);
            Add("Make Independent", OnTrackMakeIndependentClick,
                enabled: editable && header.IsSharedGroup);
        }
        if (header.Kind != ArrangementLaneKind.Conductor) Separator();
        if (header.Kind != ArrangementLaneKind.Conductor)
        {
            var cut = Add("Cut", OnCutClick, "Ctrl+X", editable);
            var copy = Add("Copy", OnCopyClick, "Ctrl+C", header.ObjectId is not null, requiresEdit: false);
            var paste = Add("Paste", OnPasteClick, "Ctrl+V", enabled: false);
            BindMusicMenu(cut, copy, paste, surface,
                captured: MusicCommandContext.For(_session.Document, _session.ActiveWorkspace,
                    MusicCommandContext.Site.Header, header.ObjectId), explicitOnly: true);
            Add("Duplicate", OnArrangementHeaderDuplicateClick, "Ctrl+D", editable);
            if (header.Kind == ArrangementLaneKind.LogicalTrack)
            {
                Add("Duplicate and Share State",
                    OnArrangementHeaderDuplicateAndShareStateClick,
                    enabled: editable && header.ParentId.HasValue);
            }
            Separator();
        }
        if (view.IsArrangement && header.Kind is ArrangementLaneKind.LogicalTrack or ArrangementLaneKind.PureMidiTrack)
        {
            bool hasSegments = ArrangementHeaderSegmentCount(header) > 0;
            Add("Select All Segments on Track", OnTrackHeaderSelectSegmentsClick, enabled: hasSegments, requiresEdit: false);
            Add("Add Track Segments to Selection", OnTrackHeaderAddSegmentsToSelectionClick, enabled: hasSegments, requiresEdit: false);
            Separator();
        }
        if (header.Kind != ArrangementLaneKind.Conductor)
        {
            (bool canMoveUp, bool canMoveDown) = ArrangementHeaderMoveAvailability(header);
            Add("Move Up", OnArrangementHeaderMoveUpClick, enabled: editable && canMoveUp);
            Add("Move Down", OnArrangementHeaderMoveDownClick, enabled: editable && canMoveDown);
            Separator();
            Add("Delete…", OnArrangementHeaderDeleteClick, enabled: editable);
        }
        if (view.IsArrangement && header.Kind == ArrangementLaneKind.Conductor)
        {
            Add("New Logical Track", OnNewTrackClick, enabled: _session.CanEditProject);
            Add("New Logical Track with Instrument…", OnNewTrackWithInstrumentClick,
                enabled: _session.CanEditProject);
            Add("New MIDI Track…", OnNewRawMidiTrackClick, enabled: _session.CanEditProject);
        }
    }
}
