using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Midora.Application;
using Midora.Domain;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;

internal static partial class Program
{
    // Real #23, no worker/window. Alternate order to separate page/JIT warmth
    // from the styling cost. Use the ordinary product surface and cache.
    private static void MeasurePianoLight(string path)
    {
        using var project = MidiProjectImportService.ImportFile(path, "9KX2").Project;
        var segment = project.PureMidiTracks.Single(t => t.Name == "MIDI Out #23").Segments.Single();
        Require(segment.Notes.Count == 1_824_636, "Unexpected source");
        var snapshot = Snapshot(segment);
        var hashes = new Dictionary<(int span, bool enabled), string>();
        for (int round = 0; round < 5; round++)
        foreach (int span in new[] { 2048, 8192, 24576, 193536 })
        foreach (bool enabled in new[] { round % 2 == 0, round % 2 != 0 })
        {
            long start = Math.Min(First, segment.ContentEndTick - span);
            double sx = 1024d / span;
            PianoNoteLight light = enabled ? new(36, 100) : default;
            long tileX = (long)Math.Floor(174080 * sx / TimelinePianoTileRasterizer.TileSize);
            var request = new TimelinePianoTileRasterRequest(snapshot, sx, 8d, tileX, 1,
                Colors.Gray, Colors.Yellow, Colors.White) { NoteLight = light };
            var sw = Stopwatch.StartNew();
            long allocation = GC.GetAllocatedBytesForCurrentThread();
            int work = request.Rasterize().CandidateCount;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocation;
            double elapsed = sw.Elapsed.TotalMilliseconds;
            Emit("tone-tile", new { round, span, enabled, elapsed, work, allocated });

            TimelineRasterCacheSession.Clear();
            var view = new TimelineSurface
            {
                SurfaceMode = TimelineSurfaceMode.PianoRoll, StartTick = start, TickSpan = span,
                LaneHeight = 8, FirstLane = 32, RangeStartTick = 0, RangeEndTick = segment.ContentEndTick,
                CanEdit = false, IsSelectionFloatingToolEnabled = false, Snapshot = snapshot, PianoLight = light
            };
            try
            {
                allocation = GC.GetTotalAllocatedBytes(false);
                sw.Restart();
                double first = -1;
                int stable = 0;
                while (stable < 2)
                {
                    Pump();
                    Draw(view, 536);
                    bool ready = Complete(view, false, span);
                    if (first < 0 && ready) first = sw.Elapsed.TotalMilliseconds;
                    if (ready && Idle(view, view)) stable++; else stable = 0;
                    CheckCache();
                    Require(sw.Elapsed.TotalSeconds < 90, "Piano timed out");
                    if (stable < 2) Thread.Sleep(2);
                }
                double settled = sw.Elapsed.TotalMilliseconds;
                allocated = GC.GetTotalAllocatedBytes(false) - allocation;
                var hash = HashSurface(view);
                if (hashes.TryGetValue((span, enabled), out string? known)) Require(hash == known, "Unstable pixels");
                hashes[(span, enabled)] = hash;
                var drag = new double[60];
                for (int i = 0; i < drag.Length; i++)
                {
                    long tick = Stopwatch.GetTimestamp();
                    view.StartTick = Math.Max(0, start + ((i % 30) - 15L) * Math.Max(1, span / 256));
                    Pump();
                    Draw(view, 536);
                    drag[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                    CheckCache();
                }
                Array.Sort(drag);
                Emit("tone-frame", new { round, span, enabled, first, settled, allocated, hash,
                    drag50 = drag[29], drag95 = drag[56], worst = drag[^1], cache = TimelineRasterCacheSession.CurrentBytes });
            }
            finally
            {
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Pump();
                TimelineRasterCacheSession.Clear();
            }
        }
        foreach (var (key, hash) in hashes)
            if (key.enabled) Require(hash != hashes[(key.span, false)], "Velocity had no effect");
        CompareRepresentative(segment);
    }

    // Isolate the representative choice on exactly the same traversal.
    // Formal last-write is deterministic but loses bright onsets. This
    // deliberately bypasses page summaries in *both* comparison arms.
    private static void CompareRepresentative(MidiSegment segment)
    {
        const int width = 1024;
        foreach (int span in new[] { 24576, 193536 })
        {
            int offset = 193536 - span;
            var projection = new TimelineRasterColumnProjection(offset, 193536, offset, 0, width / (double)span, width);
            var last = new byte[width * 128];
            var max = new byte[last.Length];
            for (int round = 0; round < 5; round++)
            foreach (bool peak in new[] { round % 2 == 0, round % 2 != 0 })
            {
                byte[] pixels = peak ? max : last;
                Array.Clear(pixels);
                long start = Stopwatch.GetTimestamp();
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                foreach (var note in segment.Notes.EnumerateValues())
                {
                    if (!projection.TryGetColumns(note.StartTick, note.StartTick + note.LengthTicks,
                        out int first, out int end)) continue;
                    byte value = (byte)note.NoteOnVelocity;
                    int index = note.Key * width;
                    if (peak)
                        for (int x = first; x < end; x++) pixels[index+x] = Math.Max(pixels[index+x], value);
                    else
                        for (int x = first; x < end; x++) pixels[index+x] = value;
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Emit("representative", new { span, round, peak, elapsed, allocated });
            }
            int occupied = 0, lost = 0, largest = 0;
            for (int i = 0; i < max.Length; i++)
            {
                Require(last[i] <= max[i] && (last[i] > 0) == (max[i] > 0), "Occupancy mismatch");
                if (max[i] > 0) occupied++;
                if (max[i] > last[i]) lost++;
                largest = Math.Max(largest, max[i] - last[i]);
            }
            Emit("representative-result", new { span, occupied, lost, largest });
        }
    }
}
