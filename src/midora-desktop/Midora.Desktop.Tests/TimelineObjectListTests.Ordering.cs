using System.Diagnostics;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class TimelineObjectListTests
{
    [Fact]
    public async Task DirectTiesAreReleasesThenOrdinaryBySourceIdentityThenOpaque()
    {
        using MidoraProject project = new(192);
        MidiSegment segment = new(project) { LengthTicks = 48 };
        segment.OpaqueEvents.Add(new(project) { Tick = 0, Kind = OpaqueMidiEventKind.SystemExclusive, Order = 4, Payload = [0x7e] });
        DirectMidiChannelEvent Make(DirectMidiChannelEventKind kind, int velocity = 0) =>
            new(project) { Kind = kind, Tick = 0, Order = 4, Data1 = 60, Data2 = velocity };
        var pc = Make(DirectMidiChannelEventKind.ProgramChange);
        var note = new DirectMidiNote(project) { LengthTicks = 48, NoteOnOrder = 4, NoteOffOrder = 5, NoteOnVelocity = 90 };
        var on = Make(DirectMidiChannelEventKind.NoteOn, 60);
        var off = Make(DirectMidiChannelEventKind.NoteOff, 25);
        var zero = Make(DirectMidiChannelEventKind.NoteOn);
        segment.ChannelEvents.AddRange([zero, on, pc, off]);
        segment.Notes.Add(note);
        using var source = TimelineObjectListSource.CreateMidi(project, segment);
        var cold = await source.ReadRowsAsync(0, source.Count);
        var expected = new[] { off.Id, zero.Id, pc.Id, note.Id, on.Id, segment.OpaqueEvents[0].Id };
        Assert.Equal(expected, cold.Select(row => row.Id));
        await source.PrepareAsync();
        Assert.Equal(cold, await source.ReadRowsAsync(0, source.Count));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(22372)]
    public async Task ExplicitProgramPositionsSurvivePageAndFilterBoundaries(int count)
    {
        using MidoraProject project = new(192);
        MidiSegment segment = new(project) { LengthTicks = 64 };
        var events = new List<DirectMidiChannelEvent>();
        var notes = new List<DirectMidiNote>();
        var groups = InstrumentChangeSet.Empty;
        for (int i = 0; i < count; i++)
        {
            int at = i * 4;
            DirectMidiChannelEvent Make(int number, int order, int data, bool pc = false) =>
                new(project) { Tick = 8, Kind = pc ? DirectMidiChannelEventKind.ProgramChange :
                    DirectMidiChannelEventKind.ControlChange, Data1 = number, Data2 = data, Order = at + order };
            var program = Make(i % 128, i % 3 == 1 ? 2 : 3, 0, true);
            var lsb = Make(32, i % 3 == 2 ? 0 : i % 3 == 1 ? 1 : 2, 22);
            var bank = Make(0, i % 3 == 2 ? 2 : 0, 11);
            events.AddRange([program, lsb, bank]);
            notes.Add(new(project) { StartTick = 8, LengthTicks = 7, Key = i % 128, NoteOnVelocity = 90,
                NoteOnOrder = at + (i % 3 == 1 ? 3 : 1), NoteOffOrder = at });
            groups = groups.Add(new(project.AllocateStableId(), bank.Id, lsb.Id, program.Id), true);
        }
        events.Reverse(); notes.Reverse();
        segment.ChannelEvents.AddRange(events); segment.Notes.AddRange(notes);
        segment.InstrumentChanges = groups;
        var timer = Stopwatch.StartNew();
        using var source = TimelineObjectListSource.CreateMidi(project, segment);
        Assert.Equal(2 * count, source.Count);
        var cold = await source.ReadRowsAsync(0, Math.Min(256, source.Count));
        double first = timer.Elapsed.TotalMilliseconds;
        await source.PrepareAsync();
        double ready = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(cold, await source.ReadRowsAsync(0, cold.Length));
        for (int start = 0; start < source.Count; start += 4096)
        {
            var rows = await source.ReadRowsAsync(start, Math.Min(4096, source.Count - start));
            for (int j = 0; j < rows.Length; j += 2)
            {
                int i = (start + j) / 2;
                var visible = rows[j + (i % 3 == 1 ? 0 : 1)];
                Assert.True(visible.IsInstrumentChange);
                Assert.Equal(events[events.Count - i * 3 - 1].Id, visible.Id);
                Assert.Equal(notes[count - i - 1].Id, rows[j + (i % 3 == 1 ? 1 : 0)].Id);
                int p = i * 4;
                Assert.Equal((i % 3) switch
                {
                    0 => new MidiMemberPositions(p + 1, p + 3, p + 4),
                    1 => new MidiMemberPositions(p + 1, p + 2, p + 3),
                    _ => new MidiMemberPositions(p + 3, p + 1, p + 4)
                }, visible.Positions);
                Assert.Equal(i % 3 != 1, visible.Positions.HasWarning);
                Assert.Equal(11, visible.InstrumentChange.BankMsb);
                Assert.Equal(22, visible.InstrumentChange.BankLsb);
                Assert.Equal(i % 128, visible.InstrumentChange.Program);
            }
        }
        Assert.Equal(0, source.RetainedScalarBytes);
        source.ApplyFilter(new() { Types = [ObjectListType.Inst] });
        await source.View.PrepareAsync(default);
        Assert.Equal(count, source.View.Count);
        var filtered = (await source.View.ReadRowsAsync(0, Math.Min(count, 2)));
        Assert.Equal(cold[1], filtered[0]);
        Assert.StartsWith("!", source.GetRowTypeLabel(filtered[0]), StringComparison.Ordinal);
        Assert.Contains("CC0 #1, CC32 #3, PC #4", source.GetRowToolTip(filtered[0]), StringComparison.Ordinal);
        if (count > 1) Assert.DoesNotContain("Positions", source.GetRowToolTip(filtered[1]), StringComparison.Ordinal);
        int atRow = Math.Min(255, count - 1);
        var target = events[events.Count - atRow * 3 - 3].Id;
        var location = await source.View.LocateAsync(target, CompressedMidoraIdSet.Create([target]));
        Assert.Equal(atRow, location.Index);
        var chosen = await source.View.ReadSelectionAsync(atRow, Math.Min(atRow + 3, count - 1));
        Assert.Contains(target, chosen);
        Assert.Equal(3 * Math.Min(4, count - atRow), chosen.Count);
        output.WriteLine($"ord_inst groups={count} cold={first:F2}ms ready={ready:F2}ms spill={source.DirectorySpillBytes}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public async Task FirstPageEndsOnProgramWithLaterBanksOtherGroupsAndHiddenMessages(int more)
    {
        using MidoraProject project = new(192);
        MidiSegment segment = new(project) { LengthTicks = 1024 };
        for (int i = 0; i < 255; i++)
            segment.Notes.Add(new(project) { StartTick = i, LengthTicks = 255 - i, Key = 1,
                NoteOnVelocity = 31, NoteOnOrder = i, NoteOffOrder = i });
        DirectMidiChannelEvent Add(long tick, long order, int data, DirectMidiChannelEventKind kind)
        {
            var item = new DirectMidiChannelEvent(project)
                { Tick = tick, Kind = kind, Order = order, Data1 = data, Data2 = 0 };
            segment.ChannelEvents.Add(item);
            return item;
        }
        InstrumentChange Group(long tick, long first, long second, long last)
        {
            var pc = Add(tick, last, 27, DirectMidiChannelEventKind.ProgramChange);
            var lsb = Add(tick, second, 32, DirectMidiChannelEventKind.ControlChange);
            var msb = Add(tick, first, 0, DirectMidiChannelEventKind.ControlChange);
            InstrumentChange change = new(project.AllocateStableId(), msb.Id, lsb.Id, pc.Id);
            segment.InstrumentChanges = segment.InstrumentChanges.Add(change, true);
            return change;
        }

        var b = Group(255, 3, 4, 5);
        var a = Group(255, 1, 6, 0);
        segment.OpaqueEvents.Add(new(project)
            { Tick = 255, Kind = OpaqueMidiEventKind.SystemExclusive, Order = 2, Payload = [0x7e] });
        segment.Notes.Add(new(project) { StartTick = 255, LengthTicks = 4, Key = 2,
            NoteOnVelocity = 40, NoteOnOrder = 2, NoteOffOrder = 3 });
        var release = Add(255, 2, 3, DirectMidiChannelEventKind.NoteOn);
        for (int i = 0; i < more; i++) Group(256 + i, 0, 1, 2);
        using var source = TimelineObjectListSource.CreateMidi(project, segment);
        var cold = await source.ReadRowsAsync(0, 256);
        Assert.Equal(a.ProgramEventId, cold[^1].Id);
        Assert.Equal(new MidiMemberPositions(2, 9, 1), cold[^1].Positions);
        await source.PrepareAsync();
        Assert.Equal(cold, await source.ReadRowsAsync(0, 256));
        var next = await source.ReadRowsAsync(256, 4);
        Assert.Equal(release.Id, next[0].Id);
        Assert.True(next[1].IsNote);
        Assert.True(next[2].IsOpaque);
        Assert.Equal(b.ProgramEventId, next[3].Id);
        Assert.Equal(new MidiMemberPositions(6, 7, 8), next[3].Positions);
        source.ApplyFilter(new() { Types = [ObjectListType.Inst] });
        await source.View.PrepareAsync(default);
        var filtered = await source.View.ReadRowsAsync(0, more + 2);
        Assert.Equal(cold[^1], filtered[0]);
        Assert.Equal(next[3], filtered[1]);
        Assert.All(filtered.Skip(2), row => Assert.Equal(new MidiMemberPositions(1, 2, 3), row.Positions));
    }

    [Fact]
    public async Task LogicalLaneAndNotePositionsAreStableAcrossEditsAndDirectoryBlocks()
    {
        using MidoraProject project = new(192);
        Segment segment = new(project) { LengthTicks = 48 };
        LogicalParameterLane late = new(project) { ParameterId = new(91000) };
        LogicalParameterLane early = new(project) { ParameterId = new(92000) };
        late.Points.Add(new(project, 0, 1, CurveInterpolation.Step));
        early.Points.Add(new(project, 0, 2, CurveInterpolation.Step));
        segment.ParameterLanes.Add(early); segment.ParameterLanes.Add(late);
        var notes = Enumerable.Range(0, 8200).Select(i => new LogicalNote(project)
            { StartTick = i % 2 == 0 ? 0 : 51, LengthTicks = 10, Note = i % 128, Velocity = 100 }).Reverse().ToArray();
        foreach (var note in notes) segment.Notes.Add(note);
        using var before = TimelineObjectListSource.CreateLogical(project, segment);
        var expectedBefore = Expected();
        notes[0].StartTick = 0;
        notes[1].StartTick = 74;
        notes[8000].StartTick = 0;
        using var after = TimelineObjectListSource.CreateLogical(project, segment);
        Assert.False(after.IsSameContent(before));
        var sparse = after.EnumerateSelectedRows([notes[8100].Id, late.Points[0].Id]).ToArray();
        Assert.Equal(8100, Assert.Single(sparse, x => x.IsNote).Order);
        Assert.Equal(1L << 32, Assert.Single(sparse, x => !x.IsNote).Order);
        var dense = notes.Skip(200).Select(n => n.Id).ToHashSet();
        Assert.Equal(Enumerable.Range(200, 8000).Select(i => (long)i),
            after.EnumerateSelectedRows(dense).Select(r => r.Order));
        Assert.False(after.IsActivated);
        await Check(after, Expected());
        await Check(before, expectedBefore);

        MidoraId[] Expected() => new[] { early.Points[0].Id, late.Points[0].Id }
            .Concat(notes.OrderBy(n => n.StartTick).Select(n => n.Id)).ToArray();
        static async Task Check(TimelineObjectListSource source, MidoraId[] expected)
        {
            var first = await source.ReadRowsAsync(0, 256);
            Assert.Equal(expected[..256], first.Select(row => row.Id));
            await source.PrepareAsync();
            Assert.Equal(first, await source.ReadRowsAsync(0, 256));
            for (int i = 0; i < source.Count; i += 4096)
                Assert.Equal(expected.Skip(i).Take(4096), (await source.ReadRowsAsync(i,
                    Math.Min(4096, source.Count - i))).Select(row => row.Id));
            Assert.True((await source.ReadSelectionAsync(250, 4100)).ToHashSet().SetEquals(expected[250..4101]));
        }
    }

    [Fact]
    public async Task SameWrapperAndSameCountersDoNotAliasAReplacementSource()
    {
        using MidoraProject project = new(192);
        SubVoice voice = new(project);
        var bank = TemplateEvent.Bank(project, 0, 1, 2);
        TemplateEvent pc = new(project) { Kind = TemplateEventKind.Program, Value = 27 };
        TemplateEvent cc = new(project) { Kind = TemplateEventKind.ControlChange, Number = 11, Value = 8 };
        TemplateEvent cc2 = new(project) { Kind = TemplateEventKind.ControlChange, Number = 7, Value = 9 };
        foreach (var e in new[] { pc, bank, cc2, cc }) voice.Events.Add(e);
        var group = new InstrumentChange(project.AllocateStableId(), bank.Id, null, pc.Id);
        voice.InstrumentChanges = InstrumentChangeSet.Empty.Add(group, false);
        using var original = TimelineObjectListSource.CreateSubVoice(project, voice);
        using var same = TimelineObjectListSource.CreateSubVoice(project, voice);
        Assert.True(original.IsSameContent(same));

        SubVoice replacement = new(project) { Id = voice.Id, InstrumentChanges = voice.InstrumentChanges };
        foreach (var e in new[] { pc, bank, cc, cc2 })
            replacement.Events.Add(new(project) { Id = e.Id, Kind = e.Kind, Number = e.Number, Value = e.Value,
                SecondaryValue = e.SecondaryValue });
        using var changed = TimelineObjectListSource.CreateSubVoice(project, replacement);
        Assert.False(original.IsSameContent(changed));
        Assert.Equal(cc2.Id, (await original.ReadRowsAsync(0, 3))[1].Id);
        Assert.Equal(cc.Id, (await changed.ReadRowsAsync(0, 3))[1].Id);
    }

    [Fact]
    public async Task TemplateGroupsUseTemplateSequenceNotNumberPitchOrIdAndCollapseAtProgram()
    {
        using MidoraProject project = new(192);
        SubVoice voice = new(project);
        TemplateEvent Item(TemplateEventKind kind, int number = 0) => new(project)
            { Tick = 0, Kind = kind, Number = number, Value = 5, LengthTicks = kind == TemplateEventKind.Note ? 3 : 0 };
        var firstNote = Item(TemplateEventKind.Note, 8);
        var secondNote = Item(TemplateEventKind.Note, 97);
        var cc7 = Item(TemplateEventKind.ControlChange, 7);
        var cc11 = Item(TemplateEventKind.ControlChange, 11);
        var bank = TemplateEvent.Bank(project, 0, 2, 5);
        var pc = Item(TemplateEventKind.Program);
        var otherBank = TemplateEvent.Bank(project, 0, 3, null);
        var msb = Item(TemplateEventKind.ControlChange, 0);
        var lsb = Item(TemplateEventKind.ControlChange, 32);
        var raw = Item(TemplateEventKind.Program);
        var pitch = Item(TemplateEventKind.PitchBend);
        var pbr = Item(TemplateEventKind.PitchBendRange);
        var rpn = Item(TemplateEventKind.RegisteredParameter, 1);
        var nrpn = Item(TemplateEventKind.NonRegisteredParameter, 3);
        foreach (var item in new[] { secondNote, pitch, firstNote, nrpn, cc11, raw, pc, rpn, lsb, pbr, cc7, otherBank, bank, msb })
            voice.Events.Add(item);
        voice.InstrumentChanges = InstrumentChangeSet.Empty.Add(
            new(project.AllocateStableId(), bank.Id, null, pc.Id), false);
        // Make the first page a spatial query that crosses multiple blocks.
        for (int i = 0; i < 400; i++) voice.Events.Add(Item(TemplateEventKind.Note, i % 128));
        using var source = TimelineObjectListSource.CreateSubVoice(project, voice);
        var cold = await source.ReadRowsAsync(0, 256);
        var expected = new[] { lsb, otherBank, msb, raw, pc, nrpn, rpn, pbr, cc11, cc7, pitch, secondNote, firstNote };
        Assert.Equal(expected.Select(e => e.Id), cold.Take(expected.Length).Select(row => row.Id));
        Assert.False(cold[4].Positions.HasWarning);
        Assert.True(cold[4].IsInstrumentChange);
        Assert.Equal(6, cold[4].Order);
        await source.PrepareAsync();
        Assert.Equal(cold, await source.ReadRowsAsync(0, 256));
        Assert.True((await source.ReadSelectionAsync(4, 4)).ToHashSet().SetEquals([pc.Id, bank.Id]));
    }
}
