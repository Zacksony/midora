using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using Midora.Desktop.Presentation.Rendering;

namespace Midora.Desktop.Presentation.Controls;

public sealed partial class TimelineSurface
{
    // A negative tile denotes one complete fixed fallback. Detail coordinates
    // describe a single independent tile. Neither key contains viewport zoom.
    private readonly record struct PreviewWork(TimelineSegmentPreview Source, long Length,
        int Tpqn, int Lod, long Width, long Tile, Color Color)
    {
        internal long Generation { get; init; } = TimelineRasterCache.Shared.PreviewGeneration;

        internal async ValueTask<bool> PrepareAsync(CancellationToken token,
            TimelineRasterRequestPriority priority = TimelineRasterRequestPriority.Visible)
        {
            long first = Tile < 0 ? 0 : Tile;
            long last = Tile < 0 ? (Width - 1) / PreviewTileSize : Tile;
            for (long index = first; index <= last; index++)
            {
                token.ThrowIfCancellationRequested();
                if (Generation != TimelineRasterCache.Shared.PreviewGeneration) return false;
                if (Source.HasNoteContent && !await LayerAsync(index, false, token, priority).ConfigureAwait(false))
                    return false;
                token.ThrowIfCancellationRequested();
                if (Source.MayHavePreviewEvents(Width, index) &&
                    !await LayerAsync(index, true, token, priority).ConfigureAwait(false))
                    return false;
            }
            return true;
        }

        private ValueTask<bool> LayerAsync(long index, bool events, CancellationToken token,
            TimelineRasterRequestPriority priority)
        {
            if (!Source.TryGetPreparedFingerprint(events, Width, index, out ulong hash))
                hash = Source.GetTileContentFingerprint(events, Width, index);
            token.ThrowIfCancellationRequested();
            var key = PreviewKey(Source, Length, Lod, Width, index, hash, Color, events);
            if (TimelineRasterCache.Shared.TryGetTile(key, out _, out _)) return ValueTask.FromResult(true);
            return TimelineRasterCache.Shared.PreparePreviewAsync(key,
                PreviewFactory(key, Source, Length, Tpqn, Color), token, priority, Generation);
        }
    }

    private long _segmentPreviewWarmupGeneration;
    private CancellationTokenSource? _segmentPreviewWarmupPlanCancellation;
    private Task _previewWarmup = Task.CompletedTask;
    private bool _warmupQueued;

    private void CancelSegmentPreviewWarmup()
    {
        _segmentPreviewWarmupGeneration++;
        _warmupQueued = false;
        _segmentPreviewWarmupPlanCancellation?.Cancel();
        _segmentPreviewWarmupPlanCancellation?.Dispose();
        _segmentPreviewWarmupPlanCancellation = null;
    }

    private void ScheduleSegmentPreviewWarmup()
    {
        CancelSegmentPreviewWarmup();
        if (!_backgroundWorkSuspended && SurfaceMode == TimelineSurfaceMode.Arrangement && Snapshot is not null)
            QueueSegmentPreviewWarmup(_segmentPreviewWarmupGeneration);
    }

