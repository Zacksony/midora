using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

// Adjacent rendering tests intentionally reset the process-wide LRU.
// A test that asserts no blank *intermediate* frames needs a session
// which isn't being concurrently revoked by another test fixture.
[CollectionDefinition(nameof(SharedRasterSession), DisableParallelization = true)]
public sealed class SharedRasterSession;

[Collection(nameof(SharedRasterSession))]
public sealed class TimelineBatchIITests
{
    [Theory]
    [InlineData(480, 125640)]
    [InlineData(960, 123360)]
    public void DistantShortMeterDoesNotThinOrdinaryBars(int tpqn, int start)
    {
        // FF 58 of track 0 of the two EP-18 reproducers. No note data needed.
        (int Tick, int Num, int Den)[] changes = tpqn == 480
            ? [(0,4,4), (86400,3,4), (109440,9,16), (125640,4,4), (866760,7,8), (868440,4,4),
               (929880,2,4), (930840,4,4), (1076760,2,4), (1077720,4,4), (1118040,3,8),
               (1118760,4,4), (1120680,2,4), (1121640,4,4)]
            : [(0,1,8), (480,4,4), (61920,2,2), (123360,4,4), (330720,2,4), (332640,4,4),
               (336480,3,4), (339360,4,4), (343200,3,4), (346080,4,4), (407520,2,4),
               (409440,4,4), (474720,6,8), (664800,3,4), (803040,4,4), (876000,3,4), (878880,4,4)];
        var map = new ProjectTimeSignatureMap(tpqn, changes.Select((p, i) =>
            new ProjectTimeSignaturePoint(new(i + 1), p.Tick, p.Num, p.Den)));
        List<TimelineGridLine> lines = [], partial = [];
        foreach (int quarters in new[] { 32, 64, 128 })
        {
            int span = tpqn * quarters;
            int step = (int)Math.Ceiling(88d * span / 1600);
            TimelineGridPresentation.BuildBarRulerLines(start, start + span, map, lines, step);
            Assert.Equal(quarters == 32 ? 8 : 16, lines.Count);
            for (int i = 1; i < lines.Count; i++)
                Assert.Equal(quarters == 32 ? 200 : 100, (lines[i].Tick - lines[i-1].Tick) * 1600 / span);
            TimelineGridPresentation.BuildBarRulerLines(127, span + 27, map, partial, step, start - 27);
            Assert.Equal(lines.Where(p => p.Tick >= start + 100).Select(p => p.Tick), partial.Select(p => p.Tick + start - 27));
        }
    }

    [Fact]
    public void LargeLabelCollisionAndMeterBoundaryDecisionsAreIndependentOfPan()
    {
        var map = new ProjectTimeSignatureMap(480, new ProjectTimeSignaturePoint[]
        {
            new(new(1), 0, 4, 4), new(new(2), 30_720_004, 1, 16), new(new(3), 30_720_600, 4, 4)
        });
        List<TimelineGridLine> all = [], range = [];
        TimelineGridPresentation.BuildBarRulerLines(30_690_000, 30_750_000, map, all, 960, 0, _ => 1499);
        Assert.NotEmpty(all);
        for (int i = 1; i < all.Count; i++) Assert.True(all[i].Tick - all[i-1].Tick >= 1499);
        for (int x = 30_702_114; x < 30_724_200; x += 107)
        {
            TimelineGridPresentation.BuildBarRulerLines(x, x + 21000, map, range, 960, 0, _ => 1499);
            Assert.Equal(all.Where(p => p.Tick >= x && p.Tick < x + 21000), range);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void EditDashesRevealPlaybackInSameDeviceColumn(double dpi) => Sta(() =>
    {
        var overlay = new TimelinePlaybackCursorOverlay
        {
            SurfaceMode = TimelineSurfaceMode.Arrangement, LaneHeaderWidthOverride = 60,
            StartTick = 20, TickSpan = 10000, PlaybackCursorTick = 5020
        };
        overlay.Resources.Add("Brush.Red", Brushes.Red);
        overlay.Resources.Add("Brush.Info", Brushes.Blue);
        // Register WPF's default DPI before a non-default synthetic root.
        VisualTreeHelper.SetRootDpi(overlay, new DpiScale(1, 1));
        VisualTreeHelper.SetRootDpi(overlay, new DpiScale(dpi, dpi));
        Size size = new(260,128);
        overlay.Measure(size);
        overlay.Arrange(new Rect(size));

        HashSet<int> Columns(bool blue)
        {
            overlay.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)(260*dpi), (int)(128*dpi), 96*dpi, 96*dpi, PixelFormats.Pbgra32);
            bitmap.Render(overlay);
            int w = bitmap.PixelWidth;
            var data = new byte[bitmap.PixelHeight * w * 4];
            bitmap.CopyPixels(data, 4*w, 0);
            HashSet<int> result = [];
            for (int i = 0; i < data.Length; i+=4)
                if (data[i + (blue ? 0 : 2)] > 128)
                {
                    Assert.True(i / 4 / w >= 32*dpi);
                    result.Add(i / 4 % w);
                }
            return result;
        }
        foreach (long tick in new[] { 5020, 5021 })
        {
            overlay.EditCursorTick = tick;
            var red = Columns(false);
            Assert.NotEmpty(red);
            Assert.True(red.Overlaps(Columns(true)));
        }
        overlay.EditCursorTick = 1520;
        Assert.False(Columns(false).Overlaps(Columns(true)));
        overlay.EditCursorTick = 19;
        overlay.PlaybackCursorTick = 10020;
        Assert.Empty(Columns(false));
        Assert.Empty(Columns(true));
    });

