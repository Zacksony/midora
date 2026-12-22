using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Midora.Desktop.Presentation.Rendering;

/// <summary>
/// Presentation scratch, not an additional source LOD. Only complete rows
/// on an identical device grid may skip projection. Reuse a frozen band
/// only when its device columns, color and height match exactly.
/// </summary>
internal sealed class TimelinePreviewEventDisplay
{
    internal const int MaximumFrameBytes = 16 * 1024 * 1024;
    private const int BandWidth = 256;
    private const int MaximumBandHeight = 1024;
    private readonly record struct Key(long Segment, double Column);
    private sealed record Band(Color Color, byte[] Columns, BitmapSource Bitmap);
    private Dictionary<Key, Band> _previous = [];
    private Dictionary<Key, Band> _current = [];
    // Always relative to the active snapshot (cleared on replacement).
    // A partial coarse/detail mixture is deliberately never memoized.
    private const int ProjectionBudget = 1024 * 1024;
    private readonly record struct Projection(long Width, double DeviceWidth, double Offset, int Count);
    private readonly record struct Row(Projection Identity, byte[] Heights);
    private Dictionary<long, Row> _rows = [];
    private Dictionary<long, Row> _nextRows = [];
    private int _rowBytes;
    private byte[] _scratch = [];

    internal Span<byte> GetRow(long segment, long width, double deviceWidth, double offset,
        int count, bool complete, out bool reuse)
    {
        Projection identity = new(width, deviceWidth, offset, count);
        reuse = _rows.Remove(segment, out Row row) && complete && row.Identity == identity;
        if (!complete || _rowBytes + 128L + count > ProjectionBudget)
        {
            if (reuse) return row.Heights;
            if (_scratch.Length < count) _scratch = new byte[Math.Max(count, 256)];
            var scratch = _scratch.AsSpan(0, count);
            scratch.Clear();
            return scratch;
        }
        var heights = row.Heights?.Length == count ? row.Heights : new byte[count];
        if (!reuse) heights.AsSpan().Clear();
        _nextRows[segment] = new(identity, heights);
        _rowBytes += count + 128;
        return heights;
    }

    internal int RetainedBytes { get; private set; }
    internal int BuiltBands { get; private set; }

    internal void BeginFrame()
    {
        _rowBytes = 0;
        RetainedBytes = 0;
        BuiltBands = 0;
    }

    internal void EndFrame()
    {
        _previous.Clear();
        (_previous, _current) = (_current, _previous);
        _rows.Clear();
        (_rows, _nextRows) = (_nextRows, _rows);
    }

    internal void Clear()
    {
        _current.Clear();
        _rows.Clear();
        _nextRows.Clear();
        _scratch = [];
        _previous.Clear();
        BeginFrame();
    }

    internal void Draw(DrawingContext context, Brush brush, ReadOnlySpan<byte> columns, long segment,
        double segmentLeft, double left, double top, double bottom, DpiScale dpi)
    {
        if (columns.IndexOfAnyExcept((byte)0) < 0) return;
        if (brush is not SolidColorBrush { Opacity: 1, Color.A: 255 } solid ||
            bottom - top is < 1 or > MaximumBandHeight || !double.IsFinite(left - segmentLeft))
        {
            TimelinePreviewEventColumns.Draw(context, brush, columns, left, top, bottom, dpi);
            return;
        }

        int height = (int)(bottom - top);
        // Draw at integer device coordinates. Independently dividing the DIP
        // bounds of consecutive images can resample a seam at fractional DPI.
        bool scaled = dpi.DpiScaleX != 1 || dpi.DpiScaleY != 1;
        if (scaled) context.PushTransform(new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY));
        int first = BandWidth - (int)((left - segmentLeft) % BandWidth);
        for (int x = 0; x < columns.Length;)
        {
            var part = columns.Slice(x, Math.Min(x == 0 ? first : BandWidth, columns.Length - x));
            if (part.IndexOfAnyExcept((byte)0) >= 0)
            {
                Key key = new(segment, left - segmentLeft + x);
                if (!_previous.Remove(key, out var band) || band.Bitmap.PixelHeight != height ||
                    band.Color != solid.Color || !part.SequenceEqual(band.Columns))
                {
                    band = BuildBand(part, solid.Color, height);
                    BuiltBands++;
                }
                int bytes = 512 + part.Length * (1 + 4 * height);
                if (RetainedBytes + bytes <= MaximumFrameBytes)
                {
                    _current[key] = band;
                    RetainedBytes += bytes;
                }
                context.DrawImage(band.Bitmap, new Rect(left + x, top, part.Length, height));
            }
            x += part.Length;
        }
        if (scaled) context.Pop();
    }

    private static Band BuildBand(ReadOnlySpan<byte> columns, Color color, int height)
    {
        int width = columns.Length;
        int[] pixels = ArrayPool<int>.Shared.Rent(width * height);
        try
        {
            pixels.AsSpan(0, width * height).Clear();
            // Pbgra32 at 50% opacity, premultiplied just once after max reduction.
            int fill = unchecked((int)0x80000000) | ((color.R + 1) / 2) << 16 |
                ((color.G + 1) / 2) << 8 | ((color.B + 1) / 2);
            const int scale = TimelineSegmentPreviewRasterizer.Height;
            for (int x = 0; x < width; x++)
            {
                int rows = (columns[x] * height + scale - 1) / scale;
                for (int i = (height - rows) * width + x; i < height * width; i += width)
                    pixels[i] = fill;
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
            image.Freeze();
            return new(color, columns.ToArray(), image);
        }
        finally { ArrayPool<int>.Shared.Return(pixels); }
    }
}
