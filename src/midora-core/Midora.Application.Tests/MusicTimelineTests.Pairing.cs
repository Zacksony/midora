using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Type = Midora.Domain.LogicalParameterType;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Fact]
    public void PairReusesOneAnswerAndNeverAssignsTwoSourcesToOneDestination()
    {
        using Song a = new(), b = new();
        var lane = AddLane(a, Define(a), 30);
        var second = AddLane(a, Define(a, name: "Second"), 31);
        var destination = Define(b);
        int calls = 0;
        var bindings = new MusicParameterBindings(false, question =>
        {
            calls++;
            return Assert.Single(question.Options).Id;
        });
        MidoraId Resolve(LogicalParameterLane source)
        {
            var seen = Share(a, Lane(a, source), source.Id);
            using var lease = _slot.Acquire(seen);
            using var data = lease.StageEvents(b.Doc, Lane(b), 0);
            return bindings.Resolve(b.Project, Lane(b), data, default);
        }
        Assert.Equal(destination.Id, Resolve(lane));
        Assert.Equal(destination.Id, Resolve(lane));
        Assert.Throws<InvalidOperationException>(() => Resolve(second));
        Assert.Equal(1, calls);
        Assert.Empty(b.Segment.ParameterLanes);
    }

    [Fact]
    public void PairCanClearPublishedSlotDuringChoiceAndStillCommitTheVerifiedCopy()
    {
        using Song a = new(), b = new();
        var lane = AddLane(a, Define(a), 30);
        var parameter = Define(b);
        var current = Share(a, Lane(a, lane), lane.Id);
        using var prepared = new MusicPasteRequest(b.Doc, Lane(b), current, 23).Prepare(_slot,
            chooseParameter: _ =>
            {
                Assert.True(_slot.Clear(current));
                return parameter.Id;
            });
        Assert.True(_slot.Query().Empty);
        Assert.True(prepared.Commit(b.Doc).Changed);
        Assert.Equal(30, Assert.Single(Assert.Single(CurrentLogical(b).ParameterLanes).Points).Value);
    }

    private static LogicalParameterDefinition Define(Song song, Type type = Type.Integer, double max = 127,
        string name = "Amount")
    {
        var parameter = new LogicalParameterDefinition(song.Project)
            { Name = name, Type = type, Minimum = 0, Maximum = max, DisplayMaximum = max };
        song.Instrument.LogicalParameters.Add(parameter);
        return parameter;
    }

    private static LogicalParameterLane AddLane(Song song, LogicalParameterDefinition parameter, params double[] values)
    {
        var lane = new LogicalParameterLane(song.Project) { ParameterId = parameter.Id };
        foreach (double value in values)
            lane.Points.Add(new(song.Project, 17 + lane.Points.Count * 7, value, CurveInterpolation.Step));
        song.Segment.ParameterLanes.Add(lane);
        return lane;
    }

    private static MusicEndpoint Lane(Song s, LogicalParameterLane? lane = null) =>
        new(Kind.LogicalParameterLane, s.Segment.Id, ParameterLane: lane?.Id ?? default);
    private static MusicEndpoint Points(Song s, LogicalParameterLane lane) =>
        new(Kind.LogicalParameterLaneContent, s.Segment.Id, ParameterLane: lane.Id);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PairLaneExplicitEvenWhenNamesIdsMatchAndNoPoints(bool empty)
    {
        using Song a = new(), b = new();
        var source = Define(a);
        var target = Define(b, max: 100);
        var unrelated = Define(b, Type.Double, name: "Not integer");
        Assert.Equal(source.Id, target.Id);
        var lane = AddLane(a, source, empty ? [] : [99, 77]);
        var current = Share(a, Lane(a, lane), lane.Id);
        Assert.Equal(MusicType.ParameterLane, current.Objects!.Value.Type);
        Assert.Equal(1, current.Objects.Value.RootCount);
        MusicPasteRequest Paste() => new(b.Doc, Lane(b), current, 2);
        long next = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => Paste().Prepare(_slot));
        Assert.Throws<InvalidOperationException>(() => Paste().Prepare(_slot, chooseParameter: _ => unrelated.Id));
        Assert.Throws<OperationCanceledException>(() => Paste().Prepare(_slot, chooseParameter: _ => null));
        Assert.Equal(next, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
        int prompts = 0;
        using var paste = Paste().Prepare(_slot, chooseParameter: question =>
        {
            prompts++;
            Assert.Equal("Amount", question.SourceName);
            Assert.Equal(Type.Integer, question.Type);
            Assert.Equal(empty ? null : (double?)77, question.ActualMinimum);
            Assert.Equal(empty ? null : (double?)99, question.ActualMaximum);
            return Assert.Single(question.Options).Id;
        });
        Assert.Equal(1, prompts);
        Assert.Equal(MusicPasteEffect.NewRoots, paste.Effect);
        var created = Assert.Single(paste.ResultIds);
        Assert.True(paste.Commit(b.Doc).Changed);
        void Check()
        {
            var restored = Assert.Single(CurrentLogical(b).ParameterLanes);
            Assert.Equal(created, restored.Id);
            Assert.Equal(target.Id, restored.ParameterId);
            Assert.Equal(empty ? Array.Empty<long>() : [2, 9], restored.Points.Select(x => x.Tick));
            Assert.Equal(lane.Points.Select(x => x.Value), restored.Points.Select(x => x.Value));
            Assert.All(restored.Points, x => Assert.Equal(CurveInterpolation.Step, x.Interpolation));
        }
        Check();
        Assert.Throws<InvalidOperationException>(() => Paste().Prepare(_slot, chooseParameter: _ => target.Id));
        b.Doc.Undo();
        Assert.Empty(CurrentLogical(b).ParameterLanes);
        b.Doc.Redo();
        Check();
        using var cut = CutRequest(a, Lane(a, lane), lane.Id).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Empty(CurrentLogical(a).ParameterLanes);
        a.Doc.Undo();
        Assert.Equal(lane.Id, Assert.Single(CurrentLogical(a).ParameterLanes).Id);
    }

    [Fact]
    public void PairPointsUseActualRangeExactLocalAndExplicitRemoteAndRespectChangedTarget()
    {
        using Song a = new(), b = new();
        var src = AddLane(a, Define(a), 11, 101, 50);
        var other = AddLane(a, Define(a, name: "Other"));
        var dst = AddLane(b, Define(b, max: 100), 4);
        var wrong = AddLane(b, Define(b, Type.Double, name: "Wrong"));
        var endpoint = Points(b, dst);
        var seen = Share(a, Points(a, src), src.Points[0].Id, src.Points[1].Id);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, endpoint, seen, 17)
            .Prepare(_slot, chooseParameter: _ => dst.ParameterId));
        seen = Share(a, Points(a, src), src.Points[0].Id, src.Points[2].Id);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, Points(b, wrong), seen, 0)
            .Prepare(_slot, chooseParameter: _ => wrong.ParameterId));
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(a.Doc, Points(a, other), seen, 0)
            .Prepare(_slot, chooseParameter: _ => other.ParameterId));
        using (var local = new MusicPasteRequest(a.Doc, Points(a, src), seen, 6)
            .Prepare(_slot, chooseParameter: _ => throw new InvalidOperationException("Unexpected prompt.")))
            Assert.Equal(2, local.ResultIds.Count);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, endpoint, seen, 17)
            .Prepare(_slot, chooseParameter: q => { b.Edit(); return q.Options.Single().Id; }));
        Assert.Single(dst.Points);
        using var paste = new MusicPasteRequest(b.Doc, endpoint, seen, 17).Prepare(_slot,
            chooseParameter: q => Assert.Single(q.Options).Id);
        Assert.Equal(2, paste.ResultIds.Count);
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal([(17L, 11d), (31L, 50d)], CurrentLogical(b).ParameterLanes.First().Points
            .OrderBy(p => p.Tick).Select(p => (p.Tick, p.Value)));
        b.Doc.Undo();
        Assert.Equal(4, Assert.Single(CurrentLogical(b).ParameterLanes.First().Points).Value);
        using var cut = CutRequest(a, Points(a, src), src.Points[0].Id).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Equal(2, CurrentLogical(a).ParameterLanes.First().Points.Count);
        a.Doc.Undo();
        Assert.Equal(3, CurrentLogical(a).ParameterLanes.First().Points.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PairEnumChecksEffectiveValueToLabelMapNotStorageOrder(bool mismatch)
    {
        using Song a = new(), b = new();
        var src = Define(a, Type.Enum, 1);
        src.EnumItems.Add(new(a.Project) { Name = "off", Value = 18 });
        src.EnumItems.Add(new(a.Project) { Name = "on", Value = 29 });
        var lane = AddLane(a, src, 0, 1);
        var dst = Define(b, Type.Enum, 100, "Target");
        dst.UsesExplicitEnumValues = true;
        dst.EnumItems.Add(new(b.Project) { Name = mismatch ? "different" : "on", Value = 1 });
        dst.EnumItems.Add(new(b.Project) { Name = "off", Value = 0 });
        var seen = Share(a, Lane(a, lane), lane.Id);
        var request = new MusicPasteRequest(b.Doc, Lane(b), seen, 0);
        if (mismatch)
        {
            Assert.Throws<InvalidOperationException>(() => request.Prepare(_slot, chooseParameter: _ => dst.Id));
            Assert.False(b.Doc.CanUndo);
            return;
        }
        using var paste = request.Prepare(_slot, chooseParameter: _ => dst.Id);
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal(2, Assert.Single(CurrentLogical(b).ParameterLanes).Points.Count);
    }

    [Fact]
    public void PairRejectsBrokenReferenceLinearPointOrOutOfRangeBeforeDeletingOrReplacingSlot()
    {
        using Song a = new(), b = new();
        var previous = Send(b, b.DirectNotes, b.Note());
        var bad = AddLane(a, Define(a), 999);
        var linear = AddLane(a, Define(a, name: "Linear"));
        linear.Points.Add(new(a.Project, 41, 12, CurveInterpolation.Linear));
        var broken = AddLane(a, Define(a, name: "Broken"));
        broken.ParameterId = a.Project.AllocateStableId();
        foreach (var lane in new[] { bad, linear, broken })
        {
            Assert.Throws<InvalidOperationException>(() => CutRequest(a, Lane(a, lane), lane.Id).Publish(_slot));
            Assert.Equal(previous, _slot.Query());
            Assert.False(a.Doc.CanUndo);
        }
    }
}
