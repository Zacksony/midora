using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace Midora.AudioDevice;

public sealed unsafe class BufferingRecoveryRenderSource : IAudioRenderSource, IDisposable
{
    private readonly IAudioRenderSource _underlying;
    private readonly MemoryMappedFile? _mapping;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly long _capacityFrameCount;
    private readonly int _workFrameCount;
    private readonly Action<long, long>? _recoveryProgress;
    private readonly bool _ownsFrameMemory;
    private byte* _acquiredPointer;
    private byte* _frames;
    private float* _workBuffer;
    // Absolute source frames. The reservation is circular relative to the
    // first prepared frame; only [next, end) is still owned by the replay.
    private long _replayOrigin;
    private long _replayNext;
    private long _replayEnd;
    private int _replaying;
    private bool _disposed;

    public BufferingRecoveryRenderSource(
        IAudioRenderSource underlying,
        string spoolPath,
        int workFrameCount,
        Action<long, long>? recoveryProgress = null)
    {
        _underlying = underlying ?? throw new ArgumentNullException(nameof(underlying));
        ArgumentException.ThrowIfNullOrWhiteSpace(spoolPath);
        if (workFrameCount < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(workFrameCount));
        }
        string path = Path.GetFullPath(spoolPath);
        long byteLength = new FileInfo(path).Length;
        if (byteLength <= 0 || byteLength % underlying.Format.BytesPerFrame != 0)
        {
            throw new InvalidDataException(
                "The Buffering recovery spool is empty or not frame-aligned.");
        }

