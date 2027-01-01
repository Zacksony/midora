using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Xunit.Abstractions;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests(ITestOutputHelper output)
{
    private static MidiChannelRoot Root(MidoraProject p, int port = -1, byte channel = 9,
        MidiChannelMode mode = MidiChannelMode.Melodic)
    {
        MidiChannelRoot r = new(p)
        {
            Name = "Same name", ChannelMode = mode,
            RoutingMode = port < 0 ? MidiChannelRootRoutingMode.Auto : MidiChannelRootRoutingMode.Fixed,
            FixedZeroBasedChannel = channel, FixedZeroBasedPort = port < 0 ? (byte)14 : (byte)port
        };
        p.MidiChannelRoots.Add(r);
        return r;
    }

    private static PureMidiTrack Member(MidoraProject p, MidiChannelRoot r, string name)
    {
        var t = new PureMidiTrack(p) { Name = name, MidiChannelRootId = r.Id };
        p.PureMidiTracks.Add(t);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, t.Id));
        return t;
    }

    private static MidiSegment Span(MidoraProject p, PureMidiTrack t, long start = 0, long length = 100)
    {
        var s = new MidiSegment(p) { ProjectStartTick = start, LengthTicks = length };
        t.Segments.Add(s);
        return s;
    }

    private static MidiExportCompilationResult Plan(MidoraCompiler compiler, MidoraProject p,
        long start = 22, long end = 96, bool strict = false, HashSet<MidoraId>? ids = null,
        MidiExportMode mode = MidiExportMode.PerPort,
        MidiExportRoutingStrategy routing = MidiExportRoutingStrategy.Preserve) =>
        new MidiExportCompilationCoordinator(compiler).Compile(new()
        {
            Project = p, Mode = mode, Routing = routing, StartTick = start, EndTick = end,
            TreatWarningsAsErrors = strict, SelectedTrackIds = ids
        });

    private static byte[] Whole(MidiExportCompilationResult c)
    {
        var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
        {
            CompiledResult = c.CompiledResult, ConductorTrackName = c.ConductorTrackName, LogicalTracks = c.Layouts
        });
        Assert.True(encoded.Succeeded, string.Join("\n", encoded.Diagnostics));
        return encoded.FileBytes;
    }

    [Theory]
    [InlineData(110, 10, 0, false)]
    [InlineData(12, 10, 0, false)]
    [InlineData(96, 10, 0, false)]
    [InlineData(12, 11, 1, true)]
    [InlineData(40, 10, 28, true)]
    [InlineData(95, 40, 74, true)]
    public void IntersectionControlsAddressAndEachOwnTail(int start, int length, int end, bool routed)
    {
        using MidoraProject p = new(480);
        var r = Root(p);
        var a = Member(p, r, "First");
        var b = Member(p, r, "Second");
        Span(p, a, start, length);
        Span(p, a, 170, 5);
        using MidoraCompiler compiler = new();
        foreach (var routing in Enum.GetValues<MidiExportRoutingStrategy>())
        {
            var c = Plan(compiler, p, routing: routing);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            var parsed = StandardMidiFile.ParseType0Or1(Whole(c));
            output.WriteLine($"ports={string.Join(',', c.UsedZeroBasedPorts)}, ends={string.Join(',', parsed.Tracks.Select(t => t.EndTick))}");
            Assert.Equal(new long[] { 74, end, 0 }, parsed.Tracks.Select(t => t.EndTick));
            Assert.Equal(routed ? new byte[] { 0 } : [], c.UsedZeroBasedPorts);
            Assert.Equal(routed ? 1 : 0, c.CompiledResult.Statistics.AllocatedMidiRootUnitCount);
            Assert.Equal(routed, parsed.Tracks[2].Events.Any(x => x.Kind == StandardMidiFileEventKind.ChannelVoice));
            var onlyB = Plan(compiler, p, ids: [b.Id], routing: routing);
            Assert.Empty(onlyB.UsedZeroBasedPorts);
        }
    }

    [Fact]
    public void FixedReservationSurvivesEmptySelectionWindow()
    {
        using MidoraProject p = new(480);
        var r = Root(p, 5);
        Span(p, Member(p, r, "Past"), 2, 10);
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        Assert.Equal(new byte[] { 5 }, c.UsedZeroBasedPorts);
        Assert.Equal(1, c.CompiledResult.Statistics.ReservedMidiRootUnitCount);
        var parsed = StandardMidiFile.ParseType0Or1(Whole(c));
        Assert.Equal(0, parsed.Tracks[1].EndTick);
        Assert.Equal(2, parsed.Tracks[1].Events.Count(e => e.Kind == StandardMidiFileEventKind.ChannelVoice));
    }
}
