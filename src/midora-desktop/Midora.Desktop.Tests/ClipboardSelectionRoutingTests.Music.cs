using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    private sealed class PrivateSlot : IDisposable
    {
        private readonly string _root = Path.Combine(AppContext.BaseDirectory, "music-tests-" + Guid.NewGuid().ToString("N"));
        internal MidoraProgramDataPaths Paths { get; }
        internal MusicSlot Slot { get; }

        public PrivateSlot()
        {
            Directory.CreateDirectory(_root);
            Paths = MidoraProgramData.Resolve(_root);
            MidoraProgramData.EnsureReadyAndProbe(Paths);
            Slot = new(Paths);
        }
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private static async Task<T> InTask<T>(DesktopSessionController session, Func<Task<T>> body)
    {
        var task = session.BeginTask("Clipboard", canCancel: true);
        try
        {
            T value = await body();
            Assert.False(task.CanRequestCancel);
            return value;
        }
        finally { session.CompleteTask(task, "Finished"); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TwoSessionsHaveIndependentSelectionAndHistory(bool srcDirect, bool dstDirect)
    {
        using var storage = new PrivateSlot();
        await using var a = await Fixture.CreateAsync();
        await using var b = await Fixture.CreateAsync();
        var source = new MusicEndpoint(srcDirect ? Kind.DirectMidiNotes : Kind.LogicalNotes,
            srcDirect ? a.MidiSegmentId : a.LogicalSegmentId);
        var destination = new MusicEndpoint(dstDirect ? Kind.DirectMidiNotes : Kind.LogicalNotes,
            dstDirect ? b.MidiSegmentId : b.LogicalSegmentId);
        var from = a.Session.OpenSegment(source.Owner);
        var to = b.Session.OpenSegment(destination.Owner);
        var ids = a.NoteIds(srcDirect);
        var before = b.NoteIds(dstDirect);
        from.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, new(
            srcDirect ? WorkspaceTimelineSelectionKind.DirectMidiNote : WorkspaceTimelineSelectionKind.LogicalNote,
            source.Owner));
        to.Selection.Replace(before[0]);
        var cut = await InTask(a.Session, () => a.Session.CopyMusicAsync(storage.Slot, from, source, cut: true));
        Assert.Equal(MusicOutcome.Cut, cut.Outcome);
        Assert.Empty(from.Selection.Ids);
        Assert.Empty(a.NoteIds(srcDirect));
        var observed = storage.Slot.Query();
        to.EditCursorTick = 193;
        await InTask(b.Session, () => b.Session.PasteMusicAsync(storage.Slot, to, destination, observed));
        var pasted = b.NoteIds(dstDirect).Except(before).ToArray();
        Assert.Equal(2, pasted.Length);
        Assert.Equal([193L, 217L], dstDirect
            ? b.MidiSegment.Notes.Where(n => pasted.Contains(n.Id)).Select(n => n.StartTick)
            : b.LogicalSegment.Notes.Where(n => pasted.Contains(n.Id)).Select(n => n.StartTick));
        WorkspaceTimelineSelectionSource expected = new(
            dstDirect ? WorkspaceTimelineSelectionKind.DirectMidiNote : WorkspaceTimelineSelectionKind.LogicalNote,
            destination.Owner);
        AssertSelection(to, pasted, expected);
        Assert.True(storage.Slot.Clear(observed.Change));
        a.Session.Undo();
        Assert.True(from.Selection.IdSet.SetEquals(ids));
        AssertSelection(to, pasted, expected);
        b.Session.Undo();
        Assert.Equal(before[0], Assert.Single(to.Selection.Ids));
        a.Session.Redo();
        Assert.Empty(from.Selection.Ids);
        b.Session.Redo();
        AssertSelection(to, pasted, expected);
        Assert.True(storage.Slot.Query().Empty);
    }

    [Theory]
    [InlineData(null, 147)]
    [InlineData(83, 83)]
    [InlineData(0, 0)]
    public async Task TemplatePasteUsesOriginalLocalTick(int? here, int expected)
    {
        using var storage = new PrivateSlot();
        await using var fixture = await Fixture.CreateAsync();
        var session = fixture.Session;
        var instrument = session.Project!.EventInstruments.Single();
        var voice = instrument.SubVoices[0];
        session.Execute(ProjectDomainEditCommands.CreateTemplateNote(instrument.Id, voice.Id, 3, 2, 60, 90));
        var workspace = session.OpenInstrument(instrument.Id);
        workspace.Selection.Replace(Voice(session, voice.Id).Events.Single().Id);
        var target = new MusicEndpoint(Kind.SubVoiceTimelineEvents, voice.Id, instrument.Id);
        await InTask(session, () => session.CopyMusicAsync(storage.Slot, workspace, target, cut: false));
        workspace.EditCursorTick = 147;
        var observed = storage.Slot.Query();
        var reader = new MusicSlot(storage.Paths) { Checkpoint = s =>
        {
            if (s == MusicStage.Reading) workspace.EditCursorTick = 331;
        } };
        await InTask(session, () => session.PasteMusicAsync(reader, workspace, target, observed, here));
        var id = Voice(session, voice.Id).Events.Single(n => n.Tick == expected).Id;
        AssertSelection(workspace, [id], new(WorkspaceTimelineSelectionKind.TemplateNote, instrument.Id, voice.Id));
        int count = session.Document!.History.Count;
        var again = await InTask(session, () => session.PasteMusicAsync(reader, workspace, target, observed, expected));
        Assert.False(again.Changed);
        Assert.Empty(workspace.Selection.Ids);
        Assert.Equal(count, session.Document.History.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedEventPastePreservesItsTargetAndEnablesTheNextEdit(bool subVoice)
    {
        using var storage = new PrivateSlot();
        await using var a = await Fixture.CreateAsync();
        await using var b = await Fixture.CreateAsync();
        var instrument = a.Session.Project!.EventInstruments.Single();
        var voice = instrument.SubVoices[0];
        var cc = MidiValueTarget.ControlChange(11);
        a.Session.Execute(subVoice
            ? ProjectDomainEditCommands.CreateTemplateControlChange(instrument.Id, voice.Id, 12, 11, 40)
            : ProjectDomainEditCommands.CreateDirectMidiChannelEvent(
                a.MidiSegmentId, 12, DirectMidiChannelEventKind.ControlChange, 11, 40));
        var original = subVoice ? Voice(a.Session, voice.Id).Events.Single().Id : a.MidiSegment.ChannelEvents.Single().Id;
        WorkspaceViewModel from = subVoice ? a.Session.OpenInstrument(instrument.Id) : a.Session.OpenSegment(a.MidiSegmentId);
        from.Selection.Replace(original);
        MusicEndpoint source = subVoice ? new(Kind.SubVoiceTimelineEvents, voice.Id, instrument.Id)
            : new(Kind.DirectMidiEvents, a.MidiSegmentId);
        var result = await InTask(a.Session, () => a.Session.CopyMusicAsync(storage.Slot, from, source, cut: true));
        Assert.Equal(MusicOutcome.Cut, result.Outcome);
        Assert.Empty(from.Selection.Ids);

        var owner = b.Session.Project!.EventInstruments.Single();
        var targetVoice = owner.SubVoices.Single().Id;
        WorkspaceViewModel to = subVoice ? b.Session.OpenInstrument(owner.Id) : b.Session.OpenSegment(b.MidiSegmentId);
        var target = subVoice ? new MusicEndpoint(Kind.SubVoiceTimelineEvents, targetVoice, owner.Id)
            : new(Kind.DirectMidiEvents, b.MidiSegmentId);
        var observed = storage.Slot.Query();
        await InTask(b.Session, () => b.Session.PasteMusicAsync(storage.Slot, to, target, observed, 19, subVoice ? cc : null));
        var pasted = subVoice ? Voice(b.Session, targetVoice).Events.Single().Id : b.MidiSegment.ChannelEvents.Single().Id;
        AssertSelection(to, [pasted], subVoice
            ? new(WorkspaceTimelineSelectionKind.SubVoiceEventPoint, owner.Id, targetVoice, cc)
            : new(WorkspaceTimelineSelectionKind.DirectMidiEventPoint, b.MidiSegmentId,
                DirectMidiEventKind: DirectMidiChannelEventKind.ControlChange, DirectMidiData1: 11));
        Assert.Equal(MusicOutcome.Cut, (await InTask(b.Session,
            () => b.Session.CopyMusicAsync(storage.Slot, to, target, cut: true))).Outcome);
        b.Session.Undo();
        Assert.Equal(pasted, Assert.Single(to.Selection.Ids));
    }

    [Fact]
    public async Task CutOnlyTheExplicitMixedSelectionSubset()
    {
        using var storage = new PrivateSlot();
        await using var fixture = await Fixture.CreateAsync();
        var session = fixture.Session;
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(
            fixture.MidiSegmentId, 88, DirectMidiChannelEventKind.ControlChange, 11, 40));
        var workspace = session.OpenSegment(fixture.MidiSegmentId);
        var point = fixture.MidiSegment.ChannelEvents.Single().Id;
        var notes = fixture.NoteIds(true);
        workspace.Selection.AdoptMaterialized([point, ..notes]);
        var partition = TimelineObjectSelection.Capture(session.Project!,
            new(ProjectTimelineOwnerKind.DirectMidiSegment, fixture.MidiSegmentId), workspace.Selection.SharedIds);
        var outcome = await InTask(session, () => session.CopyMusicAsync(storage.Slot, workspace,
            new(Kind.DirectMidiEvents, fixture.MidiSegmentId), true, partition));
        Assert.Equal(MusicOutcome.Cut, outcome.Outcome);
        AssertSelection(workspace, notes, new(WorkspaceTimelineSelectionKind.DirectMidiNote, fixture.MidiSegmentId));
        Assert.Empty(fixture.MidiSegment.ChannelEvents);
        session.Undo();
        Assert.True(workspace.Selection.IdSet.SetEquals([point, ..notes]));
        session.Redo();
        AssertSelection(workspace, notes, new(WorkspaceTimelineSelectionKind.DirectMidiNote, fixture.MidiSegmentId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedSelectionNeverRedirectsTheCut(bool afterSwitch)
    {
        using var storage = new PrivateSlot();
        await using var fixture = await Fixture.CreateAsync();
        var session = fixture.Session;
        var workspace = session.OpenSegment(fixture.LogicalSegmentId);
        var ids = fixture.NoteIds(false);
        int history = session.Document!.History.Count;
        workspace.Selection.Replace(ids[0]);
        var slot = new MusicSlot(storage.Paths) { Checkpoint = stage =>
        {
            if (stage == (afterSwitch ? MusicStage.Switched : MusicStage.BeforeSwitch))
                workspace.Selection.Replace(ids[1]);
        } };
        Task<MusicPublication> Cut() => InTask(session, () => session.CopyMusicAsync(slot, workspace,
            new(Kind.LogicalNotes, fixture.LogicalSegmentId), true));
        if (afterSwitch) Assert.Equal(MusicOutcome.CopiedNotCut, (await Cut()).Outcome);
        else await Assert.ThrowsAsync<InvalidOperationException>(Cut);
        Assert.Equal(!afterSwitch, storage.Slot.Query().Empty);
        Assert.Equal(ids[1], Assert.Single(workspace.Selection.IdSet));
        Assert.Equal(ids, fixture.NoteIds(false));
        Assert.Equal(history, session.Document.History.Count);
    }
}
