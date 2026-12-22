global using System.IO;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Midora.Application;
using Midora.Common;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

internal static partial class Program
{
    private const string FixtureSha = "948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249";
    private const long First = 168960;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["guard", var dir, var fixture, var scenario])
            {
                string host = Environment.ProcessPath!;
                if (!string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Use dotnet <probe.dll> guard OUTPUT MIDI SCENARIO");
                if (Directory.Exists(dir)) throw new IOException("Use a new output directory.");
                return MemoryGuard.Run([dir, "6144", "3072", host, typeof(Program).Assembly.Location, "run", fixture, scenario]);
            }
            if (args is ["run", "synthetic", "preview"])
            {
                MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(AppContext.BaseDirectory));
                RunPreviewExperiment();
                Emit("complete", new { });
                return 0;
            }
            if (args is ["run", "synthetic", "lane" or "lane-stress" or "lane-alloc"])
            {
                MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(AppContext.BaseDirectory));
                using var samples = args[2] == "lane-alloc" ? new LaneAllocationSamples() : null;
                RunLaneExperiment(stress: args[2] == "lane-stress");
                Emit("complete", new { });
                return 0;
            }
            if (args is not ["run", var file, var mode] ||
                mode is not ("human" or "quant" or "edge" or "sparse" or "move" or "concurrent" or "unselected" or "boundary" or "burst" or "light"))
                throw new ArgumentException("guard OUTPUT MIDI human|quant|edge|sparse|move|concurrent|unselected|boundary|burst|light");
            using var source = File.OpenRead(file);
            if (source.Length != 144_175_201 || Convert.ToHexStringLower(SHA256.HashData(source)) != FixtureSha)
                throw new InvalidDataException("Unexpected fixture; use 9KX2 from the bulk edit performance suite.");
            MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(AppContext.BaseDirectory));
            Emit("fixture", new { mode, sha256 = FixtureSha, processors = Environment.ProcessorCount,
                app = typeof(ProjectDocumentSession).Module.ModuleVersionId,
                domain = typeof(MidiSegment).Module.ModuleVersionId,
                desktop = typeof(Midora.Desktop.MainWindow).Module.ModuleVersionId,
                compiler = typeof(Midora.Compiler.MidoraCompiler).Module.ModuleVersionId,
                presentation = typeof(Midora.Desktop.Presentation.Controls.TimelineSurface).Module.ModuleVersionId,
                runtime = Environment.Version.ToString() });
            if (mode == "light")
            {
#if BEFORE_VELOCITY_LIGHT
                throw new NotSupportedException("Build without BeforeVelocityLight for the light experiment.");
#else
                MeasurePianoLight(file);
                Emit("complete", new { });
                return 0;
#endif
            }
            RunGuarded(file, mode);
            VerifyRelease();
            Emit("complete", new { });
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    // An overview and the selection index may finish on different threads.
    // Timestamp in output order, after each measurement has stopped.
    private static readonly Lock Output = new();
    private static void Emit(string stage, object data)
    {
        lock (Output)
        {
            // Endpoint diagnostics only. Don't poll the application, force
            // collections or install a profiler on the measured hot paths.
            long ms = Clock.ElapsedMilliseconds;
            var lastGc = GC.GetGCMemoryInfo();
            var memory = new
            {
                allocated = GC.GetTotalAllocatedBytes(false),
                managed = GC.GetTotalMemory(false),
                gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2),
                lastGcCommitted = lastGc.TotalCommittedBytes,
                lastGcHeap = lastGc.HeapSizeBytes,
                lastGcFragmented = lastGc.FragmentedBytes
            };
            Console.WriteLine(JsonSerializer.Serialize(new { stage, ms, data, memory }));
        }
    }

    private static void Require(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
    }

    private static void Run(string path, string mode, BoundedEditResources resources)
    {
        bool raster = mode is "human" or "quant";
        bool concurrent = mode is "concurrent" or "unselected";
        bool alternate = concurrent || mode is "sparse" or "burst";
        using var project = MidiProjectImportService.ImportFile(path, "9KX2").Project;
        var track = project.PureMidiTracks.Single(t => t.Name == "MIDI Out #23");
        MidiSegment Segment() => track.Segments.Single();
        MidiSegment before = Segment();
        Require(before.ProjectStartTick == 0 && before.ContentOffsetTick == 0 && before.ContentEndTick == 193536 &&
            before.Notes.Count == 1824636, "Unexpected source");
        Emit("imported", new { before.Notes.Count });
        using var compilation = new ProjectCompilationSession(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: raster ? TimeSpan.FromMinutes(15) : null);
        using var doc = new ProjectDocumentSession(compilation);
        // Mirror the desktop: scratch accounting applies to preparation,
        // not to the viewport, hit tests or the compiler running after commit.
        StagedProjectEdit Prepare(IProjectEditCommand operation)
        {
            using var scope = BulkEditPreparationContext.Enter(resources: resources);
            return doc.PrepareEdit(operation);
        }
        var initial = compilation.LastAttempt;
        Watch(project);
        Watch(compilation);
        Watch(doc);
        Require(initial.IsConsumable && new Expected(initial.Fingerprint, initial.TotalEventCount,
            initial.TotalNoteOnEventCount) == Original, "Initial compile");
        var ids = CompressedMidoraIdSet.Create(before.Notes.QueryValues(First, before.ContentEndTick)
            .Where(x => x.StartTick >= First).Where((_, i) => !alternate || (i & 1) == 0)
            .Take(raster || mode == "boundary" ? 1_000_000 : int.MaxValue).Select(x => x.Id));
        Require(ids.Count == (alternate ? 691454 : raster || mode == "boundary" ? 1000000 : 1382908), "Selection size");
        Emit("selected", new { ids.Count, initial.TotalNoteOnEventCount });
        int[] scales = [1024, 4096, 8192, 16384, 32768];
        if (raster) Windows(before, "original", scales);
        // This scenario starts in an already opened editor. JIT, dispatcher,
        // first WPF resource load and control initialization are not contention.
        if (concurrent) Windows(before, "warm", [1024]);

        IProjectEditCommand command = mode switch
        {
            "human" or "boundary" => HumanizeDirectMidiNotes(before.Id, ids,
                new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-5, 5), 123)),
            "quant" => QuantizeDirectMidiNotes(before.Id, ids, new(TimelineQuantizeGrid.FromCustomTicks(3))),
            "edge" => AdjustDirectMidiNoteEdges(before.Id, ids, 0, 1),
            _ => MoveDirectMidiNotes(before.Id, ids, 256, 0)
        };
        if (!raster && mode != "boundary")
            command = WithTimelineObjectSelection(command, new(ProjectTimelineOwnerKind.DirectMidiSegment, before.Id), ids);
        ConcurrentDictionary<long, long> starts = new(), completions = new();
        compilation.CompilationChanged += (_, _) =>
        {
            if (compilation.CompilationState == ProjectCompilationState.Compiling)
                starts.TryAdd(compilation.SourceRevision, Stopwatch.GetTimestamp());
            long revision = compilation.CompiledRevision;
            if (compilation.IsCompilationCurrent && revision == compilation.SourceRevision)
                completions.TryAdd(revision, Stopwatch.GetTimestamp());
        };
        long begin = Stopwatch.GetTimestamp();
        using var edit = Prepare(command);
        long packingStart = Stopwatch.GetTimestamp();
        var packed = mode == "concurrent"
            ? CompressedMidoraIdSet.Create(edit.PreparedSelection!.ResultSelectionIds)
            : null;
        long packingEnd = Stopwatch.GetTimestamp();
        Require(doc.ExecutePrepared(edit).Changed, "Command");
        long committed = Stopwatch.GetTimestamp();
        var after = Segment();
        var result = edit.PreparedSelection!.ResultSelectionIds;
        double packingMs = Stopwatch.GetElapsedTime(packingStart, packingEnd).TotalMilliseconds;
        Emit("committed", new { doneMs = Stopwatch.GetElapsedTime(begin, committed).TotalMilliseconds - packingMs, packingMs,
            after.Notes.Count, selected = result.Count, end = after.Notes.CreateQuerySnapshot().MaximumEndTick });
        CheckEdited(mode, after.Notes.Count, result.Count, after.Notes.CreateQuerySnapshot().MaximumEndTick);
        Watch(after);
        Watch(after.Notes);
        if (raster)
        {
            Windows(after, "edited", scales);
            Details(after, result);
        }
        long viewStart = 0;
        if (concurrent)
            Windows(after, "edited", [8192], true, packed: packed, onStart: () => viewStart = Stopwatch.GetTimestamp());
        long viewEnd = Stopwatch.GetTimestamp();
        long Compile(string label, long start)
        {
            long revision = compilation.SourceRevision;
            while ((!compilation.IsCompilationCurrent || !completions.ContainsKey(revision))
                && Stopwatch.GetElapsedTime(start).TotalSeconds < 120)
                Thread.Sleep(5);
            var c = compilation.LastAttempt;
            Require(compilation.IsCompilationCurrent && c.IsConsumable, "Compilation failed or timed out");
            Require(compilation.CompiledRevision == revision && completions.ContainsKey(revision),
                "Missing compilation completion for this revision");
            var done = completions[revision];
            Require(done >= start, "Compile finished before commit");
            Require(new Expected(c.Fingerprint, c.TotalEventCount, c.TotalNoteOnEventCount) == Golden(mode, label),
                "Compiled output differs: " + label);
            Emit("compiled", new { label, revision, elapsed = Stopwatch.GetElapsedTime(start, done).TotalMilliseconds,
                c.Fingerprint, c.TotalEventCount, c.TotalNoteOnEventCount });
            return c.TotalNoteOnEventCount;
        }
        long noteOns = raster ? 0 : Compile("edited", committed);
        if (concurrent)
        {
            long start = starts[compilation.SourceRevision], end = completions[compilation.SourceRevision];
            double overlapMs = Stopwatch.GetElapsedTime(Math.Max(start, viewStart), Math.Min(end, viewEnd)).TotalMilliseconds;
            Emit("concurrency", new { overlapMs, viewDelayMs = Stopwatch.GetElapsedTime(committed, viewStart).TotalMilliseconds });
            Require(viewStart != 0 && overlapMs > 0, "The viewport and compiler did not overlap");
        }
        if (mode == "edge")
        {
            Windows(after, "edited", [8192, 16384]);
            Windows(after, "selected", [8192], true, result);
        }
        if (mode == "burst")
        {
            long last = Burst(Segment, doc, result);
            Compile("settled", last);
        }
        if (mode == "boundary")
        {
            foreach (int shift in new[] { 0, 1 })
            {
                using var add = Prepare(CreateDirectMidiNote(before.Id, 290, before.ContentEndTick - 290 + shift, 1, 92));
                Require(doc.ExecutePrepared(add).Changed, "New note");
                Require(Compile("boundary" + shift, Stopwatch.GetTimestamp()) == noteOns + 1, "One more NoteOn");
                doc.Undo();
                Require(Compile("remove" + shift, Stopwatch.GetTimestamp()) == noteOns, "Remove one");
            }
        }
        doc.Undo();
        if (!raster) Require(Compile("undo", Stopwatch.GetTimestamp()) == Original.NoteOns, "Undo NoteOns");
        Require(Segment().Notes.Count == 1824636, "Undo count");
        if (raster) Windows(Segment(), "undo", [8192]);
        doc.Redo();
        if (!raster) Require(Compile("redo", Stopwatch.GetTimestamp()) == noteOns, "Redo NoteOns");
        Require(Segment().Notes.Count == after.Notes.Count, "Redo count");
        if (raster) Windows(Segment(), "redo", [8192]);
    }
}
