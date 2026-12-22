using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

public sealed partial class TimelineA3GestureTests
{
    [Theory]
    [InlineData(TimelineSurfaceMode.Arrangement, true)]
    [InlineData(TimelineSurfaceMode.PianoRoll, true)]
    [InlineData(TimelineSurfaceMode.Conductor, true)]
    [InlineData(TimelineSurfaceMode.PianoRoll, false)]
    [InlineData(TimelineSurfaceMode.EventLanes, false)]
    [InlineData(TimelineSurfaceMode.Velocity, false)]
    [InlineData(TimelineSurfaceMode.SegmentStrip, false)]
    public void TimeRangePixelsStayInsideTheLowerBandAtEveryDpi(TimelineSurfaceMode mode, bool enabled) => Sta(() =>
    {
        var s = Surface(mode, TimelineToolMode.Select);
        s.IsTimeRangeSelectionEnabled = enabled;
        try
        {
            int ruler = mode == TimelineSurfaceMode.Arrangement ? 32 : 24;
            foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
            {
                int width = (int)(s.ActualWidth * scale);
                int height = (int)(s.ActualHeight * scale);
                uint[] Pixels()
                {
                    s.InvalidateVisual();
                    s.UpdateLayout();
                    RenderTargetBitmap image = new(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    image.Render(s);
                    uint[] pixels = new uint[width * height];
                    image.CopyPixels(pixels, width * 4, 0);
                    return pixels;
                }
                s.TimeRangeStartTick = s.TimeRangeEndTick = null;
                var before = Pixels();
                s.TimeRangeStartTick = 123;
                s.TimeRangeEndTick = 300;
                var after = Pixels();
                int differences = 0;
                for (int i = 0; i < after.Length; ++i)
                {
                    if (before[i] == after[i]) continue;
                    ++differences;
                    Assert.InRange(i / width, (int)((ruler - 8) * scale), (int)(ruler * scale) - 1);
                    Assert.True(i % width >= (int)(s.LaneHeaderWidth * scale));
                }
                Assert.Equal(enabled, differences > 0);
            }
        }
        finally { Unload(s); }
    });

    [Fact]
    public void TimeRangeGripDoesNotPaintOverArrangementBarNumbers() => Sta(() =>
    {
        var s = Surface(TimelineSurfaceMode.Arrangement, TimelineToolMode.Select);
        try
        {
            s.TimeSignatureMap = new(96, [new ProjectTimeSignaturePoint(new(1), 0, 4, 4)]);
            s.DisplayGridUsesBars = true;
            s.TickSpan = 768;
            s.Measure(new Size(768 + s.LaneHeaderWidth, 280));
            s.Arrange(new Rect(0, 0, 768 + s.LaneHeaderWidth, 280));
            // Put the left grip directly under the lower half of the digit 2.
            uint[] ReadNumber()
            {
                s.InvalidateVisual();
                s.UpdateLayout();
                var image = new RenderTargetBitmap((int)s.ActualWidth, 280, 96, 96, PixelFormats.Pbgra32);
                image.Render(s);
                uint[] pixels = new uint[49];
                image.CopyPixels(new((int)s.LaneHeaderWidth + 389, 24, 7, 7), pixels, 28, 0);
                return pixels;
            }
            var before = ReadNumber();
            s.TimeRangeStartTick = 392;
            s.TimeRangeEndTick = 500;
            var after = ReadNumber();
            int ink = 0;
            for (int i = 0; i < before.Length; ++i)
            {
                if ((before[i] >> 16 & 255) < 140) continue;
                ink++;
                Assert.True((after[i] >> 16 & 255) >= 140);
            }
            Assert.True(ink > 0);
            Assert.False(before.SequenceEqual(after));
        }
        finally { Unload(s); }
    });

    [Fact]
    public void TimeRangeIsHalfOpenSnapsDeltaNotEndpointsAndClampsTheWholeRange()
    {
        TimeRangeEdit move = new(TimeRangePart.Body, new(49, 151), new(96, false, null), 1000);
        Assert.Equal(new TickRange(145, 247), move.Adjust(48));
        Assert.Equal(move.Original, move.Adjust(-48));
        Assert.Equal(new TickRange(0, 102), move.Adjust(-49));
        Assert.Equal(new TickRange(long.MaxValue - 102, long.MaxValue), move.Adjust(long.MaxValue));
        Assert.Equal(new TickRange(0, 102), move.Adjust(long.MinValue));
        TimeRangeEdit left = move with { Part = TimeRangePart.Start };
        TimeRangeEdit right = move with { Part = TimeRangePart.End };
        Assert.Equal(new TickRange(145, 151), left.Adjust(80));
        Assert.Equal(new TickRange(150, 151), left.Adjust(196));
        Assert.Equal(new TickRange(49, 50), right.Adjust(long.MinValue));
        Assert.Equal(new TickRange(49, 55), right.Adjust(-96));
        Assert.Equal(new TickRange(96, 288), move.Create(278, 88));
        Assert.Equal(move.Create(278, 88), move.Create(88, 278));
        Assert.Equal(new TickRange(96, 97), move.Create(88, 92));
        ProjectTimeSignatureMap map = new(96, [new ProjectTimeSignaturePoint(new(1), 0, 4, 4), new(new(2), 384, 3, 4)]);
        TimeRangeEdit bars = move with { Grid = new(1, true, map), ProjectOffset = 384 };
        Assert.Equal(new TickRange(337, 439), bars.Adjust(155));
        Assert.Equal(move.Original, (bars with { ProjectOffset = 0 }).Adjust(155));
        Assert.Equal(new TickRange(84, 372), (bars with { ProjectOffset = 300 }).Create(100, 380));
    }

    [Fact]
    public void TimeRangeBandClipsEndpointsAndSeparatesEvenASingleTick()
    {
        var view = new TimelineViewport(100, 1000100, 0, 1, 400, 200, 8);
        Assert.Null(TimeRangeBand.Project(new(0, 100), view, 52, 24));
        Assert.Null(TimeRangeBand.Project(new(view.EndTick, long.MaxValue), view, 52, 24));
        foreach (double width in new[] { 1.2, 11.9, 28.0, 400.0 })
        foreach (long tick in new[] { 100, 500100, 1000099 })
        {
            var band = TimeRangeBand.Project(new(tick, tick + 1), view with { Width = width }, 52, 24)!.Value;
            foreach (var (bounds, part) in new[] { (band.Start, TimeRangePart.Start), (band.Body, TimeRangePart.Body), (band.End, TimeRangePart.End) })
            {
                Assert.InRange(bounds.Left, 52, 52 + width);
                Assert.True(bounds.Right <= 52 + width + 1e-10 && bounds.Width > 0);
                double x = bounds.Left + bounds.Width / 2;
                Assert.Equal(part, band.Hit(new(x, 19)));
                Assert.Equal(TimeRangePart.Create, band.Hit(new(x, 15)));
                Assert.Equal(TimeRangePart.Create, band.Hit(new(x, 24)));
            }
        }
        var one = TimeRangeBand.Project(new(0, 104), view, 52, 24)!.Value;
        Assert.True(one.Start.IsEmpty);
        Assert.Equal(TimeRangePart.Body, one.Hit(new(53, 19)));
        var other = TimeRangeBand.Project(new(1000099, long.MaxValue), view, 52, 24)!.Value;
        Assert.True(other.End.IsEmpty);
        Assert.Equal(TimeRangePart.Body, other.Hit(new(451, 19)));
        var both = TimeRangeBand.Project(new(0, long.MaxValue), view, 52, 24)!.Value;
        Assert.True(both.Start.IsEmpty && both.End.IsEmpty);
        Assert.Equal(400, both.Body.Width);
    }

    [Theory]
    [InlineData(TimelineSurfaceMode.Arrangement)]
    [InlineData(TimelineSurfaceMode.PianoRoll)]
    [InlineData(TimelineSurfaceMode.Conductor)]
    public void TimeRangeDragsCommitOnlyOnReleaseAndKeepRulerNavigation(TimelineSurfaceMode mode) => Sta(() =>
    {
        var s = Surface(mode, TimelineToolMode.Draw);
        s.Measure(new(s.LaneHeaderWidth + 400, 280));
        s.Arrange(new(0, 0, s.LaneHeaderWidth + 400, 280));
        var selection = new TimelineSelectionSnapshot(1, [new MidoraId(1)], new MidoraId(1));
        s.SelectionSnapshot = selection;
        s.CanEdit = false; // Playing permits navigation even while music edits are locked.
        s.EditCursorTick = 93;
        s.PlaybackCursorTick = 129;
        s.TimeRangeStartTick = 55;
        s.TimeRangeEndTick = 184;
        s.OperationStepTicks = 16;
        double y = mode == TimelineSurfaceMode.Arrangement ? 28 : 20;
        List<TickRange> ranges = [];
        List<(long, bool)> clicks = [];
        s.TimeRangeSelected += (_, a) => ranges.Add(new(a.StartTick, a.EndTick));
        s.RulerClicked += (_, a) => clicks.Add((a.Tick, a.IsEditCursor));
        void At(string method, long x, double? height = null, ModifierKeys keys = ModifierKeys.None)
        {
            Set(s, "_replayingConductorPosition", new Point(s.LaneHeaderWidth + x, height ?? y));
            Set(s, "_replayingConductorModifiers", keys);
            Invoke(s, "HandleTimelineMouse" + method, MouseArgs(MouseButton.Left));
        }
        try
        {
            foreach (long tick in new[] { 55, 184 })
            {
                foreach (bool ctrl in new[] { false, true })
                {
                    At("Down", tick, 3, ctrl ? ModifierKeys.Control : ModifierKeys.None);
                    At("Up", tick, 3);
                    Assert.Equal((tick == 55 ? 48L : 176L, ctrl), Assert.Single(clicks));
                    clicks.Clear();
                }
            }
            At("Down", 55, keys: ModifierKeys.Control);
            At("Move", 94);
            At("Up", 55);
            Assert.Empty(clicks);
            Assert.Empty(ranges);
            foreach (var (tick, expected, cursor) in new[]
            {
                (55, new TickRange(87, 184), Cursors.SizeWE), (184, new TickRange(55, 216), Cursors.SizeWE),
                (95, new TickRange(87, 216), Cursors.SizeAll), (230, new TickRange(224, 256), Cursors.Arrow)
            })
            {
                At("Move", tick);
                Assert.Same(cursor, s.Cursor);
                At("Down", tick);
                At("Move", tick + 17);
                Assert.Empty(ranges);
                Assert.Equal(55, s.TimeRangeStartTick);
                Assert.Equal(184, s.TimeRangeEndTick);
                s.OperationStepTicks = 64;
                At("Up", tick + 33);
                Assert.Equal(expected, Assert.Single(ranges));
                Assert.Empty(clicks);
                ranges.Clear();
                s.OperationStepTicks = 16;
            }
            At("Down", 184);
            At("Up", 104);
            Assert.Equal(new TickRange(55, 104), Assert.Single(ranges));
            ranges.Clear();
            At("Down", 95);
            At("Move", 164);
            At("Up", 95);
            At("Down", 258);
            At("Move", 382);
            At("Up", 257);
            Assert.Empty(ranges);
            Assert.Empty(clicks);
            Assert.Same(selection, s.SelectionSnapshot);
            Assert.Equal(93, s.EditCursorTick);
            Assert.Equal(129, s.PlaybackCursorTick);
        }
        finally { Unload(s); }
    });

    private sealed class RangeKeySource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    [Fact]
    public void TimeRangeCancelAndReplacementDiscardPreviewWithoutPublishing() => Sta(() =>
    {
        var s = Surface(TimelineSurfaceMode.PianoRoll, TimelineToolMode.Select);
        int commits = 0, clicks = 0;
        s.TimeRangeSelected += (_, _) => commits++;
        s.RulerClicked += (_, _) => clicks++;
        try
        {
            foreach (Action cancel in new Action[]
            {
                () => Invoke(s, "OnKeyDown", new KeyEventArgs(Keyboard.PrimaryDevice, new RangeKeySource(), 0, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent }),
                () => Invoke(s, "OnLostMouseCapture", new MouseEventArgs(Mouse.PrimaryDevice, 0)
                    { RoutedEvent = Mouse.LostMouseCaptureEvent }),
                () => s.Snapshot = new(12, "changed", []),
                () => s.DataContext = new object(),
                () => s.ProjectTickOffset = 256,
                () => s.StartTick = 3,
                () => s.TickSpan = 425,
                () => s.IsEnabled = false,
                () => s.TimeRangeEndTick = 255,
                () => s.IsTimeRangeSelectionEnabled = false,
                () => Unload(s)
            })
            {
                s.IsEnabled = true;
                s.IsTimeRangeSelectionEnabled = true;
                s.TimeRangeStartTick = 110;
                s.TimeRangeEndTick = 220;
                Set(s, "_replayingConductorPosition", new Point(162, 19));
                Set(s, "_replayingConductorModifiers", ModifierKeys.None);
                Invoke(s, "HandleTimelineMouseDown", MouseArgs(MouseButton.Left));
                Set(s, "_replayingConductorPosition", new Point(222, 19));
                Invoke(s, "HandleTimelineMouseMove", MouseArgs(MouseButton.Left));
                Assert.NotNull(Field(s, "_rulerDrag"));
                cancel();
                Assert.Null(Field(s, "_rulerDrag"));
                Invoke(s, "HandleTimelineMouseUp", MouseArgs(MouseButton.Left));
                Assert.Equal(0, commits);
                Assert.Equal(0, clicks);
                Assert.Equal(110, s.TimeRangeStartTick);
            }
        }
        finally { Unload(s); }
    });

    [Fact]
    public void TimeRangePreviewRepaintsOnlyWhenTheSnappedRangeChanges() => Sta(() =>
    {
        var s = Surface(TimelineSurfaceMode.PianoRoll, TimelineToolMode.Select);
        s.OperationStepTicks = 96;
        s.TimeRangeStartTick = 50;
        s.TimeRangeEndTick = 200;
        void At(string action, long x)
        {
            Set(s, "_replayingConductorPosition", new Point(s.LaneHeaderWidth + x, 19));
            Invoke(s, "HandleTimelineMouse" + action, MouseArgs(MouseButton.Left));
        }
        try
        {
            Set(s, "_replayingConductorModifiers", ModifierKeys.None);
            At("Down", 130);
            Render(s);
            Assert.True(s.IsArrangeValid);
            At("Move", 141);
            Assert.True(s.IsArrangeValid);
            At("Move", 182);
            Assert.False(s.IsArrangeValid);
            Render(s);
            At("Move", 188);
            Assert.True(s.IsArrangeValid);
            At("Move", 130);
            Assert.False(s.IsArrangeValid);
            At("Up", 130);
        }
        finally { Unload(s); }
    });

    [Fact]
    public void TimeRangeBoundsAreStableAcrossInt64WithoutPerMoveAllocation()
    {
        var random = new Random(1406);
        for (int i = 0; i < 5000; i++)
        {
            long start = i % 3 == 0 ? 0 : random.NextInt64(long.MaxValue - 1);
            long end = i % 3 == 1 ? long.MaxValue : random.NextInt64(start + 1, long.MaxValue);
            long delta = (i % 7) switch
            {
                0 => long.MaxValue, 1 => long.MinValue,
                _ => random.NextInt64(long.MinValue, long.MaxValue)
            };
            long step = random.Next(1, 4800);
            // Independent integer reference: round to nearest, ties toward +infinity.
            Int128 shifted = (Int128)delta + step / 2;
            Int128 snapped = (shifted < 0 ? shifted - step + 1 : shifted) / step * step;
            TimeRangeEdit edit = new(TimeRangePart.Body, new(start, end), new(step, false, null), -start);
            long moved = (long)Int128.Clamp(start + snapped, 0, long.MaxValue - (end - start));
            Assert.Equal(new TickRange(moved, checked(moved + (end - start))), edit.Adjust(delta));
            Assert.Equal(new TickRange((long)Int128.Clamp(start + snapped, 0, end - 1), end),
                (edit with { Part = TimeRangePart.Start }).Adjust(delta));
            Assert.Equal(new TickRange(start, (long)Int128.Clamp(end + snapped, start + 1, long.MaxValue)),
                (edit with { Part = TimeRangePart.End }).Adjust(delta));
        }
        TimeRangeEdit range = new(TimeRangePart.Body, new(80, 600), new(96, false, null), -35);
        long sum = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        long time = Stopwatch.GetTimestamp();
        for (int i = 0; i < 1_000_000; i++)
            sum += range.Adjust(i % 2000 - 1000).StartTick;
        var elapsed = Stopwatch.GetElapsedTime(time);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(sum > 0);
        Assert.Equal(0, allocated);
        output.WriteLine($"W6c · 1M range adjustments: {elapsed.TotalMilliseconds:F2} ms, {allocated} bytes");
    }

    [Fact]
    public void TimeRangeCapDoesNotTakeTheSegmentEndOrSeekChannel() => Sta(() =>
    {
        var s = Surface(TimelineSurfaceMode.PianoRoll, TimelineToolMode.Draw);
        s.SegmentEditing = new(1, new(77), false, new(new(1), 900, 20, 200, 1110));
        s.RangeStartTick = 20;
        s.RangeEndTick = 220;
        s.TimeRangeStartTick = 100;
        s.TimeRangeEndTick = 220;
        var view = new TimelineViewport(0, 400, 0, 128, 400, 256, 8);
        var cap = s.SegmentHandleBounds(view);
        var band = TimeRangeBand.Project(new(100, 220), view, 52, 24)!.Value;
        try
        {
            Assert.True(cap.Bottom < band.End.Top);
            Assert.True(cap.Contains(new Point(272, 11)));
            Assert.False(cap.Contains(new Point(272, 4)));
            Assert.Equal(TimeRangePart.Create, band.Hit(new(272, 4)));
            Assert.Equal(TimeRangePart.End, band.Hit(new(272, 19)));
            Assert.False(s.StartLocalSegmentEnd(new(272, 19), view));
            Assert.True(s.StartLocalSegmentEnd(new(272, 11), view));
        }
        finally { Unload(s); }
    });
}
