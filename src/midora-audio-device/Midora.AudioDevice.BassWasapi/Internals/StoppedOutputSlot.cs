namespace Midora.AudioDevice.BassWasapi.Internals;

internal interface IStoppedOutput : IDisposable
{
    OutputEndpointHint? EndpointHint { get; }
    bool ReuseInvalidated { get; }
    bool CanReserveAgain(bool followDefault);
    bool CleanupFaulted { get; }
    int CleanupErrorCode { get; }
}

internal readonly record struct OutputRequest(string? Selection, int BufferMilliseconds);

// A one-command lookup hint, never a connection or an authorization to
// open by index. The new factory must first identify this endpoint again.
internal readonly record struct OutputEndpointHint(int Index, AudioOutputDeviceInfo Info, uint MixChannels);

// Single persistent host. The timer is independent of potentially slow
// producer/cache finalization. Only the command thread can take/return a
// device; no callback or render thread ever enters this lock.
internal sealed class StoppedOutputSlot<T> : IDisposable where T : class, IStoppedOutput
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private T? _idle;
    private long _stopped;
    private OutputRequest _request;
    private Exception? _failure;
    private bool _disposed;

    internal StoppedOutputSlot(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _timer = _clock.CreateTimer(static state => ((StoppedOutputSlot<T>)state!).OnDeadline(),
            this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal bool TryStore(T device, OutputRequest request, long stopped)
    {
        lock (_gate)
        {
            CheckAvailable();
            if (_idle is not null)
                throw new InvalidOperationException("An idle WASAPI connection is already owned.");
            TimeSpan remaining = Lifetime - _clock.GetElapsedTime(stopped);
            if (remaining <= TimeSpan.Zero || device.ReuseInvalidated) return false;
            // Transfer ownership only after the timer has been armed.
            Arm(remaining);
            _request = request;
            _stopped = stopped;
            _idle = device;
            return true;
        }
    }

    internal T? Take(OutputRequest request)
    {
        lock (_gate)
        {
            CheckAvailable();
            if (_idle is not { } device) return null;
            if (!TryExpire() && request == _request &&
                device.CanReserveAgain(request.Selection is null) && !TryExpire())
            {
                if (!_timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan))
                    throw new InvalidOperationException("The WASAPI idle timer could not be disarmed.");
                _idle = null;
                return device;
            }
            ReleaseCore();
            return null;
        }
    }

    // Device notifications only set flags. Retire on the idle command
    // thread, never from the native notification itself.
    internal void Poll()
    {
        if (Volatile.Read(ref _idle) is null && Volatile.Read(ref _failure) is null) return;
        lock (_gate)
        {
            CheckAvailable();
            TryExpire();
        }
    }

    internal OutputEndpointHint? ReleaseForPitch(OutputRequest request)
    {
        lock (_gate)
        {
            CheckAvailable();
            var hint = _idle is { } device && request == _request && !TryExpire()
                ? device.EndpointHint : null;
            ReleaseCore();
            return hint;
        }
    }

    internal void Release()
    {
        lock (_gate)
        {
            CheckAvailable();
            ReleaseCore();
        }
    }

    private void CheckAvailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_failure is not null) throw new InvalidOperationException("Idle WASAPI cleanup failed.", _failure);
    }

    private bool TryExpire()
    {
        if (_idle is null) return true;
        if (!_idle.ReuseInvalidated && _clock.GetElapsedTime(_stopped) < Lifetime) return false;
        ReleaseCore();
        return true;
    }

    private void Arm(TimeSpan remaining)
    {
        if (!_timer.Change(remaining < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : remaining,
                Timeout.InfiniteTimeSpan))
            throw new InvalidOperationException("The WASAPI idle timer is unavailable.");
    }

    private void OnDeadline()
    {
        lock (_gate)
        {
            if (_disposed || _idle is null) return;
            try
            {
                // Change/Dispose cannot recall a callback that is already
                // queued. Always use the current entry's deadline.
                if (!TryExpire()) Arm(Lifetime - _clock.GetElapsedTime(_stopped));
            }
            catch (Exception error)
            {
                _failure = error;
            }
        }
    }

    // SetNotify and Free must finish before the next Open. In particular
    // do not drop the gate between removing the idle entry and Free.
    private void ReleaseCore()
    {
        if (_idle is not { } device) return;
        try
        {
            device.Dispose();
            if (device.CleanupFaulted)
                throw new MidoraAudioDeviceException($"Stopped WASAPI cleanup failed with BASS error {device.CleanupErrorCode}.");
        }
        catch (Exception error)
        {
            _failure = error;
            throw;
        }
        finally
        {
            // Poll must not report clean completion while the timer is
            // still inside Free. Publish the outcome before the empty slot.
            Volatile.Write(ref _idle, null);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            ReleaseCore();
            if (_failure is not null)
                throw new InvalidOperationException("Idle WASAPI cleanup failed.", _failure);
        }
    }
}
