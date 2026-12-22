using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Xunit;

namespace Midora.Desktop.Presentation.Tests;

public sealed partial class TimelineRenderingTests
{
    [Fact]
    public void OverviewThumbKeepsBothResizeZonesAndTheMiddleEvenAtMinimumWidth()
    {
        var normal = new OverviewLayout(new(200, 400), 1000, 500, 22);
        Assert.Equal(new Rect(100, 2, 200, 18), normal.Thumb);
        Assert.Equal(new OverviewWindow(250, 350), normal.Drag(OverviewPart.Left, 103, 128));
        Assert.Equal(new OverviewWindow(200, 450), normal.Drag(OverviewPart.Right, 298, 323));
        Assert.Equal(new OverviewWindow(200, 800), normal.Drag(OverviewPart.Right, 298, 1000));
        Assert.Equal(new OverviewWindow(584, 16), normal.Drag(OverviewPart.Left, 100, 9999));
        Assert.Equal(new OverviewWindow(300, 400), normal.Drag(OverviewPart.Body, 210, 260));
        Assert.Equal(new OverviewWindow(600, 400), normal.Drag(OverviewPart.Track, 490, 490));
        var tiny = new OverviewLayout(new(50_000, 20), 100_000, 1000, 22);
        var left = tiny.Thumb.Left;
        Assert.Equal(18, tiny.Thumb.Width);
        Assert.Equal(OverviewPart.Left, tiny.Hit(new(left + 4, 10)));
        Assert.Equal(OverviewPart.Right, tiny.Hit(new(left + 14, 10)));
        Assert.Equal(OverviewPart.Body, tiny.Hit(new(left + 5, 10)));
        Assert.Equal(OverviewPart.Body, tiny.Hit(new(left + 13, 10)));
        Assert.Equal(OverviewPart.Track, tiny.Hit(new(left - 1, 10)));
        Assert.Equal(new OverviewWindow(49900, 120), tiny.Drag(OverviewPart.Left, left + 4, left + 3));
        Assert.Equal(new OverviewWindow(50000, 120), tiny.Drag(OverviewPart.Right, left + 14, left + 15));
        Assert.Equal(new OverviewWindow(0, 20), tiny.Drag(OverviewPart.Body, left + 8, -10));
        Assert.Equal(new OverviewWindow(99980, 20), tiny.Drag(OverviewPart.Body, left + 8, 1100));
        var full = new OverviewLayout(new(0, 16), 12, 400, 22);
        Assert.Equal(OverviewPart.None, full.Hit(new(3, 11)));
        Assert.Equal(OverviewPart.None, full.Hit(new(397, 11)));
        Assert.Equal(OverviewPart.None, full.Hit(new(200, 11)));
    }

    [Fact]
    public void OverviewFrozenWindowIsReversibleAcrossTheInt64AxisWithoutPerMoveAllocation()
    {
        var random = new Random(1117);
        for (int i = 0; i < 5000; i++)
        {
            long extent = (i % 3) switch { 0 => long.MaxValue, 1 => random.NextInt64(100, 1L << 58), _ => 10000 };
            long span = random.NextInt64(16, Math.Min(extent, 1L << 50));
            long start = i % 4 == 0 ? extent - span : random.NextInt64(0, extent - span);
            var layout = new OverviewLayout(new(start, span), extent, 937.5, 22);
            var left = layout.Thumb.Left + 2;
            var right = layout.Thumb.Right - 2;
            foreach (var part in new[] { OverviewPart.Left, OverviewPart.Body, OverviewPart.Right })
            {
                double x = part == OverviewPart.Left ? left : part == OverviewPart.Right ? right : (left + right) / 2;
                double dx = random.NextDouble() * 2100 - 1050;
                var next = layout.Drag(part, x, x + dx);
                Assert.InRange(next.Start, 0, extent - next.Span);
                Assert.InRange(next.Span, 16, 1L << 50);
                if (part == OverviewPart.Left) Assert.Equal(start + span, checked(next.Start + next.Span));
                if (part == OverviewPart.Right) Assert.Equal(start, next.Start);
                if (part == OverviewPart.Body) Assert.Equal(span, next.Span);
                Assert.Equal(layout.Original, layout.Drag(part, x, x));
            }
        }
        var frozen = new OverviewLayout(new(780_150, 1000), 1_000_000, 1400, 22);
        long checksum = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        long time = Stopwatch.GetTimestamp();
        for (int i = 0; i < 1_000_000; i++)
            checksum += frozen.Drag((i & 1) == 0 ? OverviewPart.Left : OverviewPart.Right, 1100, i % 1400).Span;
        var elapsed = Stopwatch.GetElapsedTime(time);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(checksum > 0);
        Assert.Equal(0, bytes);
        output.WriteLine($"W6b · 1M frozen edge calculations: {elapsed.TotalMilliseconds:F2} ms, {bytes} bytes");
    }

