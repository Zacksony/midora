using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

[Collection(nameof(SharedRasterSession))]
public sealed class SegmentPreviewPerformanceTests
{
    private static int[] Render(int width, int height, DpiScale dpi, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        VisualTreeHelper.SetRootDpi(visual, dpi);
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(visual, EdgeMode.Aliased);
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(66, 78, 88)), null,
                new Rect(0, 0, width / dpi.DpiScaleX, height / dpi.DpiScaleY));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(189, 199, 207)), null,
                new Rect(0, 12 / dpi.DpiScaleY, width / dpi.DpiScaleX, 3 / dpi.DpiScaleY));
            draw(context);
        }
        var target = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        target.Render(visual);
        int[] pixels = new int[width * height];
        target.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static void EqualPixels(int[] expected, int[] actual, int width, string label)
    {
        int index = expected.AsSpan().CommonPrefixLength(actual);
        if (index < expected.Length)
            Assert.Fail($"{label}: x={index % width} y={index / width}, expected {expected[index]:X8}, actual {actual[index]:X8}");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1.25, 1.25)]
    [InlineData(1.5, 1.5)]
    [InlineData(1.75, 1.75)]
    [InlineData(2, 2)]
    [InlineData(1.25, 1.5)]
    public void FrozenBandsMatchOriginalVectorPixelsAndReuseOnlyMatchingColumns(double sx, double sy) => Sta(() =>
    {
        const int width = 1051;
        var display = new TimelinePreviewEventDisplay();
        var dpi = new DpiScale(sx, sy);
        byte[] pattern = Enumerable.Range(0, 1500).Select(i => (byte)(i * 31 % 65)).ToArray();
        pattern[0] = pattern[255] = pattern[256] = 64;
        for (int i = 480; i < 517; i++) pattern[i] = 0;
        var red = new SolidColorBrush(Color.FromRgb(229, 72, 77));
        void Check(int offset, int height, Brush brush, int? built = null)
        {
            const int x0 = 7, y0 = 4;
            var columns = pattern.AsMemory(offset, width);
            int[] vector = Render(width + 14, height + 8, dpi, dc =>
                TimelinePreviewEventColumns.Draw(dc, brush, columns.Span, x0, y0, y0 + height, dpi));
            display.BeginFrame();
            int[] actual = Render(width + 14, height + 8, dpi, dc =>
                display.Draw(dc, brush, columns.Span, 55, x0 - offset, x0, y0, y0 + height, dpi));
            display.EndFrame();
            EqualPixels(vector, actual, width + 14, $"dpi={sx},{sy}, offset={offset}, height={height}");
            if (built is { } count) Assert.Equal(count, display.BuiltBands);
        }
        Check(0, 56, red, 5);
        Check(0, 56, red, 0);
        Check(5, 56, red, 2);
        pattern[302] = 63;
        Check(5, 56, red, 1);
        Check(5, 56, Brushes.Red, 5);
        Check(5, 71, Brushes.Red, 5);
        Check(5, 71, Brushes.Red, 0);
        Check(313, 37, red);
        Check(2, 3, red);
        Check(0, 56, new SolidColorBrush(Color.FromArgb(138, 221, 62, 78)));
        display.Clear();
        Assert.Equal(0, display.RetainedBytes);
        Check(0, 56, red, 5);
    });

    [Fact]
    public void SparseLookupNeverSkipsARealEventAtTileJoinsOrLastTick()
    {
        foreach (long width in new long[] { 1, 55, 255, 256, 257, 509, 768, 1536, 2048, 52327 })
        {
            long count = 1 + (width - 1) / 256;
            for (int i = 0; i <= count; i++)
            {
                double boundary = Math.Min(1, i * 256d / width);
                foreach (double t in new[] { Math.BitDecrement(boundary), boundary, Math.BitIncrement(boundary) })
                {
                    if (t is < 0 or > 1) continue;
                    var preview = new TimelineSegmentPreview(new(341), [], [new(t, .71)]);
                    long required = Math.Min(width - 1, (long)(t * width)) / 256;
                    Assert.True(preview.MayHavePreviewEvents(width, required));
                    if (count >= 4)
                        Assert.False(preview.MayHavePreviewEvents(width, required < 2 ? count - 1 : 0));
                }
            }
        }
    }

    [Fact]
    public void ProjectionReuseRequiresCompleteRowsOnTheSameGridAndSnapshot()
    {
        var display = new TimelinePreviewEventDisplay();
        void Frame(long segment = 2, long width = 256, double device = 280, double offset = 0,
            int count = 256, bool complete = true, bool expected = false)
        {
            display.BeginFrame();
            var heights = display.GetRow(segment, width, device, offset, count, complete, out bool reuse);
            Assert.Equal(expected, reuse);
            Assert.Equal(expected ? 48 : 0, heights[25]);
            heights[25] = 48;
            display.EndFrame();
        }
        Frame();
        Frame(expected: true);
        Frame(complete: false);
        Frame();
        Frame(expected: true);
        Frame(offset: -1);
        Frame(offset: -1, count: 255);
        Frame(count: 255, offset: -1, device: 281);
        Frame(count: 255, offset: -1, device: 281, width: 257);
        Frame(count: 255, offset: -1, device: 281, width: 257, segment: 3);
        Frame();
        display.Clear();
        Frame();
    }

    [Fact]
    public void DistinctTicksKeepTheirExactOccupiedColumnsAndPeakForEveryPixelWidth()
    {
        var random = new Random(587123);
        TimelineSegmentPreviewEvent[] points = [new(0, 0), new(1, 1), new(.5, .7), new(.5, 0),
            new(Math.BitDecrement(.5), .75), new(Math.BitIncrement(.5), .65),
            .. Enumerable.Range(0, 529).Select(i => new TimelineSegmentPreviewEvent(random.NextDouble(), i % 128 / 127d))];
        var preview = new TimelineSegmentPreview(new(628), [], points);
        const int sourceWidth = 1536;
        var tiles = Enumerable.Range(0, 6)
            .Select(i => new TimelinePreviewEventColumns(preview, sourceWidth, i, default)).ToArray();
        for (int width = 1; width <= 4096; width++)
        {
            int skip = width / 7, count = width - skip - width / 13;
            var expected = new byte[count];
            foreach (var point in points)
            {
                int x = Math.Min(width - 1, (int)(point.NormalizedTick * width)) - skip;
                if ((uint)x >= (uint)count) continue;
                byte height = (byte)Math.Max(1, Math.Ceiling(point.NormalizedValue * 64));
                expected[x] = Math.Max(expected[x], height);
            }
            var actual = new byte[count];
            foreach (var tile in tiles) tile.Project(actual, -skip, width, 0, count);
            Assert.True(actual.AsSpan().SequenceEqual(expected), $"Device width {width}");
        }
    }

    [Fact]
    public void DisplayRetainsOnlyAdjacentFramesWithinBudget() => Sta(() =>
    {
        var view = new TimelinePreviewEventDisplay();
        var dpi = new DpiScale(1, 1);
        byte[] heights = Enumerable.Repeat((byte)32, 256).ToArray();
        for (int index = 0; index < 2; index++)
        {
            view.BeginFrame();
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                for (int n = 0; n < 40; n++)
                    view.Draw(dc, Brushes.Red, heights, n + 1, 0, 0, 0, 512, dpi);
            }
            view.EndFrame();
            Assert.InRange(view.RetainedBytes, 15 * 1024 * 1024, TimelinePreviewEventDisplay.MaximumFrameBytes);
            Assert.Equal(index == 0 ? 40 : 9, view.BuiltBands);
        }
        view.BeginFrame();
        view.EndFrame();
        Assert.Equal(0, view.RetainedBytes);
        var image = new DrawingVisual();
        using (var dc = image.RenderOpen()) view.Draw(dc, Brushes.Red, heights, 1, 0, 0, 0, 512, dpi);
        Assert.Equal(1, view.BuiltBands);
    });

    private static TimelineRasterCacheKey Raster(long tile) => new(
        TimelineRasterLayer.ArrangementSegmentNotePreview, "preview-flow", 1, 256, 64, tile, 0, 0, 0, 0, 96, 96);

    private static TimelineRasterBuffer Empty(CancellationToken _) => new(1, 1, new byte[4]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaturatedPreviewResumesWithoutAnExtraRenderOrAnEmptyQueue(bool clear)
    {
        var cache = TimelineRasterCache.Shared;
        using var hold = new ManualResetEventSlim();
        using var shutdown = new CancellationTokenSource();
        using var last = new CancellationTokenSource();
        using var cancelWaiting = new CancellationTokenSource();
        using var started = new CountdownEvent(TimelineRasterCache.WorkerCount);
        cache.Clear();
        try
        {
            var occupied = Enumerable.Range(0, TimelineRasterCache.MaximumInFlight).Select(i =>
                cache.PreparePreviewAsync(Raster(i), token =>
                {
                    if (i < TimelineRasterCache.WorkerCount) started.Signal();
                    hold.Wait(TimeSpan.FromSeconds(15), token);
                    return Empty(token);
                }, i == TimelineRasterCache.MaximumInFlight - 1 ? last.Token : shutdown.Token).AsTask()).ToArray();
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(TimelineRasterCache.MaximumInFlight, cache.InFlightCount);
            var canceled = cache.PreparePreviewAsync(Raster(998), Empty, cancelWaiting.Token).AsTask();
            cancelWaiting.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
            var waiting = cache.PreparePreviewAsync(Raster(999), Empty, shutdown.Token).AsTask();
            Assert.False(waiting.IsCompleted);
            if (clear)
            {
                cache.Clear();
                Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.All(await Task.WhenAll(occupied).WaitAsync(TimeSpan.FromSeconds(5)), value => Assert.False(value));
                Assert.Equal(0, cache.ActiveSubscriptionCount);
                Assert.Equal(0, cache.CompletedCount);
                return;
            }
            last.Cancel();
            Assert.False(await occupied[^1].WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(SpinWait.SpinUntil(() => cache.InFlightCount == TimelineRasterCache.MaximumInFlight,
                TimeSpan.FromSeconds(5)));
            hold.Set();
            Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(cache.TryGet(Raster(999), out _));
            Assert.False(cache.TryGet(Raster(998), out _));
            Assert.All(await Task.WhenAll(occupied[..^1]).WaitAsync(TimeSpan.FromSeconds(10)), value => Assert.True(value));
            Assert.Equal(0, cache.ActiveSubscriptionCount);
        }
        finally
        {
            hold.Set();
            shutdown.Cancel();
            cache.Clear();
        }
    }

    [Fact]
    public async Task CancellationDoesNotRemoveASecondConsumerAndClearRevokesOutstandingWork()
    {
        var cache = TimelineRasterCache.Shared;
        cache.Clear();
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        try
        {
            int calculations = 0;
            TimelineRasterBuffer Slow(CancellationToken t)
            {
                Interlocked.Increment(ref calculations);
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10), t);
                return Empty(t);
            }
            var first = cache.PreparePreviewAsync(Raster(0), Slow, stop.Token, TimelineRasterRequestPriority.Background);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var next = cache.PreparePreviewAsync(Raster(0), Slow, default);
            Assert.Equal(2, cache.ActiveSubscriptionCount);
            stop.Cancel();
            Assert.False(await first);
            release.Set();
            Assert.True(await next);
            Assert.Equal(1, calculations);
            Assert.True(cache.TryGet(Raster(0), out _));
            entered.Reset();
            release.Reset();
            var pending = cache.PreparePreviewAsync(Raster(1), Slow, default);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            cache.Clear();
            Assert.False(await pending);
            Assert.False(cache.TryGet(Raster(0), out _));
            Assert.False(cache.TryGet(Raster(1), out _));
            Assert.Equal(0, cache.ActiveSubscriptionCount);
        }
        finally
        {
            release.Set();
            cache.Clear();
        }
    }

    private static TimelineRenderSnapshot Scene(int revision, int length, params TimelineSegmentPreview[] previews)
    {
        return new(revision, "focus:preview", previews.Select((p, lane) =>
                new TimelineRenderItem(p.SegmentId, TimelineItemKind.Segment, 0, length, lane, 0, 0, TimelineItemState.None)).ToArray(),
            previews.Select((_, lane) => $"Lane {lane}").ToArray(),
            segmentPreviews: previews.ToDictionary(p => p.SegmentId),
            arrangementLanes: previews.Select((_, lane) => new ArrangementLaneDescriptor(lane,
                lane % 2 == 0 ? ArrangementLaneKind.PureMidiTrack : ArrangementLaneKind.LogicalTrack,
                new MidoraId(7000 + lane), null, 0, true, false, true)).ToArray());
    }

    private static TimelineSurface Surface(TimelineSurfaceMode mode, int span)
    {
        var view = new TimelineSurface
        {
            SurfaceMode = mode, LaneHeaderWidthOverride = 40, LaneHeight = 64, GridVisible = false,
            PreviewTicksPerQuarterNote = 480, TickSpan = span
        };
        view.Resources.Add("Brush.Red", Brushes.Red);
        VisualTreeHelper.SetRootDpi(view, new DpiScale(1, 1));
        return view;
    }

    private static void Layout(TimelineSurface view, int width, int height)
    {
        var size = new Size(40 + width, height);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
    }

    private static void AwaitIdle(TimelineSurface view)
    {
        var timeout = Stopwatch.StartNew();
        for (int idle = 0; idle < 3;)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            idle = !view.HasPendingSegmentPreviewWork && TimelineRasterCacheSession.InFlightCount == 0 &&
                TimelineRasterCacheSession.ActiveSubscriptionCount == 0 ? idle + 1 : 0;
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "Preview stalled");
            Thread.Sleep(1);
        }
    }

    private static int[] RedColumns(TimelineSurface view, int width, int height, int y)
    {
        var target = new RenderTargetBitmap(40 + width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(view);
        return RedColumns(target, width, y);
    }

    private static int[] RedColumns(RenderTargetBitmap target, int width, int y)
    {
        var pixels = new byte[width * 4];
        target.CopyPixels(new Int32Rect(40, y, width, 1), pixels, width * 4, 0);
        return Enumerable.Range(0, width).Where(x => pixels[x * 4 + 2] > pixels[x * 4] + 70).ToArray();
    }

    [Theory]
    [InlineData(TimelineSurfaceMode.Arrangement)]
    [InlineData(TimelineSurfaceMode.SegmentStrip)]
    public void RapidNavigationAndEditingRefreshSameIdWithoutForcingAnotherDraw(TimelineSurfaceMode mode) => Sta(() =>
    {
        const int length = 61440, width = 1536;
        TimelineRasterCacheSession.Clear();
        var view = Surface(mode, length);
        void Show(int revision, int[] ticks)
        {
            view.Snapshot = Scene(revision, length, new TimelineSegmentPreview(new(193), [new(0, 1, 60)],
                ticks.Select(t => new TimelineSegmentPreviewEvent(t / (double)length, 1))));
            Layout(view, width, 96);
            AwaitIdle(view);
            Assert.Equal(ticks.Select(t => (int)(t / (double)length * width)).Distinct(),
                RedColumns(view, width, 96, 48));
        }
        try
        {
            int[] original = [240, 10200, 10240, 10280, 30720, 33000, 61000];
            Show(1, original);
            for (int i = 0; i < 20; i++)
            {
                view.TickSpan = 4096 + 480 * (i % 7);
                view.StartTick = 1234 * i;
                Layout(view, width, 96);
            }
            view.StartTick = 0;
            view.TickSpan = length;
            Layout(view, width, 96);
            AwaitIdle(view);
            Assert.Equal(original.Select(t => t / 40), RedColumns(view, width, 96, 48));
            Show(2, [240, 520, 5300, 20480, 30720, 50560]);
            Show(3, []);
            Show(4, original);
            view.TickSpan = 15360;
            view.StartTick = 30720;
            Layout(view, width, 96);
            AwaitIdle(view);
            Assert.Equal([0, 228], RedColumns(view, width, 96, 48));
        }
        finally
        {
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.Snapshot = null;
            TimelineRasterCacheSession.Clear();
        }
    });

    private sealed class DelayedDetail(ManualResetEventSlim release) : ITimelineSegmentPreviewSource
    {
        public bool HasNoteContent => false;
        public bool HasEventContent => true;
        public ulong NoteContentFingerprint => 0;
        public ulong EventContentFingerprint => 555;
        public int Blocked;
        public void QueryNotes(double start, double end, List<TimelineSegmentPreviewNote> result) { }
        public void QueryEvents(double start, double end, List<TimelineSegmentPreviewEvent> result)
        {
            double tick = 256d / 3072;
            if (tick >= start && tick < end) result.Add(new(tick, 1));
        }

        public ulong GetTileContentFingerprint(bool events, double width, long tile)
        {
            if (width == 3072 && tile == 1)
            {
                Interlocked.Increment(ref Blocked);
                if (!release.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException();
            }
            return EventContentFingerprint;
        }
    }

    [Theory]
    [InlineData(3308, 61440)]
    [InlineData(276, 5126)]
    public void PartialDetailRetainsRoundedBoundaryEventEvenAtViewportEnd(int width, int span) => Sta(() =>
    {
        // The event at the beginning of source tile 1 projects into device
        // column 275, but the independently snapped tile boundary is 276.
        TimelineRasterCacheSession.Clear();
        using var release = new ManualResetEventSlim();
        var source = new DelayedDetail(release);
        var view = Surface(TimelineSurfaceMode.SegmentStrip, span);
        try
        {
            view.Snapshot = Scene(1, 61440, new TimelineSegmentPreview(new(992), source));
            Layout(view, width, 96);
            var watch = Stopwatch.StartNew();
            // One completed fallback (6 tiles), plus at least the first detail tile.
            while (Volatile.Read(ref source.Blocked) == 0 || TimelineRasterCacheSession.CompletedCount < 7)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), "Expected the second detail tile to be held");
                Thread.Sleep(1);
            }
            view.InvalidateVisual();
            Layout(view, width, 96);
            Assert.Equal([275], RedColumns(view, width, 96, 48));
            release.Set();
            AwaitIdle(view);
            Assert.Equal([275], RedColumns(view, width, 96, 48));
        }
        finally
        {
            release.Set();
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.Snapshot = null;
            TimelineRasterCacheSession.Clear();
        }
    });

    private sealed class CheckedPreview(int ui, ulong seed) : ITimelineSegmentPreviewSource
    {
        internal int NoteReads, EventReads, UiReads, HashReads;
        public bool HasNoteContent => true;
        public bool HasEventContent => true;
        public ulong NoteContentFingerprint => seed;
        public ulong EventContentFingerprint => 2 * seed;

        public ulong GetTileContentFingerprint(bool events, double width, long tile)
        {
            Read(ref HashReads);
            return events ? EventContentFingerprint : NoteContentFingerprint;
        }

        public void QueryNotes(double start, double end, List<TimelineSegmentPreviewNote> destination)
        {
            Read(ref NoteReads);
            destination.Add(new(0, 1, 60));
        }

        public void QueryEvents(double start, double end, List<TimelineSegmentPreviewEvent> destination)
        {
            Read(ref EventReads);
            destination.Add(new(.5, 1));
        }

        private void Read(ref int field)
        {
            if (Environment.CurrentManagedThreadId == ui) Interlocked.Increment(ref UiReads);
            Interlocked.Increment(ref field);
        }
    }

    [Fact]
    public void CompleteVisiblePairsDoNotWaitOnDispatcherAcknowledgements() => Sta(() =>
    {
        const int length = 61440;
        var cache = TimelineRasterCache.Shared;
        cache.Clear();
        int ui = Environment.CurrentManagedThreadId;
        var sources = Enumerable.Range(0, 12).Select(i => new CheckedPreview(ui, (ulong)i + 1)).ToArray();
        var view = Surface(TimelineSurfaceMode.Arrangement, length);
        var snapshot = Scene(1, length, sources.Select((s, i) =>
            new TimelineSegmentPreview(new(i + 101), s)).ToArray());
        view.Snapshot = snapshot;
        int lod = TimelineSegmentPreviewRasterizer.SelectFallbackLod(length, 480);
        long width = TimelineSegmentPreviewRasterizer.GetFixedPreviewContentWidth(length, 480, lod);
        int tiles = checked((int)((width + 255) / 256));
        try
        {
            Layout(view, 1536, 848);
            // Deliberately DO NOT pump the STA here. The old single-slot path
            // stops after the first hash; a renderer with per-layer delivery
            // cannot start the paired event work.
            Assert.True(SpinWait.SpinUntil(() =>
                sources.All(s => Volatile.Read(ref s.EventReads) >= tiles), TimeSpan.FromSeconds(10)));
            Assert.All(sources, s =>
            {
                Assert.Equal(0, s.UiReads);
                Assert.Equal(tiles, s.NoteReads);
                Assert.Equal(tiles, s.EventReads);
                Assert.Equal(2 * tiles, s.HashReads);
            });
            Assert.Equal(0, cache.QueuedCompletionCount);
            AwaitIdle(view);
            var target = new RenderTargetBitmap(1576, 848, 96, 96, PixelFormats.Pbgra32);
            target.Render(view);
            for (int i = 0; i < 12; i++)
                Assert.Equal([768], RedColumns(target, 1536, 48 + i * 64));
            Assert.All(sources, s => Assert.Equal(0, s.UiReads));
        }
        finally
        {
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.Snapshot = null;
            cache.Clear();
        }
    });

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
