using Midora.Domain;

namespace Midora.Playback;

public sealed partial class PlaybackController
{
    // Only the owner calls into the controller. During a stop the backend
    // belongs exclusively to the drain; owner-side reads use the frozen tick.
    private enum StopReason { User, Completed, Restart, Preview, DeviceLost, Fault, CommandFault, Reset, Dispose }

    private readonly record struct RestartRange(long Start, long? End);

    private sealed record StopRequest(
        long Generation, StopReason Reason, PlaybackTaskKind Kind,
        long Position, long Anchor, StopCursorBehavior Behavior, RestartRange? Restart)
    {
        public bool OwnerRetired { get; set; } // Only accessed under _transition.
        public TaskCompletionSource<Exception?> Released { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object _transition = new();
    private long _generation;
    private volatile StopRequest? _stopping;
    private volatile HeldCommand? _heldCommand;
    private long _lastTaskTick;
    private volatile bool _closing;

    public Task StopAsync() => StopCore(StopReason.User, asynchronous: true);

    // Retiring a coordinator owns its current task, not the controller's
    // lifetime. It may join a drain that was going to seek or wrap. Veto
    // only that request's restart; never Stop a later generation on return.
    internal Task RetirePlaybackOwnerAsync()
    {
        lock (_transition)
        {
            if (_stopping is { } pending)
            {
                pending.OwnerRetired = true;
                return ObserveStopAsync(pending);
            }
            return StopCore(StopReason.User, asynchronous: true);
        }
    }

    public Task ResetPlaybackEngineAsync() => StopCore(StopReason.Reset, asynchronous: true);

    public Task CancelHeldPreviewAsync() => IsHeldPreviewGateOpen
        ? StopCore(StopReason.Preview, asynchronous: true) : Task.CompletedTask;

    // An owner-side wait for a Worker acknowledgement may re-enter WPF. A
    // Stop may reserve the session immediately, but must not touch the backend
    // or release the plan while the accepted frontier command is using it.
    private sealed class HeldCommand(bool renewing, long generation)
    {
        public bool Renewing { get; } = renewing;
        public long Generation { get; } = generation;
        public TaskCompletionSource<Exception?> Released { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class HeldPreviewInterruptedException() :
        OperationCanceledException("Playback stopped before the held preview could be released.");

    internal bool HasHeldCommand => _heldCommand is not null;

    private HeldCommand BeginHeldCommand(bool renewing, HeldCommand? afterRenewal = null)
    {
        lock (_transition)
        {
            if (afterRenewal is not null && afterRenewal.Generation != _generation)
                throw new HeldPreviewInterruptedException();
            if (_stopping is not null || _closing || _disposed || !_heldPreviewGateOpen
                || State is not (PlaybackState.Playing or PlaybackState.Buffering))
                throw new InvalidOperationException("No held-preview Gate is active.");
            if (_heldCommand is not null)
                throw new InvalidOperationException("A held-preview command is already in progress.");
            return _heldCommand = new HeldCommand(renewing, _generation);
        }
    }

    private Task? ReleaseHeldCommand(HeldCommand command, Exception? failure, bool asynchronous)
    {
        lock (_transition)
        {
            _heldCommand = null;
            // Reserve a fault drain before releasing a pending key-up. Do
            // not give another continuation a gap to claim this backend.
            try
            {
                if (_stopping is { } stop)
                {
                    if (asynchronous && (failure is not null || command.Renewing))
                        return ObserveStopAsync(stop);
                    return failure is null ? Task.CompletedTask : Task.FromException(failure);
                }
                return failure is null ? null : StopCore(StopReason.CommandFault, asynchronous, failure: failure);
            }
            finally { command.Released.SetResult(failure); }
        }
    }

    // Synchronous callers take the inline branch at every step. Never block
    // waiting for a posted continuation (including during re-entrant callbacks).
    private static void FinishInline(Task task)
    {
        if (!task.IsCompleted)
            throw new InvalidOperationException("An asynchronous playback transition is in progress.");
        task.GetAwaiter().GetResult();
    }

    private void RejectDuringTransition()
    {
        ObjectDisposedException.ThrowIf(_disposed || _closing, this);
        if (State is PlaybackState.Stopping or PlaybackState.Preparing)
            throw new InvalidOperationException("Playback is preparing or stopping. Commands are not queued.");
    }

    private Task StopCore(
        StopReason reason, bool asynchronous, RestartRange? restart = null, Exception? failure = null)
    {
        StopRequest request;
        Preparation? preparation;
        HeldCommand? command;
        bool stopBackend;
        lock (_transition)
        {
            ObjectDisposedException.ThrowIf(_disposed || _closing && reason != StopReason.Dispose, this);
            if (_stopping is { } pending)
            {
                if (reason is StopReason.User or StopReason.Preview && asynchronous)
                    return ObserveStopAsync(pending);
                throw new InvalidOperationException("Playback is already stopping.");
            }
            if (State == PlaybackState.Stopped && reason != StopReason.Reset
                || State == PlaybackState.Error && reason == StopReason.User)
                return Task.CompletedTask;
            preparation = _preparing;
            command = _heldCommand;
            if (!asynchronous && command is not null)
                throw new InvalidOperationException("Use StopAsync during a held-preview command.");
            if (!asynchronous && preparation is not null)
                throw new InvalidOperationException("Use StopAsync during asynchronous preparation.");
            stopBackend = State != PlaybackState.Stopped && State != PlaybackState.Error;
            long tick;
            try { tick = command is null ? CurrentTaskTick : _lastTaskTick; }
            catch (Exception positionFailure)
            {
                tick = _lastTaskTick;
                failure = CombineStopErrors(failure, positionFailure);
            }
            // A released keyboard gate can have relinquished the music lock.
            // Retain one for the actual stop, including a restart or reset.
            _editLockLease ??= _session.AcquirePlaybackReadLock();
            request = new(checked(++_generation), reason, ActiveTaskKind, tick,
                _taskStartTick, _stopCursorBehavior, restart);
            _stopping = request;
        }
        return CompleteStopAsync(request, preparation, command, stopBackend, asynchronous, failure);
    }

    private static async Task ObserveStopAsync(StopRequest pending)
    {
        if (await pending.Released.Task is { } error) throw error;
    }

    private static Exception CombineStopErrors(Exception? first, Exception next) =>
        first is null ? next : new AggregateException(first.Message, first, next);

    private static void TryCleanup(Action cleanup, ref Exception? failure)
    {
        try { cleanup(); }
        catch (Exception ex) { failure = CombineStopErrors(failure, ex); }
    }

    private OutputDeviceSelectionRequiredException? ReadDeviceLoss()
    {
        if (!_backend.OutputDeviceSelectionRequired) return null;
        string description = _backend.OutputDeviceSelectionReason
            ?? "The active output device became unavailable.";
        return new($"{description} Select an output device explicitly before playback or preview can start again.");
    }

    private readonly record struct DrainResult(
        Exception? Failure, OutputDeviceSelectionRequiredException? DeviceLoss);

    private DrainResult DrainBackend(bool stopBackend, StopReason reason)
    {
        Exception? error = null;
        OutputDeviceSelectionRequiredException? deviceLoss = null;
        lock (_backendPreparationSync)
        {
            if (stopBackend)
            {
                TryCleanup(() => _backend.Stop(flush: reason != StopReason.DeviceLost), ref error);
                // The last UI poll can precede OutputDeviceUnavailable. A
                // successful reply releases this generation, not permission
                // to open the lost device again. Reset clears that status.
                if (reason != StopReason.DeviceLost)
                    TryCleanup(() => deviceLoss = ReadDeviceLoss(), ref error);
            }
            if (reason == StopReason.Reset)
            {
                // Reset is also a recovery command. A successful reset supersedes
                // the previous stop error, but preserve both when reset fails.
                try { _backend.Reset(); error = null; }
                catch (Exception ex)
                {
                    error = error is null ? ex : new AggregateException(
                        "Playback stop and backend reset both failed.", error, ex);
                }
            }
        }
        return new(error, deviceLoss);
    }

    private async Task CompleteStopAsync(StopRequest request, Preparation? preparation, HeldCommand? command,
        bool stopBackend, bool asynchronous, Exception? failure)
    {
        StopReason reason = request.Reason;
        Exception? error = null;
        bool deviceLost = reason == StopReason.DeviceLost;
        try
        {
            TryCleanup(() => SetState(PlaybackState.Stopping), ref error);
            if (preparation is not null)
            {
                TryCleanup(preparation.Cancellation.Cancel, ref error);
                // The preparing owner hands the backend over once, even on
                // partial start. Never dispose its plan or session underneath it.
                if (await preparation.Released.Task is { } prepareError)
                    error = CombineStopErrors(error, prepareError);
            }
            if (command is not null && await command.Released.Task is { } commandError)
                error = CombineStopErrors(error, commandError);
            DrainResult drain = asynchronous
                ? await Task.Run(() => DrainBackend(stopBackend, reason))
                : DrainBackend(stopBackend, reason);
            if (drain.Failure is not null) error = CombineStopErrors(error, drain.Failure);
            if (drain.DeviceLoss is not null)
            {
                deviceLost = true;
                failure = CombineStopErrors(failure, drain.DeviceLoss);
            }
        }
        catch (Exception ex) { error = CombineStopErrors(error, ex); }

        if (!ReferenceEquals(_stopping, request) || request.Generation != _generation)
            throw new InvalidOperationException("The playback stop no longer owns this generation.");
        if (deviceLost || reason == StopReason.Reset)
            Volatile.Write(ref _knownSampleRate, 0);
        if (deviceLost || reason is StopReason.Reset or StopReason.Fault or StopReason.CommandFault
            || error is not null)
            TryCleanup(_session.InvalidateSampleDomainCaches, ref error);

        TryCleanup(() => _activeResult = null, ref error);
        TryCleanup(() => _activePlan = null, ref error);
        _activeTempoMap = null;
        ClearHeldPreviewState();
        _instrumentPresetPreviewOwner = null;
        _requestedUnderrunCount = 0;
        _bufferingRecoveryStartFrame = _bufferingRecoveryEndFrame = -1;
        _recoveryStorageFailure = null;

        if (request.Kind == PlaybackTaskKind.MainTimeline)
            _cursorTick = failure is null && error is null
                && request.Behavior == StopCursorBehavior.ReturnToPlaybackStart
                ? request.Anchor : request.Position;

        Task? restart = null;
        if (failure is null && error is null && request.Restart is { } range)
        {
            // Publish Preparing in the same transition as retiring the old
            // stop. A disposer must see either this drain or its successor.
            lock (_transition)
            {
                if (!_closing && !request.OwnerRetired)
                {
                    _stopping = null;
                    restart = StartPreparedRange(range.Start, range.End, acquireEditLock: false, asynchronous);
                }
            }
        }
        if (restart is not null)
        {
            try
            {
                await restart;
                request.Released.TrySetResult(null);
            }
            catch (Exception ex)
            {
                request.Released.TrySetResult(ex);
                throw;
            }
            return;
        }

        if (deviceLost) OutputDeviceSelectionRequired = true;
        TryCleanup(ReleaseEditLock, ref error);
        Exception? result = error is null ? failure : CombineStopErrors(failure, error);
        if (reason != StopReason.Reset || !OutputDeviceSelectionRequired || result is not null)
            LastError = result;
        ActiveTaskKind = PlaybackTaskKind.None;
        var final = result is null || deviceLost && result is OutputDeviceSelectionRequiredException
            ? PlaybackState.Stopped : PlaybackState.Error;
        try
        {
            lock (_transition)
            {
                _stopping = null;
                State = final;
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        finally { request.Released.TrySetResult(final == PlaybackState.Error ? result : null); }

        // Timer faults historically report through LastError. Command
        // failures must propagate to the exact caller which requested Stop.
        if (final == PlaybackState.Error && reason is not StopReason.DeviceLost and not StopReason.Fault)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(result!).Throw();
    }
}
