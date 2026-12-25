namespace Midora.AudioDevice.BassWasapi.Internals;

// The existing Worker status already carries a positive error code. Keep
// generic failures (1), invalid evidence (2) and stalled progress (3) distinct.
internal sealed class OutputDrainException(string message, Exception? cause = null) : Exception(message, cause)
{
    public int FaultCode => InnerException is TimeoutException ? 3 : 2;
}

// One instance per uninterrupted output generation. Only the control thread
// touches it. The clock can reject a stalled device, never grant completion.
internal struct OutputDrain
{
    private long _deadline;
    private long _lastRead;
    private long _furthestPresented;
    private long _tail;
    private long _origin;
    private long _submitted;
    private long _absoluteDeadline;

    public bool Poll(BassWasapiOutputDevice device, AudioFrameRingBuffer ring, long total)
    {
        if (!ring.ProducerCompleted)
            return false;
        long read = ring.ReadPositionFrame;
        if (ring.WritePositionFrame != total || read > total)
            throw new OutputDrainException(
                $"The completed output ring does not match the plan (read={read}, write={ring.WritePositionFrame}, total={total}).");
        if (read < total && ring.IsBuffering)
        {
            this = default; // A latched recovery is waiting for its own command.
            return false;
        }
        try
        {
            OutputProgress? progress = read == total ? device.ReadProgress() : null;
            return Observe(read, total, progress, device.Info.AudioFormat.SampleRate,
                device.ActualBufferFrameCount, device.LastCallbackFrameCount, Environment.TickCount64);
        }
        catch (Exception e) when (e is MidoraAudioDeviceException or InvalidDataException
            or AggregateException or TimeoutException)
        {
            throw new OutputDrainException("Cannot confirm the WASAPI playback endpoint. " + e.Message, e);
        }
    }

    internal bool Observe(long read, long total, OutputProgress? progress, int rate,
        uint bufferFrames, int callbackFrames, long now)
    {
        if (read < _lastRead || read > total || (read == total) != progress.HasValue)
            throw new InvalidDataException("Invalid playback drain observation.");

        bool started = _deadline != 0;
        bool advancing = !started || read > _lastRead;
        if (progress is { } p)
        {
            if (p.Content != total || p.Origin < 0 || p.Origin > total
                || p.LastContentEnd < total - p.Origin || p.LastContentEnd > p.Submitted
                || (p.LastContentEnd == 0) != (p.Origin == total)
                || p.Queued < 0 || p.Submitted < _submitted
                || (_tail != 0 && (p.LastContentEnd != _tail || p.Origin != _origin)))
                throw new InvalidDataException("The submitted output does not match the completed playback plan.");
            if (p.Drained) return true;
            advancing |= _tail == 0 || p.Presented > _furthestPresented;
            if (_tail == 0 || advancing) _furthestPresented = p.Presented;
            _tail = p.LastContentEnd;
            _origin = p.Origin;
            _submitted = p.Submitted;
        }
        long period = Math.Max(bufferFrames, (long)callbackFrames);
        long allowance = Math.Clamp((period * 4_000L + rate - 1) / rate, 1_000L, 5_000L);
        if (!started)
        {
            long remaining = total - read + Math.Max(period, progress?.Queued ?? 0);
            _absoluteDeadline = now + allowance * 2 + Math.Min(8_000L, remaining * 2_000L / rate);
        }
        if (advancing)
        {
            _lastRead = read;
            _deadline = now + allowance;
        }
        if (now >= _deadline || now >= _absoluteDeadline)
            throw new TimeoutException(
                $"WASAPI output did not drain (read={read}/{total}, tail={_tail}, presented={_furthestPresented}).");
        return false;
    }
}
