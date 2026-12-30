using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Direct = Midora.Domain.DirectMidiChannelEventKind;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Shape = Midora.Application.MusicClipboard.MusicShape;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    private static MusicEndpoint Channel(Song s, Shape shape = Shape.Controller, int number = 11) =>
        s.Events with { PointDestination = true, Lane = new(shape, number) };

    private static MusicEndpoint VoiceLane(Song s, Shape shape = Shape.TemplateController, int number = 11) =>
        s.TemplateEvents with { PointDestination = true, Lane = new(shape, number) };

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    public void PointsShareAllNineDirectionsAfterSourceClosesWithNoParameterMatching(int from, int to)
    {
        using (Song a = new(960))
        {
            if (from == 0) Share(a, a.Events, a.Event(Direct.ControlChange, 74, 64), a.Event(Direct.ControlChange, 74, 79, 56));
            else if (from == 1)
            {
                var lane = AddLane(a, Define(a), 64, 79);
                Share(a, Points(a, lane), lane.Points[1].Id, lane.Points[0].Id);
            }
            else
            {
                var first = TemplateEvent.ControlChange(a.Project, 10, 74, 64);
                var last = TemplateEvent.ControlChange(a.Project, 24, 74, 79);
                a.Voice.Events.Add(first);
                a.Voice.Events.Add(last);
                Share(a, a.TemplateEvents, last.Id, first.Id);
            }
        }

        using Song b = new();
        var endpoint = to switch
        {
            0 => Channel(b), 1 => Points(b, AddLane(b, Define(b, name: "Different"))) with { PointDestination = true },
            _ => VoiceLane(b)
        };
        var reader = new MusicSlot(_paths);
        using var paste = new MusicPasteRequest(b.Doc, endpoint, reader.Query(), 19).Prepare(reader);
        var selected = paste.ResultIds.ToArray();
        Assert.Equal(2, selected.Length);
        Assert.False(paste.PointReview!.NeedsConfirmation);
        Assert.True(paste.Commit(b.Doc).Changed);
        void Check()
        {
            var actual = to switch
            {
                0 => CurrentMidi(b).ChannelEvents.Select(e => (e.Id, e.Tick, e.Data2)).ToArray(),
                1 => CurrentLogical(b).ParameterLanes.Single().Points.Select(e => (e.Id, e.Tick, (int)e.Value)).ToArray(),
                _ => b.Voice.Events.Select(e => (e.Id, e.Tick, e.Value)).ToArray()
            };
            Assert.Equal([(selected[0], 19L, 64), (selected[1], from == 1 ? 23L : 26L, 79)], actual);
            if (to == 0) Assert.All(CurrentMidi(b).ChannelEvents, e => Assert.Equal(11, e.Data1));
            if (to == 2) Assert.All(b.Voice.Events, e => Assert.Equal(11, e.Number));
        }
        Check();
        b.Doc.Undo();
        Assert.Empty(b.Voice.Events);
        Assert.Empty(CurrentMidi(b).ChannelEvents);
        Assert.All(CurrentLogical(b).ParameterLanes, l => Assert.Empty(l.Points));
        Assert.True(reader.Clear(reader.Query()));
        b.Doc.Redo();
        Check();
    }

    [Theory]
    [InlineData(-0.2, 0, false)]
    [InlineData(0.5, 1, true)]
    [InlineData(127.2, 127, false)]
    public void LiteralPoliciesIncludeTheSourceFractionBeforeRounding(double value, int raw, bool kept)
    {
        var source = MusicPointDomain.Parameter(LogicalParameterType.Double, -1, 128);
        var target = MusicPointDomain.Midi(new(Shape.Controller, 11));
        Assert.Equal(kept, source.ConvertTo(target, MusicPointPolicy.DropOutside, value, out _, out _));
        Assert.True(source.ConvertTo(target, MusicPointPolicy.Clamp, value, out double result, out bool clamped));
        Assert.Equal(!kept, clamped);
        Assert.Equal(raw, result);
    }

    [Fact]
    public void RawOffsetsKeepEndpointsAndSplitAroundBipolarZero()
    {
        var signed = MusicPointDomain.Parameter(LogicalParameterType.Integer, -8192, 8191);
        var fine = MusicPointDomain.Parameter(LogicalParameterType.Double, 0, 16383);
        var bend = MusicPointDomain.Midi(new(Shape.TemplateBend));
        var cc = MusicPointDomain.Midi(new(Shape.Controller, 74));
        var volume = MusicPointDomain.Midi(new(Shape.Controller, 11));
        Assert.True(signed.NeedsChoice(bend));
        Assert.False(cc.NeedsChoice(volume));
        Check(fine, bend, 8191.5, 8192);
        Check(signed, bend, 0, 8192);
        Check(signed, bend, 0, 0, MusicPointPolicy.Clamp);
        Check(cc, bend, 0, 0);
        Check(cc, bend, 64, 8192);
        Check(cc, bend, 64, 64, MusicPointPolicy.Clamp);
        Check(cc, bend, 127, 16383);
        Check(bend, volume, 8192, 64);
        Check(signed, new(-127, 127, true, 0), -4096, -64);

        static void Check(MusicPointDomain from, MusicPointDomain target, double value, int expected,
            MusicPointPolicy policy = MusicPointPolicy.Proportional)
        {
            Assert.True(from.ConvertTo(target, policy, value, out double raw, out bool changed));
            Assert.Equal(expected, raw);
            Assert.False(changed);
        }
    }

    [Fact]
    public void DropDoesNotReanchorOrReadANewerGenerationAndRejectsAnEmptyResult()
    {
        using Song s = new(), b = new();
        var dropped = s.Event(Direct.PitchBend, 0, 64);
        var retained = s.Event(Direct.PitchBend, 7, 0, 66);
        var endpoint = Channel(b);
        var current = Share(s, s.Events, dropped);
        var request = new MusicPasteRequest(b.Doc, endpoint, current, 100);
        Assert.Throws<InvalidOperationException>(() => request.Prepare(_slot, chooseValues: _ => MusicPointPolicy.DropOutside));
        Assert.False(b.Doc.CanUndo);
        current = Share(s, s.Events, retained, dropped);
        using var paste = new MusicPasteRequest(b.Doc, endpoint, current, 100).Prepare(_slot, chooseValues: _ =>
        {
            Assert.True(_slot.Clear(current));
            return MusicPointPolicy.DropOutside;
        }, confirmPoints: review => review.Dropped == 1 && review.Result == 1);
        Assert.True(paste.Commit(b.Doc).Changed);
        var e = Assert.Single(CurrentMidi(b).ChannelEvents);
        Assert.Equal((124L, 11, 7), (e.Tick, e.Data1, e.Data2));
    }

    [Fact]
    public void MultiParameterCutRetainsExactTypeRangeAndSourceAnchorButNotSourceBindings()
    {
        using Song s = new(), b = new();
        var p = AddLane(s, Define(s, LogicalParameterType.Double, 1), 0.5);
        var q = AddLane(s, Define(s, name: "Second"), 40, 70);
        var origin = Points(s, p) with { ParameterLane = default };
        using var cut = CutRequest(s, origin, q.Points[1].Id, p.Points[0].Id).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(s.Doc).Outcome);
        Assert.Single(CurrentLogical(s).ParameterLanes.SelectMany(l => l.Points));
        s.Doc.Undo();
        Assert.Equal(3, CurrentLogical(s).ParameterLanes.Sum(l => l.Points.Count));
        var calls = 0;
        using var paste = new MusicPasteRequest(b.Doc, Channel(b), _slot.Query(), 0).Prepare(_slot,
            chooseValues: _ => { calls++; return MusicPointPolicy.Proportional; },
            confirmPoints: r => r.Sources == 2 && r.Result == 2);
        Assert.Equal(1, calls);
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal([(0L,64), (7L,70)], CurrentMidi(b).ChannelEvents.Select(e => (e.Tick,e.Data2)));
        Assert.Empty(b.Instrument.LogicalParameters);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpecialProgramReviewCanCancelBeforeUnwrappingAndUndoRestoresAllMembers(bool template)
    {
        using Song a = new(), b = new();
        AddGroup(b, template);
        long landing = template ? 3 : 42;
        var dst = template ? VoiceLane(b, Shape.TemplateProgram, 0) : Channel(b, Shape.Program, 0);
        var src = Share(a, a.Events, a.Event(Direct.ControlChange, 7, 112));
        int GroupsLeft() => InstrumentChangeSelectionQuery.Capture(b.Project, Groups(b, template).GroupOwner).Groups.Count;
        Assert.Throws<OperationCanceledException>(() => new MusicPasteRequest(b.Doc, dst, src, landing)
            .Prepare(_slot, confirmPoints: r =>
            {
                Assert.NotNull(r.Warning);
                Assert.Equal((1, 1, 1), (r.Detached, r.Replaced, r.Result));
                Assert.Equal(1, GroupsLeft());
                return false;
            }));
        Assert.False(b.Doc.CanUndo);
        Assert.Equal(1, GroupsLeft());
        using var paste = new MusicPasteRequest(b.Doc, dst, src, landing).Prepare(_slot, confirmPoints: _ => true);
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal(0, GroupsLeft());
        if (template) Assert.Equal(112, b.Voice.Events.Single(e => e.Kind == TemplateEventKind.Program).Value);
        else Assert.Equal(112, CurrentMidi(b).ChannelEvents.Single(e => e.Kind == Direct.ProgramChange).Data1);
        b.Doc.Undo();
        Assert.Equal(1, GroupsLeft());
    }

    [Fact]
    public void CollapsingDirectPointsKeepLastFormalGroupNotClickOrderOrSmfOrder()
    {
        using Song a = new(1920), b = new();
        var early = a.Event(Direct.ControlChange, 9, 5, 0, 700);
        var one = a.Event(Direct.ControlChange, 7, 43, 1, 200);
        var other = a.Event(Direct.ControlChange, 8, 42, 1, 300);
        var two = a.Event(Direct.ControlChange, 7, 44, 1, 1);
        var c = Share(a, a.Events, two, one, early, other);
        b.Event(Direct.ControlChange, 11, 100, 3);
        b.Event(Direct.ControlChange, 11, 101, 3);
        b.Event(Direct.ControlChange, 11, 102, 4);
        b.Event(Direct.ControlChange, 11, 103, 4);
        using var paste = new MusicPasteRequest(b.Doc, Channel(b), c, 3).Prepare(_slot,
            confirmPoints: r => r is { Merged: 2, Replaced: 2, Result: 2, Sources: 3 });
        var selected = paste.ResultIds.ToHashSet();
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal([43,44], CurrentMidi(b).ChannelEvents.Where(e => selected.Contains(e.Id)).Select(e => e.Data2));
        Assert.Equal([102,103], CurrentMidi(b).ChannelEvents.Where(e => e.Tick == 4).Select(e => e.Data2));
        b.Doc.Undo();
        Assert.Equal([100,101,102,103], CurrentMidi(b).ChannelEvents.Select(e => e.Data2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameTickMergeUsesStableSourceOrderAndReviewsTheLossBeforePublishing(bool reverseSelection)
    {
        using Song a = new(), b = new();
        var x = AddLane(a, Define(a), 58);
        var y = AddLane(a, Define(a, name: "Y"), 72);
        // Lower-numbered CC has the later ID, so neither ID nor click order can decide.
        var q = TemplateEvent.ControlChange(a.Project, 0, 2, 16);
        var p = TemplateEvent.ControlChange(a.Project, 0, 1, 13);
        a.Voice.Events.Add(p);
        a.Voice.Events.Add(q);
        Check(Points(a, x) with { ParameterLane = default }, x.Points[0].Id, y.Points[0].Id, 72);
        Check(a.TemplateEvents, p.Id, q.Id, 16);

        void Check(MusicEndpoint source, MidoraId first, MidoraId second, int expected)
        {
            var current = Share(a, source, reverseSelection ? [second, first] : [first, second]);
            MusicPasteRequest Request() => new(b.Doc, Channel(b), current, 22);
            Assert.Throws<OperationCanceledException>(() => Request().Prepare(_slot, confirmPoints: review =>
            {
                Assert.Equal((2, 1, 0, 1), (review.Sources, review.Merged, review.Dropped, review.Result));
                return false;
            }));
            Assert.False(b.Doc.CanUndo);
            Assert.Empty(CurrentMidi(b).ChannelEvents);
            using var paste = Request().Prepare(_slot, confirmPoints: r => r.Merged == 1);
            var id = Assert.Single(paste.ResultIds);
            Assert.True(paste.Commit(b.Doc).Changed);
            var value = Assert.Single(CurrentMidi(b).ChannelEvents);
            Assert.Equal((id, 22L, expected), (value.Id, value.Tick, value.Data2));
            b.Doc.Undo();
            Assert.Empty(CurrentMidi(b).ChannelEvents);
            Assert.True(_slot.Clear(current));
            b.Doc.Redo();
            Assert.Equal(id, Assert.Single(CurrentMidi(b).ChannelEvents).Id);
            b.Doc.Undo();
        }
    }

    [Fact]
    public void SameTickLogicalMergeUsesLastSurvivingSourceLaneNotAllocatedIdOrLiveProjectOrder()
    {
        using Song a = new(), b = new();
        var last = AddLane(a, Define(a, name: "First created"), 18, 19);
        var first = AddLane(a, Define(a, name: "Second created"), 39, 40);
        var tail = AddLane(a, Define(a, LogicalParameterType.Integer, 255, name: "Last created"), 45, 222);
        a.Segment.ParameterLanes.Reverse(0, 2);
        var source = Points(a, first) with { ParameterLane = default };
        var current = Share(a, source, [.. a.Segment.ParameterLanes.SelectMany(l => l.Points).Select(p => p.Id)]);
        a.Segment.ParameterLanes.Reverse();
        var dest = Points(b, AddLane(b, Define(b))) with { PointDestination = true };
        using var paste = new MusicPasteRequest(b.Doc, dest, current, 100).Prepare(_slot,
            chooseValues: _ => MusicPointPolicy.DropOutside,
            confirmPoints: review => review is { Sources: 3, Merged: 3, Dropped: 1, Result: 2 });
        Assert.True(paste.Commit(b.Doc).Changed);
        Assert.Equal([(100L, tail.Points[0].Value), (107L, last.Points[1].Value)],
            CurrentLogical(b).ParameterLanes.Single().Points.Select(p => (p.Tick, p.Value)));
        b.Doc.Undo();
        Assert.Empty(CurrentLogical(b).ParameterLanes.Single().Points);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(127, true)]
    public void RejectWholeForeignStrokeIfAnyConvertedBendRangeIsInvalid(int raw, bool scale)
    {
        using Song source = new(), dest = new();
        var first = source.Event(Direct.ControlChange, 11, 1, 4);
        var last = source.Event(Direct.ControlChange, 11, raw, 8);
        var slot = Share(source, source.Events, first, last);
        var reader = new MusicSlot(_paths);
        var lane = VoiceLane(dest, Shape.Rpn, 0);
        Assert.False(MusicTimelinePolicy.Paste(dest.Doc, VoiceLane(dest, Shape.Rpn, 16383), slot, 501).Allowed);
        var policy = scale ? MusicPointPolicy.Proportional : MusicPointPolicy.Clamp;
        var error = Assert.Throws<InvalidOperationException>(() =>
            new MusicPasteRequest(dest.Doc, lane, reader.Query(), 501).Prepare(reader,
                chooseValues: _ => policy, confirmPoints: _ => true));
        Assert.Contains("RPN 0", error.Message);
        Assert.Empty(dest.Voice.Events);
        Assert.False(dest.Doc.CanUndo);
        Assert.Equal(480, dest.Instrument.TemplateLengthTicks);
        using var paste = new MusicPasteRequest(dest.Doc, VoiceLane(dest, Shape.Nrpn, 16383), slot, 501).Prepare(
            reader, chooseValues: _ => policy, confirmPoints: _ => true);
        Assert.True(paste.Commit(dest.Doc).Changed);
        Assert.Contains(dest.Voice.Events, e => e.Kind == TemplateEventKind.NonRegisteredParameter
            && e.Number == 16383 && e.Value == (scale ? 16383 : raw));
    }

    [Fact]
    public void PointPasteExtendsOnlyTheReceivingTemplateRegardlessOfOrigin()
    {
        using Song a = new(), b = new();
        var e = TemplateEvent.ControlChange(a.Project, 1, 11, 61);
        a.Voice.Events.Add(e);
        var current = Share(a, a.TemplateEvents, e.Id);
        var other = a.OtherEvents with { PointDestination = true, Lane = new(Shape.TemplateController, 7) };
        Assert.True(MusicTimelinePolicy.Paste(b.Doc, VoiceLane(b), current, 480).Allowed);
        Assert.True(MusicTimelinePolicy.Paste(a.Doc, other, current, 480).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, VoiceLane(b), current, long.MaxValue).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, VoiceLane(b), current, -1).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, VoiceLane(b, number: 91), current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, VoiceLane(b, number: 93), current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, VoiceLane(b, number: 120), current, 0).Allowed);
        using var atEnd = new MusicPasteRequest(b.Doc, VoiceLane(b), current, 479).Prepare(_slot);
        Assert.True(atEnd.Commit(b.Doc).Changed);
        Assert.Equal(479, b.Voice.Events.Single().Tick);
        Assert.Equal(480, b.Instrument.TemplateLengthTicks);
        using var external = new MusicPasteRequest(b.Doc, VoiceLane(b), current, 480).Prepare(_slot);
        Assert.True(external.Commit(b.Doc).Changed);
        Assert.Equal(481, b.Instrument.TemplateLengthTicks);
        b.Doc.Undo();
        Assert.Equal(480, b.Instrument.TemplateLengthTicks);
        Assert.Equal(479, Assert.Single(b.Voice.Events).Tick);
        b.Doc.Redo();
        Assert.Equal(481, b.Instrument.TemplateLengthTicks);
        using var cross = new MusicPasteRequest(a.Doc, other, current, 512).Prepare(_slot);
        Assert.True(cross.Commit(a.Doc).Changed);
        Assert.Equal(513, a.Other.TemplateLengthTicks);
        Assert.Equal(7, Assert.Single(a.Other.SubVoices[0].Events).Number);
        Assert.Equal(480, a.Instrument.TemplateLengthTicks);
        a.Doc.Undo();
        Assert.Empty(a.Other.SubVoices[0].Events);
        Assert.Equal(480, a.Other.TemplateLengthTicks);
        using var local = new MusicPasteRequest(a.Doc, VoiceLane(a), current, 500).Prepare(_slot);
        Assert.True(local.Commit(a.Doc).Changed);
        Assert.Equal(501, a.Instrument.TemplateLengthTicks);
        a.Doc.Undo();
        Assert.Equal(480, a.Instrument.TemplateLengthTicks);
    }

    [Theory]
    [InlineData(480, 1)]
    [InlineData(960, 1)]
    [InlineData(240, 2)]
    public void ForeignMidiPointsExtendPastTemplateAfterScaling(int sourceTpqn, int distance)
    {
        MusicCurrent snapshot;
        using (Song a = new(sourceTpqn))
        {
            var first = a.Event(Direct.ControlChange, 74, 53, tick: 10);
            var second = a.Event(Direct.ControlChange, 74, 69, tick: 11);
            snapshot = Share(a, a.Events, second, first);
        }

        using Song b = new();
        b.Instrument.TemplateLengthTicks = 192;
        var target = VoiceLane(b);
        Assert.True(MusicTimelinePolicy.Paste(b.Doc, target, snapshot, 191).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, target, snapshot, long.MaxValue - distance).Allowed);
        var request = new MusicPasteRequest(b.Doc, target, snapshot, 191, templateLane: MidiValueTarget.ControlChange(11));
        using var plan = request.Prepare(new MusicSlot(_paths));
        Assert.False(plan.PointReview!.NeedsConfirmation);
        Assert.Equal(192, b.Instrument.TemplateLengthTicks);
        Assert.True(plan.Commit(b.Doc).Changed);
        Assert.Equal(192 + distance, b.Instrument.TemplateLengthTicks);
        Assert.Equal([(191L, 11, 53), (191L + distance, 11, 69)], b.Voice.Events.Select(e => (e.Tick, e.Number, e.Value)));
        b.Doc.Undo();
        Assert.Equal(192, b.Instrument.TemplateLengthTicks);
        Assert.Empty(b.Voice.Events);
        Assert.False(b.Doc.CanUndo);
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 7)]
    public void ForeignParameterPointsExtendFromProjectedSurvivorsOnly(bool keepTicks, int offset)
    {
        using Song b = new();
        b.Instrument.LoopStartTick = 24;
        b.Instrument.LoopEndTick = 192;
        MusicCurrent snapshot;
        using (Song a = new(960))
        {
            var x = AddLane(a, Define(a), 11, 19);
            var y = AddLane(a, Define(a, LogicalParameterType.Integer, 255, name: "Y"), 32, 151, 222);
            snapshot = Share(a, Points(a, x) with { ParameterLane = default },
                [.. x.Points.Concat(y.Points).Select(p => p.Id)]);
        }
        MusicPasteRequest Request() => new(b.Doc, VoiceLane(b), snapshot, 480,
            mode: keepTicks ? MusicTimingMode.KeepTicks : MusicTimingMode.PreserveBeats);
        var reader = new MusicSlot(_paths);
        var nextId = b.Project.NextStableId;
        Assert.Throws<OperationCanceledException>(() => Request().Prepare(reader,
            chooseValues: _ => MusicPointPolicy.DropOutside, confirmPoints: _ => false));
        Assert.False(b.Doc.CanUndo);
        Assert.Equal(nextId, b.Project.NextStableId);
        Assert.Equal(480, b.Instrument.TemplateLengthTicks);
        using var paste = Request().Prepare(reader, chooseValues: _ => MusicPointPolicy.DropOutside,
            confirmPoints: r => r is { Sources: 2, Dropped: 2, Merged: 1, Result: 2 });
        var selected = paste.ResultIds.ToArray();
        Assert.Empty(b.Voice.Events);
        Assert.True(paste.Commit(b.Doc).Changed);
        Check();
        b.Doc.Undo();
        Assert.Empty(b.Voice.Events);
        Assert.Equal(480, b.Instrument.TemplateLengthTicks);
        Assert.True(reader.Clear(snapshot));
        b.Doc.Redo();
        Check();

        void Check()
        {
            Assert.Equal(481 + offset, b.Instrument.TemplateLengthTicks);
            Assert.Equal(24, b.Instrument.LoopStartTick);
            Assert.Equal(192, b.Instrument.LoopEndTick);
            Assert.Equal([(480L, 32), (480L + offset, 19)], b.Voice.Events.Select(e => (e.Tick, e.Value)));
            Assert.Equal(selected, b.Voice.Events.Select(e => e.Id));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnumProjectionRequiresExactTableEvenIfUsedNamesHappenToAgree(bool mismatch)
    {
        using Song a = new(), b = new();
        var src = Define(a, LogicalParameterType.Enum, 1);
        src.EnumItems.Add(new(a.Project) { Name = "off" });
        src.EnumItems.Add(new(a.Project) { Name = "on" });
        var lane = AddLane(a, src, 0);
        var dst = Define(b, LogicalParameterType.Enum, 17);
        dst.UsesExplicitEnumValues = true;
        dst.EnumItems.Add(new(b.Project) { Name = mismatch ? "other" : "on", Value = 1 });
        dst.EnumItems.Add(new(b.Project) { Name = "off", Value = 0 });
        var endpoint = Points(b, AddLane(b, dst)) with { PointDestination = true };
        var current = Share(a, Points(a, lane), lane.Points[0].Id);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(b.Doc, Channel(b), current, 17).Prepare(_slot));
        var request = new MusicPasteRequest(b.Doc, endpoint, current, 17);
        if (mismatch)
        {
            Assert.Throws<InvalidOperationException>(() => request.Prepare(_slot));
            Assert.False(b.Doc.CanUndo);
        }
        else
        {
            using var paste = request.Prepare(_slot);
            Assert.True(paste.Commit(b.Doc).Changed);
            Assert.Equal(0, CurrentLogical(b).ParameterLanes.Single().Points.Single().Value);
        }
    }

    [Fact]
    public void PartialBankMayNotReplaceAnUnrelatedHalf()
    {
        using Song a = new(), b = new();
        var bank = TemplateEvent.Bank(b.Project, 2, 33, 55);
        b.Voice.Events.Add(bank);
        var source = Share(a, a.Events, a.Event(Direct.ControlChange, 0, 67));
        var endpoint = VoiceLane(b, Shape.Bank, 2);
        Assert.Throws<InvalidOperationException>(() =>
            new MusicPasteRequest(b.Doc, endpoint, source, 2).Prepare(_slot, confirmPoints: _ => true));
        using var paste = new MusicPasteRequest(b.Doc, endpoint, source, 5).Prepare(_slot,
            confirmPoints: r => r.Warning != null);
        Assert.True(paste.Commit(b.Doc).Changed);
        var value = b.Voice.Events.Single(e => e.Tick == 5);
        Assert.False(value.HasBankMsb);
        Assert.True(value.HasBankLsb);
        Assert.Equal(67, value.SecondaryValue);
        Assert.Equal(55, b.Voice.Events.Single(e => e.Tick == 2).SecondaryValue);
    }

    [Theory]
    [InlineData(1, 41)]
    [InlineData(2, 83)]
    [InlineData(3, 41)]
    [InlineData(4, 83)]
    public void ExplicitComponentRetainsOriginalPairButConvertsOnlyTheChosenValue(int field, int expected)
    {
        using Song a = new(), b = new();
        bool bank = field <= 2;
        var item = bank ? TemplateEvent.Bank(a.Project, 8, 41, 83)
            : new TemplateEvent(a.Project) { Kind = TemplateEventKind.PitchBendRange, Tick = 8, Value = 41, SecondaryValue = 83 };
        a.Voice.Events.Add(item);
        var whole = Share(a, a.TemplateEvents, item.Id);
        Assert.Throws<InvalidOperationException>(() =>
            new MusicPasteRequest(b.Doc, Channel(b), whole, 70).Prepare(_slot));
        var part = (MusicComponent)field;
        var observed = Share(a, a.TemplateEvents with { Component = part }, item.Id);
        Assert.Equal(part, observed.Timeline!.Value.Component);
        var reader = new MusicSlot(_paths);
        int choices = 0;
        using (var converted = new MusicPasteRequest(b.Doc, Channel(b), reader.Query(), 70).Prepare(reader,
            chooseValues: _ => { choices++; return MusicPointPolicy.Clamp; }))
        {
            Assert.True(converted.Commit(b.Doc).Changed);
            Assert.Equal(field == 4 ? 1 : 0, choices);
            Assert.Equal(expected, Assert.Single(CurrentMidi(b).ChannelEvents).Data2);
        }
        var target = VoiceLane(b, bank ? Shape.Bank : Shape.BendRange, bank ? field : 0) with { Component = part };
        using var exact = new MusicPasteRequest(b.Doc, target, reader.Query(), 60).Prepare(reader);
        Assert.True(exact.Commit(b.Doc).Changed);
        var restored = b.Voice.Events.Single(e => e.Tick == 60);
        Assert.Equal((41, 83), (restored.Value, restored.SecondaryValue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EncodedRangeComponentIsAllowedAtAnEmptyTickOnly(bool cents)
    {
        using Song a = new(), b = new();
        var source = Share(a, a.Events, a.Event(Direct.ControlChange, 11, 127));
        b.Voice.Events.Add(new(b.Project) { Kind = TemplateEventKind.PitchBendRange, Tick = 2, Value = 10, SecondaryValue = 47 });
        var target = VoiceLane(b, Shape.BendRange, 0);
        MusicPasteRequest Request(long tick) => new(b.Doc, target, source, tick,
            templateLane: cents ? MidiValueTarget.PitchBendRangeCents : MidiValueTarget.PitchBendRangeSemitones);
        Assert.Throws<InvalidOperationException>(() => Request(2).Prepare(_slot,
            chooseValues: _ => MusicPointPolicy.Proportional, confirmPoints: _ => true));
        using var paste = Request(3).Prepare(_slot, chooseValues: _ => MusicPointPolicy.Proportional,
            confirmPoints: r => r.Warning != null);
        Assert.True(paste.Commit(b.Doc).Changed);
        var created = b.Voice.Events.Single(e => e.Tick == 3);
        Assert.Equal(cents ? (2, 99) : (127, 0), (created.Value, created.SecondaryValue));
        b.Doc.Undo();
        Assert.Equal(47, b.Voice.Events.Single(e => e.Tick == 2).SecondaryValue);
    }

    [Fact]
    public void ProportionalRoundingHandlesBothHalfTiesWithoutPromotingAdjacentDoubles()
    {
        var source = new MusicPointDomain(0, 10, false);
        var up = new MusicPointDomain(0, 45, true);
        var down = new MusicPointDomain(-45, 0, true);
        Check(source, up, Math.BitDecrement(7d), 31);
        Check(source, up, 7d, 32);
        Check(source, up, Math.BitIncrement(7d), 32);
        Check(source, down, Math.BitDecrement(3d), -32);
        Check(source, down, 3d, -32);
        Check(source, down, Math.BitIncrement(3d), -31);
        Check(source, up with { Integer = false }, 7d, 31.5);
        Check(new(-double.MaxValue, double.MaxValue, false), up, 0, 23);
        Check(new(-double.MaxValue, double.MaxValue, false), up, -double.Epsilon, 22);
        Check(new(0, 2 * double.Epsilon, false), up, double.Epsilon, 23);
        Check(new(0, 2, false), new(-double.MaxValue, double.MaxValue, false), 1, 0);

        var cc = MusicPointDomain.Midi(new(Shape.Controller, 11));
        var bend = MusicPointDomain.Midi(new(Shape.Bend));
        for (int value = 0; value <= 127; value++)
            Check(cc, bend, value, (double)Math.Round(16383m * value / 127, MidpointRounding.AwayFromZero));

        static void Check(MusicPointDomain from, MusicPointDomain to, double value, double expected)
        {
            Assert.True(from.ConvertTo(to, MusicPointPolicy.Proportional, value, out double actual, out bool clamped));
            Assert.False(clamped);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void ResignedParameterDirectoryMustAgreeWithEachTypedPoint()
    {
        using Song song = new();
        var lane = AddLane(song, Define(song), 0, 126);
        using var context = BulkEditPreparationContext.Enter(project: song.Project);
        var writer = new MusicEventWriter(song.Doc, song.Doc.PublicationRevision, context);
        using var source = writer.Series(Points(song, lane), song.Segment, lane.Points.Select(p => p.Id).ToHashSet());
        using MemoryStream stream = new();
        var version = MusicCodec.Write(stream, Scope, Generation, source, default);
        byte[] good = stream.ToArray();
        const int start = 1216, width = 32;
        Assert.Equal(start + 5 * width, good.Length);
        using var valid = new MemoryStream(good);
        MusicCodec.Read(valid, Scope, version, null, default);
        // Recompute every integrity field: a checksum match must not waive
        // validation of the directory, its references or the original range.
        (int Cell, int Offset, long Value)[] changes =
        [
            (0, 8, 0), (1, 12, 1), (2, 0, BitConverter.DoubleToInt64Bits(double.NaN)),
            (2, 24, BitConverter.DoubleToInt64Bits(125)), (2, 24, BitConverter.DoubleToInt64Bits(126.25)),
            (3, 0, 3), (3, 16, 2), (4, 0, 0), (4, 16, 0),
            (4, 24, BitConverter.DoubleToInt64Bits(126.5)), (4, 24, BitConverter.DoubleToInt64Bits(128))
        ];
        foreach (var (cell, offset, value) in changes)
        {
            byte[] bad = (byte[])good.Clone();
            BinaryPrimitives.WriteInt64LittleEndian(bad.AsSpan(start + width * cell + offset), value);
            SHA256.HashData(bad.AsSpan(start), bad.AsSpan(1184, 32));
            SHA256.HashData([.. bad.AsSpan(1024, 80), .. bad.AsSpan(1136, 80)], bad.AsSpan(272, 32));
            using var file = new MemoryStream(bad);
            var resigned = Resign(bad, version);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(file, Scope, resigned, null, default));
        }
    }
}
