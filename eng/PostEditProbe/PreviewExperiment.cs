using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Application;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Cache = Midora.Desktop.Presentation.Rendering.TimelineRasterCacheSession;

internal static partial class Program
{
    private const int PreviewLength = 61440;
    private const string MixedMidiSha = "35E28E281BDA032B58B21875A6E9BB56F37D0DA6A3C20C9E2A5467A10A6E20F7";

    private static void RunPreviewExperiment()
    {
        Emit("environment", new { runtime = Environment.Version.ToString(), presentation = typeof(TimelineSurface).Module.ModuleVersionId });
        RunPreview("warmup", 64);
        RunPreview("notes", 0);
        RunPreview("single", 1);
        RunPreview("flat", 2048);
        RunPreview("mixed", 2048);
        RunPreview("events", 2048);
        RunPreview("paged", 8192);
        RunPreview("navigation", 2048);
        RunPreview("strip", 2048);
    }

    // Reproduce the original EP-07 import, including stable same-tick order.
    private static byte[] BuildPreviewMidi(string scenario, int tracks, int points)
    {
        static void Chunk(Stream output, MemoryStream track)
        {
            output.Write("MTrk"u8);
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, checked((int)track.Length));
            output.Write(size);
            track.WriteTo(output);
        }

        static void Delta(Stream output, int value)
        {
            if (value >= 16384) output.WriteByte((byte)((value >> 14) | 128));
            if (value >= 128) output.WriteByte((byte)(((value >> 7) & 127) | 128));
            output.WriteByte((byte)(value & 127));
        }