    [Fact]
    public void PreviewKeepsOneColumnAtEveryJoinAndOneCompositePerPixel()
    {
        foreach (int width in new[] { 192, 257, 512, 789, 2048 })
        {
            int[] display = [1, 48, 64, 80, 192, 891, 4000];
            for (int i = 0; i <= width; i += 256)
            foreach (double position in new[] { 0, 1, i / (double)width, (i - 0.01) / width, (i + 0.01) / width })
            {
                if (position < 0 || position > 1) continue;
                var preview = new TimelineSegmentPreview(new(3031), [],
                    [new(position, .17), new(position, 1), new(position, .01)]);
                var tiles = Enumerable.Range(0, 1 + (width - 1) / 256)
                    .Select(x => new TimelinePreviewEventColumns(preview, width, x, default)).ToArray();
                foreach (int actual in display)
                {
                    var heights = new byte[actual + 4];
                    foreach (var tile in tiles) tile.Project(heights, 2, actual, 0, heights.Length);
                    int expected = Math.Min((int)(position * actual), actual - 1);
                    Assert.Equal(64, heights[expected + 2]);
                    Assert.Single(heights, x => x > 0);
                }
            }
        }
        var low = new TimelineSegmentPreview(new(57), [], [new(.7, 0)]);
        var shifted = new TimelineSegmentPreview(new(57), [], [new(.7001, 0)]);
        Assert.NotEqual(low.GetTileContentFingerprint(true, 191, 0),
            shifted.GetTileContentFingerprint(true, 191, 0));
        byte[] single = [0];
        new TimelinePreviewEventColumns(low, 5, 0, default).Project(single, 0, 1, 0, 1);
        Assert.Equal(1, single[0]);
    }

    [Fact]
    public void DensePreviewRetainsBothSidesOfFractionalDeviceSeamAndBoundedPeak()
    {
        // All three foreground events are in source [128,128.25).
        // The destination edge 1001 lies strictly inside that interval.
        var events = Enumerable.Range(0, 4096)
            .Select(i => new TimelineSegmentPreviewEvent(i / 65536d, .5)).ToList();
        events.AddRange([new(128.01 / 256, .25), new(128.10 / 256, 1),
            new(128.24 / 256, .5), new(128.24 / 256, .1)]);
        foreach (var order in new[] { events.ToArray(), events.AsEnumerable().Reverse().ToArray() })
        {
            var preview = new TimelineSegmentPreview(new(31), [], order);
            var tile = new TimelinePreviewEventColumns(preview, 256, 0, default);
            Assert.InRange(tile.Bytes, 1, 50 * 1024);
            var heights = new byte[2000];
            tile.Project(heights, 0, 2000, 0, heights.Length);
            Assert.Equal(64, heights[1000]);
            Assert.Equal(32, heights[1001]);
            Assert.Equal(0, heights[1002]);
            Array.Clear(heights);
            tile.Project(heights, 0, 64, 0, 64);
            Assert.Equal(64, heights[32]);
            Assert.Equal(0, heights[33]);
        }
    }

