using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    [Fact]
    public void LogicalWheelPriorityIsTransitiveAndLeavesPureMidiRunsUnchanged()
    {
        var wheel = MidiMessage.PitchWheelChange(0, 8192);
        var control = MidiMessage.ControlChange(0, 6, 7);
        var rows = (from role in Enum.GetValues<CanonicalEventRole>()
                    from message in new[] { wheel, control, MidiMessage.ControlChange(0, 0, 5),
                        MidiMessage.ControlChange(0, 32, 3), MidiMessage.ControlChange(0, 7, 60), MidiMessage.ProgramChange(0, 2) }
                    select (role, message)).ToArray();
        static int Compare((CanonicalEventRole role, MidiMessage message) a,
            (CanonicalEventRole role, MidiMessage message) b) =>
            Math.Sign(CanonicalMidiOrdering.CompareMessages(a.role, a.message, b.role, b.message));
        static bool Pure(CanonicalEventRole role) => role is CanonicalEventRole.DirectMidi
            or CanonicalEventRole.RangeRestore or CanonicalEventRole.NoteOff
            or CanonicalEventRole.Reset or CanonicalEventRole.RootBoundaryCleanup;
        foreach (var a in rows)
        foreach (var b in rows)
        {
            int ab = Compare(a, b);
            Assert.Equal(-ab, Compare(b, a));
            if (Pure(a.role) && Pure(b.role))
                Assert.Equal(Math.Sign(CanonicalMidiOrdering.CompareRoles(a.role, b.role)), ab);
            if (ab > 0) continue;
            foreach (var c in rows)
                if (Compare(b, c) <= 0) Assert.True(Compare(a, c) <= 0);
        }
    }

    [Theory]
    [InlineData("initial", "template", 0)]
    [InlineData("initial", "logical", 0)]
    [InlineData("template", "logical", 0)]
    [InlineData("template", "logical", 12)]
    [InlineData("logical", "logical", 12)]
    [InlineData("template", "template", 12)]
    [InlineData("logical", "template", 12)]
    public void BendTransactionPrecedesWheelRegardlessOfRole(string wheel, string range, int tick)
    {
        using Score f = new();
        if (wheel == "initial") f.Voice.InitialState.PitchBend = 512;
        else if (wheel == "template")
            f.Voice.Events.Add(new(f.Project) { Tick = tick, Kind = TemplateEventKind.PitchBend, Value = 512 });
        else f.Lane(f.Map(MidiValueTarget.PitchBend, 0), (tick, 512));

        if (range == "template") f.Voice.Events.Add(Parameter(f, 0, 931, tick));
        else f.Lane(f.Map(Range, 256), (tick, 931));
        f.Check(r =>
        {
            var rows = Output(r).Where(e => e.Tick == tick).ToArray();
            var group = ExpectRange(rows, tick, 7, 35);
            var bend = Assert.Single(rows, e => e.Message.MessageType == MidiMessageType.PitchWheelChange);
            Assert.Equal(wheel switch
            {
                "logical" => CanonicalEventRole.LogicalParameter,
                "template" => CanonicalEventRole.PitchBend,
                _ => CanonicalEventRole.InitialState
            }, bend.Role);
            Assert.True(Array.IndexOf(rows, group[^1]) < Array.IndexOf(rows, bend));
            var file = r.EnumerateResidentAndLogicalUnitEvents(bend.ZeroBasedPort, bend.ZeroBasedChannel, default)
                .Where(e => e.Tick == tick && e.Role != CanonicalEventRole.Reset);
            Assert.Equal(rows.Select(e => e.Message), file.Select(e => e.Message));
            var cleanup = r.Events.ToArray().Where(e => e.Tick == r.EndTick && e.Role == CanonicalEventRole.Reset).ToArray();
            Assert.True(Array.FindLastIndex(cleanup, e => e.Message.Byte1 == 100)
                < Array.FindIndex(cleanup, e => e.Message.MessageType == MidiMessageType.PitchWheelChange));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BendFollowerAndActiveInstanceWriteOneCompositeTransaction(bool high)
    {
        using Score f = new(false);
        f.Voice.InitialState.RegisteredParameters[0] = 931;
        var route = f.Map(high ? Semis : Cents, 1);
        route.Steps.Add(f.Source(route, MappingOperation.Add));
        var start = CompilerTestProject.AddNote(f.Segment, f.Instrument, 120, 40, 71);
        var point = Dedicated(f, 16, 55, 20);
        f.Voice.Events.Add(point);
        f.Check(r =>
        {
            var group = ExpectRange(Output(r), 20, high ? 8 : 16, high ? 55 : 36);
            Assert.Equal(point.Id, group[high ? 3 : 2].Source.SourceEventId);
            Assert.Equal(start.Id, group[high ? 2 : 3].Source.LogicalNoteId);
            Assert.Equal(route.Id, group[high ? 2 : 3].Source.LogicalParameterMappingId);
        });
        var cut = f.Compiler.CompileFull(f.Project, new() { StartTick = 21, EndTick = 40 });
        ExpectRange(Output(cut), 21, high ? 8 : 16, high ? 55 : 36);
    }

    [Fact]
    public void InternalReleaseRestoresRangeBeforeResettingWheel()
    {
        using Score f = new();
        f.Voice.Events.Add(Parameter(f, 0, 931, 0));
        f.Voice.InitialState.PitchBend = 512;
        f.Project.GlobalResetDefaults.RegisteredParameters[0] = 1635;
        var r = f.Compiler.CompileFull(f.Project, new() { EndTick = 150 });
        _ = Output(r);
        var cleanup = r.Events.ToArray().Where(e => e.Tick == 100 && e.Role == CanonicalEventRole.Reset).ToArray();
        var group = ExpectRange(cleanup, 100, 12, 99);
        var wheel = Assert.Single(cleanup, e => e.Message.MessageType == MidiMessageType.PitchWheelChange);
        Assert.True(Array.IndexOf(cleanup, group[^1]) < Array.IndexOf(cleanup, wheel));
    }

    [Fact]
    public void BendFollowerMustNotResetUnwrittenComponent()
    {
        using Score f = new(false);
        f.Voice.InitialState.PitchBendRangeCents = 40;
        var semis = f.Map(Semis, 12);
        f.Voice.Events.Add(Dedicated(f, 5, 70, 9));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 120, 40).Note = 71;
        f.Check(r =>
        {
            ExpectRange(Output(r), 0, 12, 40);
            ExpectRange(Output(r), 9, 12, 70);
            var follower = ExpectRange(Output(r), 20, 12, null);
            Assert.Equal(semis.Id, follower[2].Source.LogicalParameterMappingId);
        });
        var cut = f.Compiler.CompileFull(f.Project, new() { StartTick = 21, EndTick = 50 });
        ExpectRange(Output(cut), 21, 12, 70);
    }
}
