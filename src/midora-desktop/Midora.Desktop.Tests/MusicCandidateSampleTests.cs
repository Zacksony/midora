using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.CoordinationProbe;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    [Fact]
    public async Task ProvidedC2ProjectsRestoreBothEditorsAndKeepIndependentCommands()
    {
        using var storage = new PrivateSlot();
        string directory = storage.Paths.TemporaryRoot;
        await MusicSamples.CreatePairAsync(directory);
        await using var a = new DesktopSessionController();
        await using var b = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(directory, "A.midora"));
        await b.OpenProjectAsync(Path.Combine(directory, "B.midora"));
        TimelineWorkspaceViewModel Opened(DesktopSessionController session)
        {
            Assert.Equal(480, session.Project!.TicksPerQuarterNote);
            var editor = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
            Assert.True(editor.IsSegment);
            Assert.True(editor.IsLowerEditorVisible);
            Assert.False(editor.EditorSettings.SnapEnabled);
            Assert.False(editor.LaneEditorSettings.SnapEnabled);
            Assert.Equal(new DirectMidiEventLaneTarget(DirectMidiChannelEventKind.ControlChange, 11),
                editor.GetActiveParameterLaneOption()?.DirectMidiTarget);
            return editor;
        }

        var from = Opened(a);
        var to = Opened(b);
        MidiSegment Segment(DesktopSessionController session) => session.Project!.PureMidiTracks.Single().Segments.Single();
        async Task Transfer(bool events)
        {
            var kind = events ? Kind.DirectMidiEvents : Kind.DirectMidiNotes;
            var source = Segment(a);
            from.Selection.AdoptMaterialized(events ? source.ChannelEvents.Select(e => e.Id).ToArray()
                : source.Notes.Select(n => n.Id).ToArray());
            var publication = await InTask(a, () => a.CopyMusicAsync(storage.Slot, from, new(kind, source.Id), events));
            Assert.Equal(events ? MusicOutcome.Cut : MusicOutcome.Copied, publication.Outcome);
            to.EditCursorTick = 480;
            var target = new MusicEndpoint(kind, Segment(b).Id, Lane: events ? new(MusicShape.Controller, 11) : null);
            await InTask(b, () => b.PasteMusicAsync(storage.Slot, to, target, storage.Slot.Query()));
        }

        await Transfer(false);
        Assert.Equal(2, Segment(b).Notes.Count);
        Assert.Equal(50, Segment(b).Notes.Single(n => n.StartTick == 480).NoteOnVelocity);
        Assert.Equal(Segment(b).Notes.Single(n => n is { StartTick: 528, Key: 64, LengthTicks: 48, NoteOnVelocity: 80 }).Id,
            Assert.Single(to.Selection.Ids));
        b.Undo();
        Assert.Single(Segment(b).Notes);
        Assert.Equal(2, from.Selection.Ids.Count);
        await Transfer(true);
        Assert.Empty(Segment(a).ChannelEvents);
        a.Undo();
        Assert.Equal(2, Segment(a).ChannelEvents.Count);
        Assert.Equal([(480L, 40), (528L, 90)], Segment(b).ChannelEvents.Select(e => (e.Tick, e.Data2)));
        b.Undo();
        Assert.Equal(12, Segment(b).ChannelEvents.Single().Data2);
        b.Redo();
        Assert.Equal(2, Segment(b).ChannelEvents.Count);
    }
}
