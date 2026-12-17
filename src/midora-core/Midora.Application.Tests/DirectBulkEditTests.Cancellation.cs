using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed partial class DirectBulkEditTests
{
    [Theory]
    [InlineData("split")]
    [InlineData("paste")]
    [InlineData("CC")]
    public void StalePlanAfterInterveningEditAndUndoCannotPublishOrKeepPages(string operation)
    {
        using var f = new Fixture();
        var original = f.Current;
        var ids = Enumerable.Range(0, 4100).Select(i => f.Add(operation != "split", i * 4, i)).ToHashSet();
        long before = f.Project.NextStableId;
        IProjectEditCommand command = operation switch
        {
            "split" => SplitDirectMidiNotes(original.Id, ids, new()
                { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 }),
            "CC" => WithTimelineObjectSelection(AdjustDirectMidiEventPoints(original.Id, ids, 1, 0, 0, false),
                new(ProjectTimelineOwnerKind.DirectMidiSegment, original.Id), ids),
            _ => PasteDirectMidiEventClipboard(Enumerable.Range(0, ids.Count)
                .Select(i => new DirectMidiEventClipboardSnapshot(i * 4L, DirectMidiChannelEventKind.ControlChange,
                    11, i % 128, i)).ToArray(), original.Id, 0)
        };
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0));
        StagedProjectEdit pending;
        using (BulkEditPreparationContext.Enter(resources: resources))
            pending = f.Document.PrepareEdit(command);
        using (pending)
        {
            Assert.True(resources.SpillBytes > 0);
            f.Document.Execute(operation == "split" ? MoveDirectMidiNotes(original.Id, ids, 3, 0)
                : AdjustDirectMidiEventPoints(original.Id, ids, 3, 0, 0, false));
            f.Document.Undo();
            Assert.Same(original, f.Current);
            Assert.Throws<InvalidOperationException>(() => f.Document.ExecutePrepared(pending));
        }
        Assert.True(f.Document.CanRedo);
        Assert.False(f.Document.CanUndo);
        Assert.Same(original, f.Current);
        Assert.Equal(before, f.Project.NextStableId);
        Assert.Equal(0, resources.SpillBytes + resources.WorkingBytes + resources.ResidentBytes);
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("split")]
    [InlineData("paste")]
    [InlineData("move")]
    public void CanceledOrAbandonedEditsDoNotRetainPartialReceiptsOrHistory(string operation)
    {
        using var f = new Fixture();
        bool events = operation == "paste";
        var ids = Enumerable.Range(0, 4100).Select(i => f.Add(events, i * 7, i)).ToArray();
        MidiSegment owner = f.Current;
        var first = f.Project.NextStableId;
        IProjectEditCommand Create() => operation switch
        {
            "selection" => Quantize(false, owner.Id, ids, 3),
            "split" => SplitDirectMidiNotes(owner.Id, ids,
                new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 }),
            "paste" => PasteDirectMidiEventClipboard(Enumerable.Range(0, ids.Length)
                .Select(i => new DirectMidiEventClipboardSnapshot(i * 7, DirectMidiChannelEventKind.ControlChange,
                    11, 1, i)).ToArray(), owner.Id, 0),
            _ => MoveDirectMidiNotes(owner.Id, ids, 1, 0)
        };
        var resources = new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0));
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        foreach (var phase in new[] { TimelineEditPreparationPhase.WritingStorage, TimelineEditPreparationPhase.Ready })
        {
            using var stop = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() =>
                f.Document.PrepareEdit(Create(), stop.Token, new CancelPhase(phase, stop)));
            Assert.True(stop.IsCancellationRequested);
            CheckUnchanged();
        }
        using (var edit = f.Document.PrepareEdit(Create()))
            Assert.True(resources.SpillBytes > 0);
        CheckUnchanged();

        void CheckUnchanged()
        {
            Assert.Same(owner, f.Current);
            Assert.Equal(ids, f.Ids(events));
            Assert.Equal(first, f.Project.NextStableId);
            Assert.Empty(f.Document.History);
            Assert.Equal(0, resources.ResidentBytes);
            Assert.Equal(0, resources.SpillBytes);
            Assert.Equal(0, resources.WorkingBytes);
            Assert.Equal(0, resources.BorrowedPayloadBytes);
        }
    }

    private sealed class CancelPhase(TimelineEditPreparationPhase phase, CancellationTokenSource stop)
        : IProgress<TimelineEditPreparationProgress>
    {
        public void Report(TimelineEditPreparationProgress value)
        {
            if (value.Phase == phase) stop.Cancel();
        }
    }
}
