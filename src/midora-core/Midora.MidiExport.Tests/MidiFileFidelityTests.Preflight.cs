using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests
{
    [Theory]
    [InlineData(MidiExportMode.PerPort, 91, 1)]
    [InlineData(MidiExportMode.PerPort, 93, 22)]
    [InlineData(MidiExportMode.WholeProject, 93, 1)]
    [InlineData(MidiExportMode.WholeProject, 91, 22)]
    public async Task FileOnlyPrefixRiskHasAnIndependentStrictGate(MidiExportMode mode, int cc, int origin)
    {
        using MidoraProject p = new(480);
        var r = Root(p, 2, 1);
        var a = Member(p, r, "A");
        Member(p, r, "B"); // no segment, but an assigned sibling
        Channel(p, Span(p, a), origin, cc, 80);
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p, mode: mode);
        var strict = Plan(compiler, p, strict: true, mode: mode);
        var onlyA = Plan(compiler, p, strict: true, mode: mode, ids: [a.Id]);
        Assert.True(c.Succeeded);
        Assert.True(strict.CompiledResult.IsConsumable);
        Assert.True(strict.BlockedByWarnings);
        Assert.False(strict.Succeeded);
        Assert.True(onlyA.Succeeded);
        CheckRisk(onlyA.Diagnostics, r, 0, -1);
        CheckRisk(c.CompiledResult.Diagnostics, r, 0, -1);
        CheckRisk(strict.CompiledResult.Diagnostics, r, 0, -1);
        var warning = CheckRisk(c.Diagnostics, r, 1, 22)!;
        Assert.Equal(warning, CheckRisk(strict.Diagnostics, r, 1, 22));
        var outPlan = Freeze(c, "artifacts");
        await Publish(p, c, outPlan);
        var smf = FileAt(outPlan, outPlan.Targets.First(t => t.FileName.EndsWith(".mid")).FileName);
        Assert.Equal(3, smf.Tracks.Count);
        Assert.Equal(origin == 22 ? new byte[] { 0, 0, 80 } : new byte[] { 0, 80 }, Changes(smf, 1, 0, cc));
        Assert.Equal(new byte[] { 0 }, Changes(smf, 2, 0, cc));
        var readme = File.ReadAllText(Path.Combine(outPlan.OutputDirectory, "README.md"));
        Assert.Contains(warning.Message, readme);
        Assert.Equal(2, readme.Split("MIDORA2251").Length);
        foreach (var target in outPlan.Targets) File.WriteAllText(target.FullPath, "old");
        var rejected = await new MidiExportTaskRunner().ExecuteAsync(new()
        {
            Compilation = strict, OutputPlan = Freeze(strict, "artifacts"), OverwriteAuthorized = true
        });
        Assert.Equal(MidiExportTaskStatus.Failed, rejected.Status);
        Assert.Equal(warning, CheckRisk(rejected.CompilerDiagnostics, r, 1, 22));
        Assert.All(Directory.GetFiles(outPlan.OutputDirectory), path => Assert.Equal("old", File.ReadAllText(path)));
        Assert.Equal(outPlan.Targets.Count, Directory.GetFiles(outPlan.OutputDirectory).Length);
    }

    private static byte[] Changes(ParsedStandardMidiFile file, int track, long tick, int cc) =>
        file.Tracks[track].Events.Where(e => e.Tick == tick && e.Kind == StandardMidiFileEventKind.ChannelVoice
            && e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == cc)
            .Select(e => e.Message.Byte2).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DistinctTickUnionIsPerRootAndPrecedesDisplayLimits(bool riskAtStartInCompiler)
    {
        using MidoraProject p = new(480);
        var r = Root(p, 5, 0);
        var a = Span(p, Member(p, r, "A"));
        var b = Span(p, Member(p, r, "B"));
        var other = Root(p, 4, 0);
        var x = Span(p, Member(p, other, "X"));
        var y = Span(p, Member(p, other, "Y"));
        Channel(p, a, 22, 91, 80);
        Channel(p, a, 22, 93, 100);
        if (riskAtStartInCompiler) Channel(p, b, 22, 91, 50);
        Channel(p, x, 22, 91, 80);
        Channel(p, y, 22, 91, 80); // prefixes overlap, but each track ends in 80
        foreach (long tick in new[] { 38, 40, 96 })
        {
            Channel(p, a, tick, 11, 19);
            Channel(p, b, tick, 11, 80);
            Channel(p, a, tick, 1, 30);
            Channel(p, b, tick, 1, 40);
        }
        Channel(p, x, 38, 11, 100);
        Channel(p, x, 40, 11, 5);
        Channel(p, y, 40, 11, 15);
        using MidoraCompiler compiler = new();
        var c = Plan(compiler, p);
        var strict = Plan(compiler, p, strict: true);
        Assert.Equal(CompilationFailureStage.WarningPolicy, strict.CompiledResult.FailureStage);
        foreach (var result in new[] { c, strict })
        {
            CheckRisk(result.CompiledResult.Diagnostics, r, riskAtStartInCompiler ? 3 : 2, riskAtStartInCompiler ? 22 : 38);
            CheckRisk(result.Diagnostics, r, 3, 22);
            CheckRisk(result.Diagnostics, other, 1, 40);
        }
        var plan = Freeze(c, "union");
        await Publish(p, c, plan);
        var readme = File.ReadAllText(Path.Combine(plan.OutputDirectory, "README.md"));
        Assert.Equal(3, readme.Split("MIDORA2251").Length);
        Assert.Contains("3 order-sensitive ticks", readme);
        Assert.Contains("1 order-sensitive tick", readme);
        var file = FileAt(plan, "Port 06.mid");
        Assert.Equal(new byte[] { 0, 0, 80 }, Changes(file, 1, 0, 91));
        Assert.Equal(new byte[] { 19 }, Changes(file, 1, 16, 11));
        Assert.Equal(new byte[] { 80 }, Changes(file, 2, 18, 11));
        Assert.DoesNotContain(Changes(file, 1, 74, 11), n => n == 19);
    }
}