    [Fact]
    public void AdjacentPreviewEventsAreNotMergedBeforeTheFinalPixelGrid()
    {
        // A TPQN=480 segment of length 960 has 192 base pixels. These
        // ticks share a base pixel; a fractional zoom may separate them.
        TimelineSegmentPreviewEvent[] points = [new(146d/960, .25), new(149d/960, 1), new(146d/960, 0)];
        foreach (var events in new[] { points, points.Reverse().ToArray() })
        {
            var preview = new TimelineSegmentPreview(new(31), [], events);
            var tile = new TimelinePreviewEventColumns(preview, 192, 0, default);
            foreach (int width in new[] { 88, 192, 251, 960, 1920 })
            {
                var expected = new byte[width];
                expected[(int)(146d / 960 * width)] = 16;
                expected[(int)(149d / 960 * width)] = 64;
                var heights = new byte[width];
                tile.Project(heights, 0, width, 0, width);
                Assert.Equal(expected, heights);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void TwelvePreviewLinesSurviveWarmupZoomAndFinalComposition(double dpi) => Sta(() =>
    {
        int[] ticks = [20,85,190,270,365,460,555,610,695,770,830,910];
        foreach (bool strip in new[] { false, true })
        foreach (bool mixed in new[] { false, true })
        {
            var segment = new TimelineRenderItem(new(8131), TimelineItemKind.Segment, 0, 960,
                0, 0, 0, TimelineItemState.None);
            var preview = new TimelineSegmentPreview(segment.Id, mixed ? [new(0, 1, 64)] : [],
                ticks.SelectMany(t => new TimelineSegmentPreviewEvent[] { new(t / 960d, 1), new(t / 960d, .4) }));
            var surface = new TimelineSurface
            {
                SurfaceMode = strip ? TimelineSurfaceMode.SegmentStrip : TimelineSurfaceMode.Arrangement,
                LaneHeaderWidthOverride = 40, LaneHeight = 64, GridVisible = false,
                PreviewTicksPerQuarterNote = 480, TickSpan = 960,
                Snapshot = new(1, "preview-on-screen", [segment], ["A"],
                    segmentPreviews: new Dictionary<MidoraId, TimelineSegmentPreview> { [segment.Id] = preview },
                    arrangementLanes: [new(0, mixed ? ArrangementLaneKind.LogicalTrack : ArrangementLaneKind.PureMidiTrack,
                        new(74), null, 0, true, false, true)])
            };
            surface.Resources.Add("Brush.Red", Brushes.Red);
            VisualTreeHelper.SetRootDpi(surface, new DpiScale(1,1));
            VisualTreeHelper.SetRootDpi(surface, new DpiScale(dpi,dpi));
            try
            {
                foreach (int width in new[] { 192, 80, 64, 48, 192 })
                {
                    int x0 = (int)(40*dpi);
                    int pixels = x0 + width;
                    int[] expected = ticks.Select(t => (int)(t / 960d * width)).ToArray();
                    int[] actual = [];
                    int frames = 0;
                    for (int attempt = 0; attempt < 150; attempt++)
                    {
                        var size = new Size(pixels / dpi, 96);
                        surface.InvalidateVisual();
                        surface.Measure(size);
                        surface.Arrange(new Rect(size));
                        surface.UpdateLayout();
                        var target = new RenderTargetBitmap(pixels, (int)(96*dpi), dpi*96, dpi*96, PixelFormats.Pbgra32);
                        target.Render(surface);
                        byte[] row = new byte[width*4];
                        target.CopyPixels(new Int32Rect(x0, (int)(48*dpi), width, 1), row, row.Length, 0);
                        actual = Enumerable.Range(0,width).Where(i => row[i*4+2] > row[i*4]+70).ToArray();
                        if (actual.Length != 0 || width != 192 || frames > 0)
                        {
                            Assert.True(actual.SequenceEqual(expected),
                                $"strip={strip} mixed={mixed} dpi={dpi} width={width}: {string.Join(',',actual)}");
                            foreach (int x in actual) Assert.InRange(row[x*4+2], 125, 186);
                            frames++;
                        }
                        if (frames >= 5) break;
                        Thread.Sleep(2);
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    Assert.Equal(5, frames);
                }
            }
            finally { surface.Snapshot = null; }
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
