using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Site = Midora.Desktop.MusicCommandContext.Site;

namespace Midora.Desktop;

public partial class MainWindow
{
    private ListBox? BrowserListTarget => ActiveArea == EditorArea.Browser &&
        _session.ActiveWorkspace is TimelineWorkspaceViewModel ? CommandElement as ListBox : null;

    private sealed record EditTarget(long Version, long Selection, long? HeaderSelection, long Publication,
        WeakReference<IInputElement>? Text, long? ListVersion);
    private long? ActiveListVersion => ActiveArea == EditorArea.Objects
        ? _session.ActiveWorkspace?.ObjectList.Source?.View.Version : null;

    private long RegionSelectionRevision => ActiveArea == EditorArea.SegmentStrip
        && _session.ActiveWorkspace is TimelineWorkspaceViewModel timeline
        ? timeline.Strip.Selection.Revision : _session.ActiveWorkspace?.Selection.Revision ?? -1;

    private void PrepareEditorMenu(DependencyObject? focus)
    {
        var workspace = _session.ActiveWorkspace;
        var text = IsTextClipboardTarget(focus) ? focus as IInputElement : null;
        var ticket = new EditTarget(_regionVersion, RegionSelectionRevision,
            HeaderHost?.TrackHeaders.SelectionVersion,
            _session.Document?.PublicationRevision ?? -1, text == null ? null : new(text), ActiveListVersion);
        EditDuplicate.Tag = EditSelectAll.Tag = ticket;
        EditDuplicate.IsEnabled = false;
        EditSelectAll.IsEnabled = text != null ? ApplicationCommands.SelectAll.CanExecute(null, text)
            : HeaderHost?.TrackHeaders.Rows?.ArrangementLanes.Any(l => l.CanContainSegments) == true ||
                ActiveArea is EditorArea.SegmentStrip or EditorArea.Objects or EditorArea.Arrangement or EditorArea.Tempo or EditorArea.Meta
                or EditorArea.ConductorList or EditorArea.Events or EditorArea.Piano or EditorArea.Velocity or EditorArea.InstrumentChanges;
        if (workspace != null && text == null)
            EditDuplicate.IsEnabled = _session.CanEditProject && AllowsRegionSelection(workspace, Key.D) == true;
    }

    private bool IsCurrent(EditTarget ticket) => ticket.Version == _regionVersion &&
        ticket.ListVersion == ActiveListVersion &&
        ticket.Selection == RegionSelectionRevision
        && ticket.HeaderSelection == HeaderHost?.TrackHeaders.SelectionVersion
        && ticket.Publication == (_session.Document?.PublicationRevision ?? -1);

    private bool HandledByEditor(object sender, RoutedCommand command)
    {
        if (sender is not MenuItem { Tag: EditTarget ticket }) return false;
        if (!IsCurrent(ticket))
        {
            if (ticket.Text is null) ShowError("Select All", MusicCommandContext.Changed);
            return true;
        }
        if (ticket.Text is null) return false;
        if (ticket.Text.TryGetTarget(out var text) && command.CanExecute(null, text)) command.Execute(null, text);
        return true;
    }

    // No enumeration or page reads during a focus change. Only an invocation
    // without a typed source or cached partition needs background classification.
    private bool? AllowsRegionSelection(WorkspaceViewModel workspace, Key key)
    {
        if (ActiveArea == EditorArea.SegmentStrip)
            return (StripShortcut(key).HasValue || key is Key.C or Key.X) && workspace is TimelineWorkspaceViewModel view
                && view.Strip is { IsPresented: true, Editing: not null, Selection.Ids.Count: > 0 };
        if (ActiveArea == EditorArea.Browser)
            return key is Key.X or Key.C or Key.Delete or Key.D && CommandElement is ListBox { SelectedItem: not null };
        if (HeaderRegion)
            return (key is Key.P or Key.C or Key.X or Key.Delete or Key.D ||
                key == Key.F2 && HeaderHost?.TrackHeaders.SelectedIds.Count == 1) && TrySelectedTrack(out _);
        if (workspace.Selection.Primary is not { } primary) return false;
        if (ActiveArea == EditorArea.Structure)
            return key is Key.P or Key.C or Key.X or Key.Delete && CommandElement is ListBox list
                && TryGetInstrumentStructureItemId(list.SelectedItem, out var current) && current == primary;
        if (ActiveArea is EditorArea.None or EditorArea.AllTracks) return false;
        if (ActiveArea is EditorArea.Arrangement or EditorArea.Tempo or EditorArea.Meta or EditorArea.ConductorList)
            return true;

        var cached = GetCachedObjectListSelection(workspace);
        if (ActiveArea == EditorArea.Objects)
        {
            if (workspace.ObjectList.Source?.View is not { Current: true }) return false;
            if (workspace.ObjectList.HasFilter && cached is null) return null;
            if (cached is { Ids.Count: 0 }) return false;
        }
        if (cached?.IsMixed == true) return key == Key.Delete;
        if (workspace is InstrumentWorkspaceViewModel instrument && workspace.Selection.SharedIds.Count == 1 &&
            MusicCommandContext.StructureKind(instrument, primary) != null) return false;
        if (workspace is TimelineWorkspaceViewModel { IsSegment: true } timeline &&
            workspace.Selection.SharedIds.Count == 1 && timeline.ParameterLaneOptions.Any(p => p.LaneId == primary))
            return ActiveArea == EditorArea.Events && timeline.GetActiveParameterLaneOption()?.LaneId == primary;
        var source = workspace.Selection.HomogeneousTimelineSource ?? cached?.HomogeneousSource;
        if (ActiveArea == EditorArea.Objects)
        {
            if (cached == null && source == null) return null;
            return key is not (Key.C or Key.X) || cached?.CanCopyOrCut != false;
        }
        if (source.HasValue)
            return CommandSurface is { } surface && IsTimelineSelectionSourceCompatible(workspace, surface, source.Value);
        if (cached != null)
            return ActiveArea switch
            {
                EditorArea.Events when key is Key.C or Key.X or Key.P or Key.Delete &&
                    CommandSurface is { } events && GetTimelineSelectionSource(workspace, events) is { } current
                    && cached.IncludesEventLane(current) => true,
                EditorArea.Events when workspace is TimelineWorkspaceViewModel view =>
                    view.GetActiveParameterLaneOption()?.IsOpaqueMidiLane == true && cached.Opaque.Count == cached.Ids.Count,
                EditorArea.InstrumentChanges => cached.InstrumentMembers.Count == cached.Ids.Count,
                _ => false
            };
        if (workspace is InstrumentWorkspaceViewModel && MusicContext(CommandSurface)?.Place == Site.Curve)
            return ActiveArea == EditorArea.Events;
        return null;
    }

