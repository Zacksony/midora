using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Midora.AudioDevice;

public sealed unsafe partial class AudioFrameRingBuffer : IAudioRenderSource, IDisposable
{
    private const int WakeWatchdogMilliseconds = 100;
    private const uint WaitTimeout = 258;
    private readonly int _capacityFrameCount;
    private readonly AutoResetEvent _producerWake;
    private int _waitingForSpace;
    private float* _buffer;
    private long _readPosition;
    private long _writePosition;
    private long _underrunCount;
    private int _underrunRequestFrames;
    private int _buffering;
    private int _producerCompleted;
    private int _producerFaulted;
    private bool _disposed;

    public AudioFrameRingBuffer(AudioFormat format, int capacityFrameCount)
        : this(format, capacityFrameCount, 0) { }

    public AudioFrameRingBuffer(AudioFormat format, int capacityFrameCount, int deviceBufferFrames)
    {
        format.Validate();
        if (format.ChannelCount != 2 || format.SampleFormat != AudioSampleFormat.Float32)
        {
            throw new ArgumentException("The initial-release ring requires stereo float32 frames.", nameof(format));
        }

        if (capacityFrameCount < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(capacityFrameCount));
        }

        if (deviceBufferFrames < 0) throw new ArgumentOutOfRangeException(nameof(deviceBufferFrames));
        // Small or unaligned rings can otherwise stall forever at the 75% mark:
        // e.g. 3 x 256 ready, 192 slots free, first device request = 960.
        // Never grow the configured ring or wait for more than it can hold.
        PrefillFrameCount = Math.Clamp(deviceBufferFrames, (int)(capacityFrameCount * 3L / 4), capacityFrameCount);
        Format = format;
        _capacityFrameCount = capacityFrameCount;
        nuint byteCount = checked((nuint)capacityFrameCount * (nuint)format.BytesPerFrame);
        _producerWake = new AutoResetEvent(initialState: false);
        try
        {
            // Resolve and exercise the actual signal/wait path in Preparing.
            // The zero-time wait consumes this signal before either thread starts.
            if (OperatingSystem.IsWindows())
            {
                if (!TrySetProducerWake() || WaitForSingleObject(_producerWake.SafeWaitHandle, 0) != 0)
                {
                    throw new InvalidOperationException("Unable to initialize the producer wake event.");
                }
            }
            _buffer = (float*)NativeMemory.Alloc(byteCount);
        }
        catch
        {
            _producerWake.Dispose();
            throw;
        }
    }

    public AudioFormat Format { get; }

    public int CapacityFrameCount => _capacityFrameCount;

    public int PrefillFrameCount { get; }

    public int AvailableFrameCount
    {
        get
        {
            long written = Volatile.Read(ref _writePosition);
            long read = Volatile.Read(ref _readPosition);
            return (int)(written - read);
        }
    }

    public int FreeFrameCount => _capacityFrameCount - AvailableFrameCount;

    internal bool WaitingForSpace => Volatile.Read(ref _waitingForSpace) != 0;

    // The only writer waits for whole blocks except when a partial block is
    // necessary to reach prefill, or to refill a latched ring.
    internal bool NeedsSpace(int free, int blockFrames) =>
        free == 0 || (free < blockFrames && !IsBuffering
            && _capacityFrameCount - free >= PrefillFrameCount);

    internal void WaitForSpace(int blockFrames, ref int stopRequested, ref int pauseRequested)
    {
        // Pair with SignalProducer's exchange *after* publishing the new read
        // cursor / latch / control request. A change before registration is
        // visible to the recheck; one after it leaves a persistent signal.
        Interlocked.Exchange(ref _waitingForSpace, 1);
        try
        {
            if (Volatile.Read(ref stopRequested) == 0 && Volatile.Read(ref pauseRequested) == 0 && !ProducerFaulted
                && NeedsSpace(FreeFrameCount, blockFrames))
            {
                // WaitHandle.WaitOne can allocate on the first blocking wait
                // of a managed thread. Only the producer ever waits here.
                if (OperatingSystem.IsWindows())
                {
                    // A failed OS signal must not hang Stop/Join. Expiration
                    // simply rechecks state; it never clocks audio or retries
                    // a failed notification.
                    uint result = WaitForSingleObject(_producerWake.SafeWaitHandle, WakeWatchdogMilliseconds);
                    if (result != 0 && result != WaitTimeout)
                    {
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
                    }
                }
                else
                {
                    _producerWake.WaitOne(WakeWatchdogMilliseconds);
                }
            }
        }
        finally
        {
            // A delayed signal is harmless: the worker always rechecks state.
            Interlocked.Exchange(ref _waitingForSpace, 0);
        }
    }

    internal void SignalProducer()
    {
        // Never wait on the reader. Do not guard the exchange with a relaxed
        // read: both sides must order their publication before the recheck.
        if (Interlocked.Exchange(ref _waitingForSpace, 0) != 0 && !TrySetProducerWake())
        {
            // Fail closed without constructing an exception on the reader.
            FaultProducer();
        }
    }

    private bool TrySetProducerWake()
    {
        if (OperatingSystem.IsWindows())
        {
            // Do not mirror native last-error into managed thread state on
            // each successful notification from the native device thread.
            return SetEvent(_producerWake.SafeWaitHandle) != 0;
        }
        return _producerWake.Set();
    }

    [LibraryImport("kernel32.dll")]
    private static partial int SetEvent(SafeWaitHandle handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

    public long UnderrunCount => Volatile.Read(ref _underrunCount);

    public int UnderrunRequestFrames => Volatile.Read(ref _underrunRequestFrames);

    public bool IsBuffering => Volatile.Read(ref _buffering) != 0;

    public long ReadPositionFrame => Volatile.Read(ref _readPosition);

    public long WritePositionFrame => Volatile.Read(ref _writePosition);

    public bool ProducerCompleted => Volatile.Read(ref _producerCompleted) != 0;

    public bool ProducerFaulted => Volatile.Read(ref _producerFaulted) != 0;

    public bool TryWriteFrames(float* source, int frameCount)
    {
        if (_disposed || source == null || frameCount < 0 || frameCount > _capacityFrameCount)
        {
            Volatile.Write(ref _producerFaulted, 1);
            return false;
        }

        long read = Volatile.Read(ref _readPosition);
        long write = _writePosition;
        if (frameCount > _capacityFrameCount - (write - read))
        {
            return false;
        }

        CopyIntoRing(source, write, frameCount);
        Volatile.Write(ref _writePosition, write + frameCount);
        return true;
    }

    public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
    {
        if (_disposed || destination == null || requestedFrameCount < 0)
        {
            Volatile.Write(ref _producerFaulted, 1);
            return AudioPullResult.Fault();
        }

        if (requestedFrameCount == 0)
        {
            return ProducerFaulted
                ? AudioPullResult.Fault()
                : AudioPullResult.Continue(0);
        }

        // Acquire the release of a recovery before reading its new frontier.
        if (IsBuffering)
        {
            NativeMemory.Clear(
                destination,
                checked((nuint)requestedFrameCount * (nuint)Format.BytesPerFrame));
            return AudioPullResult.Buffering();
        }

        // If completion is visible, its final write must be in this snapshot.
        bool completed = ProducerCompleted;
        long read = _readPosition;
        long write = Volatile.Read(ref _writePosition);
        int availableFrames = (int)(write - read);
        if (availableFrames < requestedFrameCount && !completed && !ProducerFaulted)
        {
            NativeMemory.Clear(
                destination,
                checked((nuint)requestedFrameCount * (nuint)Format.BytesPerFrame));
            Volatile.Write(ref _underrunRequestFrames, requestedFrameCount);
            Interlocked.Increment(ref _underrunCount);
            Volatile.Write(ref _buffering, 1);
            SignalProducer();
            return AudioPullResult.Buffering();
        }

        int copiedFrames = Math.Min(availableFrames, requestedFrameCount);
        CopyFromRing(destination, read, copiedFrames);
        if (copiedFrames < requestedFrameCount)
        {
            NativeMemory.Clear(
                destination + (copiedFrames * 2),
                checked((nuint)(requestedFrameCount - copiedFrames) * (nuint)Format.BytesPerFrame));
        }

        Volatile.Write(ref _readPosition, read + copiedFrames);
        SignalProducer();
        if (ProducerFaulted)
        {
            return AudioPullResult.Fault(copiedFrames);
        }

        return completed && copiedFrames == availableFrames
            ? AudioPullResult.EndOfStream(copiedFrames)
            : AudioPullResult.Continue(copiedFrames);
    }

    public void CompleteProducer()
    {
        Volatile.Write(ref _producerCompleted, 1);
    }

    public void FaultProducer()
    {
        Volatile.Write(ref _producerFaulted, 1);
    }

    /// <summary>
    /// Appends to the completed prefix without changing the callback-owned
    /// read frontier. The caller must own a paused, stable write frontier.
    /// </summary>
    internal void ReopenCompletedProducer(long expectedWriteFrame)
    {
        if (_disposed
            || ProducerFaulted
            || !ProducerCompleted
            || WritePositionFrame != expectedWriteFrame)
        {
            throw new InvalidOperationException(
                "A producer can only restart at the expected completed, non-faulted frontier.");
        }
        Volatile.Write(ref _producerCompleted, 0);
    }

    public int CopyAvailableFramesTo(float* destination, int destinationFrameCapacity)
    {
        if (_disposed || destination == null || destinationFrameCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(destinationFrameCapacity));
        }
        long read = Volatile.Read(ref _readPosition);
        long write = Volatile.Read(ref _writePosition);
        int available = checked((int)(write - read));
        if (available > destinationFrameCapacity)
        {
            throw new ArgumentException(
                "The destination cannot contain all currently buffered frames.",
                nameof(destinationFrameCapacity));
        }
        CopyFromRing(destination, read, available);
        return available;
    }

    /// <summary>
    /// Copies at most <paramref name="maximumFrameCount"/> future frames without
    /// advancing the consumer. The single producer must be externally paused.
    /// </summary>
    public int CopyPrefixFramesTo(float* destination, int maximumFrameCount)
    {
        if (_disposed || destination == null || maximumFrameCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumFrameCount));
        }
        long read = Volatile.Read(ref _readPosition);
        long write = Volatile.Read(ref _writePosition);
        int frameCount = Math.Min(checked((int)(write - read)), maximumFrameCount);
        CopyFromRing(destination, read, frameCount);
        return frameCount;
    }

    public void ResetBufferedFramesAtReadPosition()
    {
        if (_disposed || !IsBuffering)
        {
            throw new InvalidOperationException(
                "Buffered frames can only be reset while an underrun is latched.");
        }
        long read = Volatile.Read(ref _readPosition);
        Volatile.Write(ref _writePosition, read);
        SignalProducer();
    }

    /// <summary>
    /// Discards prepared future frames while the single producer is externally paused.
    /// This does not change the consumer position or latch underrun recovery.
    /// </summary>
    public void DiscardBufferedFramesAtReadPosition()
    {
        if (_disposed || ProducerFaulted)
        {
            throw new InvalidOperationException(
                "Prepared frames cannot be discarded from a disposed or faulted ring.");
        }
        long read = Volatile.Read(ref _readPosition);
        Volatile.Write(ref _writePosition, read);
        SignalProducer();
    }

    /// <summary>
    /// Repositions an empty ring at a new absolute consumer frontier. The output
    /// callback must be stopped and the single producer must be externally paused.
    /// </summary>
    public void ResetAtFramePosition(long framePosition)
    {
        if (_disposed || ProducerFaulted || framePosition < 0)
        {
            throw new InvalidOperationException(
                "A live, non-faulted ring and a non-negative frontier are required.");
        }

        Volatile.Write(ref _readPosition, framePosition);
        Volatile.Write(ref _writePosition, framePosition);
        Volatile.Write(ref _underrunRequestFrames, 0);
        Volatile.Write(ref _buffering, 0);
        Volatile.Write(ref _producerCompleted, 0);
    }

    /// <summary>
    /// Latches a controlled silence interval while a paused producer replaces
    /// its speculative future. Unlike an underrun, this does not increment the
    /// underrun counter.
    /// </summary>
    public void BeginControlledBuffering()
    {
        if (_disposed || ProducerFaulted)
        {
            throw new InvalidOperationException(
                "Controlled buffering requires a live, non-faulted ring.");
        }
        Volatile.Write(ref _buffering, 1);
        SignalProducer();
    }

    public void ReleaseBuffering()
    {
        if (_disposed || !IsBuffering)
        {
            throw new InvalidOperationException("No ring underrun is latched.");
        }
        Volatile.Write(ref _underrunRequestFrames, 0);
        Volatile.Write(ref _buffering, 0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _producerWake.Dispose();
        if (_buffer != null)
        {
            NativeMemory.Free(_buffer);
            _buffer = null;
        }
    }

    private void CopyIntoRing(float* source, long writePosition, int frameCount)
    {
        int writeIndex = (int)(writePosition % _capacityFrameCount);
        int firstFrames = Math.Min(frameCount, _capacityFrameCount - writeIndex);
        CopyFrames(source, _buffer + (writeIndex * 2), firstFrames);
        int remainingFrames = frameCount - firstFrames;
        if (remainingFrames != 0)
        {
            CopyFrames(source + (firstFrames * 2), _buffer, remainingFrames);
        }
    }

    private void CopyFromRing(float* destination, long readPosition, int frameCount)
    {
        int readIndex = (int)(readPosition % _capacityFrameCount);
        int firstFrames = Math.Min(frameCount, _capacityFrameCount - readIndex);
        CopyFrames(_buffer + (readIndex * 2), destination, firstFrames);
        int remainingFrames = frameCount - firstFrames;
        if (remainingFrames != 0)
        {
            CopyFrames(_buffer, destination + (firstFrames * 2), remainingFrames);
        }
    }

    private static void CopyFrames(float* source, float* destination, int frameCount)
    {
        nuint byteCount = checked((nuint)frameCount * 2 * sizeof(float));
        NativeMemory.Copy(source, destination, byteCount);
    }
}
