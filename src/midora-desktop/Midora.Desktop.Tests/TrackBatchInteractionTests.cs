using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Domain;
using Xunit;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;
using static Midora.Desktop.Tests.SegmentTrackCommandsTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class TrackBatchInteractionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleTrackDuplicateSelectsNewRowAndPreservesAutoButNotUsage(bool midi)
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var host = session.OpenArrangement();
        var source = TrackRow.Read(p).Single(t => t.Logical != midi);
        host.TrackHeaders.Select([source.Id]);
        session.ExecutePreservingWorkspaceSelection(midi
            ? DuplicatePureMidiTrack(source.Id) : DuplicateLogicalTrack(source.Id), host);
        var copy = TrackRow.Read(p).Single(t => t.Logical != midi && t.Id != source.Id);
        Assert.Equal(copy.Id, Assert.Single(host.TrackHeaders.SelectedIds));
        Assert.Equal(midi, source.Group == copy.Group);
        session.Undo();
        Assert.Equal(source.Id, Assert.Single(host.TrackHeaders.SelectedIds));
        session.Redo();
        Assert.Equal(copy.Id, Assert.Single(host.TrackHeaders.SelectedIds));
    }

    [Fact]
    public async Task BatchDuplicateInsideEditorKeepsHostAndCommutesWithHistoryAndSave()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName, "batch.midora");
            TrackRow[] expected;
            await using (var session = await CreateSession())
            {
                var p = session.Project!;
                var segment = p.Tracks[0].Segments[0].Id;
                var host = session.OpenSegment(segment);
                host.ShowTracks = true;
                var state = host.TrackHeaders;
                var original = TrackRow.Read(p);
                state.SelectAll();
                var targets = state.Selection;
                var batch = new TrackBatch(p, targets.Ids);
                var command = DuplicateTracks(batch, TrackCopyPlacement.Nearby);
                using (var prepared = session.PrepareListEdit(command, host, default, null, null, null))
                    session.ExecutePreparedPreservingWorkspaceSelection(prepared, host);
                Assert.Same(host, session.ActiveWorkspace);
                var duplicated = TrackRow.Read(session.Project!);
                Assert.Equal(4, duplicated.Length);
                Assert.True(state.SelectedIds.SetEquals([duplicated[1].Id, duplicated[3].Id]));
                Assert.Equal(duplicated[1].Id, state.SelectedTrackId);
                var copies = new TrackBatch(session.Project!, state.SelectedIds);
                var rename = copies.Properties(new(new(TrackNameStyle.Numbered, "Result ")));
                session.ExecutePreservingWorkspaceSelection(rename, host);
                expected = TrackRow.Read(session.Project!);
                Assert.Equal("Result 01", expected[1].Name);
                Assert.Equal("Result 02", expected[3].Name);
                session.Undo();
                Assert.Equal(duplicated, TrackRow.Read(session.Project!));
                session.Undo();
                Assert.Equal(original, TrackRow.Read(session.Project!));
                Assert.True(state.SelectedIds.SetEquals(targets.Ids));
                session.Redo();
                Assert.True(state.SelectedIds.SetEquals([duplicated[1].Id, duplicated[3].Id]));
                session.Redo();
                Assert.Equal(expected, TrackRow.Read(session.Project!));
                await AssertCanonicalMatchesFull(session);
                await session.SaveCopyAsync(file, false);
                var remove = new TrackBatch(session.Project!, targets.Ids).Delete();
                session.ExecutePreservingWorkspaceSelection(remove, host);
                Assert.DoesNotContain(host, session.Workspaces);
                Assert.Equal(2, session.Project!.ArrangementTracks.Count);
                session.Undo();
                Assert.Equal(expected, TrackRow.Read(session.Project!));
                Assert.DoesNotContain(host, session.Workspaces);
            }
            await using var reopened = new DesktopSessionController();
            await reopened.OpenProjectAsync(file);
            Assert.Equal(expected, TrackRow.Read(reopened.Project!));
            Assert.Empty(reopened.OpenArrangement().TrackHeaders.SelectedIds);
            await AssertCanonicalMatchesFull(reopened);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SortExpandsShareDoesNotAndStaleDropsAreIgnored(int site)
    {
        await using var session = await CreateSession();
        var p = session.Project!;
        var a1 = p.Tracks[0].Id;
        session.Execute(DuplicateLogicalTrackAndShareState(a1, "A2"));
        var a2 = p.Tracks[1].Id;
        session.Execute(CreateLogicalTrackWithNewEventInstrument("B"));
        var b = p.Tracks[2].Id;
        session.Execute(CreateLogicalTrackWithNewEventInstrument("C"));
        var c = p.Tracks[3].Id;
        var midi = p.PureMidiTracks[0].Id;
        var host = site switch
        {
            0 => session.OpenArrangement(),
            1 => session.OpenSegment(p.Tracks[0].Segments[0].Id),
            _ => session.OpenSegment(p.PureMidiTracks[0].Segments[0].Id)
        };
        if (!host.IsArrangement) host.ShowTracks = true;
        var state = host.TrackHeaders;
        state.Select([b, a2], b, a2);
        MidoraId[] Order() => p.ArrangementTracks.Select(t => t.TrackId).ToArray();
        var prior = Order();
        TimelineLaneHeaderReorderEventArgs Drop(MidoraId target, bool join) =>
            new(Array.IndexOf(Order(), a2) + 1, Array.IndexOf(Order(), target) + 1, join, false, true, false)
                { Rows = state.Rows, SelectionAtPress = state.SelectedIds };
        var stale = Drop(c, false);
        Assert.Null(session.PlanTrackDrop(host, stale, text =>
        {
            Assert.Contains("Keep groups together", text);
            state.Select([a2]);
            return true;
        }));
        Assert.Null(session.PlanTrackDrop(host, stale, _ => true));
        state.Select([b, a2], b, a2);
        var sort = session.PlanTrackDrop(host, Drop(c, false), _ => true);
        session.ExecutePreservingWorkspaceSelection(sort!, host);
        Assert.Equal([midi, c, a1, a2, b], Order());
        Assert.True(state.SelectedIds.SetEquals([a2, b]));
        session.Undo();
        Assert.Equal(prior, Order());
        var group = p.Tracks[0].EventInstrumentUsageId!.Value;
        session.SetSharedGroupMuted(group, true);
        Assert.Throws<InvalidOperationException>(() => session.PlanTrackDrop(host, Drop(midi, true), _ => true));
        var shared = session.PlanTrackDrop(host, Drop(c, true), text =>
        {
            Assert.Contains("Clear group Mute", text);
            Assert.DoesNotContain("Keep groups together", text);
            return true;
        });
        session.ExecutePreservingWorkspaceSelection(shared!, host);
        Assert.Equal([a1, midi, c, a2, b], Order());
        Assert.False(session.IsSharedGroupMuted(group));
        Assert.Equal(group, p.Tracks[0].EventInstrumentUsageId);
        Assert.Equal(p.Tracks[3].EventInstrumentUsageId, p.Tracks[1].EventInstrumentUsageId);
        await AssertCanonicalMatchesFull(session);
        session.Undo();
        Assert.Equal(prior, Order());
        Assert.False(session.IsSharedGroupMuted(group));
        await AssertCanonicalMatchesFull(session);
    }
}
