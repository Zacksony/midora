using System.Windows;
using System.Windows.Media;

namespace Midora.Desktop.Presentation.Rendering;

/// <summary>Keep distinct positions in sparse tiles. Dense tiles switch
/// to a bounded sub-column summary: the UI never enumerates source events.
/// Both use the same final device-column maximum and single alpha pass.</summary>
internal sealed class TimelinePreviewEventColumns
{
    private readonly double[] _positions;
    private readonly byte[] _heights;
    internal long Bytes => 128L + (sizeof(double) + sizeof(byte)) * (long)_positions.Length;

    internal TimelinePreviewEventColumns(TimelineSegmentPreview preview, long width, long tile,
        CancellationToken token)
    {
        const int size = TimelineSegmentPreviewRasterizer.FixedPreviewTileSize;
        long first = checked(tile * size);
        int length = checked((int)Math.Min(size, width - first));
        const int capacity = size * 4;
        var sparse = new Dictionary<double, double>();
        double[]? densePositions = null;
        double[]? denseValues = null;

        void Accumulate(double tick, double value)
        {
            // A fractional target pixel can split even one sub-column.
            // Retain its actual endpoints as well as its peak: never fill
            // intervening empty space or fabricate a position at a cell edge.
            double[] values = denseValues!;
            double[] positions = densePositions!;
            int slot = Math.Clamp((int)((tick * width - first) * 4), 0, length * 4 - 1) * 3;
            if (values[slot] < 0 || tick < positions[slot] || tick == positions[slot] && value > values[slot])
            {
                positions[slot] = tick;
                values[slot] = value;
            }
            if (value > values[slot + 1] || value == values[slot + 1] && tick < positions[slot + 1])
            {
                positions[slot + 1] = tick;
                values[slot + 1] = value;
            }
            if (values[slot + 2] < 0 || tick > positions[slot + 2] || tick == positions[slot + 2] && value > values[slot + 2])
            {
                positions[slot + 2] = tick;
                values[slot + 2] = value;
            }
        }

        int visited = 0;
        token.ThrowIfCancellationRequested();
        preview.VisitEvents(Math.Max(0, (first - 1d) / width),
            Math.Min(Math.BitIncrement(1d), (first + length + 1d) / width), point =>
            {
                if ((visited++ & 255) == 0) token.ThrowIfCancellationRequested();
                double x = point.NormalizedTick * width;
                long column = x >= width ? width - 1 : (long)x;
                if (column < first || column >= first + length) return;
                if (denseValues is null)
                {
                    double tick = point.NormalizedTick;
                    if (sparse.TryGetValue(tick, out var existing))
                    {
                        if (point.NormalizedValue > existing) sparse[tick] = point.NormalizedValue;
                        return;
                    }
                    if (sparse.Count < capacity)
                    {
                        sparse.Add(tick, point.NormalizedValue);
                        return;
                    }
                    densePositions = new double[length * 4 * 3];
                    denseValues = new double[length * 4 * 3];
                    Array.Fill(denseValues, -1);
                    foreach (var pair in sparse) Accumulate(pair.Key, pair.Value);
                }
                Accumulate(point.NormalizedTick, point.NormalizedValue);
            });
        // Preserve full precision while choosing endpoints and peaks.
        // Their 1..64 source heights are independent of final device size.
        static byte Height(double value) => (byte)Math.Clamp(
            Math.Ceiling(value * TimelineSegmentPreviewRasterizer.Height),
            1, TimelineSegmentPreviewRasterizer.Height);
        if (denseValues is not null)
        {
            _positions = densePositions!;
            _heights = new byte[denseValues.Length];
            for (int i = 0; i < denseValues.Length; i++)
                if (denseValues[i] >= 0) _heights[i] = Height(denseValues[i]);
        }
        else
        {
            _positions = new double[sparse.Count];
            _heights = new byte[sparse.Count];
            int i = 0;
            foreach (var (tick, value) in sparse)
            {
                _positions[i] = tick;
                _heights[i++] = Height(value);
            }
        }
        token.ThrowIfCancellationRequested();
    }

    internal void Project(Span<byte> heights, double offset, double deviceWidth, int start, int end,
        HashSet<long>? missingTiles = null, long detailWidth = 0)
    {
        for (int i = 0; i < _heights.Length; i++)
        {
            if (_heights[i] == 0) continue;
            double x = offset + Math.Min(deviceWidth - 1, Math.Floor(_positions[i] * deviceWidth));
            if (x < start || x >= end) continue;
            if (missingTiles is not null)
            {
                double source = _positions[i] * detailWidth;
                long sourceColumn = source >= detailWidth ? detailWidth - 1 : (long)source;
                if (!missingTiles.Contains(sourceColumn / TimelineSegmentPreviewRasterizer.FixedPreviewTileSize)) continue;
            }
            int column = (int)x;
            heights[column] = Math.Max(_heights[i], heights[column]);
        }
    }

    internal static void Draw(DrawingContext context, Brush brush, ReadOnlySpan<byte> heights,
        double left, double top, double bottom, DpiScale dpi)
    {
        int x = heights.IndexOfAnyExcept((byte)0);
        if (x < 0) return;
        StreamGeometry geometry = new();
        using (var stream = geometry.Open())
        {
            while (x < heights.Length)
            {
                int start = x;
                byte height = heights[x++];
                while (x < heights.Length && height == heights[x]) x++;
                if (height == 0) continue;
                double x1 = (left + start) / dpi.DpiScaleX;
                double x2 = (left + x) / dpi.DpiScaleX;
                double y1 = (bottom - Math.Max(1, Math.Ceiling((bottom - top) * height /
                    TimelineSegmentPreviewRasterizer.Height))) / dpi.DpiScaleY;
                double y2 = bottom / dpi.DpiScaleY;
                stream.BeginFigure(new Point(x1, y1), true, true);
                stream.LineTo(new Point(x2, y1), false, false);
                stream.LineTo(new Point(x2, y2), false, false);
                stream.LineTo(new Point(x1, y2), false, false);
            }
        }
        geometry.Freeze();
        context.PushOpacity(.5);
        context.DrawGeometry(brush, null, geometry);
        context.Pop();
    }
}
