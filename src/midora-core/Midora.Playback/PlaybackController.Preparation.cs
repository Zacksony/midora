using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;

namespace Midora.Playback;

public sealed partial class PlaybackController
{
    private sealed class Preparation(CancellationToken token) : IDisposable
    {
        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(token);
        public TaskCompletionSource<Exception?> Released { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() => Cancellation.Dispose();
    }

    private Preparation? _preparing;

    private readonly record struct PreparedRange(CanonicalCompiledResult Result,
        MidiRenderPlan? Plan, TempoSampleMap? TempoMap, SkippedAudioRange? Skipped = null);

    private PreparedRange PrepareRange(long cursorTick, long? endTick, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Projecting a published revision needs no device. Let that work
        // overlap negotiation. A previously unknown format may still have
        // its own mandatory probe in progress, never race that probe.
        int previousRate = Volatile.Read(ref _knownSampleRate);
        long domain = _session.SampleDomainGeneration;
        var warm = DefaultPreparationFor(cursorTick, endTick);
        if (previousRate == 0) warm.WaitAsync(token).GetAwaiter().GetResult();
        int sampleRate = PrepareTaskOutput(PlaybackTaskKind.MainTimeline, token);
        if (sampleRate == previousRate && domain == _session.SampleDomainGeneration)
            warm.WaitAsync(token).GetAwaiter().GetResult();
        else if (previousRate != 0)
            SupersedeDefaultPreparation();
        token.ThrowIfCancellationRequested();
        CanonicalCompiledResult result = _session.CompileForPlayback(cursorTick, endTick, token);
        if (!result.IsConsumable || result.IsPartial)
            throw new CompilationRejectedException(result.Diagnostics);
        if (result.EndTick < result.StartTick)
            throw new InvalidOperationException("Playback range must not be reversed.");
        if (result.EndTick == result.StartTick) return Empty();
        TempoSampleMap map = new(result.TicksPerQuarterNote, result.Tempos);
        long frames = map.TickToSampleFrame(result.EndTick, result.StartTick, sampleRate);
        if (_loopRange is { } loop)
        {
            if (cursorTick < loop.StartTick)
            {
                // Even a valid lead-in must not start if the loop itself has no frame.
                if (map.TickToSampleFrame(loop.EndTick, loop.StartTick, sampleRate) == 0)
                    return Empty(SkippedAudioRange.Loop);
            }
            else if (frames == 0)
            {
                if (cursorTick == loop.StartTick)
                    return Empty(SkippedAudioRange.Loop);

                // A positive suffix already proves a positive cycle. Only the
                // collapsed suffix needs a new cold start from L, never from P.
                token.ThrowIfCancellationRequested();
                result = _session.CompileForPlayback(loop.StartTick, loop.EndTick, token);
                if (!result.IsConsumable || result.IsPartial)
                    throw new CompilationRejectedException(result.Diagnostics);
                map = new(result.TicksPerQuarterNote, result.Tempos);
                frames = map.TickToSampleFrame(result.EndTick, result.StartTick, sampleRate);
                if (frames == 0) return Empty(SkippedAudioRange.Loop);
            }
        }
        if (frames == 0) return Empty(SkippedAudioRange.Playback);
        token.ThrowIfCancellationRequested();
        MidiRenderPlan plan = _session.GetOrCreateRealtimeRenderPlan(result, sampleRate, _audibleTracks, token);
        token.ThrowIfCancellationRequested();
        return new(result, plan, map);

        PreparedRange Empty(SkippedAudioRange? skipped = null)
        {
            ReleaseUnusedOutput();
            return new(result, null, null, skipped);
        }
    }

    private void StartBackend(CanonicalCompiledResult result, MidiRenderPlan plan, string soundFont,
        CancellationToken cancellationToken,
        RealtimePlaybackCacheMode cache = RealtimePlaybackCacheMode.UnitPcmAndPlaybackSpan)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConfigureNextBufferingRecovery(result, plan);
        SetNextPlaybackCacheMode(cache);
        cancellationToken.ThrowIfCancellationRequested();
        if (_backend is ICancellableRealtimePlaybackStartBackend cancellable)
            cancellable.Start(plan, soundFont, _masterConfiguration, cancellationToken);
        else
            _backend.Start(plan, soundFont, _masterConfiguration);
    }

