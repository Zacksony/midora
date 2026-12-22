using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Midora.Desktop.Presentation.Rendering;

namespace Midora.Desktop.Presentation.Controls;

public sealed partial class TimelineSurface
{
    private const int PreviewTileSize = TimelineSegmentPreviewRasterizer.FixedPreviewTileSize;
    private readonly record struct SegmentPreviewTile(BitmapSource? Notes, TimelinePreviewEventColumns? Events);

    [InlineArray(TimelineSegmentPreviewRasterizer.MaximumFallbackTilesPerSegment)]
    private struct CoarseTiles
    {
        private SegmentPreviewTile _first;
    }

    private readonly record struct SegmentPreviewDetailTile(Rect Destination, SegmentPreviewTile Tile);
    private readonly record struct SegmentPreviewFallbackFrame(int Lod, long ContentWidth,
        int TileCount, CoarseTiles Tiles);

    private bool PrepareVisibleSegmentPreviewFallbacks(
        TimelineRenderSnapshot snapshot, IReadOnlyList<TimelineRenderItem> visibleItems, Brush defaultNoteBrush)
    {
        Color defaultColor = GetSolidColor(defaultNoteBrush, Color.FromRgb(189, 199, 207));
        bool ready = true;
        foreach (var item in visibleItems)
        {
            if (item.Kind != TimelineItemKind.Segment
                || !snapshot.SegmentPreviews.TryGetValue(item.Id, out var preview)
                || !preview.HasNoteContent && !preview.HasEventContent) continue;

            var color = item.AccentColor == 0 ? defaultColor : TimelineAccentPalette.FromArgb(item.AccentColor).NotePreview;
            long length = checked(item.EndTick - item.StartTick);
            int lod = TimelineSegmentPreviewRasterizer.SelectFallbackLod(length, PreviewTicksPerQuarterNote);
            long width = TimelineSegmentPreviewRasterizer.GetFixedPreviewContentWidth(length, PreviewTicksPerQuarterNote, lod);
            int count = checked((int)(1 + (width - 1) / PreviewTileSize));
            CoarseTiles tiles = default;
            bool complete = true;
            for (int i = 0; i < count; i++)
                complete &= TryGetPreviewTile(preview, length, lod, width, i, color, out tiles[i]);
            if (complete) _visibleSegmentPreviewFallbackFrames[item.Id] = new(lod, width, count, tiles);
            else
            {
                // The entire fallback is one publishable unit, independent of zoom.
                RequestPreview(new(preview, length, PreviewTicksPerQuarterNote, lod, width, -1, color));
                ready = false;
            }
        }
        return ready;
    }

    private static TimelineRasterCacheKey PreviewKey(TimelineSegmentPreview preview, long length,
        int lod, long width, long tile, ulong fingerprint, Color color, bool events) =>
        new(events ? TimelineRasterLayer.ArrangementSegmentEventPreview : TimelineRasterLayer.ArrangementSegmentNotePreview,
            preview.GetRasterIdentity(length),
            fingerprint, width, TimelineSegmentPreviewRasterizer.Height, tile, lod,
            events ? 0 : ColorToArgb(color), 0, 0, 96, 96);

    private static Func<CancellationToken, TimelineRasterBuffer> PreviewFactory(
        TimelineRasterCacheKey key, TimelineSegmentPreview preview, long length, int tpqn, Color color)
        => key.Layer == TimelineRasterLayer.ArrangementSegmentEventPreview
            ? token => new TimelineRasterBuffer(new TimelinePreviewEventColumns(
                preview, key.HorizontalScaleKey, key.TileX, token))
            : token => TimelineSegmentPreviewRasterizer.RasterizeFixedPreviewTile(
                preview, length, tpqn, (int)key.TileY, key.TileX, color, default, token, includeEvents: false);

    private static bool TryGetPreviewTile(TimelineSegmentPreview preview, long length, int lod, long width,
        long tile, Color color, out SegmentPreviewTile result)
    {
        result = default;
        BitmapSource? notes = null;
        TimelinePreviewEventColumns? events = null;
        if (preview.HasNoteContent &&
            (!preview.TryGetPreparedFingerprint(false, width, tile, out ulong noteHash) ||
             !TimelineRasterCache.Shared.TryGet(
                 PreviewKey(preview, length, lod, width, tile, noteHash, color, false), out notes)))
            return false;
        if (preview.MayHavePreviewEvents(width, tile) &&
            (!preview.TryGetPreparedFingerprint(true, width, tile, out ulong eventHash) ||
             !TimelineRasterCache.Shared.TryGetTile(
                 PreviewKey(preview, length, lod, width, tile, eventHash, color, true), out _, out events)))
            return false;
        result = new(notes, events);
        return true;
    }

