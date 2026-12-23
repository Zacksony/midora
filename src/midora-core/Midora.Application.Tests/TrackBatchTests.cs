using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed partial class TrackBatchTests
{
    private static MidoraProject Groups()
    {
        var p = new MidoraProject(480);
        var instrument = EventInstrumentLibrary.Create(p, "Strings");
        foreach (string name in new[] { "A1", "A2", "A3", "B", "C1", "C2", "D" })
        {
            CreateLogicalTrack(name, instrument.Id).Prepare(p).Apply(p);
            if (name is "A2" or "A3" or "C2")
                MoveArrangementTrackIntoSharedGroup(p.Tracks[^1].Id, p.Tracks[^2].Id).Prepare(p).Apply(p);
        }
        return p;
    }

    private static TrackBatch Choose(MidoraProject p, params int[] positions) =>
        new(p, positions.Select(i => p.ArrangementTracks[i].TrackId));

    private static string Order(MidoraProject p) => string.Join(" ", TrackRow.Read(p).Select(t => t.Name));

    [Theory]
    [InlineData(3, 6, 0, false, false, "B D A1 A2 A3 C1 C2")]
    [InlineData(2, 0, 2, true, false, "A2 A1 A3 B C1 C2 D")]
    [InlineData(1, 3, 7, false, true, "C1 C2 D A1 A2 A3 B")]
    [InlineData(1, 4, 7, false, true, "B D A1 A2 A3 C1 C2")]
    [InlineData(0, 2, -1, false, false, "A3 A2 A1 B C1 C2 D")]
    [InlineData(0, 6, -1, false, true, "D B C1 C2 A1 A2 A3")]
    public void SortUsesOriginalGapsAndNeverDetaches(int a, int b, int gap, bool inside, bool expands, string expected)
    {
        var p = Groups();
        var old = TrackRow.Read(p);
        var selection = Choose(p, a, b);
        var plan = gap == -1 ? selection.Order(TrackOrderAction.Reverse)
            : selection.Order(TrackOrderAction.Insert, gap, inside);
        Assert.Equal(expands, plan.Warnings.Any(w => w.StartsWith("Keep groups", StringComparison.Ordinal)));
        Assert.Equal(old, TrackRow.Read(p));
        using var compilation = new ProjectCompilationSession(p);
        var document = new ProjectDocumentSession(compilation, ProjectDocumentOrigin.Persisted);
        document.Execute(plan);
        Assert.Equal(expected, Order(p));
        Assert.Equal(old.OrderBy(r => r.Id), TrackRow.Read(p).OrderBy(r => r.Id));
        document.Undo();
        Assert.Equal(old, TrackRow.Read(p));
        document.Redo();
        Assert.Equal(expected, Order(p));
    }

    [Fact]
    public void NudgeMovesACompleteBlockButPartialNudgeStaysInside()
    {
        using var p = Groups();
        var whole = Choose(p, 4, 5).Order(TrackOrderAction.Up);
        Assert.Equal("A1 A2 A3 C1 C2 B D", string.Join(" ", whole.Result.Select(r => r.Label)));
        var partial = Choose(p, 0, 2).Order(TrackOrderAction.Down);
        Assert.Equal("A2 A1 A3 B C1 C2 D", string.Join(" ", partial.Result.Select(r => r.Label)));
        var mixed = Choose(p, 2, 6).Order(TrackOrderAction.Down);
        Assert.Equal("B A1 A2 A3 C1 C2 D", string.Join(" ", mixed.Result.Select(r => r.Label)));
    }

    [Fact]
    public void EveryExteriorGapAndMultiSelectionKeepsStableOriginalBlockOrder()
    {
        using var p = Groups();
        var original = TrackRow.Read(p);
        int[][] groups = [[0, 1, 2], [3], [4, 5], [6]];
        for (int mask = 1; mask < 128; mask++)
        {
            bool Pick(int i) => (mask & (1 << i)) != 0;
            var positions = Enumerable.Range(0, 7).Where(Pick).ToArray();
            if (positions.Length < 2) continue;
            var batch = Choose(p, positions.Reverse().ToArray());
            foreach (var gap in new[] { 0, 3, 4, 6, 7 })
            {
                var sorted = groups.OrderBy(g => g.Any(Pick) ? 1 : g[0] < gap ? 0 : 2).SelectMany(g => g);
                var plan = batch.Order(TrackOrderAction.Insert, gap);
                Assert.Equal(sorted.Select(i => original[i]), plan.Result);
                var prepared = plan.Prepare(p);
                if (prepared.HasChanges)
                {
                    prepared.Apply(p);
                    Assert.Equal(plan.Result, TrackRow.Read(p));
                    prepared.Undo(p);
                }
                Assert.Equal(original, TrackRow.Read(p));
            }
        }
    }

    [Fact]
    public void SharingMovesOnlySelectedAndDeleteCleansEmptyOwners()
    {
        var p = Groups();
        CreatePureMidiTrackWithNewRoot("M").Prepare(p).Apply(p);
        var snapshot = TrackRow.Read(p);
        var target = p.Tracks[4];
        Assert.Throws<InvalidOperationException>(() => Choose(p, 1, 7).Share(target.Id));
        using var compilation = new ProjectCompilationSession(p);
        var document = new ProjectDocumentSession(compilation, ProjectDocumentOrigin.Persisted);
        document.Execute(Choose(p, 3, 1, 4).Share(target.Id));
        Assert.Equal("A1 A3 C1 C2 A2 B D M", Order(p));
        Assert.Equal(target.EventInstrumentUsageId, p.Tracks[1].EventInstrumentUsageId);
        document.Execute(Choose(p, 2, 3, 4, 5, 7).Delete());
        Assert.Equal("A1 A3 D", Order(p));
        Assert.Equal(2, p.EventInstrumentUsages.Count);
        Assert.Empty(p.MidiChannelRoots);
        Assert.Single(p.EventInstruments);
        document.Undo();
        document.Undo();
        Assert.Equal(snapshot, TrackRow.Read(p));
        document.Redo();
        document.Redo();
        Assert.Equal("A1 A3 D", Order(p));
    }
}
