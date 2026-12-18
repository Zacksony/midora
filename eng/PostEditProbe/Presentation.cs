using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

internal static partial class Program
{
    private static TimelineRenderSnapshot Snapshot(MidiSegment segment, bool velocity = false,
        CompressedMidoraIdSet? selection = null, long revision = 0) => new(revision, velocity ? "vel" : "notes", [],
        itemSource: new PagedDirectMidiTimelineItemSource(segment, velocity ? DirectMidiTimelineProjection.Velocities
            : DirectMidiTimelineProjection.Notes, selectedIds: selection),
        overviewSource: velocity ? null : new PureMidiSegmentOverviewSource(segment));

    private static string Overview(TimelineRenderSnapshot piano, long end)
    {
        var bytes = new byte[1024];
        piano.AccumulateOverviewChannels(end, bytes, new byte[bytes.Length]);
        Require(bytes.Contains((byte)1), "Overview cannot be empty");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void Details(MidiSegment segment, IReadOnlyList<MidoraId> ids)
    {
        var piano = Snapshot(segment);
        var selected = CompressedMidoraIdSet.Create(ids);
        var q = segment.Notes.CreateQuerySnapshot();
        Measure("whole", () => q.CountStarts(0, segment.ContentEndTick));
        Measure("partial", () => q.CountStarts(0, segment.ContentEndTick - 1));
        for (int i = 0; i < 2; i++)
            Measure("range" + i, () => q.QueryValues(First + 4096, First + 4352).Count());
        // Older binaries have only QueryValues. Compare like for like, without
        // changing the measured domain code or relying on internals to count hits.
        var display = q.GetType().GetMethod("QueryDisplayValues")?.CreateDelegate<
            Func<long, long, int, int, bool, IEnumerable<DirectMidiNoteValue>>>(q);
        const long start = First + 4096, end = start + 256;
        var reference = q.QueryValues(start, end).OrderBy(n => n.Id).ToArray();
        IEnumerable<DirectMidiNoteValue> Read(bool onsets) => display is not null
            ? display(start, end, 0, 127, onsets)
            : q.QueryValues(start, end).Where(n => !onsets || n.StartTick >= start);
        Measure("displayFirst", () => Read(false).Count());
        Measure("displayRepeat", () => Read(false).Count());
        Measure("onsets", () => Read(true).Count());
        foreach (bool onsets in new[] { false, true })
            Require(reference.Where(n => !onsets || n.StartTick >= start).SequenceEqual(Read(onsets).OrderBy(n => n.Id)),
                "Range vs display values");
        Measure("overview", () => Overview(piano, segment.ContentEndTick));
        Measure("selection", () =>
        {
            int n = piano.MaterializeSelectionPresentation(selected).RenderIndex.Count;
            Require(n == ids.Count, "Materialized selection count mismatch");
            return n;
        });
    }

    private static void Measure(string label, Func<object> run)
    {
        long bytes = GC.GetTotalAllocatedBytes(false), contention = Monitor.LockContentionCount;
        var sw = Stopwatch.StartNew();
        var result = run();
        Emit("query", new { label, elapsed = sw.Elapsed.TotalMilliseconds, result,
            allocated = GC.GetTotalAllocatedBytes(false) - bytes, locks = Monitor.LockContentionCount - contention });
    }

    private static void Pump()
    {
        Dispatcher d = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        d.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    // Observe product frames on the UI thread without requiring a Window or a test hook in the product.
    private static bool Complete(TimelineSurface surface, bool velocity, int span)
    {
        string field = velocity ? "_committedVelocityFrame" : "_committedPianoFrame";
        object? frame = typeof(TimelineSurface).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface);
        if (frame == null || ((Array)Property(frame, velocity ? "Tiles" : "NoteTiles")).Length == 0)
            return false;
        if (!velocity && surface.SelectionSnapshot is { Count: > 0 } s &&
            ((long)Property(frame, "SelectionRevision") != s.Revision ||
             ((Array)Property(frame, "SelectionTiles")).Length == 0)) return false;
        object projection = Property(frame, "Projection");
        return velocity ? (int)Property(projection, "HorizontalLod") == TimelineRasterLod.Quantize(1024d / span)
            : (long)Property(projection, "HorizontalScaleKey") == BitConverter.DoubleToInt64Bits(1024d / span);

        static object Property(object subject, string name) => subject.GetType().GetProperty(name)!.GetValue(subject)!;
    }

    private static void Draw(TimelineSurface view, int height)
    {
        view.InvalidateVisual();
        view.Measure(new Size(1076, height));
        view.Arrange(new Rect(0, 0, 1076, height));
        view.UpdateLayout();
    }

    private static (string Notes, string Velocity) Windows(MidiSegment segment, string label, int[] spans, bool concurrent = false,
        IReadOnlyList<MidoraId>? ids = null, CompressedMidoraIdSet? packed = null, Action? onStart = null)
    {
        (string Notes, string Velocity) hashes = ("", "");
        var selected = packed ?? (ids == null ? null : CompressedMidoraIdSet.Create(ids));
        var piano = Snapshot(segment, selection: selected);
        var vel = Snapshot(segment, true, selected);
        var selection = selected == null ? null : TimelineSelectionSnapshot.FromTrustedIds(1, selected, null);
        TimelineSurface View(TimelineSurfaceMode mode, TimelineRenderSnapshot source) => new()
        {
            SurfaceMode = mode, LaneHeight = 8, RangeStartTick = 0, RangeEndTick = segment.ContentEndTick,
            GridStepTicks = 192, FirstLane = mode == TimelineSurfaceMode.PianoRoll ? 32 : 0,
            CanEdit = false, IsSelectionFloatingToolEnabled = false, Snapshot = source, SelectionSnapshot = selection
        };
        var top = View(TimelineSurfaceMode.PianoRoll, piano);
        var bottom = View(TimelineSurfaceMode.Velocity, vel);
        Watch(top);
        Watch(bottom);
        Task? overview = null;
        Task<TimelineSelectionPresentationMaterialization>? index = null;
        if (concurrent)
        {
            onStart?.Invoke();
            overview = Task.Run(() => Measure("overview", () => Overview(piano, segment.ContentEndTick)));
            if (selected != null)
                index = Task.Run(async () =>
                {
                    await Task.Delay(100);
                    long indexStart = Stopwatch.GetTimestamp();
                    var result = piano.MaterializeSelectionPresentation(selected);
                    Require(result.RenderIndex.Count == selected.Count, "Concurrent selection");
                    Emit("selection", new { selected.Count, elapsed = Stopwatch.GetElapsedTime(indexStart).TotalMilliseconds });
                    return result;
                });
        }

        foreach (int span in spans)
        {
            var watch = Stopwatch.StartNew();
            long waits = Monitor.LockContentionCount, bytes = GC.GetTotalAllocatedBytes(false);
            top.TickSpan = bottom.TickSpan = span;
            top.StartTick = bottom.StartTick = (First + 4096) / (span / 4) * (span / 4);
            long notes = -1, velocity = -1;
            int settled = 0;
            while (settled < 2)
            {
                Require(watch.Elapsed.TotalSeconds < 90, "Incomplete WPF frame or unsettled tasks");
                Pump();
                if (index?.IsCompleted == true)
                {
                    var m = index.Result;
                    top.SelectionSnapshot = bottom.SelectionSnapshot = TimelineSelectionSnapshot.FromTrustedIds(
                        1, selected!, null, metrics: m.Metrics, metricsAreComplete: true, renderIndex: m.RenderIndex);
                    index = null;
                }
                Draw(top, 536);
                Draw(bottom, 184);
                if (notes < 0 && Complete(top, false, span)) notes = watch.ElapsedMilliseconds;
                if (velocity < 0 && Complete(bottom, true, span)) velocity = watch.ElapsedMilliseconds;
                CheckCache();
                if (notes >= 0 && velocity >= 0 && index == null && Idle(top, bottom)) settled++;
                else settled = 0;
                if (settled < 2) Thread.Sleep(10);
            }
            long elapsed = watch.ElapsedMilliseconds;
            long allocated = GC.GetTotalAllocatedBytes(false) - bytes;
            hashes = (HashSurface(top), HashSurface(bottom));
            Emit("window", new { label, span, notes, velocity, elapsed,
                noteHash = hashes.Notes, velocityHash = hashes.Velocity,
                allocated, locks = Monitor.LockContentionCount - waits,
                cacheBytes = TimelineRasterCacheSession.CurrentBytes });
        }
        overview?.GetAwaiter().GetResult();
        top.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        bottom.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Pump();
        TimelineRasterCacheSession.Clear();
        return hashes;
    }
}
