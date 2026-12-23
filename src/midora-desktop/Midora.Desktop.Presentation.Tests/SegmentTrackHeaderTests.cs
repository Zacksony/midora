using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Part = Midora.Desktop.Presentation.Controls.SegmentTrackHeaders.Part;

namespace Midora.Desktop.Presentation.Tests;

public sealed partial class TimelineRenderingTests
{
    private static void SetHeaderTestDpi(Visual root, double scale)
    {
        // Detached WPF visuals initially use DPI table entry zero. Register the
        // normal test baseline before the first fractional-DPI visual, regardless
        // of xUnit's case order, so later visuals do not inherit a test scale.
        VisualTreeHelper.SetRootDpi(root, new DpiScale(1, 1));
        VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
        Assert.Equal(scale, VisualTreeHelper.GetDpi(root).DpiScaleY);
    }

    [Theory]
    [InlineData(1.0, 50)]
    [InlineData(1.25, 200)]
    [InlineData(1.5, 400)]
    public void SegmentTracksHaveIndependentScrollAndMutuallyExclusiveTargets(double scale, int count)
    {
        RunOnSta(() =>
        {
            var lanes = new ArrangementLaneDescriptor[count + 1];
            lanes[0] = new(0, ArrangementLaneKind.Conductor, null, null, 0, true, false, false);
            for (int i = 1; i <= count; i++)
                lanes[i] = new(i, i <= 4 || i % 2 == 0 ? ArrangementLaneKind.LogicalTrack : ArrangementLaneKind.PureMidiTrack,
                    new(i), new(500), 0, true, false, true)
                {
                    IsSharedGroup = i <= 4, SharedGroupId = i <= 4 ? new(501) : null,
                    IsSharedGroupStart = i == 1, IsSharedGroupEnd = i == 4
                };
            var rows = new TrackHeaderRows(Enumerable.Repeat("Track", count + 1).ToArray(),
                Enumerable.Repeat("Instrument", count + 1).ToArray(), [], [], lanes);
            var layout = new TrackHeaderLayout();
            layout.Update(rows, 56);
            Assert.Equal((1, 5), layout.GroupAt(3));
            Assert.Equal(default, layout.GroupAt(5));
            long cold = Stopwatch.GetTimestamp();
            var headers = new SegmentTrackHeaders { Rows = rows, OwnerTrack = new(1), SelectedTrack = new(2) };
            headers.Resources.MergedDictionaries.Add(TrackIcons());
            SetHeaderTestDpi(headers, scale);
            headers.Measure(new Size(215, 174));
            headers.Arrange(new Rect(0, 0, 215, 174));
            headers.UpdateLayout();
            output.WriteLine($"TRACK initial layout {count}: {Stopwatch.GetElapsedTime(cold).TotalMilliseconds:F3} ms");
            Assert.Equal(2, headers.Page);
            Assert.Equal(count - 1, headers.Maximum);
            Assert.Equal(Part.None, headers.HitAt(new(100, 20)).Part);
            Assert.Equal(Part.None, headers.HitAt(new(200, 50)).Part);
            Assert.Equal(Part.None, headers.HitAt(new(200, 100)).Part);
            Assert.Equal(Part.Source, headers.HitAt(new(200, 166)).Part);
            Assert.Equal(Part.Brace, headers.HitAt(new(5, 100)).Part);
            Assert.Equal(Part.Monitoring, headers.HitAt(new(177, 100)).Part);
            Assert.Equal(Part.Chip, headers.HitAt(new(52, 124)).Part);
            headers.MovePointer(new(52, 124));
            Assert.Same(Cursors.Hand, headers.Cursor);
            headers.MovePointer(new(150, 100)); // mute
            Assert.Same(Cursors.Arrow, headers.Cursor);
            headers.MovePointer(new(200, 166)); // onion toggle
            Assert.Same(Cursors.Hand, headers.Cursor);
            headers.MovePointer(new(177, 100)); // solo
            Assert.Same(Cursors.Arrow, headers.Cursor);
            Point body = new(74, 100);
            Assert.Equal(Part.Body, headers.HitAt(body).Part);
            List<TrackHeaderAction> actions = [];
            headers.Requested += (_, request) => actions.Add(request.Action);
            void Click(Point at, int clicks = 1, bool right = false)
            {
                headers.BeginPress(at, clicks, right);
                headers.EndPress(at, right);
            }
            Click(body); Click(body, 2); Click(body, right: true);
            headers.BeginPress(body, 2);
            headers.MovePointer(new(130, 100));
            headers.EndPress(body, false);
            Click(new(5, 100), 2); Click(new(177, 100), 2); Click(new(52, 124), 2);
            Click(new(200, 166));
            Click(new(130, 100));
            Assert.Equal([TrackHeaderAction.Toggle, TrackHeaderAction.Navigate, TrackHeaderAction.Select,
                TrackHeaderAction.Group, TrackHeaderAction.Solo, TrackHeaderAction.OpenChip, TrackHeaderAction.ToggleSource,
                TrackHeaderAction.Properties], actions);
            headers.BeginPress(body, 1);
            headers.Scroll(-60);
            Assert.Equal(0, headers.ScrollPosition);
            headers.Scroll(-60);
            headers.EndPress(body, false);
            Assert.Equal(8, actions.Count);
            Assert.Equal(1, headers.ScrollPosition);
            Assert.Equal(2, headers.HitAt(body).Lane);
            headers.OwnerTrack = new(count);
            Assert.Equal(headers.Maximum, headers.ScrollPosition);
            headers.Scroll(-120);
            Assert.Equal(count, headers.HitAt(body).Lane);
            Assert.Equal(Part.Empty, headers.HitAt(new(50, 160)).Part);
            Click(new(50, 160));
            Assert.Equal(TrackHeaderAction.Clear, actions.Last());
            headers.Measure(new Size(215, 194));
            headers.Arrange(new Rect(0, 0, 215, 194));
            headers.ScrollPosition = headers.Maximum;
            Assert.Equal(Part.Empty, headers.HitAt(new(50, 180)).Part);
            headers.Measure(new Size(215, 174));
            headers.Arrange(new Rect(0, 0, 215, 174));
            headers.ScrollPosition = 2;
            headers.Sources = new([new(3)], new HashSet<MidoraId> { new(2) }, true, "Previous");
            headers.UpdateLayout();
            var pixels = new RenderTargetBitmap((int)Math.Ceiling(scale * 215), (int)Math.Ceiling(scale * 174),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            pixels.Render(headers);
            // In the partial group, keep the real center of the brace. The
            // active-source dot and the saved manual toggle belong to different rows.
            Color Pixel(int x, int y)
            {
                byte[] data = new byte[4];
                pixels.CopyPixels(new Int32Rect((int)(x * scale), (int)(y * scale), 1, 1), data, 4, 0);
                return Color.FromArgb(data[3], data[2], data[1], data[0]);
            }
            var shown = Pixel(210, 51);
            int redPixels = 0;
            for (int y = 108; y < 124; y++)
                for (int x = 192; x < 208; x++)
                    if (Pixel(x, y) is { R: > 100 } c && c.R > c.B) redPixels++;
            Assert.True(redPixels > 10);
            Assert.True(shown.G > shown.R && shown.G > 120);
            var owner = new MidoraId(2);
            headers.OwnerTrack = owner;
            headers.UpdateLayout();
            pixels.Clear();
            pixels.Render(headers);
            int bluePixels = 0;
            for (int y = 50; y < 70; y++)
                for (int x = 190; x < 210; x++)
                    if (Pixel(x, y) is { B: > 100 } c && c.B > c.R) bluePixels++;
            Assert.InRange(bluePixels, 100, 240);
            Assert.True(Pixel(200, 60).B < 100); // The center of EyeCircleFilled is cut out.
            for (int round = 0; round < 3; round++)
            {
                var start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                double longest = 0;
                for (int i = 0; i < 64; i++)
                {
                    long frame = Stopwatch.GetTimestamp();
                    headers.Scroll(i % 2 == 0 ? -120 : 120);
                    headers.UpdateLayout();
                    pixels.Render(headers);
                    longest = Math.Max(longest, Stopwatch.GetElapsedTime(frame).TotalMilliseconds);
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                output.WriteLine($"TRACK scroll {count}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds/64:F3} ms, {longest:F3} max, {bytes/64} B");
                start = Stopwatch.GetTimestamp();
                before = GC.GetAllocatedBytesForCurrentThread();
                int checksum = 0;
                for (int i = 0; i < 2000; i++)
                    checksum += headers.HitAt(new(74, 32 + i % 142)).Lane;
                bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                output.WriteLine($"TRACK hit {count}: {Stopwatch.GetElapsedTime(start).TotalMicroseconds/2000:F3} us, {bytes/2000} B");
                Assert.True(checksum > 0);
            }
            Assert.Null(PresentationSource.FromVisual(headers));
            Assert.Equal(0, VisualTreeHelper.GetChildrenCount(headers));
        });
    }

    [Fact]
    public void TrackHeadersZoomIndependentlyWithCtrlAndClampScrollAtBothLimits() => RunOnSta(() =>
    {
        var pane = new SegmentTrackHeaders { Rows = DropRows() };
        pane.Measure(new Size(215, 300));
        pane.Arrange(new Rect(0, 0, 215, 300));
        pane.UpdateLayout();
        Assert.Equal(4, pane.Page);
        pane.HandleWheel(-120, ModifierKeys.None);
        Assert.Equal(1, pane.ScrollPosition);
        pane.HandleWheel(120, ModifierKeys.Control);
        Assert.Equal(64.4, pane.RowHeight, 6);
        Assert.Equal(1, pane.ScrollPosition);
        Assert.Equal(1, pane.HitAt(new(74, 96)).Lane);
        pane.AdjustVerticalZoom(false);
        Assert.Equal(56, pane.RowHeight, 6);
        for (int i = 0; i < 20; i++) pane.HandleWheel(120, ModifierKeys.Control);
        Assert.Equal(112, pane.RowHeight);
        Assert.Equal(2, pane.Page);
        Assert.Equal(Part.None, pane.HitAt(new(200, 36)).Part);
        Assert.Equal(Part.Source, pane.HitAt(new(200, 88)).Part);
        pane.ScrollPosition = pane.Maximum;
        for (int i = 0; i < 20; i++) pane.HandleWheel(-120, ModifierKeys.Control);
        Assert.Equal(28, pane.RowHeight);
        Assert.Equal(9, pane.Page);
        Assert.Equal(3, pane.Maximum);
        Assert.Equal(pane.Maximum, pane.ScrollPosition);
        Assert.Equal(10, pane.HitAt(new(74, 32 + 28 * 7 + 1)).Lane);
        Assert.Equal(Part.Empty, pane.HitAt(new(74, 290)).Part);
    });

    [Theory]
    [InlineData(1d)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2d)]
    public void ArrangementOverviewExtendsOnlyTheHeadersAndKeepsLastTrackReachable(double scale) => RunOnSta(() =>
    {
        var rows = DropRows();
        var timeline = new TimelineSurface
        {
            SurfaceMode = TimelineSurfaceMode.Arrangement, LaneHeight = 56, TickSpan = 100,
            LaneHeaderWidthOverride = 255, HeaderSeparatorWidth = 5, ArrangementBodyHeight = 144,
            SelectedArrangementTrackId = new MidoraId(2),
            Snapshot = new(1, "headers", [], rows.LaneLabels, arrangementLanes: rows.ArrangementLanes)
        };
        timeline.Resources["Brush.Red.Subtle"] = Brushes.Magenta;
        SetHeaderTestDpi(timeline, scale);
        timeline.Measure(new Size(700, 167));
        timeline.Arrange(new Rect(0, 0, 700, 167));
        timeline.UpdateLayout();

        // The first two rows exactly fill the time area; only header 2 extends into the footer.
        Assert.Equal(2, timeline.VisibleLaneCount);
        Assert.True(timeline.TryGetArrangementLaneHeader(new(40, 150), out int lane));
        Assert.Equal(2, lane);
        Assert.True(timeline.TryGetArrangementTrackInsertionIndex(new(40, 146), out int index));
        Assert.Equal(1, index);
        Assert.False(timeline.TryGetArrangementLaneAt(new(252, 150), out _));
        Assert.True(timeline.TryGetArrangementLaneAt(new(260, 143), out lane));
        Assert.Equal(1, lane);
        var footer = new Point(260, 146);
        Assert.False(timeline.TryGetArrangementLaneAt(footer, out _));
        Assert.False(timeline.TryGetArrangementTrackInsertionIndex(footer, out _));
        Assert.False(timeline.TryGetNavigationTick(footer, out _));
        Assert.False(timeline.IsArrangementEmptyBackground(footer));

        int width = (int)(700 * scale);
        var image = new RenderTargetBitmap(width, (int)(167 * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(timeline);
        var row = new int[width];
        image.CopyPixels(new Int32Rect(0, (int)(154 * scale), width, 1), row, width * 4, 0);
        Assert.Equal(0xFF00FF, row[(int)(150 * scale)] & 0xFFFFFF);
        Assert.Equal(0, row[(int)(280 * scale)]);

        // One full row fits on the right, two on the left. Scrolling must expose the last full body row.
        timeline.ArrangementBodyHeight = 133;
        Assert.Equal(1, timeline.VisibleLaneCount);
        Assert.Equal(10, timeline.MaximumFirstLane);
        timeline.FirstLane = timeline.MaximumFirstLane;
        Assert.True(timeline.TryGetArrangementLaneAt(new(260, 87), out lane));
        Assert.Equal(10, lane);
        Assert.True(timeline.IsArrangementEmptyBackground(new(40, 150)));
    });

    [Theory]
    [InlineData(1d)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2d)]
    public void ArrangementAndTracksUseSoftGlyphsAndOnePixelMonitorBorders(double scale) => RunOnSta(() =>
    {
        var rows = DropRows();
        var monitor = new TimelineLaneState[rows.LaneLabels.Count];
        monitor[1] = TimelineLaneState.Muted | TimelineLaneState.Solo;
        var timeline = new TimelineSurface
        {
            SurfaceMode = TimelineSurfaceMode.Arrangement, LaneHeight = 56, TickSpan = 100,
            LaneHeaderWidthOverride = 255, HeaderSeparatorWidth = 5, Monitoring = monitor,
            Snapshot = new(1, "trackHeaders", [], rows.LaneLabels, arrangementLanes: rows.ArrangementLanes)
        };
        var pane = new SegmentTrackHeaders { Rows = rows, Monitoring = monitor };
        var icons = TrackIcons();
        foreach (string key in new[] { "Fluent.Eye16Regular", "Fluent.EyeOff16Regular", "Fluent.EyeCircle16Filled" })
            Assert.False(Assert.IsAssignableFrom<Geometry>(icons[key]).Bounds.IsEmpty);
        foreach (var host in new FrameworkElement[] { pane, timeline })
        {
            host.Resources.MergedDictionaries.Add(icons);
            // A filled design canvas makes the settings icon size measurable independently of
            // the Fluent path's own margins. At other DPIs exercise the real curved glyph.
            if (scale == 1)
                host.Resources["Fluent.Settings20Regular"] = new RectangleGeometry(new Rect(0, 0, 20, 20));
            host.Resources["Brush.Text.Tertiary"] = Brushes.White;
            host.Resources["Brush.Red"] = Brushes.Red;
            host.Resources["Brush.Success"] = Brushes.Lime;
            SetHeaderTestDpi(host, scale);
            host.Measure(new Size(host == pane ? 280 : 700, 580));
            host.Arrange(new Rect(0, 0, host == pane ? 280 : 700, 580));
            host.UpdateLayout();
            int width = (int)(280 * scale), height = (int)(580 * scale);
            var image = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(host);
            var data = new int[width * height];
            image.CopyPixels(data, width * 4, 0);
            int Pixel(int x, int y) => data[width * y + x] & 0xFFFFFF;
            int Px(int dip) => (int)Math.Round(scale * dip);

            if (scale == 1)
            {
                foreach (int center in new[] { 116, 508 }) // Logical and MIDI.
                    for (int offset = -10; offset < 10; offset++)
                    {
                        bool inside = offset is >= -8 and < 8;
                        Assert.Equal(inside, Pixel(200 + offset, center) == 0xffffff);
                        Assert.Equal(inside, Pixel(200, center + offset) == 0xffffff);
                    }
            }

            // Wrench, music note and MIDI. Hard edges have no intermediate white coverage.
            foreach (int lane in new[] { 0, 1, 8 })
            {
                int partial = 0;
                int center = 32 + 56 * lane + 28;
                for (int y = Px(center - 10); y < Px(center + 10); y++)
                    for (int x = Px(5); x < Px(25); x++)
                        if ((Pixel(x, y) & 255) is > 32 and < 240) partial++;
                Assert.True(partial > 8, $"{host} {scale} lane {lane} antialiasing: {partial}");
            }
            foreach (var (left, color) in new[] { (211, 0xff0000), (230, 0x00ff00) })
            {
                int x = Px(left), y = Px(108);
                Assert.Equal(color, Pixel(x, y + 3));
                Assert.Equal(color, Pixel(x + 3, y));
                Assert.NotEqual(color, Pixel(x + 1, y + 3));
                Assert.NotEqual(color, Pixel(x + 3, y + 1));
            }
            Assert.Equal(Pixel(Px(135), Px(87) - 1), Pixel(Px(135), Px(88) - 1));
            Assert.Equal(Pixel(Px(135), Px(88) - 1), Pixel(Px(135), Px(88)));
            host.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, host));
        }
    });

    private static ResourceDictionary TrackIcons() =>
        (ResourceDictionary)System.Windows.Application.LoadComponent(
            new Uri("/Midora.Desktop.Presentation;component/Themes/FluentSystemIcons.xaml", UriKind.Relative));
}