    [Fact]
    public void OverviewWiderThanMusicKeepsItsRightGripAtReleaseUntilTheSourceChanges() => RunOnSta(() =>
    {
        var surface = new TimelineOverviewSurface { ExtentEndTick = 100, TickSpan = 1000 };
        surface.Measure(new Size(1000, 22));
        surface.Arrange(new Rect(0, 0, 1000, 22));
        Assert.True(surface.BeginNavigation(new(997, 10)));
        surface.UpdateNavigation(597);
        surface.FinishNavigation(true);
        Assert.Equal(600, surface.TickSpan);
        Assert.True(surface.BeginNavigation(new(597, 10)));
        Assert.Same(Cursors.SizeWE, surface.Cursor);
        surface.UpdateNavigation(997);
        Assert.Equal(1000, surface.TickSpan);
        surface.CancelNavigation();
        Assert.Equal(600, surface.TickSpan);
        Assert.True(surface.BeginNavigation(new(597, 10)));
        Assert.Same(Cursors.SizeWE, surface.Cursor);
        surface.DataContext = new object();
        Assert.False(surface.IsNavigating);
        Assert.False(surface.BeginNavigation(new(597, 10)));
        Assert.True(surface.BeginNavigation(new(997, 10)));
        surface.CancelNavigation();
    });

    [Fact]
    public void OverviewNavigationCancelsRestoresAndKeepsItsSummaryWhileZooming() => RunOnSta(() =>
    {
        var source = new CountingOverviewSource();
        var surface = new TimelineOverviewSurface
        {
            Snapshot = new TimelineRenderSnapshot(1, "overview zoom", [], overviewSource: source),
            ExtentEndTick = 10_000, StartTick = 2000, TickSpan = 5000
        };
        surface.Measure(new Size(1000, 22));
        surface.Arrange(new Rect(0, 0, 1000, 22));
        _ = RenderVisual(surface);
        WaitForOverview(() => GetPrivateField(surface, "_hasCachedOverview") is true);
        var states = new List<bool>();
        surface.NavigationChanged += (_, _) => states.Add(surface.IsNavigating);
        Assert.True(surface.BeginNavigation(new(201, 10)));
        for (int i = 1; i <= 40; i++)
        {
            surface.UpdateNavigation(201 + i);
            _ = RenderVisual(surface);
            Assert.Equal(7000, surface.StartTick + surface.TickSpan);
        }
        Assert.Equal(2400, surface.StartTick);
        Assert.Equal(Cursors.SizeWE, surface.Cursor);
        surface.CancelNavigation();
        Assert.Equal((2000L, 5000L), (surface.StartTick, surface.TickSpan));
        Assert.True(surface.BeginNavigation(new(698, 10)));
        surface.UpdateNavigation(448);
        surface.FinishNavigation(true);
        Assert.Equal((2000L, 2500L), (surface.StartTick, surface.TickSpan));
        Assert.True(surface.BeginNavigation(new(299, 10)));
        surface.UpdateNavigation(419);
        Assert.Equal(3200, surface.StartTick);
        surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.False(surface.IsNavigating);
        Assert.Equal((2000L, 2500L), (surface.StartTick, surface.TickSpan));
        Assert.Equal([true, false, true, false, true, false], states);
        Assert.Equal(1, source.AccumulateCalls);
    });
}
