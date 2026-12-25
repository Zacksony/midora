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
        int sampleRate = PrepareBackend(token);
        token.ThrowIfCancellationRequested();
        CanonicalCompiledResult result = _session.CompileForPlayback(cursorTick, endTick, token);
        if (!result.IsConsumable || result.IsPartial)
            throw new CompilationRejectedException(result.Diagnostics);
        if (result.EndTick < result.StartTick)
            throw new InvalidOperationException("Playback range must not be reversed.");
        if (result.EndTick == result.StartTick) return new(result, null, null);
        TempoSampleMap map = new(result.TicksPerQuarterNote, result.Tempos);
        long frames = map.TickToSampleFrame(result.EndTick, result.StartTick, sampleRate);
        if (_loopRange is { } loop)
        {
            if (cursorTick < loop.StartTick)
            {
                // Even a valid lead-in must not start if the loop itself has no frame.
                if (map.TickToSampleFrame(loop.EndTick, loop.StartTick, sampleRate) == 0)
                    return new(result, null, null, SkippedAudioRange.Loop);
            }
            else if (frames == 0)
            {
                if (cursorTick == loop.StartTick)
                    return new(result, null, null, SkippedAudioRange.Loop);

                // A positive suffix already proves a positive cycle. Only the
                // collapsed suffix needs a new cold start from L, never from P.
                token.ThrowIfCancellationRequested();
                result = _session.CompileForPlayback(loop.StartTick, loop.EndTick, token);
                if (!result.IsConsumable || result.IsPartial)
                    throw new CompilationRejectedException(result.Diagnostics);
                map = new(result.TicksPerQuarterNote, result.Tempos);
                frames = map.TickToSampleFrame(result.EndTick, result.StartTick, sampleRate);
                if (frames == 0) return new(result, null, null, SkippedAudioRange.Loop);
            }
        }
        if (frames == 0) return new(result, null, null, SkippedAudioRange.Playback);
        token.ThrowIfCancellationRequested();
        MidiRenderPlan plan = _session.GetOrCreateRealtimeRenderPlan(result, sampleRate, _audibleTracks);
        token.ThrowIfCancellationRequested();
        return new(result, plan, map);
    }

    private void StartBackend(CanonicalCompiledResult result, MidiRenderPlan plan, string soundFont,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConfigureNextBufferingRecovery(result, plan);
        SetNextPlaybackCacheMode(RealtimePlaybackCacheMode.UnitPcmAndPlaybackSpan);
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
                    await Task.Run(() => _session.WaitForSourcePublication(token), token);
                    var current = await _session.EnsureCurrentCompilationAsync(token);
                    if (!current.IsConsumable)
                        throw new CompilationRejectedException(current.Diagnostics);
                }
                Task warm;
                lock (_prewarmSync) warm = _prewarmTask;
                await warm.WaitAsync(token);
            }
            else WaitForDefaultPlaybackPreparation();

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
                    else SetState(buffered ? PlaybackState.Buffering : PlaybackState.Playing);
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
