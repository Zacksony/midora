using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

public partial class MainWindow
{
    private readonly ConditionalWeakTable<TimelineObjectListPane, ObjectListInteraction> _objectListInteractions = new();
    private readonly ConditionalWeakTable<WorkspaceViewModel, ObjectListSelectionCache> _objectListSelections = new();
    private TimelineObjectListPane? _pendingObjectListCommandFocus;

    private sealed class ObjectListFocusRestoration(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    private IDisposable? PreserveObjectListCommandFocus()
    {
        TimelineObjectListPane? pane = _pendingObjectListCommandFocus ?? CommandElement as TimelineObjectListPane;
        if (pane?.DataContext is not WorkspaceViewModel || !pane.IsVisible) return null;
        var version = _regionVersion;
        return new ObjectListFocusRestoration(() =>
        {
            if (version == _regionVersion && CommandElement == pane) RestoreRegionLater();
        });
    }

    private sealed class ObjectListInteraction
    {
        public bool Attached;
        public CancellationTokenSource Cancellation = new();
        public void Cancel() { Cancellation.Cancel(); Cancellation.Dispose(); Cancellation = new(); }
    }

    private sealed class ObjectListSelectionCache
    {
        public long DocumentRevision = -1;
        public long SelectionRevision = -1;
        public TimelineObjectSelection? Value;
    }

    private void OnTimelineObjectListLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TimelineObjectListPane pane) return;
        ObjectListInteraction state = _objectListInteractions.GetOrCreateValue(pane);
        if (!state.Attached)
        {
            state.Attached = true;
            pane.SelectionRequested += OnTimelineObjectListSelectionRequested;
            pane.PropertiesRequested += async (_, row) =>
            {
                try
                {
                    if (pane.DataContext is not WorkspaceViewModel workspace) return;
                    await SelectObjectListRowAsync(pane, row);
                    if (!ReferenceEquals(_session.ActiveWorkspace, workspace) || !ReferenceEquals(pane.DataContext, workspace)
                        || workspace.Selection.Primary != row.Id || !row.IsSelected(workspace.Selection.IdSet)
                        || GetCachedObjectListSelection(workspace) is not { } current) return;
                    if (row.IsInstrumentChange)
                    { RunInstrumentAction(workspace, "Properties", () => pane.Focus(), partition: current); return; }
                    if (current.Ids.Count == 1) await OpenListPropertiesAsync(workspace, current);
                }
                catch (Exception ex) { ShowError("Properties", ex.Message); }
            };
            pane.LocateRequested += (_, row) =>
            {
                try { LocateObjectListRow(pane, row); }
                catch (Exception ex) { ShowError("Locate", ex.Message); }
            };
            pane.ContextRequested += OnTimelineObjectListContextRequested;
            pane.ReadFailed += (_, error) => _session.SetStatusMessage($"Read object list: {error.Message}", isError: true);
            pane.PreviewMouseDown += (_, _) => state.Cancel();
            pane.PreviewKeyDown += (_, key) => { if (key.Key == Key.Escape) state.Cancel(); };
            pane.DataContextChanged += (_, change) =>
            {
                state.Cancel();
                if (change.OldValue is WorkspaceViewModel previous) previous.ObjectList.SetActive(false);
                UpdateObjectListActivity(pane, pane.IsLoaded && pane.IsVisible);
            };
        }
        UpdateObjectListActivity(pane, pane.IsVisible);
    }

    private void OnTimelineObjectListUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is TimelineObjectListPane pane) UpdateObjectListActivity(pane, false);
    }

    private void OnTimelineObjectListVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TimelineObjectListPane pane) UpdateObjectListActivity(pane, pane.IsVisible && pane.IsLoaded);
    }

    private void UpdateObjectListActivity(TimelineObjectListPane pane, bool active)
    {
        if (!active) _objectListInteractions.GetOrCreateValue(pane).Cancel();
        if (pane.DataContext is WorkspaceViewModel workspace) workspace.ObjectList.SetActive(active);
        pane.IsActive = active;
        if (pane.DataContext is WorkspaceViewModel failed && failed.ObjectList.ErrorText is { Length: > 0 } error)
            _session.SetStatusMessage($"Object list: {error}", isError: true);
    }

    internal static bool TryGetTimelineObjectOwner(WorkspaceViewModel workspace, out TimelineObjectOwner owner)
    {
        owner = default;
        if (workspace is TimelineWorkspaceViewModel { IsSegment: true, ObjectId: MidoraId segmentId } segment)
        {
            owner = new(segment.TabIconKind == WorkspaceTabIconKind.PureMidiTrack
                ? ProjectTimelineOwnerKind.DirectMidiSegment : ProjectTimelineOwnerKind.LogicalSegment, segmentId);
            return true;
        }
        if (workspace is InstrumentWorkspaceViewModel { ObjectId: MidoraId instrumentId, ActiveSubVoiceId: MidoraId voiceId })
        {
            owner = new(ProjectTimelineOwnerKind.SubVoice, voiceId, instrumentId);
            return true;
        }
        return false;
    }

    private TimelineSurface? ObjectListCommandSurface(WorkspaceViewModel workspace, bool notes) =>
        FindWorkspaceElement<TimelineSurface>(workspace is InstrumentWorkspaceViewModel
            ? notes ? "SubVoiceNotes" : "SubVoiceEvents"
            : notes ? "PrimaryTimeline" : "ParameterLanes")
        ?? FindWorkspaceElement<TimelineSurface>(workspace is InstrumentWorkspaceViewModel ? "SubVoiceNotes" : "PrimaryTimeline");

    private async void OnTimelineObjectListSelectionRequested(object? sender, TimelineObjectListSelectionEventArgs e)
    {
        if (sender is not TimelineObjectListPane pane) return;
        await SelectObjectListRangeAsync(pane, e);
    }

    private Task SelectObjectListRowAsync(TimelineObjectListPane pane, TimelineObjectListRow row) =>
        SelectObjectListRangeAsync(pane, new(0, 0, ModifierKeys.None, row, forceSingle: true));

    private async Task SelectObjectListRangeAsync(TimelineObjectListPane pane, TimelineObjectListSelectionEventArgs e)
    {
        if (pane.DataContext is not WorkspaceViewModel workspace || pane.Source is not { } source
            || _session.Project is not MidoraProject project || !TryGetTimelineObjectOwner(workspace, out var owner)) return;
        ObjectListInteraction state = _objectListInteractions.GetOrCreateValue(pane);
        state.Cancel();
        CancellationToken token = state.Cancellation.Token;
        var view = source.View;
        if (e.First < 0 && view.Filter == null)
        {
            workspace.Selection.Clear();
            _session.RefreshWorkspaceSelection(workspace);
            return;
        }
        long selectionRevision = workspace.Selection.Revision;
        long documentRevision = _session.Document!.PublicationRevision;
        CompressedMidoraIdSet basis = workspace.Selection.SharedIds;
        try
        {
            var visible = await view.IntersectAsync(basis, token);
            IReadOnlyCollection<MidoraId> range = e.First < 0 ? CompressedMidoraIdSet.Empty
                : e.First == e.Last && e.Primary is { } row
                    ? row.SelectionIds.ToArray() : await view.ReadSelectionAsync(e.First, e.Last, token);
            var prepared = await Task.Run(() =>
            {
                var touched = CompressedMidoraIdSet.Create(range, token);
                var ids = touched;
                if (!e.ForceSingle && e.Modifiers.HasFlag(ModifierKeys.Control))
                    ids = e.Modifiers.HasFlag(ModifierKeys.Shift) ? visible.Union(ids) : visible.SymmetricExcept(ids);
                // A partial raw Inst. selection isn't a selected wrapper. Selecting
                // its visible row explicitly is the only way to complete the set.
                var hidden = basis.Except(visible).Except(touched);
                return TimelineObjectSelection.Capture(project, owner, ids, token) with
                {
                    FilterVersion = view.FilterVersion, Hidden = hidden, AllIds = ids.Union(hidden)
                };
            }, token);
            token.ThrowIfCancellationRequested();
            if (!view.Current || !ReferenceEquals(pane.Source, source) || _session.Document?.PublicationRevision != documentRevision
                || workspace.Selection.Revision != selectionRevision || !_session.Workspaces.Contains(workspace)) return;
            MidoraId? primary = e.Primary is { } selected && prepared.Ids.Contains(selected.Id) ? selected.Id
                : prepared.Ids.TryGetMinimum(out MidoraId first) ? first
                : workspace.Selection.Primary is { } previous && prepared.Hidden.Contains(previous) ? previous
                : prepared.Hidden.TryGetMinimum(out var remaining) ? remaining : null;
            if (prepared.Hidden.Count == 0 && prepared.HomogeneousSource is { } homogeneous)
                workspace.Selection.RegisterTimelineMaterialization(prepared.Ids, homogeneous,
                    WorkspaceSelectionRangeMode.Replace, prepared.Ids.Count, 0);
            view.Remember(prepared.AllIds, prepared.Ids);
            workspace.Selection.AdoptMaterialized(prepared.AllIds, primary);
            CacheObjectListSelection(workspace, prepared);
            _lastTimelineCommandSurface = ObjectListCommandSurface(workspace, prepared.Notes.Count != 0);
            _session.RefreshWorkspaceSelection(workspace);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError("Select timeline objects", ex.Message); }
    }

    private void CacheObjectListSelection(WorkspaceViewModel workspace, TimelineObjectSelection selection)
    {
        ObjectListSelectionCache cache = _objectListSelections.GetOrCreateValue(workspace);
        cache.Value = selection;
        cache.SelectionRevision = workspace.Selection.Revision;
        cache.DocumentRevision = _session.Document?.PublicationRevision ?? -1;
    }

    private TimelineObjectListSource.Projection? ActiveListView(WorkspaceViewModel workspace) =>
        ActiveArea == EditorArea.Objects ? workspace.ObjectList.Source?.View : null;

    private TimelineObjectSelection? GetCachedObjectListSelection(WorkspaceViewModel workspace) =>
        GetCachedSelectionPartition(workspace, ActiveListView(workspace));

    private TimelineObjectSelection? GetCachedSelectionPartition(WorkspaceViewModel workspace,
        TimelineObjectListSource.Projection? view) =>
        _objectListSelections.TryGetValue(workspace, out var cache)
        && cache.SelectionRevision == workspace.Selection.Revision
        && cache.DocumentRevision == _session.Document?.PublicationRevision
        && cache.Value?.FilterVersion == (view?.FilterVersion ?? 0)
        && ReferenceEquals(cache.Value?.AllIds, workspace.Selection.SharedIds) ? cache.Value : null;

    private bool IsObjectListSelectionCommandContext(WorkspaceViewModel workspace) =>
        TryGetTimelineObjectOwner(workspace, out _)
        && (GetCachedObjectListSelection(workspace) is not null
            || ActiveArea == EditorArea.Objects
            || workspace.Selection.Ids.Count > 1 && CommandSurface != null);

    private async void InvokeObjectListShortcut(Key key, WorkspaceViewModel workspace)
    {
        using IDisposable? restoreFocus = PreserveObjectListCommandFocus();
        try
        {
            // An edit/Undo invalidates the cached partition. Re-resolve off the
            // Dispatcher instead of requiring another click to enable tools.
            var pane = CommandElement as TimelineObjectListPane;
            var version = _regionVersion;
            CancellationToken token = pane is null ? default : _objectListInteractions.GetOrCreateValue(pane).Cancellation.Token;
            var selection = await ReadObjectListSelectionAsync(workspace, token);
            if (version != _regionVersion || selection is null || selection.Ids.Count == 0 || selection.IsMixed
                || !ReferenceEquals(_session.ActiveWorkspace, workspace) || IsTransientInputSurfaceOpen()) return;
            if (selection.InstrumentMembers.Count != 0)
            {
                if (key is Key.P or Key.Q) RunInstrumentAction(workspace, key == Key.P ? "Properties" : "Scale",
                    RestoreRegionLater, partition: selection);
                return;
            }
            if (key == Key.P)
            {
                if (!selection.ContainsOpaque || selection.Ids.Count == 1)
                    await OpenListPropertiesAsync(workspace, selection);
                return;
            }
            if (!_session.CanEditProject || selection.HomogeneousSource is not { } source) return;
            _lastTimelineCommandSurface = ObjectListCommandSurface(workspace, selection.Notes.Count != 0);
            if (CreateTimelineSelectionOperationContext(source, selection.Ids) is not { } context) return;
            _timelineSelectionOperationContext = context with
                { RetainedIds = selection.RetainHidden, FrozenSelectionRevision = workspace.Selection.Revision };
            if (!PrepareForModalSurface()) return;
            switch (key)
            {
                case Key.Q: OnScaleSelectionClick(this, new()); break;
                case Key.T when selection.Notes.Count != 0: OnTransposeSelectionClick(this, new()); break;
                case Key.E: OnBatchEditSelectionClick(this, new()); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError("Timeline objects", ex.Message); }
    }

    private async Task OpenListPropertiesAsync(WorkspaceViewModel workspace, TimelineObjectSelection current)
    {
        if (current.FilterVersion == 0) await OpenWorkspacePropertiesCoreAsync(workspace);
        else if (current.ContainsOpaque && current.Ids.Count == 1) OpenOpaqueObjectProperties(workspace, current.Ids.First());
        else await OpenObjectSubsetPropertiesAsync(workspace, current.Ids, current.Hidden, current.HomogeneousSource,
            workspace.Selection.Revision);
    }

    private Task<TimelineObjectSelection?> ReadObjectListSelectionAsync(WorkspaceViewModel workspace,
        CancellationToken token = default) => ReadSelectionPartitionAsync(workspace, forCanvas: false, token);

    private async Task<TimelineObjectSelection?> ReadSelectionPartitionAsync(WorkspaceViewModel workspace,
        bool forCanvas, CancellationToken token)
    {
        var view = forCanvas ? null : ActiveListView(workspace);
        if (!forCanvas && ActiveArea == EditorArea.Objects && view is not { Current: true }) return null;
        if (GetCachedSelectionPartition(workspace, view) is { } cached) return cached;
        if (_session.Project is not MidoraProject project || !TryGetTimelineObjectOwner(workspace, out var owner)) return null;
        long revision = _session.Document!.PublicationRevision, selectedRevision = workspace.Selection.Revision;
        var ids = workspace.Selection.SharedIds;
        var visible = view == null ? ids : await view.IntersectAsync(ids, token);
        var selection = await Task.Run(() => TimelineObjectSelection.Capture(project, owner, visible, token) with
        {
            FilterVersion = view?.FilterVersion ?? 0, AllIds = ids, Hidden = ids.Except(visible)
        }, token);
        token.ThrowIfCancellationRequested();
        if (_session.Document?.PublicationRevision != revision || workspace.Selection.Revision != selectedRevision
            || (!forCanvas && view != ActiveListView(workspace)) || view is { Current: false }
            || !_session.Workspaces.Contains(workspace)) return null;
        // A background toolbar query must not evict a filtered List command target.
        if (!forCanvas || ActiveListView(workspace)?.Filter == null)
            CacheObjectListSelection(workspace, selection);
        return selection;
    }

    private async void OnTimelineObjectListContextRequested(object? sender, TimelineObjectListContextEventArgs e)
    {
        if (sender is not TimelineObjectListPane pane || pane.DataContext is not WorkspaceViewModel workspace) return;
        try
        {
            var view = e.Source.View;
            if (e.Row is { } row && !row.IsSelected(workspace.Selection.IdSet))
                await SelectObjectListRowAsync(pane, row);
            if (!view.Current || !ReferenceEquals(pane.Source, e.Source) || !pane.IsVisible ||
                e.Row is { } clicked && !clicked.IsSelected(workspace.Selection.IdSet)) return;
            ContextMenu menu = new() { PlacementTarget = pane, Placement = PlacementMode.MousePoint };
            menu.SetResourceReference(StyleProperty, typeof(ContextMenu));
            pane.ContextMenu = menu;
            menu.IsOpen = true;
            await PopulateObjectListMenuAsync(menu, workspace, e.Row);
        }
        catch (Exception ex) { _session.SetStatusMessage($"Object menu: {ex.Message}", isError: true); }
    }

    private void LocateObjectListRow(TimelineObjectListPane pane, TimelineObjectListRow row)
    {
        if (pane.DataContext is not WorkspaceViewModel workspace) return;
        if (row.IsInstrumentChange)
        {
            if (workspace is TimelineWorkspaceViewModel t) { t.StartTick = Math.Max(0, row.Tick - t.TickSpan / 2); t.IsLowerEditorVisible = true; }
            if (workspace is InstrumentWorkspaceViewModel v) { v.TimelineStartTick = Math.Max(0, row.Tick - v.TimelineTickSpan / 2); v.IsLowerEditorVisible = true; }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                LaneTabHeader.Find<LaneTabHost>(this, host => host.IsVisible && ReferenceEquals(host.DataContext, workspace))?.ShowInstrumentTarget()));
            return;
        }
        int visibleKeys = Math.Clamp(ObjectListCommandSurface(workspace, true)?.VisibleLaneCount ?? 24, 1, 128);
        int firstKeyLane = Math.Clamp(127 - row.Key - visibleKeys / 2, 0, 128 - visibleKeys);
        if (workspace is TimelineWorkspaceViewModel timeline)
        {
            timeline.StartTick = Math.Max(0, row.Tick - timeline.TickSpan / 2);
            if (row.IsNote) timeline.FirstLane = firstKeyLane;
            else
            {
                timeline.IsLowerEditorVisible = true;
                if (row.DirectMidiTarget is { } target) timeline.AddDirectMidiLaneTarget(target);
                _session.RefreshWorkspace(workspace);
                timeline.ActiveParameterLaneIndex = timeline.ParameterLaneOptions.ToList().FindIndex(lane =>
                    row.IsOpaque ? lane.IsOpaqueMidiLane : row.Kind == TimelineItemKind.LogicalParameterPoint
                        ? lane.ParameterId == row.ParameterId : lane.DirectMidiTarget == row.DirectMidiTarget);
                timeline.PreferCurrentParameterLaneOnNextRebuild();
                _session.RefreshWorkspace(workspace);
                ShowActiveEventLaneTab(workspace);
            }
        }
        else if (workspace is InstrumentWorkspaceViewModel instrument)
        {
            instrument.TimelineStartTick = Math.Max(0, row.Tick - instrument.TimelineTickSpan / 2);
            if (row.IsNote) instrument.TimelineFirstLane = firstKeyLane;
            else
            {
                instrument.IsLowerEditorVisible = true;
                instrument.ActiveLowerEditorIndex = 2;
                instrument.ActiveRenderLaneIndex = instrument.RenderLanes.ToList().FindIndex(lane =>
                    lane.EventMappingTarget == row.MidiTarget);
                instrument.PreferCurrentRenderLaneOnNextRebuild();
                _session.RefreshWorkspace(workspace);
                ShowActiveEventLaneTab(workspace);
            }
        }
        var input = InputVersion;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!ReferenceEquals(_session.ActiveWorkspace, workspace)) return;
            _lastTimelineCommandSurface = ObjectListCommandSurface(workspace, row.IsNote);
            if (_lastTimelineCommandSurface is { } target) ActivateCommandLane(target, input);
        }));
    }

    private async Task PopulateObjectListMenuAsync(ContextMenu menu, WorkspaceViewModel workspace,
        TimelineObjectListRow? hitRow = null, bool requireOpen = true, CancellationToken cancellationToken = default)
    {
        long revision = workspace.Selection.Revision;
        long documentRevision = _session.Document?.PublicationRevision ?? -1;
        var pasteSurface = menu.PlacementTarget as TimelineSurface;
        // Floating tools belong to their canvas even while the List has focus.
        // Only commands originating in the List use its visible subset.
        bool forCanvas = pasteSurface != null && menu.Tag is TimelineSelectionAction;
        var listView = forCanvas ? null : ActiveListView(workspace);
        long? hereTick = menu.Tag is not TimelineSelectionAction &&
            pasteSurface?.ContextTargetPosition is Point point && pasteSurface.TryGetNavigationTick(point, out long tick) ? tick : null;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "Reading selection…", IsEnabled = false });
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        RoutedEventHandler closed = (_, _) => cancellation.Cancel();
        menu.Closed += closed;
        try
        {
            var selection = await ReadSelectionPartitionAsync(workspace, forCanvas, cancellation.Token);
            if (requireOpen && !menu.IsOpen || selection is null || !Current()) return;
            menu.Items.Clear();
            bool canEdit = _session.CanEditProject;
            if (selection.FilterVersion != 0)
                Add(menu.Items, $"{selection.Ids.Count:N0} selected here · {selection.Hidden.Count:N0} hidden", () => { }, false);
            if (selection.InstrumentMembers.Count != 0)
            {
                var instrumentMenu = InstrumentMenu(workspace, true, partition: selection, here: hereTick,
                    floating: menu.Tag is TimelineSelectionAction);
                ItemCollection items = menu.Items;
                if (selection.IsMixed) { var parent = new MenuItem { Header = "For Instrument Changes" }; menu.Items.Add(parent); items = parent.Items; }
                foreach (var item in instrumentMenu.Items.Cast<object>().ToArray()) { instrumentMenu.Items.Remove(item); items.Add(item); }
            }
            if (selection.IsMixed)
            {
                MenuItem notes = new() { Header = "For Notes" };
                MenuItem events = new() { Header = "For Events" };
                if (selection.Notes.Count != 0) { menu.Items.Add(notes); PopulateType(notes.Items, true); }
                if (selection.Events.Count != 0) { menu.Items.Add(events); PopulateType(events.Items, false); }
                menu.Items.Add(new Separator());
                Add(menu.Items, "Delete All Selected", () => DeleteAll(), canEdit, "Delete");
                Add(menu.Items, "Copy", () => { }, false, "Ctrl+C");
                Add(menu.Items, "Cut", () => { }, false, "Ctrl+X");
            }
            else if (selection.InstrumentMembers.Count != 0) { }
            else if (selection.Ids.Count != 0) PopulateType(menu.Items, selection.Notes.Count != 0);
            else Add(menu.Items, "Properties…", () => { }, false, "Ctrl+P");
            menu.Items.Add(new Separator());
            Add(menu.Items, "Batch Create Notes…", () =>
            {
                _lastTimelineCommandSurface = ObjectListCommandSurface(workspace, true);
                OnBatchCreateTimelineObjectsClick(this, new());
            }, canEdit);
            var eventSurface = ObjectListCommandSurface(workspace, false);
            bool eventCreation = eventSurface is not null && GetTimelineSelectionSource(workspace, eventSurface)
                is { } eventCreationSource && !IsTimelineNoteGenerationSource(eventCreationSource)
                && IsTimelineGenerationSource(eventCreationSource);
            Add(menu.Items, "Batch Create Events…", () =>
            {
                _lastTimelineCommandSurface = eventSurface;
                OnBatchCreateTimelineObjectsClick(this, new());
            }, canEdit && eventCreation);
            if ((selection.IsMixed || selection.InstrumentMembers.Count == 0 || pasteSurface == null) && menu.Tag is not TimelineSelectionAction)
            {
                MenuItem? paste = null, here = null;
                paste = Add(menu.Items, "Paste", () => OnPasteClick(paste!, new()), false, "Ctrl+V");
                if (hereTick.HasValue) here = Add(menu.Items, "Paste Here", () => OnPasteClick(here!, new()), false);
                BindMusicMenu(null, null, paste, pasteSurface, here, hereTick, fromList: pasteSurface is null);
            }
            Add(menu.Items, "Deselect All", () => DeselectTimelineObjects(workspace), selection.Ids.Count != 0, DeselectAllGesture);
            if (hitRow is { } row && menu.PlacementTarget is TimelineObjectListPane pane)
                Add(menu.Items, "Locate", () => LocateObjectListRow(pane, row));
            if (pasteSurface != null && menu.Tag is not TimelineSelectionAction && selection.Ids.Count > 0)
                Add(menu.Items, "Locate in List", () => LocateInList(workspace));

            void DeleteAll() => Run(async () => await ExecuteStagedProjectOperationAsync("Delete timeline objects",
                ProjectDomainEditCommands.DeleteTimelineObjects(selection.Owner, selection.Ids), workspace,
                _lastTimelineCommandSurface, retainedSelectionIds: selection.RetainHidden));

            void PopulateType(ItemCollection items, bool notes)
            {
                CompressedMidoraIdSet ids = notes ? selection.Notes : selection.Events;
                CompressedMidoraIdSet retained = selection.AllIds.Except(ids);
                WorkspaceTimelineSelectionSource? source = notes ? selection.NoteSource : selection.EventSource;
                WorkspaceTimelineSelectionSource? quantizeSource = notes ? source : selection.EventQuantizeScope;
                TimelineSelectionOperationContext? operation = source is { } homogeneous
                    ? CreateTimelineSelectionOperationContext(homogeneous, ids) : null;
                if (operation is not null) operation = operation with
                    { RetainedIds = retained.Count == 0 ? null : retained, FrozenSelectionRevision = revision };
                TimelineSelectionOperationContext? quantize = quantizeSource is { } scope
                    ? CreateTimelineSelectionOperationContext(scope, ids) : null;
                if (quantize is not null) quantize = quantize with
                    { RetainedIds = retained.Count == 0 ? null : retained, FrozenSelectionRevision = revision };
                bool tools = notes || selection.CanUseEventValueTools;
                MenuItem? copyItem = null, cutItem = null;
                copyItem = Add(items, "Copy", () => Run(() => CopySubset(false)), false, selection.IsMixed ? null : "Ctrl+C");
                cutItem = Add(items, "Cut", () => Run(() => CopySubset(true)), false, selection.IsMixed ? null : "Ctrl+X");
                if (MusicContext(pasteSurface, fromList: listView != null) is { } captured)
                    BindCopyItems(captured, workspace, cutItem, copyItem, selection, notes);
                Add(items, "Delete", () => Run(async () => await ExecuteStagedProjectOperationAsync("Delete timeline objects",
                    ProjectDomainEditCommands.DeleteTimelineObjects(selection.Owner, ids), workspace,
                    _lastTimelineCommandSurface, retainedSelectionIds: retained.Count == 0 ? null : retained)), canEdit);
                items.Add(new Separator());
                AddTool("Flip Horizontal", OnFlipSelectionHorizontalClick, tools);
                if (notes) AddTool("Flip Vertical", OnFlipSelectionVerticalClick);
                AddTool("Scale…", OnScaleSelectionClick, tools, "Ctrl+Q");
                if (notes) AddTool("Transpose…", OnTransposeSelectionClick, true, "Ctrl+T");
                AddTool("Batch Edit…", OnBatchEditSelectionClick, tools, "Ctrl+E");
                if (notes)
                {
                    AddTool("Humanize…", OnHumanizeSelectionClick);
                    AddTool("Split…", OnSplitNotesClick);
                    AddTool("Join…", OnJoinNotesClick);
                }
                Add(items, "Quantize…", () =>
                {
                    SetContexts(); _timelineQuantizeOperationContext = quantize;
                    OnQuantizeSelectionClick(this, new());
                }, canEdit && quantize is not null);
                items.Add(new Separator());
                bool properties = notes || !selection.ContainsOpaque || ids.Count == 1;
                Add(items, "Properties…", () => Run(async () =>
                {
                    SetContexts();
                    if (ids.Count == 1 && selection.ContainsOpaque)
                        OpenOpaqueObjectProperties(workspace, ids.First());
                    else await OpenObjectSubsetPropertiesAsync(workspace, ids, retained, source, revision);
                }), properties, selection.IsMixed ? null : "Ctrl+P");

                void SetContexts()
                {
                    _timelineSelectionOperationContext = operation;
                    _timelineQuantizeOperationContext = quantize;
                    _lastTimelineCommandSurface = ObjectListCommandSurface(workspace, notes);
                }
                void AddTool(string text, RoutedEventHandler handler, bool enabled = true, string? gesture = null)
                    => Add(items, text, () => { SetContexts(); handler(this, new()); },
                        canEdit && enabled && operation is not null, selection.IsMixed ? null : gesture);
                async Task CopySubset(bool cut)
                {
                    SetContexts();
                    await InvokeMusicAsync(cut ? cutItem! : copyItem!, cut ? MusicAction.Cut : MusicAction.Copy, selection, notes);
                }
            }
            MenuItem Add(ItemCollection items, string text, Action action, bool enabled = true, string? gesture = null)
            {
                MenuItem item = new() { Header = text, IsEnabled = enabled, InputGestureText = gesture ?? "" };
                SetTimelineCommandIcon(item);
                item.Click += (_, _) =>
                {
                    if (!Current())
                    {
                        ShowError(text, "The selection or its Project changed. Reopen the list menu and try again.");
                        return;
                    }
                    TimelineObjectListPane? previous = _pendingObjectListCommandFocus;
                    _pendingObjectListCommandFocus = menu.PlacementTarget as TimelineObjectListPane;
                    try { action(); }
                    finally { _pendingObjectListCommandFocus = previous; }
                };
                items.Add(item);
                return item;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            menu.IsOpen = false;
            _session.SetStatusMessage($"Read selection menu: {ex.Message}", isError: true);
        }
        finally { menu.Closed -= closed; }
        bool Current() => _session.Document?.PublicationRevision == documentRevision
            && (forCanvas || listView == ActiveListView(workspace)) && listView is not { Current: false }
            && workspace.Selection.Revision == revision && ReferenceEquals(_session.ActiveWorkspace, workspace);
        async void Run(Func<Task> action)
        {
            using IDisposable? restoreFocus = PreserveObjectListCommandFocus();
            try { await action(); }
            catch (Exception ex) { ShowError("Timeline objects", ex.Message); }
        }
    }

    private async Task OpenObjectSubsetPropertiesAsync(WorkspaceViewModel workspace, CompressedMidoraIdSet ids,
        CompressedMidoraIdSet retained, WorkspaceTimelineSelectionSource? source, long selectionRevision)
    {
        if (!PrepareForModalSurface() || _session.Project is not MidoraProject project) return;
        var context = ObjectPropertiesSelectionContext.Capture(workspace) with { Ids = ids, Source = source };
        ObjectPropertiesViewModel? properties = null;
        bool read = await RunEditOperationAsync("Read Properties", async token =>
        {
            using DispatcherCoalescingProgress<TimelineEditPreparationProgress> progress = new(Dispatcher,
                TimeSpan.FromMilliseconds(100), value => _session.ActiveForegroundTask?.Report(
                    FormatTimelineEditPreparationProgress(value), value.IsIndeterminate ? null : value.OverallFraction));
            properties = await Task.Run(() => ObjectPropertiesProjection.ReadMultiSelection(project, context, token, progress), token);
            progress.Flush();
        }, canCancel: true);
        if (read && properties is { Fields.Count: > 0 } && workspace.Selection.Revision == selectionRevision)
        {
            ObjectPropertiesDialog dialog = new(_session, workspace, properties, context, retained)
                { Owner = this, ListView = ActiveListView(workspace) };
            ShowModalDialog(dialog);
            _session.RefreshWorkspaceSelection(workspace);
        }
        RestoreModalCommandFocus(workspace, _lastTimelineCommandSurface);
    }

    private void OpenOpaqueObjectProperties(WorkspaceViewModel workspace, MidoraId id)
    {
        if (!PrepareForModalSurface() || workspace is not TimelineWorkspaceViewModel timeline
            || _session.Project is not { } project) return;
        // Read-only projection with a frozen single identity; the real mixed
        // Workspace selection is never temporarily replaced.
        using TimelineWorkspaceViewModel target = new(timeline.Key, timeline.Header, timeline.Mode);
        target.Selection.Replace(id);
        ObjectPropertiesViewModel properties = new();
        ObjectPropertiesProjection.Rebuild(properties, project, target, _instrumentCatalogResolver);
        ObjectPropertiesDialog dialog = new(properties, _ => true) { Owner = this };
        ShowModalDialog(dialog);
        RestoreModalCommandFocus(workspace, _lastTimelineCommandSurface);
    }
}