    // Coalesce property changes before scanning the snapshot. A stale idle
    // message holds only a weak owner, never a project or the old viewport.
    private void QueueSegmentPreviewWarmup(long generation)
    {
        if (_backgroundWorkSuspended || _warmupQueued) return;
        _warmupQueued = true;
        long session = TimelineRasterCache.Shared.PreviewGeneration;
        QueueWeakSurfaceSignal(surface =>
        {
            if (surface._backgroundWorkSuspended || generation != surface._segmentPreviewWarmupGeneration) return;
            surface._warmupQueued = false;
            if (surface.SurfaceMode != TimelineSurfaceMode.Arrangement ||
                surface.Snapshot is not { } snapshot || snapshot.SegmentPreviews.Count == 0) return;
            var color = GetSolidColor(surface.Brush("Brush.Segment.NotePreview", Color.FromRgb(189, 199, 207)),
                Color.FromRgb(189, 199, 207));
            int tpqn = surface.PreviewTicksPerQuarterNote;
            surface._segmentPreviewWarmupPlanCancellation = new();
            var token = surface._segmentPreviewWarmupPlanCancellation.Token;
            surface._previewWarmup = Task.Run(() => WarmSegmentsAsync(snapshot, color, tpqn, session, token));
        }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task WarmSegmentsAsync(TimelineRenderSnapshot snapshot, Color defaultColor,
        int tpqn, long session, CancellationToken token)
    {
        try
        {
            foreach (var item in snapshot.Items)
            {
                token.ThrowIfCancellationRequested();
                if (session != TimelineRasterCache.Shared.PreviewGeneration) return;
                if (item.Kind != TimelineItemKind.Segment ||
                    !snapshot.SegmentPreviews.TryGetValue(item.Id, out var preview) ||
                    !preview.HasNoteContent && !preview.HasEventContent) continue;
                var color = item.AccentColor == 0 ? defaultColor : TimelineAccentPalette.FromArgb(item.AccentColor).NotePreview;
                long length = checked(item.EndTick - item.StartTick);
                int lod = TimelineSegmentPreviewRasterizer.SelectWarmupLod(length, tpqn);
                long width = TimelineSegmentPreviewRasterizer.GetFixedPreviewContentWidth(length, tpqn, lod);
                var work = new PreviewWork(preview, length, tpqn, lod, width, -1, color) { Generation = session };
                await work.PrepareAsync(token, TimelineRasterRequestPriority.Background).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceError($"Preview warmup failed: {error}");
        }
    }

    private PreviewQueue? _previewQueue;
    private readonly HashSet<PreviewWork> _previewDemand = [];
    internal bool HasPendingSegmentPreviewWork =>
        _warmupQueued || !_previewWarmup.IsCompleted || _previewQueue?.HasWork == true;

    private void CancelSegmentPreviews()
    {
        _previewQueue?.Stop();
        _previewQueue = null;
        _previewDemand.Clear();
        _previewEventDisplay?.Clear();
        _visibleSegmentPreviewFallbackFrames.Clear();
        _segmentPreviewDetailTiles.Clear();
    }

    private void RequestPreview(PreviewWork work)
    {
        // A completion causes a fresh visible pass, admitting more requests
        // even on an unusually wide display. Never queue an entire project.
        if (!_backgroundWorkSuspended && _previewDemand.Count < 256)
            _previewDemand.Add(work);
    }

    private void SubmitSegmentPreviews()
    {
        if (_previewDemand.Count != 0) _previewQueue ??= new(this);
        _previewQueue?.Submit(_previewDemand);
        _previewDemand.Clear();
    }

    // A pair of lightweight producers routes through the existing priority,
    // byte budget and subscription system. They never hold a raster worker
    // across a wait, and do not wait for the view to acknowledge completions.
    private sealed class PreviewQueue(TimelineSurface view)
    {
        private readonly WeakReference<TimelineSurface> _owner = new(view);
        private readonly Dispatcher _dispatcher = view.Dispatcher;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _delivery = new();
        private readonly Dictionary<PreviewWork, CancellationTokenSource> _active = [];
        private readonly Queue<PreviewWork> _pending = [];
        private int _workers;
        private bool _notification;
        private bool _stopped;

        internal bool HasWork
        {
            get { lock (_gate) return _notification || _workers != 0; }
        }

        internal void Submit(HashSet<PreviewWork> visible)
        {
            lock (_gate)
            {
                _pending.Clear();
                // Never cancel a still-visible fallback just because the
                // horizontal projection changed.
                foreach (var pair in _active)
                    if (!visible.Contains(pair.Key)) pair.Value.Cancel();
                foreach (var work in visible)
                    if (!_active.TryGetValue(work, out var active) || active.IsCancellationRequested)
                        _pending.Enqueue(work);
                int count = Math.Min(2, _pending.Count + _active.Count);
                while (_workers < count)
                {
                    _workers++;
                    _ = Task.Run(ProduceAsync);
                }
            }
        }

        internal void Stop()
        {
            lock (_gate)
            {
                _stopped = true;
                _pending.Clear();
                foreach (var source in _active.Values) source.Cancel();
            }
            _delivery.Cancel();
            _delivery.Dispose();
        }

        private async Task ProduceAsync()
        {
            while (true)
            {
                PreviewWork work;
                CancellationTokenSource cancellation;
                lock (_gate)
                {
                    if (!_pending.TryDequeue(out work))
                    {
                        _workers--;
                        return;
                    }
                    cancellation = new();
                    _active[work] = cancellation;
                }

                bool ready = false;
                try
                {
                    ready = await work.PrepareAsync(cancellation.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error)
                {
                    Trace.TraceError($"Preview preparation failed: {error}");
                }

                CancellationToken delivery;
                lock (_gate)
                {
                    if (_active.TryGetValue(work, out var current) && current == cancellation)
                        _active.Remove(work);
                    bool publish = ready && !_stopped && !cancellation.IsCancellationRequested;
                    cancellation.Dispose();
                    if (!publish || _notification) continue;
                    _notification = true;
                    delivery = _delivery.Token;
                }
                CancelablePresentationDispatch.Post(_dispatcher, delivery, Publish, DispatcherPriority.Background);
            }
        }

        private void Publish()
        {
            lock (_gate) _notification = false;
            if (_owner.TryGetTarget(out var owner) && owner._previewQueue == this && !owner._backgroundWorkSuspended)
                owner.InvalidateVisual();
        }
    }
}
