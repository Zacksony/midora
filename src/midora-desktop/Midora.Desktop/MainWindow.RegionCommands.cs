using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Site = Midora.Desktop.MusicCommandContext.Site;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

public partial class MainWindow
{
    private bool CanPasteBrowserInstrument() => _session.CanEditProject &&
        _projectClipboard?.Kind == ProjectObjectClipboardKind.EventInstrument &&
        ReferenceEquals(_session.Document, _clipboardDocument);

    private ListBox? BrowserListTarget => ActiveArea == EditorArea.Browser &&
        _session.ActiveWorkspace is TimelineWorkspaceViewModel ? CommandElement as ListBox : null;

    private sealed record EditTarget(long Version, long Selection, long Publication, WeakReference<IInputElement>? Text);

    private async void PrepareEditorMenu(DependencyObject? focus)
    {
        var workspace = _session.ActiveWorkspace;
        var text = IsTextClipboardTarget(focus) ? focus as IInputElement : null;
        var ticket = new EditTarget(_regionVersion, workspace?.Selection.Revision ?? -1,
            _session.Document?.PublicationRevision ?? -1, text == null ? null : new(text));
        EditDuplicate.Tag = EditSelectAll.Tag = ticket;
        EditDuplicate.IsEnabled = false;
        EditSelectAll.IsEnabled = text != null ? ApplicationCommands.SelectAll.CanExecute(null, text)
            : ActiveArea is EditorArea.Objects or EditorArea.Arrangement or EditorArea.Tempo or EditorArea.Meta
                or EditorArea.ConductorList or EditorArea.Events or EditorArea.Piano or EditorArea.Velocity or EditorArea.InstrumentChanges;
        if (!IsMusicCandidate)
        {
            EditCopy.Tag = EditCut.Tag = EditPaste.Tag = ticket;
            EditCut.IsEnabled = text != null && ApplicationCommands.Cut.CanExecute(null, text);
            EditCopy.IsEnabled = text != null && ApplicationCommands.Copy.CanExecute(null, text);
            EditPaste.IsEnabled = text != null ? ApplicationCommands.Paste.CanExecute(null, text) : CanPasteLocal();
        }
        if (workspace == null || text != null) return;
        try
        {
            if (!IsMusicCandidate && AllowsRegionSelection(workspace, Key.C) is null)
                await ReadObjectListSelectionAsync(workspace);
            if (!ReferenceEquals(ticket, EditDuplicate.Tag) || !IsCurrent(ticket)) return;
            EditDuplicate.IsEnabled = _session.CanEditProject && AllowsRegionSelection(workspace, Key.D) == true;
            if (!IsMusicCandidate)
            {
                EditCopy.IsEnabled = AllowsRegionSelection(workspace, Key.C) == true;
                EditCut.IsEnabled = EditCopy.IsEnabled && _session.CanEditProject &&
                    BrowserListTarget?.SelectedItem is not EventInstrumentBrowserRow { UsageCount: > 0 };
            }
        }
        catch (Exception e) { _session.SetStatusMessage($"Selection: {e.Message}", isError: true); }
    }

    private bool IsCurrent(EditTarget ticket) => ticket.Version == _regionVersion &&
        ticket.Selection == (_session.ActiveWorkspace?.Selection.Revision ?? -1)
        && ticket.Publication == (_session.Document?.PublicationRevision ?? -1);

    private bool HandledByEditor(object sender, RoutedCommand command)
    {
        if (sender is not MenuItem { Tag: EditTarget ticket }) return false;
        if (!IsCurrent(ticket)) return true;
        if (ticket.Text is null) return false;
        if (ticket.Text.TryGetTarget(out var text) && command.CanExecute(null, text)) command.Execute(null, text);
        return true;
    }

    private bool CanPasteLocal()
    {
        if (!_session.CanEditProject || _projectClipboard is not { } payload
            || !ReferenceEquals(_session.Document, _clipboardDocument)) return false;
        var kind = payload.Kind;
        return ActiveArea switch
        {
            EditorArea.Browser => CanPasteBrowserInstrument(),
            EditorArea.Headers => IsArrangementHeaderShortcutContext() && TryGetArrangementHeaderContext(out var header)
                && CanPasteArrangementHeader(header),
            EditorArea.Arrangement => kind is Kind.Segments or Kind.MidiSegments or Kind.ArrangementSegments,
            EditorArea.Tempo or EditorArea.Meta or EditorArea.ConductorList => kind == Kind.ConductorEvents,
            EditorArea.InstrumentChanges => kind == Kind.InstrumentChanges,
            EditorArea.Structure => CanPasteStructure(kind),
            EditorArea.Events or EditorArea.Piano or EditorArea.Objects or EditorArea.Velocity =>
                CanPasteInRoll(kind),
            _ => false
        };
    }