        _capacityFrameCount = byteLength / underlying.Format.BytesPerFrame;
        _workFrameCount = workFrameCount;
        _recoveryProgress = recoveryProgress;
        MemoryMappedFile? mapping = null;
        MemoryMappedViewAccessor? view = null;
        byte* acquiredPointer = null;
        try
        {
            mapping = MemoryMappedFile.CreateFromFile(
                path,
                FileMode.Open,
                mapName: null,
                capacity: byteLength,
                MemoryMappedFileAccess.ReadWrite);
            view = mapping.CreateViewAccessor(
                0,
                byteLength,
                MemoryMappedFileAccess.ReadWrite);
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref acquiredPointer);
            _mapping = mapping;
            _view = view;
            _acquiredPointer = acquiredPointer;
            _frames = acquiredPointer + view.PointerOffset;
            _workBuffer = AllocateWorkBuffer(underlying, workFrameCount);
        }
        catch
        {
            if (view is not null && acquiredPointer != null)
            {
                view.SafeMemoryMappedViewHandle.ReleasePointer();
            }
            view?.Dispose();
            mapping?.Dispose();
            throw;
        }
    }

    public BufferingRecoveryRenderSource(
        IAudioRenderSource underlying,
        long capacityFrameCount,
        int workFrameCount,
        Action<long, long>? recoveryProgress = null)
    {
        _underlying = underlying ?? throw new ArgumentNullException(nameof(underlying));
        underlying.Format.Validate();
        if (capacityFrameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacityFrameCount));
        }
        if (workFrameCount < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(workFrameCount));
        }

        _capacityFrameCount = capacityFrameCount;
        _workFrameCount = workFrameCount;
        _recoveryProgress = recoveryProgress;
        nuint byteLength = checked((nuint)capacityFrameCount
            * (nuint)underlying.Format.BytesPerFrame);
        _frames = (byte*)NativeMemory.Alloc(byteLength);
        if (_frames is null)
        {
            throw new OutOfMemoryException(
                "The in-memory Buffering recovery reservation could not be allocated.");
        }
        _ownsFrameMemory = true;
        try
        {
            _workBuffer = AllocateWorkBuffer(underlying, workFrameCount);
        }
        catch
        {
            NativeMemory.Free(_frames);
            _frames = null;
            throw;
        }
    }

    public AudioFormat Format => _underlying.Format;

    public long CapacityFrameCount => _capacityFrameCount;

    public bool IsReplaying => Volatile.Read(ref _replaying) != 0;

    public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
    {
        if (_disposed || destination == null || requestedFrameCount < 0)
        {
            return AudioPullResult.Fault();
        }
        if (!IsReplaying)
        {
            return _underlying.PullFrames(destination, requestedFrameCount);
        }

        long remaining = _replayEnd - _replayNext;
        int replayed = (int)Math.Min(requestedFrameCount, remaining);
        if (replayed != 0)
        {
            long index = (_replayNext - _replayOrigin) % _capacityFrameCount;
            int first = (int)Math.Min(replayed, _capacityFrameCount - index);
            NativeMemory.Copy(FrameAt(index), destination, ByteCount(first));
            if (first < replayed)
            {
                NativeMemory.Copy(_frames, (byte*)destination + ByteCount(first), ByteCount(replayed - first));
            }
            _replayNext += replayed;
        }
        if (_replayNext != _replayEnd)
        {
            return AudioPullResult.Continue(replayed);
        }

        Volatile.Write(ref _replaying, 0);
        if (replayed == requestedFrameCount)
        {
            return AudioPullResult.Continue(replayed);
        }
        AudioPullResult tail = _underlying.PullFrames(
            destination + (replayed * Format.ChannelCount),
            requestedFrameCount - replayed);
        if (!tail.IsValidForRequest(requestedFrameCount - replayed))
        {
            return AudioPullResult.Fault(replayed);
        }
        return tail.Status switch
        {
            AudioPullStatus.Fault => AudioPullResult.Fault(replayed + tail.FrameCount),
            // The replay cursor has already advanced. Returning Buffering here would
            // report zero frames and make the render-ahead worker discard the replayed
            // prefix, permanently moving the producer source ahead of the ring. A later
            // recovery that ends at EOS would then fail before its requested endpoint.
            AudioPullStatus.Buffering => replayed == 0
                ? AudioPullResult.Buffering()
                : AudioPullResult.Continue(replayed),
            AudioPullStatus.EndOfStream => AudioPullResult.EndOfStream(replayed + tail.FrameCount),
            _ => AudioPullResult.Continue(replayed + tail.FrameCount)
        };
    }

    public void PrepareRecovery(
        AudioFrameRingBuffer ring,
        long recoveryEndFrame)
    {
        _ = PrepareRecoveryCore(ring, recoveryEndFrame, cancellationRequested: null);
    }

    public bool TryPrepareRecovery(
        AudioFrameRingBuffer ring,
        long recoveryEndFrame,
        Func<bool> cancellationRequested)
    {
        ArgumentNullException.ThrowIfNull(cancellationRequested);
        return PrepareRecoveryCore(ring, recoveryEndFrame, cancellationRequested);
    }

    /// <summary>
    /// Discards a prepared underrun replay before a paused outer producer
    /// replaces its monitoring future. The caller must own the producer
    /// frontier so PullFrames cannot run concurrently.
    /// </summary>
    public void DiscardPreparedRecoveryForMonitoring()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _replayOrigin = _replayNext = _replayEnd = 0;
        Volatile.Write(ref _replaying, 0);
    }

    private byte* FrameAt(long index) => _frames + checked(index * Format.BytesPerFrame);

    private nuint ByteCount(int frames) => checked((nuint)frames * (nuint)Format.BytesPerFrame);

    private bool PrepareRecoveryCore(
        AudioFrameRingBuffer ring,
        long recoveryEndFrame,
        Func<bool>? cancellationRequested)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(ring);
        // A record equality check initializes generic comparers on first use.
        // This path must also be allocation-free on the first underrun.
        AudioFormat format = Format;
        if (ring.Format.SampleRate != format.SampleRate
            || ring.Format.ChannelCount != format.ChannelCount
            || ring.Format.SampleFormat != format.SampleFormat
            || !ring.IsBuffering || ring.ProducerFaulted)
        {
            throw new InvalidOperationException(
                "A recovery span requires a matching, non-faulted latched ring.");
        }
        long failureFrame = ring.ReadPositionFrame;
        if (recoveryEndFrame <= failureFrame || recoveryEndFrame - failureFrame > _capacityFrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(recoveryEndFrame));
        }

        // The producer is paused. The ring owns [F, write), then the spool
        // owns [write, replayEnd). A relatch can happen at any point, even F.
        bool extending = IsReplaying;
        long write = ring.WritePositionFrame;
        if (extending && _replayNext != write)
        {
            throw new InvalidDataException("The recovery replay is not contiguous with the latched ring.");
        }
        long prepared = extending ? _replayEnd : write;
        if (prepared >= recoveryEndFrame)
        {
            // Do not truncate a longer suffix or empty a completed producer.
            _recoveryProgress?.Invoke(failureFrame, recoveryEndFrame);
            return cancellationRequested?.Invoke() != true;
        }
        if (ring.ProducerCompleted)
        {
            throw new EndOfStreamException("The completed ring ends before the recovery endpoint.");
        }

        if (!extending)
        {
            ring.CopyAvailableFramesTo((float*)_frames, (int)Math.Min(_capacityFrameCount, ring.CapacityFrameCount));
            _replayOrigin = failureFrame;
        }
        _recoveryProgress?.Invoke(failureFrame, prepared);
        while (prepared < recoveryEndFrame)
        {
            if (cancellationRequested?.Invoke() == true)
            {
                return false;
            }
            int requested = (int)Math.Min(_workFrameCount, recoveryEndFrame - prepared);
            AudioPullResult result = _underlying.PullFrames(_workBuffer, requested);
            if (result.Status == AudioPullStatus.Buffering && result.FrameCount == 0)
            {
                // A cache read-ahead source may need its dedicated I/O thread to
                // refill. Recovery is already off the realtime render callback and
                // must wait for the complete natural interval instead of failing or
                // resuming in short bursts.
                Thread.Sleep(1);
                continue;
            }
            if (!result.IsValidForRequest(requested)
                || result.Status is AudioPullStatus.Fault or AudioPullStatus.Buffering
                || result.FrameCount == 0)
            {
                throw new InvalidDataException(
                    "The audio renderer could not complete the latched recovery span.");
            }
            // R - F fits the reservation. Wrapping here can only overwrite
            // frames already handed to the ring, never an unplayed suffix.
            long index = (prepared - _replayOrigin) % _capacityFrameCount;
            int first = (int)Math.Min(result.FrameCount, _capacityFrameCount - index);
            NativeMemory.Copy(_workBuffer, FrameAt(index), ByteCount(first));
            if (first < result.FrameCount)
            {
                NativeMemory.Copy((byte*)_workBuffer + ByteCount(first), _frames, ByteCount(result.FrameCount - first));
            }
            prepared += result.FrameCount;
            _recoveryProgress?.Invoke(failureFrame, prepared);
            if (result.Status == AudioPullStatus.EndOfStream && prepared != recoveryEndFrame)
            {
                throw new EndOfStreamException(
                    "The audio renderer ended before the recovery endpoint.");
            }
        }

        if (cancellationRequested?.Invoke() == true)
        {
            return false;
        }

        if (!extending)
        {
            ring.ResetBufferedFramesAtReadPosition();
            _replayNext = failureFrame;
        }
        _replayEnd = recoveryEndFrame;
        Volatile.Write(ref _replaying, 1);
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_workBuffer != null)
        {
            NativeMemory.Free(_workBuffer);
            _workBuffer = null;
        }
        _view?.Flush();
        if (_view is not null && _acquiredPointer != null)
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _acquiredPointer = null;
            _frames = null;
        }
        else if (_ownsFrameMemory && _frames != null)
        {
            NativeMemory.Free(_frames);
            _frames = null;
        }
        _view?.Dispose();
        _mapping?.Dispose();
    }

    private static float* AllocateWorkBuffer(
        IAudioRenderSource underlying,
        int workFrameCount)
    {
        float* result = (float*)NativeMemory.Alloc(
            checked((nuint)workFrameCount * (nuint)underlying.Format.BytesPerFrame));
        return result is not null
            ? result
            : throw new OutOfMemoryException(
                "The Buffering recovery work buffer could not be allocated.");
    }
}
