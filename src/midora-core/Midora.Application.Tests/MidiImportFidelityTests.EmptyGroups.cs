using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Persistence;

namespace Midora.Application.Tests;

public sealed partial class MidiImportFidelityTests
{
    [Fact]
    public async Task HundredsOfEmptyGroupsRoundTripWithoutAllocatingOrAskingForRoutes()
    {
        using MidoraProject p = new(480);
        for (int i = 0; i < 257; i++)
        {
            var root = new MidiChannelRoot(p) { Name = "同名", RoutingMode = MidiChannelRootRoutingMode.Auto };
            p.MidiChannelRoots.Add(root);
            for (int j = 0; j < (i == 1 ? 2 : 1); j++)
            {
                var t = new PureMidiTrack(p) { Name = $"Track {i}.{j}", MidiChannelRootId = root.Id };
                p.PureMidiTracks.Add(t);
                p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, t.Id));
            }
        }
        using MidoraCompiler compiler = new();
        var compilation = new MidiExportCompilationCoordinator(compiler).Compile(new()
        {
            Project = p, Mode = MidiExportMode.PerPort, Routing = MidiExportRoutingStrategy.Compact, EndTick = 192
        });
        Assert.True(compilation.Succeeded);
        Assert.Empty(compilation.UsedZeroBasedPorts);
        Assert.Equal(0, compilation.CompiledResult.Statistics.AllocatedMidiRootUnitCount);
        var plan = MidiExportOutputPlanner.PlanCompilation(compilation, _dir, null, null, false);
        Assert.Equal("Unassigned.mid", Assert.Single(plan.Targets).FileName);
        var task = await new MidiExportTaskRunner().ExecuteAsync(new() { Compilation = compilation, OutputPlan = plan });
        Assert.Equal(MidiExportTaskStatus.Succeeded, task.Status);
        var bytes = File.ReadAllBytes(plan.Targets[0].FullPath);
        Assert.Equal(259, StandardMidiFile.ParseType0Or1(bytes).Tracks.Count);
        var package = new MidoraProjectPackageV1("1.0.0-dev",
            instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
        foreach (bool disk in new[] { false, true })
        {
            var read = Read(bytes, disk);
            using var imported = read.Project;
            Verify(imported);
            var path = Path.Combine(_dir, $"no-address-{disk}.midora");
            await package.SaveCopyAsync(imported, path);
            using var reopened = (await package.OpenAsync(path)).Project;
            Verify(reopened);
            Assert.Equal(259, StandardMidiFile.ParseType0Or1(Export(reopened, 192)).Tracks.Count);
        }

        var representatives = p.PureMidiTracks.GroupBy(t => t.MidiChannelRootId).Select(g => g.First()).ToArray();
        foreach (var t in representatives.Take(256))
            t.Segments.Add(new(p) { LengthTicks = 192 });
        var request = new CompilationRequest { Purpose = CompilationPurpose.MidiExport, EndTick = 192 };
        var full = compiler.CompileFull(p, request);
        Assert.True(full.IsConsumable, string.Join("\n", full.Diagnostics));
        Assert.Equal(256, full.Statistics.AllocatedMidiRootUnitCount);
        Assert.Contains(full.Diagnostics, d => d.Code == "MIDORA2250");
        Assert.Single(full.SmfTracks.ToArray(), t => t.Unit is null);
        representatives[256].Segments.Add(new(p) { LengthTicks = 192 });
        var tooMany = compiler.CompileFull(p, request);
        Assert.False(tooMany.IsConsumable);
        Assert.Contains(tooMany.Diagnostics, d => d.Code == "MIDORA2203");

        void Verify(MidoraProject project)
        {
            Assert.Equal(257, project.MidiChannelRoots.Count);
            Assert.Equal(258, project.PureMidiTracks.Count);
            Assert.Equal(p.PureMidiTracks.Select(t => t.Name), project.PureMidiTracks.Select(t => t.Name));
            Assert.Same(Root(project, 1), Root(project, 2));
            Assert.All(project.MidiChannelRoots, r =>
            {
                Assert.Equal("同名", r.Name);
                Assert.Equal(MidiChannelRootRoutingMode.Auto, r.RoutingMode);
            });
            Assert.All(project.PureMidiTracks, t => Assert.Empty(t.Segments));
            Assert.Equal(515, project.PureMidiTracks.Select(t => t.Id)
                .Concat(project.MidiChannelRoots.Select(r => r.Id)).Distinct().Count());
        }
    }
}
