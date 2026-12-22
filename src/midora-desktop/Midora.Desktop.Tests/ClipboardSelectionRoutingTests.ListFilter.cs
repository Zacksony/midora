using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using Cc = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    private static TimelineObjectListSource.Projection Filter(WorkspaceViewModel workspace, ObjectListFilter filter)
    {
        var state = workspace.ObjectList;
        state.IsVisible = true;
        state.SetActive(true);
        state.ApplyFilter(filter);
        return state.Source!.View;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListDeletesOrCutsJustTheThirtyVisibleSelectionsAndKeepsSeventyAcrossHistory(bool cut)
    {
        using var storage = new PrivateSlot();
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        for (int n = 2; n < 100; n++)
            session.Execute(ProjectDomainEditCommands.CreateDirectMidiNote(f.MidiSegmentId, 40 + n, 3, n, 90));
        var view = session.OpenSegment(f.MidiSegmentId);
        var before = f.NoteIds(true);
        var all = CompressedMidoraIdSet.Create(before);
        view.Selection.AdoptMaterialized(all, before[64]);
        var projection = Filter(view, new() { Tick = ListIntervals<long>.Parse("..69", "tick", 0, long.MaxValue) });
        var visible = await projection.IntersectAsync(all);
        Assert.Equal(30, visible.Count);
        var hidden = all.Except(visible);
        var menu = MusicCommandContext.Capture(session.Document, view)!.Value with { FilterVersion = projection.FilterVersion };
        var subset = TimelineObjectSelection.Capture(session.Project!, menu.Owner, visible) with
            { AllIds = all, Hidden = hidden, FilterVersion = projection.FilterVersion };
        if (cut)
        {
            Assert.False(menu.Copy(session.Document!, view, true, false, out _).Allowed);
            menu.Copy(session.Document!, view, true, false, out var endpoint, subset).Require();
            var cutResult = await InTask(session, () => session.CopyMusicAsync(storage.Slot, view, endpoint, true, subset,
                validate: () => menu.Matches(session.Document, view), origin: menu));
            Assert.Equal(MusicOutcome.Cut, cutResult.Outcome);
            Assert.Equal(30, storage.Slot.Query().Timeline!.Value.Count);
        }
        else
        {
            var command = ProjectDomainEditCommands.DeleteTimelineObjects(menu.Owner, visible);
            var capture = new FilteredListEdit(projection, visible, hidden);
            using var staged = session.PrepareListEdit(command, view, default, null, hidden, capture);
            Assert.Equal(0, capture.HiddenReplacements);
            session.ExecutePreparedPreservingWorkspaceSelection(staged, view);
        }
        Assert.Equal(70, f.NoteIds(true).Length);
        Assert.True(hidden.SetEquals(f.NoteIds(true)));
        Assert.True(view.Selection.IdSet.SetEquals(hidden));
        session.Undo();
        Assert.True(view.Selection.IdSet.SetEquals(before));
        session.Redo();
        Assert.True(view.Selection.IdSet.SetEquals(hidden));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ListPointPasteReviewsHiddenCollisionOnceAndNeverKeepsDeadIds(bool accepted, bool selected)
    {
        using var storage = new PrivateSlot();
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(f.MidiSegmentId, 10, Cc.ControlChange, 74, 64));
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(f.MidiSegmentId, 100, Cc.ControlChange, 11, 40));
        var view = session.OpenSegment(f.MidiSegmentId);
        var original = f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 11).Id;
        var source = f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 74).Id;
        view.Selection.Replace(source);
        var endpoint = new MusicEndpoint(ProjectObjectClipboardKind.DirectMidiEvents, f.MidiSegmentId);
        await InTask(session, () => session.CopyMusicAsync(storage.Slot, view, endpoint, false));
        var observed = storage.Slot.Query();
        view.AddDirectMidiLaneTarget(new(Cc.ControlChange, 11));
        session.RefreshWorkspace(view);
        var target = view.ParameterLaneOptions.Single(o => o.DirectMidiTarget?.Data1 == 11);
        view.IsLowerEditorVisible = true;
        view.ActiveParameterLaneIndex = view.ParameterLaneOptions.IndexOf(target);
        view.PresentedLane = (new object(), f.MidiSegmentId, LaneTabKey.From(target));
        var note = f.NoteIds(true)[0];
        view.Selection.AdoptMaterialized(selected ? new[] { source, note, original } : new[] { source, note }, source);
        var filter = Filter(view, new() { Controller = ListIntervals<int>.Parse("74", "CC", 0, 127) });
        var selection = view.Selection.SharedIds;
        var frozen = MusicCommandContext.Capture(session.Document, view, here: 100)!.Value with { FilterVersion = filter.FilterVersion };
        frozen.Paste(session.Document!, observed, false, out var dest).Require();
        var history = session.Document!.History.Count;
        int reviews = 0;

        var questions = new MusicPrompts(_ => null, _ => false, _ => false, _ => false,
            Values: _ => throw new InvalidOperationException("CC74 and CC11 have equivalent raw domains."),
            ConfirmPoints: impact =>
            {
                reviews++;
                Assert.Equal(1, impact.Replaced);
                Assert.Contains("1 replacement(s) are hidden", impact.Warning);
                return accepted;
            });
        Task<ProjectEditExecution> Paste() => InTask(session, () => session.PasteMusicAsync(storage.Slot, view, dest,
            observed, frozen.Tick, prompts: questions, validate: () => frozen.Matches(session.Document, view), origin: frozen));
        if (!accepted)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Paste);
            Assert.Equal(history, session.Document.History.Count);
            Assert.Same(selection, view.Selection.SharedIds);
            Assert.Equal(40, f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 11).Data2);
        }
        else
        {
            Assert.True((await Paste()).Changed);
            var created = f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 11);
            Assert.NotEqual(original, created.Id);
            Assert.Equal(64, created.Data2);
            Assert.True(view.Selection.IdSet.SetEquals([note, created.Id]));
            session.Undo();
            Assert.True(view.Selection.IdSet.SetEquals(selection));
            Assert.Equal(40, f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 11).Data2);
            session.Redo();
            Assert.True(view.Selection.IdSet.SetEquals([note, created.Id]));
        }
        Assert.Equal(1, reviews);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MovingAFilteredEventReviewsHiddenIncumbentsAndProjectsOnlySurvivors(bool selectOld, bool paged)
    {
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        var segment = f.MidiSegment;
        if (paged)
        {
            for (int n = 0; n < 4100; n++)
                segment.ChannelEvents.Add(new(session.Project!) { Tick = n, Kind = Cc.ControlChange, Data1 = 2, Data2 = 2 });
        }
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(segment.Id, 10, Cc.ControlChange, 11, 64));
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(segment.Id, 40, Cc.ControlChange, 11, 40));
        var view = session.OpenSegment(segment.Id);
        var original = f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 11 && p.Tick == 40).Id;
        var source = f.MidiSegment.ChannelEvents.Single(p => p.Data1 == 11 && p.Tick == 10).Id;
        var note = f.NoteIds(true)[0];
        var before = CompressedMidoraIdSet.Create(selectOld ? [source, note, original] : [source, note]);
        view.Selection.AdoptMaterialized(before, source);
        var projection = Filter(view, new() { Controller = ListIntervals<int>.Parse("11", "CC", 0, 127),
            Tick = ListIntervals<long>.Parse("10", "tick", 0, long.MaxValue) });
        var visible = await projection.IntersectAsync(before);
        Assert.Equal(source, Assert.Single(visible));
        Assert.Same(visible, await projection.IntersectAsync(before));
        var hidden = before.Except(visible);
        var capture = new FilteredListEdit(projection, visible, hidden);
        var move = ProjectDomainEditCommands.AdjustDirectMidiEventPointValues(segment.Id, visible, 30, 1, false);
        var command = ProjectDomainEditCommands.WithTimelineObjectSelection(move,
            new(ProjectTimelineOwnerKind.DirectMidiSegment, segment.Id), visible);
        using var staged = session.PrepareListEdit(command, view, default, null, hidden, capture);
        Assert.Equal(1, capture.HiddenReplacements);
        Assert.Equal(note, Assert.Single(capture.Remaining));
        Assert.Equal(2, f.MidiSegment.ChannelEvents.Count(x => x.Data1 == 11));
        session.ExecutePreparedPreservingWorkspaceSelection(staged, view);
        var point = f.MidiSegment.ChannelEvents.Single(x => x.Data1 == 11);
        Assert.Equal((source, 40L, 65), (point.Id, point.Tick, point.Data2));
        Assert.True(view.Selection.IdSet.SetEquals([source, note]));
        session.Undo();
        Assert.True(view.Selection.IdSet.SetEquals(before));
        Assert.Contains(f.MidiSegment.ChannelEvents, p => p.Id == original);
        session.Redo();
        Assert.True(view.Selection.IdSet.SetEquals([source, note]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilteredLogicalAndTemplateMovesDropOnlyTheOverwrittenHiddenIdentity(bool template)
    {
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        var instrument = session.Project!.EventInstruments.Single();
        var voice = instrument.SubVoices.Single().Id;
        var segment = f.LogicalSegmentId;
        MidoraId[] rows;
        WorkspaceViewModel workspace;
        TimelineObjectOwner owner;
        Func<CompressedMidoraIdSet, IProjectEditCommand> move;
        if (template)
        {
            foreach (int tick in new[] { 12, 36, 72 })
                session.Execute(ProjectDomainEditCommands.CreateTemplateControlChange(instrument.Id, voice, tick, 11, tick));
            rows = Voice(session, voice).Events.OrderBy(x => x.Tick).Select(x => x.Id).ToArray();
            var editor = session.OpenInstrument(instrument.Id);
            editor.ActiveSectionIndex = 1;
            session.RefreshWorkspace(editor);
            workspace = editor;
            owner = new(ProjectTimelineOwnerKind.SubVoice, voice, instrument.Id);
            move = ids => ProjectDomainEditCommands.AdjustSubVoiceEventPoints(instrument.Id, voice, ids,
                MidiValueTarget.ControlChange(11), 24, 1, false);
        }
        else
        {
            session.Execute(ProjectDomainEditCommands.CreateLogicalParameter(instrument.Id, "Expression",
                LogicalParameterType.Integer, 0, 127, 0, 127, 0));
            var parameter = session.Project.EventInstruments.Single().LogicalParameters.Single().Id;
            session.Execute(ProjectDomainEditCommands.CreateLogicalParameterLane(segment, parameter));
            var lane = f.LogicalSegment.ParameterLanes.Single().Id;
            foreach (int tick in new[] { 12, 36, 72 })
                session.Execute(ProjectDomainEditCommands.CreateLogicalParameterPoint(segment, lane, tick, tick, CurveInterpolation.Step));
            rows = f.LogicalSegment.ParameterLanes.Single().Points.OrderBy(x => x.Tick).Select(x => x.Id).ToArray();
            workspace = session.OpenSegment(segment);
            owner = new(ProjectTimelineOwnerKind.LogicalSegment, segment);
            move = ids => ProjectDomainEditCommands.AdjustLogicalParameterPoints(segment, lane, ids, 24, 1);
        }
        var all = CompressedMidoraIdSet.Create(rows);
        workspace.Selection.AdoptMaterialized(all, rows[1]);
        var view = Filter(workspace, new() { Tick = ListIntervals<long>.Parse("12", "Tick", 0, long.MaxValue),
            Types = [template ? ObjectListType.Controller : ObjectListType.Parameter] });
        var subset = await view.IntersectAsync(all);
        Assert.Equal(rows[0], Assert.Single(subset));
        var retained = all.Except(subset);
        var filtered = new FilteredListEdit(view, subset, retained);
        var command = ProjectDomainEditCommands.WithTimelineObjectSelection(move(subset), owner, subset);
        using var stage = session.PrepareListEdit(command, workspace, default, null, retained, filtered);
        Assert.Equal(1, filtered.HiddenReplacements);
        Assert.Equal(rows[2], Assert.Single(filtered.Remaining));
        session.ExecutePreparedPreservingWorkspaceSelection(stage, workspace);
        Assert.True(workspace.Selection.IdSet.SetEquals([rows[0], rows[2]]));
        session.Undo();
        Assert.True(workspace.Selection.IdSet.SetEquals(rows));
        session.Redo();
        Assert.True(workspace.Selection.IdSet.SetEquals([rows[0], rows[2]]));
    }
}
