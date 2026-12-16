using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    [Fact]
    public async Task MusicMenuRejectsOrdinaryMarkersInNoteEditorWithoutReadingPages()
    {
        using var storage = new PrivateSlot();
        await using var f = await Fixture.CreateAsync();
        var document = f.Session.Document!;
        var view = f.Session.OpenSegment(f.LogicalSegmentId);
        var context = MusicCommandContext.Capture(document, view)!.Value;
        var markers = new MusicObjectDescriptor(Guid.NewGuid(), 0, document.Project.TicksPerQuarterNote, 10, 0, 2, 2);
        MusicCurrent state = new(Guid.NewGuid(), false, MusicCodec.Size(markers.Layout), Objects: markers);
        Assert.True(MusicTimelinePolicy.Read(state).Allowed);
        Assert.False(context.Paste(document, state, false, out _).Allowed);
        Assert.True(context.Matches(document, view));
        Assert.True(storage.Slot.Query().Empty);
    }

    [Fact]
    public async Task MusicMenuPinsCursorOwnerAndSelectionButDoesNotRetainData()
    {
        using var storage = new PrivateSlot();
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        var document = session.Document!;
        var view = session.OpenSegment(f.MidiSegmentId);
        view.Selection.ApplyRange(f.NoteIds(true), WorkspaceSelectionRangeMode.Replace,
            new(WorkspaceTimelineSelectionKind.DirectMidiNote, f.MidiSegmentId));
        view.EditCursorTick = 57;
        var context = MusicCommandContext.Capture(document, view)!.Value;
        var here = MusicCommandContext.Capture(document, view, here: 89)!.Value;
        view.EditCursorTick = 90;
        Assert.True(context.Matches(document, view));
        Assert.Equal(57, context.Tick);
        Assert.Equal(89, here.Tick);
        Assert.False(context.Copy(document, view, true, true, out _).Allowed);
        Assert.True(context.Copy(document, view, false, true, out var source).Allowed);
        Assert.False(context.Paste(document, storage.Slot.Query(), false, out _).Allowed);
        await InTask(session, () => session.CopyMusicAsync(storage.Slot, view, source, false));
        var current = storage.Slot.Query();
        Assert.False(context.Paste(document, current, true, out _).Allowed);
        Assert.True(here.Paste(document, current, false, out var destination).Allowed);
        Assert.Equal(Kind.DirectMidiNotes, destination.Family);
        view.Selection.Clear();
        Assert.False(context.Matches(document, view));
        Assert.False(context.Copy(document, view, true, false, out _).Allowed);
        Assert.False(context.Matches(document, session.OpenSegment(f.LogicalSegmentId)));
        Assert.Null(MusicCommandContext.Capture(document, session.OpenInstrument(session.Project!.EventInstruments.Single().Id)));
        Assert.Null(MusicCommandContext.Capture(document, session.Workspaces[0]));
        Assert.Equal(current.Change, storage.Slot.Query().Change);
    }

    [Fact]
    public async Task MixedMenuRequiresSubsetAndExplicitLaneDoesNotRetargetPoints()
    {
        using var storage = new PrivateSlot();
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(f.MidiSegmentId, 99,
            DirectMidiChannelEventKind.ControlChange, 11, 40));
        var doc = session.Document!;
        var view = session.OpenSegment(f.MidiSegmentId);
        view.Selection.AdoptMaterialized([f.MidiSegment.ChannelEvents.Single().Id, ..f.NoteIds(true)]);
        var menu = MusicCommandContext.Capture(doc, view)!.Value;
        var selected = TimelineObjectSelection.Capture(doc.Project, menu.Owner, view.Selection.SharedIds);
        Assert.Equal(MusicCommandContext.Mixed, menu.Copy(doc, view, false, false, out _, selected).Reason);
        Assert.True(menu.Copy(doc, view, true, false, out var notes, selected, true).Allowed);
        Assert.Equal(Kind.DirectMidiNotes, notes.Family);
        Assert.True(menu.Copy(doc, view, false, false, out var points, selected, false).Allowed);
        Assert.Equal(Kind.DirectMidiEvents, points.Family);
        await InTask(session, () => session.CopyMusicAsync(storage.Slot, view, points, false, selected));
        var seen = storage.Slot.Query();
        MusicCommandContext At(int cc) => menu with { Lane = new(WorkspaceTimelineSelectionKind.DirectMidiEventPoint,
            f.MidiSegmentId, DirectMidiEventKind: DirectMidiChannelEventKind.ControlChange, DirectMidiData1: cc) };
        Assert.False(At(7).Paste(doc, seen, false, out _).Allowed);
        Assert.True(At(11).Paste(doc, seen, false, out var same).Allowed);
        Assert.Equal(new MusicLane(MusicShape.Controller, 11), same.Lane);
        Assert.True(menu.Paste(doc, seen, false, out var original).Allowed);
        Assert.Null(original.Lane);
        Assert.False((menu with { Lane = new(WorkspaceTimelineSelectionKind.DirectMidiNote) })
            .Paste(doc, seen, false, out _).Allowed);
        Assert.False(MusicCommandContext.Capture(doc, session.OpenSegment(f.LogicalSegmentId))!.Value
            .Paste(doc, seen, false, out _).Allowed);
    }

    [Fact]
    public async Task CancelReleaseLossBeforePasteDoesNotMutateSelectionOrHistory()
    {
        using var storage = new PrivateSlot();
        await using var f = await Fixture.CreateAsync();
        var session = f.Session;
        session.Execute(ProjectDomainEditCommands.CreateDirectMidiNote(f.MidiSegmentId, 240, 32, 70, 98, 37));
        var view = session.OpenSegment(f.MidiSegmentId);
        view.Selection.Replace(f.MidiSegment.Notes.Single(n => n.NoteOffVelocity == 37).Id);
        await InTask(session, () => session.CopyMusicAsync(storage.Slot, view, new(Kind.DirectMidiNotes, f.MidiSegmentId), false));
        var destination = session.OpenSegment(f.LogicalSegmentId);
        var ids = f.NoteIds(false);
        destination.Selection.Replace(ids[0]);
        var seen = storage.Slot.Query();
        int history = session.Document!.History.Count;
        var task = session.BeginTask("Paste", canCancel: true);
        int asked = 0;
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.PasteMusicAsync(storage.Slot, destination,
                new(Kind.LogicalNotes, f.LogicalSegmentId), seen, 120, confirmLoss: count => { asked = count; return false; }));
        }
        finally { session.CompleteTask(task, "Cancelled"); }
        Assert.Equal(1, asked);
        Assert.Equal(history, session.Document.History.Count);
        Assert.Equal(ids, f.NoteIds(false));
        Assert.Equal(ids[0], Assert.Single(destination.Selection.Ids));
        Assert.Equal(seen.Change, storage.Slot.Query().Change);
    }

    [Fact]
    public void StorageErrorsDoNotDisclosePrivatePathsOrIds()
    {
        const string secret = @"D:\private\opaque-identifier";
        foreach (Exception ex in new Exception[] { new IOException(secret), new UnauthorizedAccessException(secret),
                     new InvalidDataException(secret), new NotSupportedException(secret), new TimeoutException(secret) })
            Assert.DoesNotContain(secret, MainWindow.MusicFailure(ex));
        Assert.Contains("space", MainWindow.MusicFailure(new IOException("Not enough space")));
        Assert.Contains("busy", MainWindow.MusicFailure(new TimeoutException()));
    }
}