    private bool TryHandleRegionKey(KeyEventArgs e)
    {
        if (EditMenu.IsSubmenuOpen) return false;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (CommandElement is InstrumentChangeLane inst &&
            (e.Key == Key.Escape || e.Key == Key.A || ctrl && e.Key == Key.V))
            return inst.HandleShortcut(e);
        bool rename = HeaderRegion && e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None;
        if (!rename && e.Key != Key.Delete && (!ctrl || e.Key is not (Key.P or Key.Q or Key.E or Key.T or Key.C or Key.X or Key.D)))
            return false;
        if (_session.ActiveWorkspace is not { } workspace || ProjectTree.IsKeyboardFocusWithin) return false;
        e.Handled = true;
        InvokeRegionSelectionCommand(workspace, e.Key);
        return true;
    }

    private async void InvokeRegionSelectionCommand(WorkspaceViewModel workspace, Key key)
    {
        try
        {
            if (key is Key.P or Key.Q or Key.E or Key.T or Key.F2 && _session.IsInstrumentKeyboardPreview)
            {
                var target = CommandElement;
                if (!await PrepareForModalSurfaceAsync() || !ReferenceEquals(target, CommandElement)) return;
            }
            if (key != Key.C && !(key == Key.P && HeaderRegion) && !_session.CanEditProject) return;
            var allowed = AllowsRegionSelection(workspace, key);
            if (!allowed.HasValue && key is Key.C or Key.X)
            {
                // Classification may read many pages. It must be protected by
                // the same reservation and timer as the eventual copy/cut.
                await InvokeMusicAsync(this, key == Key.C ? MusicAction.Copy : MusicAction.Cut,
                    classifyShortcut: true);
                return;
            }
            if (!allowed.HasValue)
            {
                long version = _regionVersion, input = InputVersion;
                if (await ReadObjectListSelectionAsync(workspace) == null || _regionVersion != version || input != InputVersion
                    || !ReferenceEquals(workspace, _session.ActiveWorkspace) || IsTextEditingFocus() || IsTransientInputSurfaceOpen()
                    || _session.IsMainWindowTaskLocked) return;
                allowed = AllowsRegionSelection(workspace, key);
            }
            if (allowed != true) return;
            if (ActiveArea == EditorArea.SegmentStrip && StripShortcut(key) is { } stripAction)
            {
                if (CommandSurface is { } surface && TryGetStripEditor(surface, out var page)
                    && SegmentStripTarget.Capture(page.Strip) is { } target)
                    RunStripCommand(surface, target, stripAction);
                return;
            }
            if (ActiveArea == EditorArea.InstrumentChanges && GetCachedObjectListSelection(workspace)?.IsMixed != true)
            {
                string? action = key switch
                {
                    Key.X => "Cut", Key.C => "Copy", Key.P => "Properties", Key.Q => "Scale", Key.Delete => "Delete", _ => null
                };
                if (action != null) RunInstrumentAction(workspace, action);
                return;
            }
            switch (key)
            {
                case Key.F2: OnArrangementHeaderRenameClick(this, new()); break;
                case Key.X: OnCutClick(this, new()); break;
                case Key.C: OnCopyClick(this, new()); break;
                case Key.P: if (PrepareForModalSurface()) TryOpenActiveProperties(); break;
                case Key.Q or Key.T or Key.E: TryInvokeTimelineSelectionOperationShortcut(key); break;
                case Key.D: DuplicateFocusedSelection(); break;
                case Key.Delete:
                    if (BrowserListTarget is { } list) OnEventInstrumentBrowserDeleteClick(list, new());
                    else if (HeaderRegion) OnArrangementHeaderDeleteClick(this, new());
                    else DeleteWorkspaceSelection();
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError("Selection", ex.Message); }
    }
}
