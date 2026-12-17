using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectBulkEditTests
{
    // Independently resolve the complete small fixture from both revisions.
    // Never derive expected ranges, ID sets or ordinal ranks from the patch.
    private static void CheckReceipt(Fixture f, bool events, IProjectEditCommand edit)
    {
        MidiSegment before = f.Current;
        var ids = f.Ids(events);
        using var ready = f.Document.PrepareEdit(edit);
        var actual = ready.Prepared.Changes;
        Assert.True(f.Document.ExecutePrepared(ready).Changed);
        MidiSegment after = f.Current;

        var expected = new ProjectChangeSet();
        var all = ids.Concat(f.Ids(events)).Distinct().OrderDescending().ToArray();
        // This old implementation still handles non-patch commands.
        if (events) ProjectTimelineOwnerChangeSetBuilder.AddDirectEvents(expected, before, after, all);
        else ProjectTimelineOwnerChangeSetBuilder.AddDirectNotes(expected, before, after, all);
        var owner = Assert.Single(actual.TimelineOwnerChanges);
        Assert.Equal(before.Id, owner.OwnerId);
        Assert.Equal(ProjectTimelineOwnerKind.DirectMidiSegment, owner.OwnerKind);
        var reference = Assert.Single(Assert.Single(expected.TimelineOwnerChanges).Sources);
        var trace = Assert.Single(owner.Sources);
        Assert.Equal(reference.SourceKind, trace.SourceKind);
        Assert.Equal(reference.LaneOrCurveId, trace.LaneOrCurveId);
        Assert.Equal(reference.PreviousRevision, trace.PreviousRevision);
        Assert.Equal(reference.CurrentRevision, trace.CurrentRevision);
        Assert.Equal(reference.OrdinalRanges, trace.OrdinalRanges);
        Assert.Equal(reference.CurrentOrdinalRanges, trace.CurrentOrdinalRanges);
        Assert.Equal(reference.PreviousContentRanges, trace.PreviousContentRanges);
        Assert.Equal(reference.CurrentContentRanges, trace.CurrentContentRanges);
        Assert.Equal(reference.ContentRanges, trace.ContentRanges);
        Assert.Empty(trace.CurrentPageIndices);
        Assert.Empty(trace.PageIndices);
        f.Document.Undo();
        Assert.Same(before, f.Current);
        f.Document.Redo();
        Assert.Same(after, f.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeltaReceiptMatchesIndependentResolverForFragmentedHistory(bool events)
    {
        const int n = 12_291;
        using var f = new Fixture();
        using var ctx = BulkEditPreparationContext.Enter(project: f.Project,
            resources: new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        var owner = f.Current.Id;
        var input = Enumerable.Range(0, n).Select(i =>
            f.Add(events, 8L * (i * 167 % n), n - i, events ? 11 : 60 + i % 5)).ToArray();
        var deleted = input.Where((_, i) => i % 3 == 0).Reverse().ToArray();
        CheckReceipt(f, events, events ? DeleteDirectMidiEvents(owner, deleted) : DeleteDirectMidiNotes(owner, deleted));
        var rest = f.Ids(events);
        CheckReceipt(f, events, events ? SetDirectMidiEventValues(owner, rest, data2: 33)
            : SetDirectMidiNoteValues(owner, rest, noteOnVelocity: 33));
        // More than one page of non-adjacent ordinal ranges in the new live order.
        var everyOther = rest.Where((_, i) => i % 2 == 1).ToArray();
        CheckReceipt(f, events, events ? AdjustDirectMidiEventPoints(owner, everyOther, 1, 0, 0, false)
            : MoveDirectMidiNotes(owner, everyOther, 1, 3));
        CheckReceipt(f, events, Quantize(events, owner, rest, 12));
        if (!events)
        {
            CheckReceipt(f, false, SplitDirectMidiNotes(owner, f.Ids(false),
                new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 }));
            CheckReceipt(f, false, JoinDirectMidiNotes(owner, f.Ids(false), new()));
        }
    }

    [Fact]
    public void EventPasteThenDrawMergesOnlyTheAffectedLaneAndPreservesUnrelatedDuplicates()
    {
        using var f = new Fixture();
        using var ctx = BulkEditPreparationContext.Enter(project: f.Project, preferredPageRecordCount: 256);
        var owner = f.Current.Id;
        const int n = 4400;
        var ids = Enumerable.Range(0, n).Select(i => f.Add(true, i * 4, i)).ToArray();
        var atOtherKey = f.Add(true, 0, n, 7);
        var atOtherKey2 = f.Add(true, 0, n + 1, 7);
        var atUntouchedTick = f.Add(true, 60000, n + 2);
        var atUntouchedTick2 = f.Add(true, 60000, n + 3);
        var extraHit = f.Add(true, 0, n + 4);
        CheckReceipt(f, true, DeleteDirectMidiEvents(owner, ids.Where((_, i) => i % 2 == 1).ToArray()));

        // Replace old live events, append new ones, and discard new losers.
        var points = Enumerable.Range(0, n * 2).Select(i => new DirectMidiEventClipboardSnapshot(
            i % n * 4L, Kind.ControlChange, 11, 50 + i / n, i)).ToArray();
        CheckReceipt(f, true, PasteDirectMidiEventClipboard(points, owner, 0));
        var after = f.Ids(true);
        Assert.Equal(n + 4, after.Length);
        Assert.DoesNotContain(extraHit, after);
        Assert.Equal([atOtherKey, atOtherKey2, atUntouchedTick, atUntouchedTick2], after.Take(4));
        Assert.All(f.Current.ChannelEvents.Skip(4), v => Assert.Equal(51, v.Data2));

        // An edited root, mixing unmodified, updated and newly created points.
        var draw = Enumerable.Range(0, n + 1).Select(i =>
            new DirectMidiEventPointEdit(i * 3L, 11, i % 3 == 0 ? 51 : 84)).Reverse().ToArray();
        CheckReceipt(f, true, UpsertDirectMidiEventPoints(owner, Kind.ControlChange, 11, draw));
    }
}
