using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    public static TheoryData<int, int, bool> TimbreCases
    {
        get
        {
            var cases = new TheoryData<int, int, bool>();
            foreach (int tick in new[] { 0, 12 })
            for (int mask = 0; mask < 8; mask++)
            foreach (bool asCc in new[] { false, true })
                cases.Add(tick, mask, asCc);
            return cases;
        }
    }

    private static string Tone(MidiMessage m) => m.MessageType switch
    {
        MidiMessageType.ControlChange when m.Byte1 is 0 or 32 => $"{m.Byte1}:{m.Byte2}",
        MidiMessageType.ProgramChange => $"P{m.Byte1}",
        _ => ""
    };

    private static string[] Timbres(IEnumerable<CanonicalMidiEvent> items) =>
        items.Select(e => Tone(e.Message)).Where(v => v.Length != 0).ToArray();

    [Theory]
    [MemberData(nameof(TimbreCases))]
    public void ExplicitComponentsOverrideOnlyTheirTargetAndPrecedeTheWinningProgram(int tick, int mask, bool asCc)
    {
        using Score f = new();
        f.Voice.InitialState.BankMsb = 5;
        f.Voice.InitialState.BankLsb = 7;
        f.Voice.InitialState.Program = 12;
        bool msb = (mask & 1) != 0, lsb = (mask & 2) != 0, pc = (mask & 4) != 0;
        if (pc) f.Voice.Events.Add(TemplateEvent.Program(f.Project, tick, 14));
        if (asCc)
        {
            if (lsb) f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, tick, 32, 9));
            if (msb) f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, tick, 0, 60));
        }
        else if (msb || lsb)
            f.Voice.Events.Add(TemplateEvent.Bank(f.Project, tick, msb ? 60 : null, lsb ? 9 : null));
        List<string> expected = [];
        if (msb || tick == 0) expected.Add(msb ? "0:60" : "0:5");
        if (lsb || tick == 0) expected.Add(lsb ? "32:9" : "32:7");
        if (pc || tick == 0) expected.Add(pc ? "P14" : "P12");
        f.Check(r =>
        {
            Assert.Equal(expected, Timbres(Output(r).Where(e => e.Tick == tick)));
            var baseline = r.Events.ToArray().Where(e => e.Tick == 0 && e.Role == CanonicalEventRole.Reset);
            Assert.Equal(["0:0", "32:0", "P0"], Timbres(baseline));
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public void ProgramDependsOnBothBankComponentsEvenWhenTheirSourcesHaveDifferentPriority(int tick)
    {
        using Score f = new();
        f.Voice.InitialState.Program = 12;
        f.Voice.InitialState.Controllers[32] = 7;
        f.Voice.Events.Add(TemplateEvent.Program(f.Project, tick, 14));
        f.Voice.Events.Add(TemplateEvent.Bank(f.Project, tick, 1, 9));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, tick, 1, 73));
        f.Voice.Events.Add(new(f.Project) { Tick = tick, Kind = TemplateEventKind.RegisteredParameter, Number = 2, Value = 69 });
        var mapping = f.Map(MidiValueTarget.ControlChange(0), tick == 0 ? 60 : 45);
        if (tick > 0) f.Lane(mapping, (tick, 60));
        f.Check(r =>
        {
            var ordered = Output(r).Where(e => e.Tick == tick && e.Role != CanonicalEventRole.NoteOn).ToArray();
            Assert.Equal(["0:60", "32:9", "P14"], Timbres(ordered));
            Assert.Equal(mapping.Id, ordered[0].Source.LogicalParameterMappingId);
            var index = Array.FindIndex(ordered, e => e.Message.MessageType == MidiMessageType.ProgramChange);
            Assert.Equal(new byte[] { 101, 100, 6, 38, 101, 100 }, ordered.Skip(index + 1).Take(6).Select(e => e.Message.Byte1));
            Assert.Contains(ordered.Skip(index + 7), e => e.Message.Byte1 == 1 && e.Message.Byte2 == 73);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public void SharedTracksWithIdenticalLocalSequenceNumbersKeepOnlyTheWinningBankAndParameterGroup(int tick)
    {
        using Score f = new(false);
        var p = f.Project;
        f.Voice.Events.Add(TemplateEvent.Bank(p, tick, 5, 9));
        f.Voice.Events.Add(TemplateEvent.Program(p, tick, 12));
        f.Voice.Events.Add(new(p) { Tick = tick, Kind = TemplateEventKind.RegisteredParameter, Number = 2, Value = 69 });
        LogicalTrack other = new(p) { Name = "Second", EventInstrumentUsageId = f.Track.EventInstrumentUsageId };
        p.Tracks.Add(other);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, other.Id));
        Segment segment = new(p) { LengthTicks = 100 };
        other.Segments.Add(segment);
        CompilerTestProject.RegisterSegment(p, segment);
        CompilerTestProject.AddNote(segment, f.Instrument, 0, 80).Note = 62;

        void Check(CanonicalCompiledResult r)
        {
            var ordered = Output(r).Where(e => e.Tick == tick && e.Role != CanonicalEventRole.NoteOn).ToArray();
            Assert.Equal(["0:5", "32:9", "P12"], Timbres(ordered));
            var group = ordered.Where(e => e.Role == CanonicalEventRole.Parameter).ToArray();
            Assert.Equal(new byte[] { 101, 100, 6, 38, 101, 100 }, group.Select(e => e.Message.Byte1));
            Assert.Equal(new byte[] { 0, 2, 0, 69, 127, 127 }, group.Select(e => e.Message.Byte2));
            Assert.All(group, e => Assert.Equal(other.Id, e.Source.TrackId));
            Assert.All(ordered.Where(e => Tone(e.Message).Length != 0), e => Assert.Equal(other.Id, e.Source.TrackId));
            Assert.Equal(2, r.Events.ToArray().Count(e => e.Role == CanonicalEventRole.NoteOn));
        }
        Check(f.Compiler.CompileFull(p));
        Check(f.Compiler.CompileIncremental(p, new()));
        var cut = f.Compiler.CompileIncremental(p, new(), new() { StartTick = tick + 1 });
        Assert.Equal(["0:5", "32:9", "P12"], Timbres(Output(cut).Where(e => e.Role == CanonicalEventRole.RangeRestore)));
    }
}
