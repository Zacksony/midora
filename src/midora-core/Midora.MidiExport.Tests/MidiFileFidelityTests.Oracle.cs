using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests
{
    // This oracle knows nothing about the risk detector. Simulate every
    // order-preserving merge of short CC streams read from an actual file.
    private static HashSet<int> EndValues(byte[][] messages)
    {
        int[] indices = new int[messages.Length];
        HashSet<int> outcomes = [];
        void Step(int state)
        {
            bool complete = true;
            for (int i = 0; i < indices.Length; i++)
            {
                if (indices[i] >= messages[i].Length) continue;
                complete = false;
                Step(messages[i][indices[i]++]);
                indices[i]--;
            }
            if (complete) outcomes.Add(state);
        }
        Step(-1);
        return outcomes;
    }

    [Fact]
    public void EveryOrderedShuffleOfThreeTracksMatchesActualCc91Risk()
    {
        using MidoraProject p = new(480);
        using MidoraCompiler compiler = new();
        var r = Root(p, 0, 0);
        var segments = new[] { Span(p, Member(p, r, "1")), Span(p, Member(p, r, "2")),
            Span(p, Member(p, r, "3")) };
        byte[][] options = [[], [0], [80], [0, 80], [80, 0]];
        int cases = 0, expected = 0;
        foreach (var a in options)
        foreach (var b in options)
        foreach (var c in options)
        {
            byte[][] inputs = [a, b, c];
            for (int track = 0; track < inputs.Length; track++)
            {
                var s = segments[track];
                s.ChannelEvents.Clear();
                foreach (var value in inputs[track]) Channel(p, s, 22, 91, value);
            }
            var export = Plan(compiler, p);
            var file = StandardMidiFile.ParseType0Or1(Whole(export));
            byte[][] actual = [Changes(file, 1, 0, 91), Changes(file, 2, 0, 91), Changes(file, 3, 0, 91)];
            for (int track = 0; track < 3; track++)
            {
                Assert.NotEmpty(actual[track]);
                Assert.Equal(0, actual[track][0]);
                Assert.True(actual[track].AsSpan().EndsWith(inputs[track]));
            }
            int canon = EndValues(actual.Select(t => t[1..]).ToArray()).Count > 1 ? 1 : 0;
            int risk = EndValues(actual).Count > 1 ? 1 : 0;
            CheckRisk(export.CompiledResult.Diagnostics, r, canon, 22);
            CheckRisk(export.Diagnostics, r, risk, 22);
            expected += risk;
            cases++;
        }
        Assert.Equal(125, cases);
        Assert.Equal(90, expected);
    }

    [Fact]
    public void PreflightInsertionPreservesCompactTailAndTheExistingDiagnosticOrder()
    {
        const int count = 65_537;
        var builder = new CompilerDiagnosticList.Builder();
        var sources = Enumerable.Range(0, count).Select(i =>
            new CompilerDiagnosticList.OverlapDiagnosticSourceValue(new(100_001), new(100_002),
                new(i + 1), new(100_003), i)).ToArray();
        int group = builder.AddOverlapSource(sources, DiagnosticSeverity.Warning);
        for (int i = 0; i < count - 1; i++) builder.AddRange(group, i + 1, count - i - 1);
        var compact = builder.Build();

        var check = new SmfExportPreflight(CanonicalMidiFileExporter.Initialization);
        var first = new CompilerDiagnostic("I", DiagnosticSeverity.Info, "Early", new());
        var second = first with { Code = "J" };
        var prior = new CompilerDiagnostic("MIDORA2251", DiagnosticSeverity.Warning, "Before prefix", new(Tick: 40));
        var updated = prior with { Message = "With prefix", Source = new(Tick: 22) };
        var extra = updated with { Source = new(MidiChannelRootId: new(500), Tick: 22) };
        check.Add(updated);
        check.Add(extra);
        var bank = CompilerDiagnosticList.Insert([second], 1, compact);
        var ordinary = new List<CompilerDiagnostic> { first, prior, second, first };
        check.Freeze(ordinary, 1, 1, 3, compact, 3, bank);
        var file = Assert.IsType<CompilerDiagnosticList>(check.FileDiagnostics);
        long pairs = (long)count * (count - 1) / 2;
        Assert.Equal(2 * pairs + 6, file.Count);
        Assert.Equal(first, file[0]);
        Assert.Equal(updated, file[1]);
        Assert.Equal(extra, file[2]);
        Assert.Equal(second, file[3]);
        Assert.Equal("MIDORA2201", file[4].Code);
        Assert.Equal(second, file[pairs + 4]);
        Assert.Equal("MIDORA2201", file[pairs + 5].Code);
        Assert.Equal(first, file[2 * pairs + 5]);
        Assert.Equal(prior, ordinary[1]);
        var projection = MidiExportReadmeDiagnosticProjection.Create(file);
        Assert.Equal(file.Count, projection.TotalCount);
        Assert.Equal(1000, projection.Count);
        Assert.Equal(2, projection.Count(d => d.Code == "MIDORA2251"));
    }
}
