using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Application;
using Midora.Domain;
using Midora.Desktop.Presentation.Interaction;

namespace Midora.Desktop;

public partial class MainWindow
{
    internal InstrumentChangeOwner? InstrumentOwner(WorkspaceViewModel workspace) => GetInstrumentLaneOwner(workspace) is { } owner
        ? owner.Midi is { } midi ? new(midi.Id) : new(owner.Voice!.Id, owner.Instrument!.Id) : null;

    internal void PublishInstrumentSelection(WorkspaceViewModel workspace, CompressedMidoraIdSet ids)
    {
        workspace.Selection.AdoptMaterialized(ids);
        ClearTimelineCommandTargets();
        _session.RefreshWorkspaceSelection(workspace);
    }

    internal async void RunInstrumentAction(WorkspaceViewModel workspace, string action, Action? completed = null,
        long delta = 0, bool duplicate = false, TimelineObjectSelection? partition = null)
    {
        if (action is "Copy" or "Cut" or "Paste")
        {
            if (!ReferenceEquals(_session.ActiveWorkspace, workspace)) return;
            var context = MusicCommandContext.For(_session.Document, workspace, MusicCommandContext.Site.Inst);
            if (context == null) { RejectStructureClipboard(); return; }
            await InvokeMusicAsync(this, Enum.Parse<MusicAction>(action), direct: context);
            completed?.Invoke();
            return;
        }
        if (action == "Deselect All" && ReferenceEquals(workspace, _session.ActiveWorkspace))
        {
            DeselectTimelineObjects(workspace);
            completed?.Invoke();
            return;
        }
        if (_session.Document is null || InstrumentOwner(workspace) is not { } owner
            || !_session.CanEditProject && action != "Properties" || !ReferenceEquals(workspace, _session.ActiveWorkspace)) return;
        if (partition != null && (!ReferenceEquals(partition.AllIds, workspace.Selection.SharedIds)
            || partition.FilterVersion != (ActiveListView(workspace)?.FilterVersion ?? 0))) return;
        var ids = partition?.InstrumentMembers ?? workspace.Selection.SharedIds;
        var retained = partition?.AllIds.Except(ids);
        if (retained?.Count == 0) retained = null;
        try
        {
            if (action == "Move" && duplicate)
            { await ExecuteWorkspaceEditAsync(ProjectDomainEditCommands.DuplicateInstrumentChanges(owner, ids, delta)); return; }
            InstrumentChangeEdit edit = new(action switch
            {
                "Move" => InstrumentChangeOperation.Move, "Delete" => InstrumentChangeOperation.Delete,
                "Flip" => InstrumentChangeOperation.Flip, "Scale" => InstrumentChangeOperation.Scale,
                "Quantize" => InstrumentChangeOperation.Quantize, _ => InstrumentChangeOperation.Properties
            }, TickDelta: delta);
            if (action is "Scale" or "Properties")
            {
                var read = await ReadSelectionInputAsync((project, token) =>
                {
                    var source = InstrumentChangeSelectionQuery.Capture(project, owner);
                    long min = long.MaxValue, max = 0; InstrumentChangeValue first = default;
                    int count = 0; bool tickSame = true, msbSame = true, lsbSame = true, programSame = true;
                    foreach (var group in InstrumentChangeSelectionQuery.EnumerateGroups(source.Groups, ids, token))
                    {
                        var value = source.Read(group) ?? throw new InvalidOperationException("Incomplete Instrument Change.");
                        if (count++ == 0) first = value;
                        min = Math.Min(min, value.Tick); max = Math.Max(max, value.Tick);
                        tickSame &= first.Tick == value.Tick; msbSame &= first.BankMsb == value.BankMsb;
                        lsbSame &= first.BankLsb == value.BankLsb; programSame &= first.Program == value.Program;
                    }
                    return (min, max, first, count, tickSame, msbSame, lsbSame, programSame);
                });
                if (!read.Completed || read.Value.count == 0) return;
                var value = read.Value;
                if (action == "Properties" && value.count == 1 && _session.CanEditProject && retained == null
                    && partition?.FilterVersion is null or 0)
                { EditInstrumentChange(workspace, value.first.Tick, value.first.Id); return; }
                if (!PrepareForModalSurface()) return;
                if (action == "Scale")
                {
                    var dialog = new ScaleSelectionDialog(value.max - value.min, false) { Owner = this };
                    if (ShowModalDialog(dialog) != true) return;
                    edit = edit with { Scale = dialog.ScaleFactor };
                }
                else
                {
                    var properties = new ObjectPropertiesViewModel();
                    PropertyField Field(string key, string label, long number, bool same) => new(key, label,
                        number.ToString(CultureInfo.InvariantCulture), valueState: same ? PropertyFieldValueState.SameValue : PropertyFieldValueState.Mixed);
                    properties.Replace("Instrument Changes", $"{value.count:N0} selected", [
                        Field("Tick", "Tick", value.first.Tick, value.tickSame),
                        Field("MSB", "Bank MSB", value.first.BankMsb, value.msbSame),
                        Field("LSB", "Bank LSB", value.first.BankLsb, value.lsbSame),
                        Field("Program", "Program", value.first.Program, value.programSame)]);
                    var dialog = new ObjectPropertiesDialog(_session, workspace, properties, changes =>
                        changes.Count == 0 ? null : ProjectDomainEditCommands.EditInstrumentChanges(owner, ids, new(InstrumentChangeOperation.Properties,
                            Tick: Number("Tick"), BankMsb: Small("MSB"), BankLsb: Small("LSB"), Program: Small("Program"))),
                            retained) { Owner = this, ListView = partition == null ? null : ActiveListView(workspace) };
                    ShowModalDialog(dialog);
                    long? Number(string key) => properties.Fields.First(field => field.Key == key) is { HasPendingChange: true } field
                        ? long.Parse(field.Value, CultureInfo.InvariantCulture) : null;
                    int? Small(string key) => Number(key) is { } n ? checked((int)n) : null;
                    return;
                }
            }
            if (action == "Quantize")
            {
                if (!PrepareForModalSurface()) return;
                var dialog = new QuantizeSelectionDialog(false) { Owner = this };
                if (ShowModalDialog(dialog) != true) return;
                edit = edit with { Grid = dialog.Grid };
            }
            var command = ProjectDomainEditCommands.EditInstrumentChanges(owner, ids, edit);
            await ExecuteStagedProjectOperationAsync(command.Name, command, workspace, retainedSelectionIds: retained);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { ShowError(action + " Instrument Changes", exception.Message); }
        finally { completed?.Invoke(); }
    }

    internal ContextMenu InstrumentMenu(WorkspaceViewModel workspace, bool hasSelection, Action? completed = null,
        TimelineObjectSelection? partition = null, long? here = null, bool floating = false)
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(StyleProperty, typeof(ContextMenu));
        var copy = Add("Copy", "Ctrl+C");
        var cut = Add("Cut", "Ctrl+X");
        var paste = partition is { IsMixed: false } && ActiveArea == EditorArea.Objects ? null : Add("Paste", "Ctrl+V");
        var context = MusicCommandContext.For(_session.Document, workspace, MusicCommandContext.Site.Inst);
        if (context is { } inst && partition != null && ActiveListView(workspace) is { } list)
            context = inst with { FilterVersion = partition.FilterVersion, ListVersion = list.Version };
        if (partition != null && context is { } selected)
            BindCopyItems(selected, workspace, cut, copy, partition, notes: false);
        if (!floating && paste != null)
            BindMusicMenu(hasSelection && partition == null ? cut : null, hasSelection && partition == null ? copy : null,
                paste, null, here.HasValue ? Add("Paste", "", "Paste Here") : null, here, captured: context, explicitOnly: true);
        Add("Delete", "Del");
        menu.Items.Add(new Separator()); Add("Flip", "", "Flip Horizontal"); Add("Scale", "Ctrl+Q", "Scale…");
        Add("Quantize", "", "Quantize…"); Add("Properties", "Ctrl+P", "Properties…");
        if (!floating && partition == null && hasSelection)
        {
            var locate = new MenuItem { Header = "Locate in List" };
            locate.Click += (_, _) => LocateInList(workspace);
            menu.Items.Add(locate);
        }
        return menu;
        MenuItem Add(string action, string gesture, string? title = null)
        {
            var item = new MenuItem { Header = title ?? action, InputGestureText = gesture,
                IsEnabled = (_session.CanEditProject || action is "Copy" or "Properties") && action != "Paste" && hasSelection };
            SetTimelineCommandIcon(item);
            if (action is "Copy" or "Cut" or "Paste")
                item.Click += async (_, _) =>
                {
                    await InvokeMusicAsync(item, Enum.Parse<MusicAction>(action), partition, partition is null ? null : false);
                    completed?.Invoke();
                };
            else item.Click += (_, _) => RunInstrumentAction(workspace, action, completed, partition: partition);
            menu.Items.Add(item);
            return item;
        }
    }
}