    private bool CanPasteStructure(Kind kind)
    {
        // Insertion may have no reference row. Replacement and step insertion
        // need a real destination in this list, not an old selection elsewhere.
        if (kind is not (Kind.LogicalParameterMapping or Kind.MappingChain or Kind.MappingStep))
            return kind == _region.Structure;
        return (kind == Kind.LogicalParameterMapping
                ? _region.Structure == kind
                : _region.Structure is Kind.MappingChain or Kind.MappingStep)
            && CommandElement is ListBox { DataContext: InstrumentWorkspaceViewModel owner } list
            && TryGetInstrumentStructureItemId(list.SelectedItem, out var id) && owner.Selection.Primary == id;
    }

    private bool CanPasteInRoll(Kind kind)
    {
        if (kind == Kind.InstrumentChanges)
            return ActiveArea is EditorArea.Piano or EditorArea.Objects &&
                _session.ActiveWorkspace is { } owner && InstrumentOwner(owner) != null;
        if (_session.ActiveWorkspace is InstrumentWorkspaceViewModel instrument)
            return instrument.GetRenderLane(instrument.ActiveRenderLaneIndex) != null &&
                (kind == Kind.SubVoiceTimelineEvents || kind == Kind.ValueCurveContent && ActiveArea == EditorArea.Events);
        if (_session.ActiveWorkspace is not TimelineWorkspaceViewModel { IsSegment: true } segment) return false;
        if (kind is Kind.LogicalNotes or Kind.DirectMidiNotes) return ActiveArea != EditorArea.Events;
        if (ActiveArea == EditorArea.Velocity) return false;
        if (segment.TabIconKind == WorkspaceTabIconKind.PureMidiTrack)
            return kind is Kind.DirectMidiEvents or Kind.OpaqueMidiEvents &&
                (ActiveArea != EditorArea.Events || segment.GetActiveParameterLaneOption() is { } lane &&
                    lane.IsOpaqueMidiLane == (kind == Kind.OpaqueMidiEvents));
        return kind == Kind.LogicalParameterLane ||
            kind == Kind.LogicalParameterLaneContent && segment.GetActiveParameterLaneOption()?.LaneId != null;
    }

    // No enumeration or page reads during a focus change. Only an invocation
    // without a typed source or cached partition needs background classification.
    private bool? AllowsRegionSelection(WorkspaceViewModel workspace, Key key)
    {
        if (ActiveArea == EditorArea.Browser)
            return key is Key.X or Key.C or Key.Delete or Key.D && CommandElement is ListBox { SelectedItem: not null };
        if (ActiveArea == EditorArea.Headers)
            return key is Key.P or Key.C or Key.X or Key.Delete or Key.D && IsArrangementHeaderShortcutContext();
        if (workspace.Selection.Primary is not { } primary) return false;
        if (ActiveArea == EditorArea.Structure)
            return key is Key.P or Key.C or Key.X or Key.Delete && CommandElement is ListBox list
                && TryGetInstrumentStructureItemId(list.SelectedItem, out var current) && current == primary;
        if (ActiveArea is EditorArea.None or EditorArea.AllTracks) return false;
        if (ActiveArea is EditorArea.Arrangement or EditorArea.Tempo or EditorArea.Meta or EditorArea.ConductorList)
            return true;

        var cached = GetCachedObjectListSelection(workspace);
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
        if (e.Key != Key.Delete && (!ctrl || e.Key is not (Key.P or Key.Q or Key.E or Key.T or Key.C or Key.X or Key.D)))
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
            if (key != Key.C && !_session.CanEditProject) return;
            var allowed = AllowsRegionSelection(workspace, key);
            if (!allowed.HasValue)
            {
                long version = _regionVersion, input = InputVersion;
                if (await ReadObjectListSelectionAsync(workspace) == null || _regionVersion != version || input != InputVersion
                    || !ReferenceEquals(workspace, _session.ActiveWorkspace) || IsTextEditingFocus() || IsTransientInputSurfaceOpen()
                    || _session.IsMainWindowTaskLocked) return;
                allowed = AllowsRegionSelection(workspace, key);
            }
            if (allowed != true) return;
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
                case Key.X: OnCutClick(this, new()); break;
                case Key.C: OnCopyClick(this, new()); break;
                case Key.P: if (PrepareForModalSurface()) TryOpenActiveProperties(); break;
                case Key.Q or Key.T or Key.E: TryInvokeTimelineSelectionOperationShortcut(key); break;
                case Key.D: DuplicateFocusedSelection(); break;
                case Key.Delete:
                    if (BrowserListTarget is { } list) OnEventInstrumentBrowserDeleteClick(list, new());
                    else if (IsArrangementHeaderShortcutContext()) OnArrangementHeaderDeleteClick(this, new());
                    else DeleteWorkspaceSelection();
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _session.SetStatusMessage($"Selection: {ex.Message}", isError: true); }
    }
}
