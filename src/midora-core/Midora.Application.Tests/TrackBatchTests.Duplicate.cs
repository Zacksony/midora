using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed partial class TrackBatchTests
{
    [Theory]
    [InlineData(false, "A1 A2 A3 A1 Copy A3 Copy B C1 C2 C1 Copy D M M Copy")]
    [InlineData(true, "A1 A2 A3 B C1 C2 D M A1 Copy A3 Copy C1 Copy M Copy")]
    public void DuplicateRetainsOnlyInternalSharingAndSourceOrder(bool together, string expected)
    {
        var p = Groups();
        CreatePureMidiTrackWithNewRoot("M").Prepare(p).Apply(p);
        var before = TrackRow.Read(p);
        using var compilation = new ProjectCompilationSession(p);
        var document = new ProjectDocumentSession(compilation, ProjectDocumentOrigin.Persisted);
        var source = Choose(p, 7, 4, 0, 2);
        var command = DuplicateTracks(source, together ? TrackCopyPlacement.Together : TrackCopyPlacement.Nearby);
        document.Execute(command);
        Assert.Equal(expected, Order(p));
        var copies = TrackRow.Read(p).Where(r => r.Name.EndsWith(" Copy", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, copies.Length);
        Assert.Equal(copies[0].Group, copies[1].Group);
        Assert.Equal(3, copies.Select(r => r.Group).Distinct().Count());
        Assert.Empty(copies.Select(r => r.Group).Intersect(before.Select(r => r.Group)));
        Assert.Single(p.EventInstruments);
        document.Undo();
        Assert.Equal(before, TrackRow.Read(p));
        document.Redo();
        Assert.Equal(expected, Order(p));
        Assert.Equal(copies, TrackRow.Read(p).Where(r => r.Name.EndsWith(" Copy", StringComparison.Ordinal)));
    }

    [Fact]
    public void SharingDuplicateStaysImmediatelyAfterEachSource()
    {
        var p = Groups();
        CreatePureMidiTrackWithNewRoot("M").Prepare(p).Apply(p);
        Assert.Throws<InvalidOperationException>(() => DuplicateTracks(Choose(p, 0, 7), TrackCopyPlacement.Share));
        DuplicateTracks(Choose(p, 0, 2, 4), TrackCopyPlacement.Share).Prepare(p).Apply(p);
        Assert.Equal("A1 A1 Copy A2 A3 A3 Copy B C1 C1 Copy C2 D M", Order(p));
        Assert.Equal(4, p.EventInstrumentUsages.Count);
    }
}
