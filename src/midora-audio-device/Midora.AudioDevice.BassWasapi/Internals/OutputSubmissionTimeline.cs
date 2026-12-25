using System.Runtime.InteropServices;

namespace Midora.AudioDevice.BassWasapi.Internals;

// D and LastContentEnd count physical device frames since the last reset.
// Content is absolute within the current plan. Queue length can include
// driver latency and exceed both the buffer and D, especially at startup.
internal readonly record struct OutputProgress(
    long Submitted, long LastContentEnd, long Content, long Queued, long Origin = 0)
{
    public long Presented => Submitted - Queued;
    public bool Drained => LastContentEnd == 0 || Presented >= LastContentEnd;
}

internal sealed class OutputSubmissionTimeline
{
    private const int Capacity = 4096;
    private readonly Record[] _history = new Record[Capacity];
    private long _sequence;
    private long _submitted;
    private long _lastContentEnd;
    private long _origin;
    private long _content;
    private int _enabled;

    public long Consumed => Volatile.Read(ref _content);
    public bool Enabled => Volatile.Read(ref _enabled) != 0;

    public void Enable() => Volatile.Write(ref _enabled, 1);
    public void Disable() => Volatile.Write(ref _enabled, 0);

    // A callback queued before Stop(reset) may enter after the native lock
    // is released. Do not let it consume the old ring against the new origin.
    public unsafe bool Fill(IAudioRenderSource source, float* samples, int requested)
    {
        if (!Enabled)
        {
            NativeMemory.Clear(samples, (nuint)requested * BassWasapiInitializationPolicy.BytesPerFrame);
            return true;
        }
        AudioPullResult pull = source.PullFrames(samples, requested);
        if (!BassWasapiOutputDevice.IsValidCallbackPullResult(pull, requested) || pull.Status == AudioPullStatus.Fault)
        {
            NativeMemory.Clear(samples, (nuint)requested * BassWasapiInitializationPolicy.BytesPerFrame);
            return false;
        }
        if (pull.FrameCount < requested)
            NativeMemory.Clear(samples + pull.FrameCount * 2,
                (nuint)(requested - pull.FrameCount) * BassWasapiInitializationPolicy.BytesPerFrame);
        if (source is AudioFrameRingBuffer ring && _content + pull.FrameCount != ring.ReadPositionFrame)
        {
            NativeMemory.Clear(samples, (nuint)requested * BassWasapiInitializationPolicy.BytesPerFrame);
            return false;
        }
        Append(requested, pull.FrameCount);
        return true;
    }

    // One callback writer. All other access except Consumed and Enabled is
    // serialized by the native device lock or a quiescent, stopped device.
    public void Append(int requested, int content)
    {
        if (content != 0)
        {
            _history[(int)(_sequence++ % Capacity)] = new(_submitted, _content, content);
            _lastContentEnd = checked(_submitted + content);
            Volatile.Write(ref _content, checked(_content + content));
        }
        _submitted = checked(_submitted + requested);
    }

    public OutputProgress Snapshot(uint bufferedBytes)
    {
        if (bufferedBytes % BassWasapiInitializationPolicy.BytesPerFrame != 0)
            throw new InvalidDataException("WASAPI returned a partial frame for the output queue.");
        return new(_submitted, _lastContentEnd, _content,
            bufferedBytes / BassWasapiInitializationPolicy.BytesPerFrame, _origin);
    }

    public long ResolveContent(long presented)
    {
        if (presented <= 0) return _origin;
        if (presented >= _lastContentEnd) return _content;
        long oldest = Math.Max(0, _sequence - Capacity);
        for (long i = _sequence - 1; i >= oldest; --i)
        {
            ref readonly Record record = ref _history[(int)(i % Capacity)];
            if (presented >= record.DeviceStart)
                return record.ContentStart + Math.Min(presented - record.DeviceStart, record.ContentCount);
        }
        if (oldest == 0) return _origin;
        throw new InvalidDataException("The WASAPI queue exceeds the retained output submission history.");
    }

    public void Reset(long origin)
    {
        _sequence = _submitted = _lastContentEnd = 0;
        _origin = origin;
        Volatile.Write(ref _content, origin);
    }

    private readonly record struct Record(long DeviceStart, long ContentStart, int ContentCount);
}
