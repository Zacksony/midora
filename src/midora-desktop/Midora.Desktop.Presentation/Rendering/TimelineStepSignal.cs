using System.Windows.Media;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Rendering;

public readonly record struct TimelineStepPoint(long Tick, long Order, double Value);

/// <summary>First/last refer to musical order, not enumeration order or Stable ID.</summary>
public readonly record struct TimelineStepSummary(long Count, TimelineStepPoint First,
    TimelineStepPoint Last, double Minimum, double Maximum)
{
    public bool OrderSensitive { get; init; }
    public TimelineStepSummary Add(TimelineStepPoint point, Func<long, long>? resolveOrder = null)
    {
        if (Count == 0) return new(1, point, point, point.Value, point.Value);
        return new(checked(Count + 1), Before(point, First, resolveOrder) ? point : First,
            Before(Last, point, resolveOrder) ? point : Last, Math.Min(Minimum, point.Value), Math.Max(Maximum, point.Value))
        { OrderSensitive = OrderSensitive || resolveOrder is not null && (point.Tick == First.Tick || point.Tick == Last.Tick) };
    }
    private static bool Before(TimelineStepPoint a, TimelineStepPoint b, Func<long, long>? resolve) =>
        a.Tick < b.Tick || a.Tick == b.Tick && (resolve?.Invoke(a.Order) ?? a.Order) < (resolve?.Invoke(b.Order) ?? b.Order);
}

/// <summary>
/// An immutable lane projection. Queries run only in existing cancellable raster workers.
/// The shared bounded cache retains scalar summaries, never Project/snapshot delegates.
/// Exponentially growing suffixes find a sparse predecessor in bounded steps.
/// </summary>
public sealed class TimelineStepSignalSource(
    string identity, Func<long, long, ulong> fingerprint,
    Func<long, long, CancellationToken, IEnumerable<TimelineStepPoint>> query,
    Func<long, long>? resolveOrder = null, ulong formalOrderRevision = 0,
    Action<CancellationToken>? prepareOrder = null)
{
    public string Identity { get; } = identity;
    public long EndTick { get; init; } = long.MaxValue;
    public TimelineLaneRevision Revision { get; init; } = new();
    public const int SharedSummaryCapacity = 16_384;
    private const int LocalCapacity = 1_024;
    private static readonly object SharedLock = new();
    private static readonly Dictionary<CacheKey, TimelineStepSummary> Shared = [];
    private static readonly Queue<CacheKey> SharedOrder = [];
    private readonly object _lock = new();
    private readonly Dictionary<(long, long), TimelineStepSummary> _local = [];
    private readonly Queue<(long, long)> _order = [];
    private readonly Dictionary<(long, long), ulong> _fingerprints = [];
    private readonly Queue<(long, long)> _fingerprintOrder = [];
    private volatile bool _orderReady;
    private readonly record struct CacheKey(TimelineLaneRevision Revision, string Identity, long Start, long End, ulong FormalOrder);

    public TimelineStepSummary Summarize(long start, long end, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (end <= start) return default;
        lock (_lock) if (_local.TryGetValue((start, end), out var ready)) return ready;
        var key = new CacheKey(Revision, Identity, start, end, formalOrderRevision);
        TimelineStepSummary summary;
        bool found;
        lock (SharedLock) found = Shared.TryGetValue(key, out summary);
        if (!found)
        {
            int visited = 0;
            foreach (var point in query(start, end, token))
            {
                if ((visited++ & 255) == 0) token.ThrowIfCancellationRequested();
                if (point.Tick >= start && point.Tick < end)
                {
                    summary = Add(summary, point, token);
                }
            }
            token.ThrowIfCancellationRequested();
            lock (SharedLock)
            {
                if (!Shared.ContainsKey(key)) SharedOrder.Enqueue(key);
                Shared[key] = summary;
                while (Shared.Count > SharedSummaryCapacity) Shared.Remove(SharedOrder.Dequeue());
            }
        }
        lock (_lock)
        {
            if (_local.TryAdd((start, end), summary)) _order.Enqueue((start, end));
            while (_local.Count > LocalCapacity) _local.Remove(_order.Dequeue());
        }
        return summary;
    }

    private TimelineStepSummary Add(TimelineStepSummary summary, TimelineStepPoint point, CancellationToken token)
    {
        if (!_orderReady && prepareOrder is not null && summary.Count != 0
            && (point.Tick == summary.First.Tick || point.Tick == summary.Last.Tick))
        {
            prepareOrder(token);
            _orderReady = true;
        }
        return summary.Add(point, resolveOrder);
    }

    // Query a single spatial range and stream records into bounded device
    // columns. Don't materialize or sort the viewport, or re-query each pixel.
    internal void FillColumns(long start, long end, double left, double scale,
        TimelineStepSummary[] columns, CancellationToken token)
    {
        int visited = 0;
        foreach (var point in query(start, end, token))
        {
            if ((visited++ & 255) == 0) token.ThrowIfCancellationRequested();
            if (point.Tick < start || point.Tick >= end) continue;
            double x = point.Tick * scale - left;
            // Start rounds down to include the tick just left of the
            // gutter. It carries state into this tile even at large zoom.
            if (x >= columns.Length) continue;
            ref var column = ref columns[(int)Math.Max(0, x)];
            column = Add(column, point, token);
        }
        token.ThrowIfCancellationRequested();
    }

    public bool TryGetBefore(long tick, out TimelineStepPoint point, CancellationToken token = default)
    {
        long end = tick, block = 64;
        while (end > 0)
        {
            // Small suffix first, even at a power-of-two tick in a dense
            // region. Expand geometrically for a very distant predecessor.
            long start = end > block ? end - block : 0;
            var summary = Summarize(start, end, token);
            if (summary.Count != 0) { point = summary.Last; return true; }
            end = start;
            block = block <= long.MaxValue / 2 ? block * 2 : long.MaxValue;
        }
        point = default;
        return false;
    }

    public ulong GetFingerprint(long start, long end, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ulong hash = RangeFingerprint(start, end);
        if (TryGetBefore(start, out var previous, token))
        {
            hash = (hash ^ (ulong)previous.Tick) * 1099511628211UL;
            hash = (hash ^ (ulong)previous.Order) * 1099511628211UL;
            hash = (hash ^ (ulong)BitConverter.DoubleToInt64Bits(previous.Value)) * 1099511628211UL;
        }
        return hash;
    }

    private ulong RangeFingerprint(long start, long end)
    {
        // This source is immutable. Reusing its bounded metadata result also
        // avoids rebuilding a page-reference list on warm raster preparation.
        lock (_lock) if (_fingerprints.TryGetValue((start, end), out ulong ready)) return ready;
        ulong value = fingerprint(start, end);
        lock (_lock)
        {
            if (_fingerprints.TryAdd((start, end), value)) _fingerprintOrder.Enqueue((start, end));
            while (_fingerprints.Count > LocalCapacity) _fingerprints.Remove(_fingerprintOrder.Dequeue());
        }
        return value;
    }

    public static void ClearSharedCache()
    {
        lock (SharedLock) { Shared.Clear(); SharedOrder.Clear(); }
        TimelineStepSignalRasterizer.ClearStrips();
    }
}