    private void DrawSegmentPreview(DrawingContext context, Rect visible, Rect full,
        TimelineSegmentPreview preview, long length, double currentPixelsPerTick, Brush noteBrush,
        Brush eventBrush, bool allowDetailedRequests)
    {
        if (visible.Width <= 0 || visible.Height <= 0 || full.Width <= 0 || full.Height <= 0
            || !_visibleSegmentPreviewFallbackFrames.TryGetValue(preview.SegmentId, out var fallback))
            return;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        static double Snap(double value) => Math.Round(value, MidpointRounding.AwayFromZero);
        double left = Snap(full.Left * dpi.DpiScaleX);
        double top = Snap(full.Top * dpi.DpiScaleY);
        double width = Math.Max(1, Snap(full.Width * dpi.DpiScaleX));
        double bottom = top + Math.Max(1, Snap(full.Height * dpi.DpiScaleY));
        double x0 = Math.Max(left, Math.Floor(visible.Left * dpi.DpiScaleX));
        double x1 = Math.Min(left + width, Math.Ceiling(visible.Right * dpi.DpiScaleX));
        if (x1 <= x0 || !double.IsFinite(x1 - x0) || x1 - x0 > int.MaxValue) return;

        var clip = new Rect(x0 / dpi.DpiScaleX, top / dpi.DpiScaleY,
            (x1 - x0) / dpi.DpiScaleX, (bottom - top) / dpi.DpiScaleY);
        int lod = TimelineSegmentPreviewRasterizer.SelectDisplayLod(
            currentPixelsPerTick * dpi.DpiScaleX, PreviewTicksPerQuarterNote);
        long fixedWidth = TimelineSegmentPreviewRasterizer.GetFixedPreviewContentWidth(
            length, PreviewTicksPerQuarterNote, lod);
        while (fixedWidth > width && lod < TimelineSegmentPreviewRasterizer.MaximumFixedPreviewLod)
            fixedWidth = TimelineSegmentPreviewRasterizer.GetFixedPreviewContentWidth(
                length, PreviewTicksPerQuarterNote, ++lod);
        _segmentPreviewDetailTiles.Clear();
        _segmentPreviewDetailedBounds.Clear();
        _missingPreviewTiles.Clear();
        if (fixedWidth != fallback.ContentWidth)
        {
            Color noteColor = GetSolidColor(noteBrush, Color.FromRgb(189, 199, 207));
            // Request one device column of overscan to cover rounded joins.
            long first = FloorToLong(Math.Max(0, x0 - left - 1) / width * fixedWidth / PreviewTileSize);
            long last = Math.Min((fixedWidth - 1) / PreviewTileSize,
                FloorToLong((x1 - left + 1) / width * fixedWidth / PreviewTileSize));
            foreach (long tile in TimelineTickMath.InclusiveIndices(first, last))
            {
                if (!TryGetPreviewTile(preview, length, lod, fixedWidth, tile, noteColor, out var content))
                {
                    _missingPreviewTiles.Add(tile);
                    if (allowDetailedRequests)
                        RequestPreview(new(preview, length, PreviewTicksPerQuarterNote, lod, fixedWidth, tile, noteColor));
                    continue;
                }
                Rect bounds = PreviewBounds(full, fixedWidth, tile, dpi);
                _segmentPreviewDetailTiles.Add(new(bounds, content));
                _segmentPreviewDetailedBounds.Add(bounds);
            }
        }

        context.PushClip(new RectangleGeometry(clip));
        TimelineRasterPlacement.BuildUncoveredHorizontalGaps(clip,
            _segmentPreviewDetailedBounds, _segmentPreviewFallbackGaps);
        foreach (Rect gap in _segmentPreviewFallbackGaps)
        {
            if (!preview.HasNoteContent) break;
            context.PushClip(new RectangleGeometry(gap));
            for (int i = 0; i < fallback.TileCount; i++)
                if (fallback.Tiles[i].Notes is { } notes)
                    context.DrawImage(notes, PreviewBounds(full, fallback.ContentWidth, i, dpi));
            context.Pop();
        }
        if (preview.HasNoteContent)
            foreach (var detail in _segmentPreviewDetailTiles)
                context.DrawImage(detail.Tile.Notes, detail.Destination);

        if (preview.HasEventContent)
        {
            int count = (int)(x1 - x0);
            var display = _previewEventDisplay ??= new();
            Span<byte> heights = display.GetRow(preview.SegmentId.Value, fixedWidth, width, left - x0, count,
                _missingPreviewTiles.Count == 0, out bool reuse);
            if (!reuse)
            {
                // A snapped note-image edge and floor(event tick * width) can
                // disagree by a pixel. Choose the source by event tile, not by
                // the rounded image gap. Neighbours still share one max pass.
                bool coarse = fixedWidth == fallback.ContentWidth;
                if (coarse || _missingPreviewTiles.Count != 0)
                {
                    for (int i = 0; i < fallback.TileCount; i++)
                        fallback.Tiles[i].Events?.Project(heights, left - x0, width, 0, count,
                            coarse ? null : _missingPreviewTiles, fixedWidth);
                }
                foreach (var detail in _segmentPreviewDetailTiles)
                    detail.Tile.Events?.Project(heights, left - x0, width, 0, count);
            }
            display.Draw(context, eventBrush, heights,
                preview.SegmentId.Value, left, x0, top, bottom, dpi);
        }
        context.Pop();
    }

    private TimelinePreviewEventDisplay? _previewEventDisplay;
    private readonly HashSet<long> _missingPreviewTiles = [];

    private static Rect PreviewBounds(Rect full, long width, long tile, DpiScale dpi)
    {
        long offset = checked(tile * PreviewTileSize);
        return TimelineRasterPlacement.GetSegmentPreviewTileDestination(full, width, offset,
            (int)Math.Min(PreviewTileSize, width - offset), dpi);
    }
}
