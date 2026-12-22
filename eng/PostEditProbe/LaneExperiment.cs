using System.Collections;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Windows;
using System.Windows.Media;
using Midora.Application;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Midora.Desktop.Presentation.Interaction;

internal static partial class Program
{
    // Optional process-local allocations only. Sampling affects scheduling;
    // never use this mode for the ordinary timings or golden baselines.
    private sealed class LaneAllocationSamples : EventListener
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Samples = new();
        private static volatile bool _active;
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name != "Microsoft-Windows-DotNETRuntime") return;
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)1);
            _active = true;
        }

        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            if (args.EventId != 10 || args.Payload is not { Count: >= 6 } values ||
                values[5] is not string type) return;
            Samples.AddOrUpdate(type, 1, static (_, previous) => previous + 1);
        }

        public static void Reset() { if (_active) Samples.Clear(); }
        public static void Report(string kind, int count, bool enabled, string phase)
        {
            if (_active)
                Emit("lane-alloc", new { kind, count, enabled, phase,
                    samples = Samples.OrderByDescending(x => x.Value).Take(12).ToArray() });
        }
    }

    // Synthetic, silent, no real window. Same x distribution, 1024 x 200 DIP
    // content and four visible columns of tiles across all projections.
    private static void RunLaneExperiment(bool stress)
    {
        foreach (int count in new[] { 10, 10_000, 1_000_000 })
        foreach (string kind in new[] { "tempo", "logical", "template", "direct" })
        {
            MeasureLane(kind, count, stress);
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private sealed class TempoFixture(TempoChange[] values) : IImmutableTimelineValueSource<TempoChange>
    {
        public int Count => values.Length;
        public int PageCapacity => 128;
        public TempoChange this[int index] => values[index];
        public ReadOnlyMemory<TempoChange> ReadPage(int page)
        {
            int start = PageCapacity * page;
            return values.AsMemory(start, Math.Min(Count - start, PageCapacity));
        }
        public IEnumerator<TempoChange> GetEnumerator() => ((IEnumerable<TempoChange>)values).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void MeasureLaneBurst(string kind, int count, Func<int, TimelineRenderSnapshot> capture,
        int extent, Action unrelated, Action edit)
    {
        TimelineRasterCacheSession.Clear();
        int revision = 1;
        TimelineSurface Create() => new()
        {
            SurfaceMode = TimelineSurfaceMode.EventLanes, StartTick = 0, TickSpan = extent,
            LaneHeight = 200, ShowStepSignal = true, CanEdit = false, GridVisible = false,
            IsSelectionFloatingToolEnabled = false, Snapshot = capture(revision++)
        };

        var surface = Create();
        var reference = string.Empty;
        var latencies = new List<double>();
        int highWater = 0;
        static HashSet<object> SignalLayer()
        {
            var cache = TimelineRasterCache.Shared;
            var entries = new HashSet<object>(ReferenceEqualityComparer.Instance);
            lock (Field<object>(cache, "_gate")!)
                foreach (DictionaryEntry pair in Field<IDictionary>(cache, "_completed")!)
                    if (((TimelineRasterCacheKey)pair.Key).Layer == TimelineRasterLayer.EventSignal)
                        entries.Add(pair.Value!);
            return entries;
        }

        void Step()
        {
            Pump();
            Draw(surface, 224);
            highWater = Math.Max(highWater, TimelineRasterCacheSession.InFlightCount);
            CheckCache();
        }

        string Settle()
        {
            var watch = Stopwatch.StartNew();
            for (int stable = 0; stable < 3;)
            {
                Step();
                stable = Idle(surface, surface) ? stable + 1 : 0;
                Require(watch.Elapsed.TotalSeconds < 60, "Busy lane failed to settle");
                if (stable < 3) Thread.Sleep(3);
            }
            return HashSurface(surface);
        }

        void Close()
        {
            surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Pump();
            TimelineRasterCacheSession.Clear();
        }

        try
        {
            string before = Settle();
            int completed = TimelineRasterCacheSession.CompletedCount;
            var existing = SignalLayer();
            unrelated();
            surface.Snapshot = capture(revision++);
            Step();
            var first = HashSurface(surface);
            var after = Settle();
            Require(before == after, "Unrelated edit changed visible lane content");
            int additional = TimelineRasterCacheSession.CompletedCount - completed;
            if (kind != "tempo")
            {
                Require(existing.Count >= 4 && existing.SetEquals(SignalLayer()), "Rebuilt unrelated lines: " + kind);
                Require(before == first, "Unrelated update dropped existing content: " + kind);
            }

            for (int i = 0; i < 48; i++)
            {
                int span = extent >> (1 + (i % 4));
                long start = Stopwatch.GetTimestamp();
                surface.TickSpan = span;
                surface.StartTick = (i * 8171) % (extent - span);
                if (i % 4 == 0) surface.Snapshot = capture(revision++);
                if (i % 5 == 0 && kind != "tempo") surface.ShowStepSignal = !surface.ShowStepSignal;
                Step();
                latencies.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Thread.Sleep(3);
            }
            edit();
            var watch = Stopwatch.StartNew();
            surface.Snapshot = capture(revision++);
            surface.ShowStepSignal = true;
            surface.TickSpan = extent;
            surface.StartTick = 0;
            reference = Settle();
            double settled = watch.Elapsed.TotalMilliseconds;
            latencies.Sort();
            Emit("lane-burst", new { kind, count, additional, reusedSignals = existing.Count, highWater, settled,
                p50 = latencies[23], p95 = latencies[45], worst = latencies[^1], hash = reference });
        }
        finally { Close(); }

        surface = Create();
        try { Require(reference == Settle(), "Stale lane frame after superseding revisions: " + kind); }
        finally { Close(); }
    }

    private static void MeasureLane(string kind, int count, bool stress)
    {
        using var project = new MidoraProject(480);
        const int extent = 1_024_000;
        static long T(int index, int n) => (long)index * extent / n;
        static int V(int i) => 1 + (i * 37 % 126);
        var series = Enumerable.Range(0, count);
        var midi = new MidiSegment(project) { LengthTicks = extent };
        var cc = new DirectMidiEventLaneTarget(DirectMidiChannelEventKind.ControlChange, 10);
        var voice = EventInstrumentLibrary.Create(project, "SubVoice").SubVoices[0];
        var lane = new LogicalParameterLane(project);
        Func<int, TimelineRenderSnapshot> capture;
        switch (kind)
        {
            case "direct":
                midi.ChannelEvents.AddRange(series.Select(i => new DirectMidiChannelEvent(project)
                    { Tick = T(i, count), Kind = cc.Kind, Data1 = 10, Data2 = V(i), Order = i }));
                capture = revision =>
                {
                    var events = midi.ChannelEvents.CreateQuerySnapshot();
                    return new(revision, kind, [], itemSource: new PagedDirectMidiTimelineItemSource(midi,
                            DirectMidiTimelineProjection.ChannelEvents, cc, channelEventSnapshot: events),
                        stepSignalSource: EventStepSignalSources.Direct(midi.Id, events, cc));
                };
                break;
            case "logical":
                lane.Points.AddRange(series.Select(i => new CurvePoint(project, T(i, count), V(i), CurveInterpolation.Step)));
                capture = revision =>
                {
                    var points = lane.Points.CreateQuerySnapshot();
                    return new(revision, kind, [], itemSource: new PagedLogicalParameterTimelineItemSource(
                            lane, points, 0, 127, false, 0, extent),
                        stepSignalSource: EventStepSignalSources.Logical(lane.Id, points, 0, 127));
                };
                break;
            case "template":
                voice.Events.AddRange(series.Select(i => TemplateEvent.ControlChange(project, T(i, count), 10, V(i))));
                capture = revision =>
                {
                    var events = voice.Events.CreateQuerySnapshot();
                    var target = MidiValueTarget.ControlChange(10);
                    return new(revision, kind, [], itemSource: new PagedTemplateEventLaneTimelineItemSource(voice, events, target),
                        stepSignalSource: EventStepSignalSources.Template(voice.Id, events, target, extent));
                };
                break;
            default:
                project.Conductor.Tempos.AdoptSource(new TempoFixture(series.Select(i =>
                    new TempoChange(project, T(i, count), 60 + V(i))).ToArray()));
                capture = revision => new ConductorTimelineProjection(project.Conductor, revision, 60, 187).TempoSnapshot;
                break;
        }

        var captureTime = Stopwatch.StartNew();
        var snapshot = capture(1);
        Emit("lane-ready", new { kind, count, captureMs = captureTime.Elapsed.TotalMilliseconds });
        if (stress)
        {
            MeasureLaneBurst(kind, count, capture, extent, () =>
            {
                if (kind == "template") voice.Events.Add(TemplateEvent.Note(project, 45, 24, 70, 60));
                if (kind == "direct") midi.ChannelEvents.Add(new(project)
                { Tick = 50, Kind = cc.Kind, Data1 = 11, Data2 = 120, Order = count });
            }, () =>
            {
                if (kind == "template") voice.Events[0].Value = 126;
                if (kind == "direct") midi.ChannelEvents[0].Data2 = 126;
                if (kind == "logical") lane.Points[0] = lane.Points[0] with { Value = 126 };
            });
            return;
        }
        // Frame 1 is cold. In frame 2 the source is unchanged; frame 3 advances
        // the workspace revision only. Timings are observed WPF DrawingGroups,
        // not the moment a worker happens to complete.
        foreach (bool enabled in kind == "tempo" ? new[] { true } : new[] { false, true })
        {
            TimelineRasterCacheSession.Clear();
            var surface = new TimelineSurface
            {
                SurfaceMode = TimelineSurfaceMode.EventLanes, StartTick = 0, TickSpan = extent,
                LaneHeight = 200, ShowStepSignal = enabled, CanEdit = false, GridVisible = false,
                IsSelectionFloatingToolEnabled = false, Snapshot = snapshot
            };
            try
            {
                Frame("cold");
                Frame("warm");
                Frame("revision", () => surface.Snapshot = capture(2));
                Frame("zoom", () => surface.TickSpan = extent / 4);
                Frame("pan", () => surface.StartTick = extent / 2);
            }
            finally
            {
                surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Pump();
                TimelineRasterCacheSession.Clear();
            }

            void Frame(string phase, Action? update = null)
            {
                LaneAllocationSamples.Reset();
                int start = TimelineRasterCacheSession.CompletedCount;
                long before = GC.GetTotalAllocatedBytes(false);
                var sw = Stopwatch.StartNew();
                update?.Invoke();
                double change = sw.Elapsed.TotalMilliseconds;
                double firstPoint = -1, fullPoints = -1, firstLine = -1, fullLines = -1;
                int settled = 0, frames = 0, gaps = 0, maxPending = 0;
                bool lines = enabled && kind != "tempo";
                while (settled < 2)
                {
                    Require(sw.Elapsed.TotalSeconds < 90, "Timed out rendering " + kind + " " + phase);
                    Pump();
                    Draw(surface, 224);
                    double elapsed = sw.Elapsed.TotalMilliseconds;
                    int p = 0, l = 0;
                    var cache = TimelineRasterCache.Shared;
                    lock (Field<object>(cache, "_gate")!)
                    {
                        var drawn = new HashSet<ImageSource>();
                        Collect(VisualTreeHelper.GetDrawing(surface), drawn);
                        foreach (DictionaryEntry entry in Field<IDictionary>(cache, "_completed")!)
                        {
                            var key = (TimelineRasterCacheKey)entry.Key;
                            if (key.TileY != 0 ||
                                !drawn.Contains((ImageSource)entry.Value!.GetType().GetProperty("Bitmap")!.GetValue(entry.Value)!))
                                continue;
                            if (key.Layer == TimelineRasterLayer.EventPoints) p++;
                            if (key.Layer == TimelineRasterLayer.EventSignal) l++;
                        }
                    }
                    if (p > 0 && firstPoint < 0) firstPoint = elapsed;
                    if (p >= 4 && fullPoints < 0) fullPoints = elapsed;
                    if (l > 0 && firstLine < 0) firstLine = elapsed;
                    if (l >= 4 && fullLines < 0) fullLines = elapsed;
                    if (lines && l == 0) gaps++;
                    maxPending = Math.Max(maxPending, TimelineRasterCacheSession.InFlightCount);
                    frames++;
                    CheckCache();
                    if (Idle(surface, surface)) settled++;
                    else settled = 0;
                    if (settled < 2) Thread.Sleep(2);
                }
                long allocated = GC.GetTotalAllocatedBytes(false) - before;
                LaneAllocationSamples.Report(kind, count, enabled, phase);
                Emit("lane-frame", new { kind, count, enabled, phase, change, firstPoint, fullPoints, firstLine,
                    fullLines, frames, gaps, maxPending, newTiles = TimelineRasterCacheSession.CompletedCount - start,
                    allocated, hash = HashSurface(surface) });
                Require(fullPoints >= 0 && (!lines || fullLines >= 0), "Incomplete layer: " + kind + " " + phase);
            }
        }
        if (capture(3).StepSignalSource is { } source)
        {
            TimelineStepSignalSource.ClearSharedCache();
            long before = GC.GetTotalAllocatedBytes(false);
            var sw = Stopwatch.StartNew();
            double ppt = 1024d / extent;
            var hash = TimelineStepSignalRasterizer.Fingerprint(source, ppt, 3, 1);
            double prepare = sw.Elapsed.TotalMilliseconds;
            var pixels = TimelineStepSignalRasterizer.Rasterize(source, ppt, 200, 3, 0, 1, 1, Colors.Blue);
            double paint = sw.Elapsed.TotalMilliseconds - prepare;
            Emit("lane-cpu", new { kind, count, hash, prepare, paint,
                allocated = GC.GetTotalAllocatedBytes(false) - before, pixels.CandidateCount });
        }

        static void Collect(Drawing? drawing, HashSet<ImageSource> dest)
        {
            if (drawing is ImageDrawing image) dest.Add(image.ImageSource);
            if (drawing is DrawingGroup group)
                foreach (Drawing child in group.Children) Collect(child, dest);
        }
    }
}