public static class TimelineStepSignalRasterizer
{
    // Cache only the scalar data that can contribute to a line. A strip is
    // independent of Y, palette, selection, range shading and workspace
    // revision. Changing a lane's immutable revision revokes the fast path;
    // equal visible summaries can still reuse the completed bitmap.
    internal readonly record struct StripKey(TimelineLaneRevision Revision, string Identity,
        double Scale, long TileX, double DpiX);
    internal sealed record Strip(TimelineStepSummary[] Columns,
        TimelineStepPoint? Previous, ulong Fingerprint);

    private const int MaxCachedColumns = 65_536;
    private static readonly Dictionary<StripKey, Strip> Strips = [];
    private static readonly Queue<StripKey> StripOrder = [];
    private static int _columnCount;

    internal static void ClearStrips()
    {
        lock (Strips)
        {
            Strips.Clear();
            StripOrder.Clear();
            _columnCount = 0;
        }
    }

    internal static bool TryGetStrip(StripKey key,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Strip? strip)
    {
        lock (Strips) return Strips.TryGetValue(key, out strip);
    }

    internal static Strip Prepare(TimelineStepSignalSource source, double pixelsPerTick,
        long tileX, double dpiX, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        var key = new StripKey(source.Revision, source.Identity, pixelsPerTick, tileX, dpiX);
        if (TryGetStrip(key, out var ready)) return ready;
        var (start, end) = Range(pixelsPerTick, tileX, dpiX);
        int gutter = TimelineEventPointTileRasterizer.GetGutter(dpiX);
        double left = tileX * (double)TimelineEventPointTileRasterizer.TileSize - gutter;
        var columns = new TimelineStepSummary[TimelineEventPointTileRasterizer.GetRasterSize(dpiX)];
        source.FillColumns(start, end, left, pixelsPerTick, columns, token);
        TimelineStepPoint? previous = source.TryGetBefore(start, out var predecessor, token)
            ? predecessor : null;
        ulong hash = 14695981039346656037UL;
        Mix(previous.HasValue ? 1 : 0);
        if (previous.HasValue) MixPoint(predecessor);
        foreach (ref readonly var column in columns.AsSpan())
        {
            Mix(column.Count);
            if (column.Count == 0) continue;
            MixPoint(column.First);
            MixPoint(column.Last);
            Mix(BitConverter.DoubleToInt64Bits(column.Minimum));
            Mix(BitConverter.DoubleToInt64Bits(column.Maximum));
        }
        var result = new Strip(columns, previous, hash);
        lock (Strips)
        {
            token.ThrowIfCancellationRequested();
            if (Strips.TryAdd(key, result))
            {
                StripOrder.Enqueue(key);
                _columnCount += columns.Length;
                while (_columnCount > MaxCachedColumns && StripOrder.TryDequeue(out var oldest))
                    if (Strips.Remove(oldest, out var removed)) _columnCount -= removed.Columns.Length;
            }
        }
        return result;

        void Mix(long value) => hash = (hash ^ unchecked((ulong)value)) * 1099511628211UL;
        void MixPoint(TimelineStepPoint point)
        {
            Mix(point.Tick);
            Mix(point.Order);
            Mix(BitConverter.DoubleToInt64Bits(point.Value));
        }
    }

