using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Xunit;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class OverviewAxisTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewNeverReplacesTrackProfileAndCommitKeepsStartLocal(bool midi)
    {
        await using var session = await CreateSession();
        var project = session.Project!;
        var logical = project.Tracks[0];
        var direct = project.PureMidiTracks[0];
        if (midi) session.Execute(ProjectDomainEditCommands.CreateMidiSegment(direct.Id, 3000, 1000));
        else session.Execute(ProjectDomainEditCommands.CreateSegment(logical.Id, 3000, 1000));
        var first = session.OpenSegment(midi ? direct.Segments[0].Id : logical.Segments[0].Id);
        var other = session.OpenSegment(midi ? direct.Segments[1].Id : logical.Segments[1].Id);
        other.StartTick = 44;
        session.ActiveWorkspace = first;
        first.TickSpan = 400;
        first.StartTick = 100;
        first.Strip.Expanded = true;
        var upper = first.Strip.View;
        var axis = first.HorizontalAxis;
        var tracker = session.EditorStates;
        var track = first.EditorState!.ProfileOwner!.Value;
        var local = first.EditorState.LocalOwner!.Value;
        Assert.True(tracker.TryGetProfile(track, out var initial));
        session.Document!.MarkSaveSucceeded();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            axis.Begin(() => axis.End(false));
            for (int i = 1; i <= 200; i++) axis.Preview(new(100 + i, 400 - i));
            Assert.Equal((300L, 200L), (first.StartTick, first.TickSpan));
            Assert.Equal(new OverviewWindow(100, 400), axis.Committed);
            Assert.True(tracker.TryGetProfile(track, out var preview));
            Assert.Equal(initial, preview);
            first.EditorState.CaptureLocal();
            Assert.True(tracker.TryGetView(local, out var stored));
            Assert.Equal(100, stored.StartTick);
            Assert.Equal(upper, first.Strip.View);
            if (attempt == 0)
            {
                session.ActiveWorkspace = other;
                Assert.False(axis.Previewing);
                Assert.Equal((44L, 400L), (other.StartTick, other.TickSpan));
                session.ActiveWorkspace = first;
                Assert.Equal((100L, 400L), (first.StartTick, first.TickSpan));
            }
            else axis.End(true);
        }
        Assert.True(tracker.TryGetProfile(track, out var final));
        Assert.Equal(200, final.Value.TickSpan);
        Assert.True(tracker.TryGetView(local, out var saved));
        Assert.Equal(300, saved.StartTick);
        session.ActiveWorkspace = other;
        Assert.Equal((44L, 200L), (other.StartTick, other.TickSpan));
        Assert.False(session.Document.IsModified);
    }

    [Fact]
    public async Task ChangingSubVoiceCannotCommitThePreviousVoicePreview()
    {
        await using var session = await CreateSession();
        var definition = session.Project!.EventInstruments[0];
        var instrument = session.OpenInstrument(definition.Id);
        var a = definition.SubVoices[0].Id;
        var b = definition.SubVoices[1].Id;
        session.ActivateSubVoiceEditor(instrument, a);
        instrument.TimelineStartTick = 40;
        instrument.TimelineTickSpan = 160;
        session.ActivateSubVoiceEditor(instrument, b);
        instrument.TimelineStartTick = 400;
        instrument.TimelineTickSpan = 1600;
        var axis = instrument.HorizontalAxis;
        axis.Begin(() => axis.End(false));
        axis.Preview(new(800, 1200));
        session.ActivateSubVoiceEditor(instrument, a);
        axis.End(true);
        Assert.Equal(new OverviewWindow(40, 160), axis.Visible);
        session.ActivateSubVoiceEditor(instrument, b);
        Assert.Equal(new OverviewWindow(400, 1600), axis.Visible);
    }
}
