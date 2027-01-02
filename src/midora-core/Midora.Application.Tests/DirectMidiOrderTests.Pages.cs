using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Application.DirectMidiPlacement;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(16383)]
    [InlineData(16384)]
    [InlineData(16385)]
    public void ReleasePageAndTieAreStableAcrossAnActualSpill(int count)
    {
        using var scope = BulkEditPreparationContext.Enter(resources:
            new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        // One intentional old tie: all releases outrank the attack. The
        // insertion splits off the attack, not the equal-order releases.
        int writes = 0;
        using (var planner = new Planner(scope, item =>
        {
            Assert.Equal(Part.Off, item.Item.Part);
            Assert.Equal(long.MaxValue - 2, item.Order);
            Assert.Equal(++writes, item.Item.Id.Value);
        }, _ => Assert.Fail("No fallback is necessary.")))
        {
            planner.Add(new(768, long.MaxValue, new(1_000_000), 768, 1_000_000, Part.On, Rank.On, Placement.Stay));
            for (int i = count - 2; i >= 1; i--)
                planner.Add(new(768, long.MaxValue, new(i), 768, i, Part.Off, Rank.Off, Placement.Stay));
            planner.Add(new(768, long.MaxValue - 1, new(1_000_001), 768, 1_000_001, Part.Event, Rank.Control, Placement.Arrive));
            planner.Flush();
        }
        Assert.Equal(count - 2, writes);
        Assert.Equal(count > 4096, scope.Resources.PeakSpillBytes > 0);
        Assert.Equal(0, scope.Resources.WorkingBytes);
        Assert.Equal(0, scope.Resources.SpillBytes);
        Assert.Equal(0, scope.Resources.ResidentBytes);
    }

    [Fact]
    public void CancellingTheOutputOfADenseGroupReturnsAllPages()
    {
        using var cancel = new CancellationTokenSource();
        var resources = new BoundedEditResources(new PagedEditResourceBudget(
            pageRecordCount: 64, maximumResidentBytes: 0));
        using var scope = BulkEditPreparationContext.Enter(cancel.Token, resources: resources);
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var planner = new Planner(scope, _ => cancel.Cancel(), _ => Assert.Fail("No fallback."));
            for (int i = 1; i <= 16384; i++)
                planner.Add(new(768, 0, new(i), 768, i, Part.Off, Rank.Off, Placement.Arrive));
            planner.Flush();
        });
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.ResidentBytes);
        Assert.Equal(0, resources.SpillBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastRepresentablePointIncludesBothActualReleases(bool large)
    {
        using var f = new Song();
        Pad(f, large);
        const long last = long.MaxValue - 1;
        f.Note(last - 3, 62, 0, length: 3, off: 99);
        f.Note(last - 4, 60, 0, length: 4, off: 98);
        f.Event(last, Kind.ControlChange, 11, 100, 55);
        f.Execute(CreateDirectMidiChannelEvent(f.Segment.Id, last, Kind.ProgramChange, 12));
        Assert.Equal(["off60", "off62", "pc12", "cc11"], Sequence(f.Segment, last));
        f.Document.Undo();
        Assert.Equal(["off60", "off62", "cc11"], Sequence(f.Segment, last));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaximumTickAllowsReleasesButNeverAnUnrepresentablePoint(bool large)
    {
        using var f = new Song();
        Pad(f, large);
        f.Note(long.MaxValue - 3, 62, 0, length: 3, off: 99);
        f.Note(long.MaxValue - 4, 60, 0, length: 4, off: 98);
        var next = f.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() =>
            f.Execute(CreateDirectMidiChannelEvent(f.Segment.Id, long.MaxValue, Kind.ProgramChange, 12)));
        Assert.Equal(next, f.Project.NextStableId);
        Assert.Empty(f.Document.History);
        f.Execute(CreateDirectMidiNote(f.Segment.Id, long.MaxValue - 5, 5, 61, 55));
        Assert.Equal(["off60", "off62", "off61"], Sequence(f.Segment, long.MaxValue));
        f.Document.Undo();
        Assert.Equal(["off60", "off62"], Sequence(f.Segment, long.MaxValue));
    }
}