    public static ulong Fingerprint(TimelineStepSignalSource source, double pixelsPerTick,
        long tileX, double dpiX, CancellationToken token = default) =>
        Prepare(source, pixelsPerTick, tileX, dpiX, token).Fingerprint;

    public static (long Start, long End) Range(double pixelsPerTick, long tileX, double dpiX)
    {
        ValidateScale(pixelsPerTick, nameof(pixelsPerTick));
        ValidateScale(dpiX, nameof(dpiX));
        int gutter = TimelineEventPointTileRasterizer.GetGutter(dpiX);
        double left = tileX * (double)TimelineEventPointTileRasterizer.TileSize - gutter;
        long start = TimelineTickMath.RasterQueryStart(left / pixelsPerTick);
        return (start, TimelineTickMath.RasterQueryEnd((left + TimelineEventPointTileRasterizer.TileSize + 2 * gutter) / pixelsPerTick, start));
    }

    public static TimelineRasterBuffer Rasterize(TimelineStepSignalSource source,
        double pixelsPerTick, double pixelsPerValue, long tileX, long tileY,
        double dpiX, double dpiY, Color color, CancellationToken token = default)
    {
        ValidateScale(pixelsPerValue, nameof(pixelsPerValue));
        ValidateScale(dpiY, nameof(dpiY));
        return Paint(Prepare(source, pixelsPerTick, tileX, dpiX, token), pixelsPerValue,
            tileY, dpiX, dpiY, color, token);
    }

    internal static TimelineRasterBuffer Paint(Strip strip, double pixelsPerValue, long tileY,
        double dpiX, double dpiY, Color color, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int gy = TimelineEventPointTileRasterizer.GetGutter(dpiY);
        int width = strip.Columns.Length;
        int height = TimelineEventPointTileRasterizer.TileSize + gy * 2;
        double top = tileY * (double)TimelineEventPointTileRasterizer.TileSize - gy;
        byte[] pixels = new byte[width * height * 4];
        var columns = strip.Columns;
        bool hasPrevious = strip.Previous.HasValue;
        double last = strip.Previous.GetValueOrDefault().Value;
        int previousX = 0;
        int lineWidth = Math.Max(1, (int)Math.Round(dpiX));
        int lineHeight = Math.Max(1, (int)Math.Round(dpiY));
        for (int x = 0; x < width; x++)
        {
            var column = columns[x];
            if (column.Count == 0) continue;
            if (hasPrevious)
            {
                Horizontal(previousX, x, Y(last));
                Vertical(x, Y(last), Y(column.First.Value));
            }
            if (column.Count > 1) Vertical(x, Y(column.Minimum), Y(column.Maximum));
            hasPrevious = true; last = column.Last.Value; previousX = x;
        }
        if (hasPrevious) Horizontal(previousX, width - 1, Y(last));
        return new(width, height, pixels);

        double Y(double value) => (1 - value) * pixelsPerValue - top;
        void Horizontal(int from, int to, double y)
        {
            if (y < -lineHeight || y >= height) return;
            int iy = (int)Math.Floor(y);
            for (int row = Math.Max(0, iy); row < Math.Min(height, iy + lineHeight); row++)
                for (int x = Math.Max(0, from); x <= Math.Min(width - 1, to); x++) Pixel(x, row);
        }
        void Vertical(int x, double from, double to)
        {
            double lo = Math.Max(0, Math.Min(from, to)), hi = Math.Min(height - 1, Math.Max(from, to));
            if (hi < lo) return;
            for (int y = (int)Math.Floor(lo); y <= (int)Math.Floor(hi); y++)
                for (int col = x; col < Math.Min(width, x + lineWidth); col++) Pixel(col, y);
        }
        void Pixel(int x, int y)
        {
            int i = (y * width + x) * 4;
            pixels[i] = (byte)(color.B * color.A / 255);
            pixels[i + 1] = (byte)(color.G * color.A / 255);
            pixels[i + 2] = (byte)(color.R * color.A / 255); pixels[i + 3] = color.A;
        }
    }

    private static void ValidateScale(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(name);
    }
}
