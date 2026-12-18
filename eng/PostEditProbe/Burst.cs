using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

internal static partial class Program
{
    private static string HashSurface(TimelineSurface surface)
    {
        int width = (int)surface.ActualWidth, height = (int)surface.ActualHeight;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        Require(pixels.AsSpan().ContainsAnyExcept((byte)0), "Empty raster");
        return Convert.ToHexString(SHA256.HashData(pixels));
    }

    private static T? Field<T>(object target, string name) =>
        (T?)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target);

    private static void DrawOverview(TimelineOverviewSurface view)
    {
        view.Measure(new Size(1024, 20));
        view.Arrange(new Rect(0, 0, 1024, 20));
        view.UpdateLayout();
    }

    private static bool Idle(TimelineSurface top, TimelineSurface bottom) => TimelineRasterCacheSession.InFlightCount == 0
        && TimelineRasterCacheSession.RunningCount == 0
        && TimelineRasterCacheSession.QueuedCompletionCount == 0
        && NoPendingFingerprint(top) && NoPendingFingerprint(bottom);

    private static bool NoPendingFingerprint(TimelineSurface surface)
    {
        var pending = Field<object>(surface, "_pendingTileFingerprints")!;
        return (int)pending.GetType().GetProperty("Count")!.GetValue(pending)! == 0;
    }

    private static void CheckCache()
    {
        Require(TimelineRasterCacheSession.CurrentBytes <= 256L << 20 &&
            TimelineRasterCacheSession.InFlightCount <= 64 &&
            BoundedEditPageCache.ResidentBytes <= 64L << 20 &&
            PureMidiContentPack.DefaultDecodedCacheByteLimit == 64L << 20, "Cache budget");
    }

    // A real dispatcher + three production controls. Supersede in-flight
    // snapshots using the *same* projection key. Compare the final revision
    // with independent cold controls; cached frames alone aren't proof.
    private static long Burst(Func<MidiSegment> segment, ProjectDocumentSession doc, IReadOnlyList<MidoraId> ids)
    {
        var selected = CompressedMidoraIdSet.Create(ids);
        var top = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.PianoRoll, LaneHeight = 8,
            FirstLane = 32, CanEdit = false, GridStepTicks = 192, RangeStartTick = 0, RangeEndTick = segment().ContentEndTick };
        var bottom = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.Velocity, LaneHeight = 8,
            CanEdit = false, GridStepTicks = 192, RangeStartTick = 0, RangeEndTick = segment().ContentEndTick };
        var overview = new TimelineOverviewSurface { ExtentEndTick = segment().ContentEndTick };
        const int last = 10;
        long committed = 0;
        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i <= last; i++)
        {
            if ((i & 1) != 0) doc.Undo();
            else if (i > 0) doc.Redo();
            committed = Stopwatch.GetTimestamp();
            var notes = segment();
            var chosen = (i & 1) == 0 ? selected : null;
            var selection = chosen is null ? null : TimelineSelectionSnapshot.FromTrustedIds(i + 1, chosen, null);
            int span = i == last ? 8192 : 4096 << (i % 4);
            top.TickSpan = bottom.TickSpan = overview.TickSpan = span;
            top.StartTick = bottom.StartTick = overview.StartTick = (First + 4096) / (span / 4) * (span / 4);
            top.SelectionSnapshot = bottom.SelectionSnapshot = selection;
            top.Snapshot = overview.Snapshot = Snapshot(notes, selection: chosen, revision: i + 1);
            bottom.Snapshot = Snapshot(notes, true, chosen, i + 1);
            DrawOverview(overview);
            Draw(top, 536);
            Draw(bottom, 184);
            Pump();
            CheckCache();
            if (i < last) Thread.Sleep(15);
        }
        long settleStart = Stopwatch.GetTimestamp();
        int stable = 0;
        while (stable < 3)
        {
            Require(stopwatch.Elapsed.TotalSeconds < 60, "Burst failed to settle");
            Pump();
            Draw(top, 536);
            Draw(bottom, 184);
            DrawOverview(overview);
            bool fresh = Field<ulong>(overview, "_cachedContentFingerprint") == top.Snapshot!.ContentFingerprint;
            if (Complete(top, false, 8192) && Complete(bottom, true, 8192) && fresh && Idle(top, bottom)) stable++;
            else stable = 0;
            CheckCache();
            Thread.Sleep(10);
        }
        double settle = Stopwatch.GetElapsedTime(settleStart).TotalMilliseconds;
        var hashes = (HashSurface(top), HashSurface(bottom));
        var columns = Field<byte[]>(overview, "_noteStartColumns")!;
        string overviewSha = Convert.ToHexString(SHA256.HashData(columns));
        Require(overviewSha == Overview(top.Snapshot!, segment().ContentEndTick), "Stale overview");
        foreach (var control in new FrameworkElement[] { top, bottom, overview })
            control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Pump();
        TimelineRasterCacheSession.Clear();
        Require(hashes == Windows(segment(), "reference", [8192], ids: ids), "Late pixels after burst");
        Emit("burst", new { revisions = last + 1, overviewSha, settle });
        return committed;
    }
}