    private async Task StartPreparedRange(long cursorTick, long? endTick, bool acquireEditLock,
        bool asynchronous, CancellationToken cancellationToken = default)
    {
        using var work = new Preparation(cancellationToken);
        CancellationToken token = work.Cancellation.Token;
        _cursorTick = _lastTaskTick = cursorTick;
        if (acquireEditLock)
            _editLockLease = asynchronous ? _session.AcquirePlaybackReadLock() : _session.AcquireProjectEditLock();
        ActiveTaskKind = PlaybackTaskKind.MainTimeline;
        _preparing = work;
        Exception? failure = null;
        bool empty = false;
        SkippedAudioRange? skipped = null;
        bool buffered = false;
        try
        {
            SetState(PlaybackState.Preparing);
            string soundFont = RequireEffectiveSoundFont("Playback");
            if (asynchronous)
            {
                if (acquireEditLock)
                {
                    if (!_session.TryObserveSourcePublication())
                        await Task.Run(() => _session.WaitForSourcePublication(token), token);
                    var current = await _session.EnsureCurrentCompilationAsync(token);
                    if (!current.IsConsumable)
                        throw new CompilationRejectedException(current.Diagnostics);
                }
            }

            token.ThrowIfCancellationRequested();
            // Only the caller updates the runtime monitoring snapshot. It is
            // immutable until Playing/Buffering, including while preparing a seek.
            RebuildAudibleTracks();
            PreparedRange range = asynchronous
                ? await Task.Run(() => PrepareRange(cursorTick, endTick, token), token)
                : PrepareRange(cursorTick, endTick, token);
            token.ThrowIfCancellationRequested();

            empty = range.Plan is null;
            skipped = range.Skipped;
            if (range.Plan is { } plan)
            {
                _activeResult = range.Result;
                _activePlan = plan;
                _activeTempoMap = range.TempoMap;
                if (asynchronous)
                    await Task.Run(() => StartBackend(range.Result, plan, soundFont, token), token);
                else
                    StartBackend(range.Result, plan, soundFont, token);
                token.ThrowIfCancellationRequested();
                buffered = _backend.IsBuffering;
            }
        }
        catch (Exception ex) { failure = ex; }

        await PublishPreparedTask(work, failure, asynchronous, buffered, empty, skipped);
    }

    // The dispatcher owns publication. A competing Stop drains exactly once,
    // after the preparing thread has stopped touching the backend and plan.
    private async Task PublishPreparedTask(Preparation work, Exception? failure, bool asynchronous,
        bool buffered, bool empty = false, SkippedAudioRange? skipped = null, bool held = false)
    {
        CancellationToken token = work.Cancellation.Token;
        StopRequest? stop;
        Task? cleanup = null;
        lock (_transition)
        {
            stop = _stopping;
            _preparing = null;
            bool cancelled = token.IsCancellationRequested && failure is null or OperationCanceledException;
            work.Released.TrySetResult(cancelled ? null : failure);
            if (stop is null)
            {
                if (cancelled || failure is not null)
                {
                    cleanup = cancelled
                        ? StopCore(StopReason.User, asynchronous)
                        : StopCore(StopReason.CommandFault, asynchronous, failure: failure);
                }
                else
                {
                    LastError = null;
                    if (empty)
                    {
                        if (skipped is SkippedAudioRange.Loop) _loopRange = null;
                        if (skipped.HasValue && _stopCursorBehavior == StopCursorBehavior.ReturnToPlaybackStart)
                            _cursorTick = _taskStartTick;
                        LastSkippedRange = skipped;
                        ClearHeldPreviewState();
                        ReleaseEditLock();
                        ActiveTaskKind = PlaybackTaskKind.None;
                        SetState(PlaybackState.Stopped);
                    }
                    else
                    {
                        if (held)
                        {
                            _heldPreviewGateOpen = true;
                            LastHeldPreviewGateEndReport = null;
                        }
                        SetState(buffered ? PlaybackState.Buffering : PlaybackState.Playing);
                    }
                    return;
                }
            }
        }
        // A Stop which overtook this preparation owns its cleanup error. Do
        // not publish a second terminal state or restart a cancelled task.
        if (stop is not null) await stop.Released.Task;
        else await cleanup!;
        throw new OperationCanceledException(token);
    }
}
