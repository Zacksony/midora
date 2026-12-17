using System.Collections.Frozen;
using System.Diagnostics;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;

namespace Midora.CoordinationProbe;

internal static class MarkerProbe
{
    internal static async Task RunAsync(Fixtures files, EventWaitHandle barrier)
    {
        var paths = MidoraProgramData.Resolve(files.A);
        MusicSlot slot = new(paths);
        await using (var source = new Peer(files, 0))
        {
            await source.ReadyAsync();
            await source.ExpectAsync("music-marker copy first", "Copied");
        }
        await using var survivor = new Peer(files, 1);
        await survivor.ReadyAsync();
        await survivor.ExpectAsync("music-marker paste first", "Redone");
        await survivor.ExpectAsync("music-marker cut second", "Cut");
        await survivor.ExpectAsync("music-marker paste second", "Redone");
        Console.WriteLine("PASS marker: independent sender exit, same-tick order, paste/clear/undo/redo, cut history");

        await using (var other = new Peer(files, 2))
        {
            await other.ReadyAsync();
            barrier.Reset();
            await other.ExpectAsync("music-marker copy early BeforeSwitch", "ARMED");
            await survivor.ExpectAsync("music-marker copy late", "Copied");
            var old = slot.Query();
            using var held = slot.Acquire(old.Change);
            barrier.Set();
            if (await other.ReadAsync() != "Copied") throw new InvalidDataException("Writer failed.");
            await survivor.ExpectAsync("music-marker paste early", "Redone");
            if (!new MusicSlot(paths).Query().Empty) throw new InvalidDataException("Clear failed.");
            using MidoraProject project = new(480);
            using ProjectCompilationSession compilation = new(project);
            using ProjectDocumentSession document = new(compilation);
            using var data = held.StageMarkers(document, MusicEndpoint.Markers, 7);
            if (!data.Select(x => x.Text).SequenceEqual(Names("late")))
                throw new InvalidDataException("Leased marker data changed.");
        }
        Console.WriteLine("PASS marker: distinct writers, leased reader survives replacement and clear");

        foreach (var stage in Enum.GetValues<MusicStage>())
        {
            barrier.Reset();
            bool reading = stage is MusicStage.Reading or MusicStage.ReadComplete;
            await survivor.ExpectAsync("music-marker copy old", "Copied");
            await using var victim = new Peer(files, 0);
            await victim.ReadyAsync();
            string action = reading ? "paste old" : "cut new";
            await victim.ExpectAsync($"music-marker {action} {stage}", "ARMED");
            if (reading) await survivor.ExpectAsync("music-marker copy new", "Copied");
            await victim.AbortAsync();
            string expected = reading || stage == MusicStage.Switched ? "new" : "old";
            await survivor.ExpectAsync("music-marker paste " + expected, "Redone");
            using var storage = new MusicSlotFiles(paths);
            await MusicFaultProbe.CheckReclamationAsync(slot, storage, 0);
            if (Directory.GetFiles(storage.Work).Length != 0 || Directory.GetFiles(storage.Data, "*.music").Length != 0)
                throw new InvalidDataException("Abandoned marker transaction retained files.");
            Console.WriteLine($"PASS marker: abrupt exit at {stage}, recovered {expected}");
        }
    }

    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse)
    {
        const long MiB = 1 << 20;
        using MidoraProject project = new(480);
        long Tick(int i) => sparse ? i * 480L : i / 128;
        static string Name(int i) => (i % 3) switch { 0 => "🎵", 1 => "Marker B", _ => "" };
        if (mode is "copy" or "cut")
            project.Conductor.Markers.AddRange(Enumerable.Range(0, count)
                .Select(i => new ProjectMarker(project, Tick(i), Name(i))));
        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(1));
        using ProjectDocumentSession document = new(compilation);
        var ids = project.Conductor.Markers.Select(m => m.Id).ToFrozenSet();
        var target = MusicEndpoint.Markers;
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var marks = new List<string>();
        long start = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        void Mark(string part) => marks.Add($"{part}={watch.Elapsed.TotalMilliseconds:F1}");
        MusicSlot slot = new(paths) { Checkpoint = stage => Mark(stage.ToString()) };
        if (mode == "empty")
        {
            if (slot.Query().Empty && !MusicTimelinePolicy.Copy(document, target, 0).Allowed)
                return "OK empty rejected";
            throw new InvalidDataException("Empty marker selection accepted.");
        }
        if (mode == "paste")
        {
            var seen = slot.Query();
            Mark("query");
            using var paste = new MusicPasteRequest(document, target, seen, 7).Prepare(slot);
            Mark("ready");
            if (paste.ResultIds.Count != count || !paste.Commit(document).Changed) throw new InvalidDataException();
        }
        else
        {
            using var receipt = new MusicCopyRequest(document, target, ids, mode == "cut").Publish(slot);
            var result = receipt.Complete(document);
            if (result.Outcome != (mode == "cut" ? MusicOutcome.Cut : MusicOutcome.Copied))
                throw new IOException("Unexpected marker publication", result.Reason);
        }
        Mark("done");
        if (mode != "copy")
        {
            document.Undo();
            Mark("undo");
            if (project.Conductor.Markers.Count != (mode == "cut" ? count : 0)) throw new InvalidDataException("Undo count");
            document.Redo();
            Mark("redo");
        }
        if (project.Conductor.Markers.Count != (mode == "cut" ? 0 : count)) throw new InvalidDataException("Result count");
        long allocation = GC.GetTotalAllocatedBytes(true) - start;
        if (mode == "paste")
        {
            int i = 0;
            foreach (var item in project.Conductor.Markers)
            {
                if (item.Tick != Tick(i) + 7 || item.Name != Name(i++)) throw new InvalidDataException("Marker mismatch.");
            }
        }
        if (mode == "copy" && (resources.ResidentBytes != 0 || resources.SpillBytes != 0 || resources.WorkingBytes != 0))
            throw new InvalidDataException("Marker transfer retained staging.");
        using var process = Process.GetCurrentProcess();
        return $"OK {string.Join(',', marks)} alloc={allocation/MiB} live={GC.GetTotalMemory(true)/MiB} " +
            $"handles={process.HandleCount} spill={resources.PeakSpillBytes/MiB} working={resources.PeakWorkingBytes/MiB}";
    }

    private static string[] Names(string label) => [$"{label} A", $"{label} B 日本語 🎵"];

    internal static string Exchange(MusicSlot slot, string action, string label)
    {
        using MidoraProject project = new(480);
        string[] names = Names(label);
        if (action != "paste")
            foreach (string name in names) project.Conductor.Markers.Add(new(project, 19, name));
        using ProjectCompilationSession compilation = new(project);
        using ProjectDocumentSession document = new(compilation);
        var endpoint = MusicEndpoint.Markers;
        if (action is "copy" or "cut")
        {
            var ids = project.Conductor.Markers.Select(m => m.Id).Reverse().ToFrozenSet();
            using var receipt = new MusicCopyRequest(document, endpoint, ids, action == "cut").Publish(slot);
            var result = receipt.Complete(document);
            if (action == "cut")
            {
                if (project.Conductor.Markers.Count != 0) return "Not cut";
                document.Undo();
                if (!project.Conductor.Markers.Select(m => m.Name).SequenceEqual(names)) return "Bad cut undo";
                document.Redo();
                if (project.Conductor.Markers.Count != 0 || slot.Query().Change != result.Change) return "Bad cut redo";
            }
            return result.Outcome.ToString();
        }
        var seen = slot.Query();
        using var paste = new MusicPasteRequest(document, endpoint, seen, 7).Prepare(slot);
        var selected = paste.ResultIds.ToArray();
        if (!paste.Commit(document).Changed || !slot.Clear(seen.Change)) return "Not pasted";
        document.Undo();
        if (project.Conductor.Markers.Count != 0) return "Not undone";
        document.Redo();
        var markers = project.Conductor.Markers;
        return markers.Select(m => m.Name).SequenceEqual(names) && markers.All(m => m.Tick == 7)
            && markers.Select(m => m.Id).SequenceEqual(selected) && slot.Query().Empty ? "Redone" : "Mismatch";
    }
}