        using var midi = new MemoryStream();
        midi.Write("MThd"u8);
        midi.Write([0, 0, 0, 6, 0, 1, 0, (byte)(tracks + 1), 1, 224]);
        using var conductor = new MemoryStream([0, 0xff, 0x2f, 0]);
        Chunk(midi, conductor);
        var random = new Random(338982);
        for (int track = 0; track < tracks; track++)
        {
            using var data = new MemoryStream();
            var values = new List<(int tick, int status, int key, int value)>();
            if (scenario != "events")
            {
                for (int i = 0; i < 128; i++)
                {
                    values.Add((i * 480, 0x90, 48 + i % 20, 100));
                    values.Add((i * 480 + 240, 0x80, 48 + i % 20, 0));
                }
            }
            for (int i = 0; i < points; i++)
                values.Add((i * PreviewLength / points, 0xb0, 11, scenario == "flat" ? 100 : random.Next(5, 128)));
            int last = 0;
            foreach (var entry in values.OrderBy(v => v.tick))
            {
                Delta(data, entry.tick - last);
                last = entry.tick;
                data.WriteByte((byte)(entry.status + track));
                data.WriteByte((byte)entry.key);
                data.WriteByte((byte)entry.value);
            }
            Delta(data, PreviewLength - last);
            data.Write([0xff, 0x2f, 0]);
            Chunk(midi, data);
        }
        return midi.ToArray();
    }

    private static void RunPreview(string scenario, int points, int tracks = 12)
    {
        byte[] midi = BuildPreviewMidi(scenario, tracks, points);
        string sha = Convert.ToHexString(SHA256.HashData(midi));
        if (scenario is "mixed" or "navigation" or "strip") Require(sha == MixedMidiSha, "Changed EP-07 MIDI fixture");
        string path = Path.Combine(AppContext.BaseDirectory, ".tmp", $"preview-{Guid.NewGuid():N}.mid");
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(midi);
        try
        {
            using var project = MidiProjectImportService.ImportFile(path, "EP07 demo").Project;
            using var arrangement = new TimelineWorkspaceViewModel(WorkspaceKey.ForType(WorkspaceKind.Arrangement),
                "Arrangement", TimelineWorkspaceMode.Arrangement);
            arrangement.Rebuild(project, 1);
            var imported = project.PureMidiTracks.SelectMany(t => t.Segments)
                .Where(s => s.Notes.Count + s.ChannelEvents.Count > 0).ToArray();
            Require(imported.Length == tracks && imported.All(s => s.LengthTicks == PreviewLength &&
                s.Notes.Count == (scenario == "events" ? 0 : 128) && s.ChannelEvents.Count == points), "EP-07 import mismatch");
            using var host = scenario == "strip"
                ? new TimelineWorkspaceViewModel(WorkspaceKey.ForObject(WorkspaceKind.SegmentEditor, imported[0].Id),
                    "Segment", TimelineWorkspaceMode.Segment)
                : null;
            if (host is not null)
            {
                host.Strip.Arrangement = arrangement;
                host.Rebuild(project, 1);
                host.Strip.Expanded = true;
            }
            Emit("input", new { scenario, sha, bytes = midi.Length, tracks, points });
            MeasurePreview(scenario, arrangement, host, tracks);
        }
        finally { File.Delete(path); }
    }

    private static void MeasurePreview(string scenario, TimelineWorkspaceViewModel vm, TimelineWorkspaceViewModel? host, int tracks)
    {
        const int header = 192, width = 1536;
        bool strip = host is not null, navigation = scenario is "strip" or "navigation";
        int expected = strip ? 1 : tracks;
        var snapshot = host?.Strip.Snapshot ?? vm.Snapshot!;
        Require(vm.LaneHeight == 56 && (!navigation || vm.TickSpan == 15360), "EP-07 viewport changed");
        int height = strip ? 96 : 56 * (tracks + 1) + 48;
        var size = new Size(width + header, height);
        Cache.Clear();
        var view = new TimelineSurface
        {
            SurfaceMode = strip ? TimelineSurfaceMode.SegmentStrip : TimelineSurfaceMode.Arrangement,
            LaneHeaderWidthOverride = header, LaneHeight = vm.LaneHeight, GridVisible = navigation && vm.GridVisible,
            TickSpan = navigation ? 15360 : PreviewLength, PreviewTicksPerQuarterNote = 480, CaptureRenderPhaseTimings = true
        };
        if (navigation)
        {
            // Not present in pre-EP builds also used by the Lane probe.
            typeof(TimelineSurface).GetProperty("ExternalEditCursor")?.SetValue(view, true);
            view.GridStepTicks = vm.GridStepTicks;
            view.OperationStepTicks = vm.OperationStepTicks;
            view.DisplayGridUsesBars = vm.EditorSettings.DisplayGridUsesBars;
            view.TimeSignatureMap = vm.EditorSettings.TimeSignatureMap;
            view.SelectionSnapshot = host?.Strip.SelectionSnapshot ?? vm.SelectionSnapshot;
            view.RulerSnapshot = strip ? null : vm.RulerSnapshot;
        }
        view.Resources.Add("Brush.Red", Brushes.Red);
        VisualTreeHelper.SetRootDpi(view, new DpiScale(1, 1));
        Pump();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var timing = typeof(TimelineSurface).GetField("<LastRenderPhaseTiming>k__BackingField", flags)!;
        int Count(string key)
        {
            object value = Field<object>(view, key)!;
            return (int)value.GetType().GetProperty("Count")!.GetValue(value)!;
        }

        // Support frozen references predating the continuous background producer.
        var pending = typeof(TimelineSurface).GetProperty("HasPendingSegmentPreviewWork", flags);
        bool Idle() => Cache.InFlightCount == 0 && Cache.ActiveSubscriptionCount == 0 && Cache.RunningCount == 0 &&
            Count("_pendingTileFingerprints") == 0 && Count("_requestedRasterKeys") == 0 &&
            (pending is not null ? pending.GetValue(view) is false :
                Count("_segmentPreviewWarmupQueue") == 0 && Field<int>(view, "_segmentPreviewWarmupInFlight") == 0);
        var pixels = new byte[4 * width * height];
        string Hash(out int red)
        {
            var bitmap = new RenderTargetBitmap(width + header, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            bitmap.CopyPixels(new Int32Rect(header, 0, width, height), pixels, width * 4, 0);
            red = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 2] > pixels[i] + 70) red++;
            return Convert.ToHexString(SHA256.HashData(pixels));
        }

        void Draw()
        {
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }

        var seen = new Dictionary<(long, long), string>();
        void Stage(string kind, long start, long span)
        {
            int calls = 0, minHits = int.MaxValue;
            double first = -1, all = -1, render = 0, content = 0, idle = -1;
            int n = Cache.CompletedCount;
            var sw = new Stopwatch();
            // Count product OnRender passes, not probe iterations or WPF layout messages.
            void Layout(object? sender, EventArgs args)
            {
                var measure = view.LastRenderPhaseTiming;
                if (measure.Total.Ticks == 0) return;
                int h = Count("_visibleSegmentPreviewFallbackFrames");
                minHits = Math.Min(minHits, h);
                if (h >= 1 && first < 0) first = sw.Elapsed.TotalMilliseconds;
                if (h >= expected && all < 0) all = sw.Elapsed.TotalMilliseconds;
                calls++;
                render += measure.Total.TotalMilliseconds;
                content += measure.Content.TotalMilliseconds;
                timing.SetValue(view, default(TimelineSurfaceRenderPhaseTiming));
            }
            view.LayoutUpdated += Layout;
            long allocated = GC.GetTotalAllocatedBytes(true);
            sw.Start();
            view.StartTick = start;
            view.TickSpan = span;
            if (kind == "cold")
            {
                view.Snapshot = snapshot;
                Draw();
            }
            for (int settled = 0; settled < 3;)
            {
                Pump();
                if (Idle() && all >= 0)
                {
                    if (settled++ == 0) idle = sw.Elapsed.TotalMilliseconds;
                }
                else settled = 0;
                Require(sw.ElapsedMilliseconds < 45000, $"Preview stalled: {scenario}/{kind}, passes={calls}, all={all}");
                if (settled < 3) Thread.Sleep(1);
            }
            allocated = GC.GetTotalAllocatedBytes(true) - allocated;
            view.LayoutUpdated -= Layout;
            int added = Cache.CompletedCount - n;
            string sha = Hash(out int red);
            if (seen.TryGetValue((start, span), out string? previous))
                Require(sha == previous && added == 0, $"Changed pixels or rebuilt cached viewport: {scenario}/{kind}");
            seen[(start, span)] = sha;
            Require(kind == "cold" || minHits >= expected, $"Missing coarse frame: {scenario}/{kind}");
            Emit("frame", new { scenario, kind, start, span, first, all, idle, render, content, calls, added, allocated,
                minHits, red, sha, cache = Cache.CurrentBytes });
        }

        try
        {
            Stage("cold", 0, view.TickSpan);
            if (navigation)
            {
                Stage("pan", 30720, 15360);
                Stage("back", 0, 15360);
                Stage("out", 0, 49152);
                Stage("all", 0, 61440);
                Stage("smaller", 0, 122880);
                Stage("again", 0, 49152);
                Stage("original", 0, 15360);
                Stage("in", 0, 8192);
                Stage("back2", 0, 15360);
            }
            // The slow path used to execute several hundred extra draws
            // during a "cold" stage. Give both builds the same explicit
            // warm-up before measuring steady-state Content vs other chrome.
            const int frames = 31;
            var elapsed = new double[frames];
            var content = new double[frames];
            var other = new double[frames];
            var allocation = new long[frames];
            int conditioning = scenario == "warmup" ? 512 : 64;
            for (int i = -conditioning; i < frames; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread(), t = Stopwatch.GetTimestamp();
                view.InvalidateVisual();
                Draw();
                double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                if (i < 0) continue;
                allocation[i] = GC.GetAllocatedBytesForCurrentThread() - before;
                elapsed[i] = ms;
                content[i] = view.LastRenderPhaseTiming.Content.TotalMilliseconds;
                other[i] = ms - content[i];
            }
            Array.Sort(elapsed);
            Array.Sort(content);
            Array.Sort(other);
            Array.Sort(allocation);
            Require(Idle() && Hash(out _) == seen[(view.StartTick, view.TickSpan)], $"Unstable stationary frame: {scenario}");
            Emit("hot", new { scenario, conditioning, frames, ms = elapsed[frames / 2], bytes = allocation[frames / 2],
                content = content[frames / 2], other = other[frames / 2] });
        }
        finally
        {
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.Snapshot = null;
            Pump();
            Cache.Clear();
            Require(Idle() && Cache.CurrentBytes == 0, "Outstanding work after preview unload");
        }
    }
}
