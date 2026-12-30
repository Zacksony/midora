using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using System.Runtime.InteropServices;

namespace Midora.Playback;

public enum PlaybackState
{
    Stopped,
    Preparing,
    Playing,
    Buffering,
    Stopping,
    Error
}

public enum SkippedAudioRange { Playback, Loop, Preview }

public enum PlaybackTaskKind
{
    None,
    MainTimeline,
    SegmentPreview,
    EventInstrumentPreview,
    SubVoicePreview,
    InstrumentPresetPreview
}

public interface IRealtimePlaybackBackend : IDisposable
{
    int ActualSampleRate { get; }
    long PositionFrames { get; }
    long RenderPositionFrames { get; }
    bool IsBuffering { get; }
    bool IsCompleted { get; }
    bool IsFaulted { get; }
    string? FaultDescription { get; }
    bool OutputDeviceSelectionRequired { get; }
    string? OutputDeviceSelectionReason { get; }
    int Prepare();
    void Start(MidiRenderPlan plan, string soundFontPath, PlaybackMasterConfiguration master);
    void ApplyMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands);
    void Stop(bool flush);
    void Reset();
    void SelectOutputDevice(string? deviceId);
}

public interface ICancellableRealtimePlaybackPreparationBackend
{
    int Prepare(CancellationToken cancellationToken);
}

// Only an actual task may hold the unopened-for-playback output from
// format negotiation until Start. Ordinary Prepare remains probe-only.
public interface IRealtimePlaybackOutputReservation
{
    string? ActualEndpointId => null;
    int ReserveOutput(PlaybackTaskKind kind, CancellationToken cancellationToken);
    void ReleaseUnusedOutput();
}

public interface ICancellableRealtimePlaybackStartBackend
{
    void Start(MidiRenderPlan plan, string soundFontPath, PlaybackMasterConfiguration master, CancellationToken cancellationToken);
}

public interface IHeldPreviewRealtimePlaybackBackend
{
    long PauseHeldPreviewAtProducerFrontier(TimeSpan timeout);
    void ReplaceHeldPreviewFutureAndResume(
        MidiRenderPlan plan,
        long producerFrontierFrame,
        TimeSpan timeout);
    void ResumeHeldPreviewFromProducerFrontier();
}

public interface IRealtimePlaybackCacheStore : IAudioPcmCacheSessionAccess
{
    bool TryReadReusableAudio(string key, out byte[] payload);
    AudioCachePublishResult PublishReusableAudio(string key, ReadOnlySpan<byte> payload);
}

public interface IRealtimePlaybackCacheBackend
{
    void SetAudioCacheStore(IRealtimePlaybackCacheStore cacheStore);
    void SetNextPlaybackCacheMode(RealtimePlaybackCacheMode mode);
}

public interface IRealtimePlaybackSoundFontBackend
{
    void SetSoundFontSet(
        IReadOnlyList<SoundFontConfiguration> soundFonts,
        string? cacheIdentity);
}

public interface ISimplePitchAuditionRealtimePlaybackBackend
{
    void BeginPitchAudition(int pitch, int velocity, PlaybackMasterConfiguration master);
    void EndPitchAudition();
}

public enum RealtimePlaybackCacheMode
{
    Disabled,
    UnitPcm,
    UnitPcmAndPlaybackSpan
}

public readonly record struct BufferingRecoveryStatus(
    long UnderrunCount,
    long FailureFrame,
    long PreparedThroughFrame);

public interface IBufferingRecoveryRealtimePlaybackBackend
{
    void SetNextBufferingRecoveryStorage(
        AudioCacheSessionStore.AudioRecoverySpool? recoverySpool,
        long memoryFallbackFrameCapacity);

    bool HasBufferingRecoveryStorage { get; }

    // Null outside Buffering. All three values come from one committed status.
    BufferingRecoveryStatus? CurrentRecovery { get; }
    void BeginBufferingRecovery(long recoveryEndFrame, long underrunCount);
}

public sealed class OutputDeviceSelectionRequiredException : InvalidOperationException
{
    public OutputDeviceSelectionRequiredException(string message)
        : base(message)
    {
    }
}

public readonly record struct PlaybackMasterConfiguration(float VolumeDecibels, bool LimiterEnabled);

public readonly record struct HeldPreviewGateEndReport(
    long FinalGateLengthTicks,
    long ConsumedFrameAtGateEnd,
    long ProducerFrontierFrame,
    long QueuedLatencyFrameCount,
    double QueuedLatencyMilliseconds);

public sealed partial class PlaybackController : IDisposable, IAsyncDisposable
{
    private const int HeldPreviewWindowSeconds = 8;
    private const int HeldPreviewRenewalThresholdSeconds = 4;
    private static readonly TimeSpan HeldPreviewBackendTimeout = TimeSpan.FromSeconds(5);
    private readonly ProjectCompilationSession _session;
    private readonly IRealtimePlaybackBackend _backend;
    private HashSet<MidoraId> _mutedTracks = [];
    private HashSet<MidoraId> _soloTracks = [];
    private HashSet<MidoraId> _mutedSharedGroups = [];
    private HashSet<MidoraId> _soloSharedGroups = [];
    private readonly HashSet<MidoraId> _audibleTracks = [];
    private readonly object _backendPreparationSync = new();
    private readonly object _prewarmSync = new();
    private readonly CancellationTokenSource _prewarmCancellation = new();
    private Task _prewarmTask = Task.CompletedTask;
    private long _prewarmRequestGeneration;
    private bool _prewarmRunning;
    private bool _prewarmRequiresKnownRate;
    private long _supersededDefault;
    private long _prewarmDomain = -1;
    private CancellationTokenSource? _prewarmRequest;
    private int _knownSampleRate;
    private string? _knownEndpointId;
    private CanonicalCompiledResult? _activeResultValue;
    private MidiRenderPlan? _activePlanValue;
    private IDisposable? _activeResultStorage;
    private IDisposable? _activePlanStorage;
    private CanonicalCompiledResult? _activeResult
    {
        get => _activeResultValue;
        set => ReplaceActiveStorage(ref _activeResultValue, ref _activeResultStorage, value);
    }
    private MidiRenderPlan? _activePlan
    {
        get => _activePlanValue;
        set => ReplaceActiveStorage(ref _activePlanValue, ref _activePlanStorage, value);
    }

    private void ReplaceActiveStorage<T>(ref T? target, ref IDisposable? lease, T? value)
        where T : class, Midora.Common.IRetainedStorageSource
    {
        if (ReferenceEquals(target, value)) return;
        IDisposable? next = value is null ? null : _session.RetainPreparationStorage(value);
        IDisposable? previous = lease;
        target = value;
        lease = next;
        previous?.Dispose();
    }
    private TempoSampleMap? _activeTempoMap;
    private long _taskStartTick;
    private long _cursorTick;
    private long? _requestedEndTick;
    private TickRange? _loopRange;
    private IDisposable? _editLockLease;
    private Func<long, CanonicalCompiledResult>? _heldPreviewOpenCompiler;
    private Func<long, long, CanonicalCompiledResult>? _heldPreviewEndCompiler;
    private decimal _heldPreviewTempo;
    private long _heldPreviewWindowEndTick;
    private bool _heldPreviewGateOpen;
    private bool _releaseEditLockAtHeldGateEnd;
    private AudioRecoveryStorageUnavailableException? _recoveryStorageFailure;
    private long _requestedUnderrunCount;
    private long _bufferingRecoveryStartFrame = -1;
    private long _bufferingRecoveryEndFrame = -1;
    private PlaybackMasterConfiguration _masterConfiguration;
    private StopCursorBehavior _stopCursorBehavior;
    private bool _disposed;

    public PlaybackController(
        ProjectCompilationSession session,
        IRealtimePlaybackBackend backend,
        PlaybackMasterConfiguration? masterConfiguration = null,
        StopCursorBehavior stopCursorBehavior = StopCursorBehavior.ReturnToPlaybackStart)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _masterConfiguration = masterConfiguration ?? new(-0.1f, true);
        if (!Enum.IsDefined(stopCursorBehavior))
        {
            throw new ArgumentOutOfRangeException(nameof(stopCursorBehavior));
        }
        _stopCursorBehavior = stopCursorBehavior;
        if (backend is IRealtimePlaybackCacheBackend cacheBackend)
        {
            cacheBackend.SetAudioCacheStore(session);
        }
        RebuildAudibleTracks();
        _session.CompilationChanged += HandleCompilationChangedForPrewarm;
        _session.EffectiveSoundFontChanged += HandleEffectiveSoundFontChanged;
        RefreshBackendSoundFontIdentity();
    }

    public void ConfigurePlaybackPreferences(
        PlaybackMasterConfiguration masterConfiguration,
        StopCursorBehavior stopCursorBehavior)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State != PlaybackState.Stopped || ActiveTaskKind != PlaybackTaskKind.None)
        {
            throw new InvalidOperationException(
                "Playback preferences can only change while playback is stopped.");
        }
        if (!float.IsFinite(masterConfiguration.VolumeDecibels)
            || masterConfiguration.VolumeDecibels > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(masterConfiguration));
        }
        if (!Enum.IsDefined(stopCursorBehavior))
        {
            throw new ArgumentOutOfRangeException(nameof(stopCursorBehavior));
        }
        _masterConfiguration = masterConfiguration;
        _stopCursorBehavior = stopCursorBehavior;
    }

    private volatile PlaybackState _state;
    public PlaybackState State { get => _state; private set => _state = value; }
    public PlaybackTaskKind ActiveTaskKind { get; private set; }
    public Exception? LastError { get; private set; }
    public SkippedAudioRange? LastSkippedRange { get; private set; }
    public bool OutputDeviceSelectionRequired { get; private set; }
    public bool IsHeldPreviewGateOpen => _heldPreviewGateOpen;
    public HeldPreviewGateEndReport? LastHeldPreviewGateEndReport { get; private set; }
    public TickRange? LoopRange => _loopRange;
    public double? BufferingProgress
    {
        get
        {
            if (State != PlaybackState.Buffering
                || _requestedUnderrunCount == 0
                || _backend is not IBufferingRecoveryRealtimePlaybackBackend recovery
                || recovery.CurrentRecovery is not { } status
                || status.UnderrunCount != _requestedUnderrunCount
                || status.FailureFrame != _bufferingRecoveryStartFrame
                || _bufferingRecoveryStartFrame < 0
                || _bufferingRecoveryEndFrame <= _bufferingRecoveryStartFrame)
            {
                return null;
            }
            long preparedThroughFrame = Math.Clamp(
                status.PreparedThroughFrame,
                _bufferingRecoveryStartFrame,
                _bufferingRecoveryEndFrame);
            return (double)(preparedThroughFrame - _bufferingRecoveryStartFrame)
                / (_bufferingRecoveryEndFrame - _bufferingRecoveryStartFrame);
        }
    }
    public event EventHandler? StateChanged;

    public void BeginDefaultPlaybackPreparation()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequestDefaultPreparation(requireKnownRate: false);
    }

    public long CurrentTick
    {
        get
        {
            if (ActiveTaskKind is not PlaybackTaskKind.MainTimeline)
            {
                return _cursorTick;
            }
            return CurrentTaskTick;
        }
    }

    public long CurrentTaskTick
    {
        get
        {
            if (_stopping is { } pending) return pending.Position;
            if (State == PlaybackState.Preparing) return _cursorTick;
            CanonicalCompiledResult? active = _activeResult;
            TempoSampleMap? map = _activeTempoMap;
            if (active is null || map is null || State is PlaybackState.Stopped or PlaybackState.Error)
            {
                return _cursorTick;
            }
            return _lastTaskTick = map.SampleFrameToTick(
                _backend.PositionFrames, active.StartTick, _backend.ActualSampleRate, active.EndTick);
        }
    }

    public void Start(long? cursorTick = null, long? endTick = null) =>
        FinishInline(StartCore(cursorTick, endTick, asynchronous: false, default));

    public async Task StartAsync(long? cursorTick = null, long? endTick = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (State == PlaybackState.Error && !OutputDeviceSelectionRequired)
            await ResetPlaybackEngineAsync();
        await StartCore(cursorTick, endTick, asynchronous: true, cancellationToken);
    }

    private Task StartCore(long? cursorTick, long? endTick, bool asynchronous, CancellationToken token)
    {
        EnsureCanStartTask();
        long effectiveCursorTick = cursorTick ?? _cursorTick;
        if (effectiveCursorTick < 0 || endTick.HasValue && endTick < effectiveCursorTick)
        {
            throw new ArgumentOutOfRangeException(nameof(cursorTick), "Playback requires a non-negative, non-reversed range.");
        }
        long? effectiveEndTick = EffectiveEndTick(endTick);
        if (effectiveEndTick < effectiveCursorTick)
        {
            throw new ArgumentOutOfRangeException(nameof(cursorTick),
                "The effective playback or loop end must not precede the playback cursor.");
        }
        _ = RequireEffectiveSoundFont("Playback");
        _taskStartTick = effectiveCursorTick;
        _cursorTick = effectiveCursorTick;
        _requestedEndTick = endTick;
        return StartPreparedRange(effectiveCursorTick, effectiveEndTick, acquireEditLock: true, asynchronous, token);
    }

    public void StartEventInstrumentPreview(EventInstrumentPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureCanStartTask();
        StartPreview(
            () => new PreviewCompiler().CompileEventInstrument(_session.Project, request),
            request.SubVoiceId.HasValue
                ? PlaybackTaskKind.SubVoicePreview
                : PlaybackTaskKind.EventInstrumentPreview);
    }

    private Guid? _instrumentPresetPreviewOwner;

    public void StartInstrumentPresetPreview(Guid owner, InstrumentPresetPreviewRequest request, bool held,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (owner == Guid.Empty) throw new ArgumentException("A preview owner is required.", nameof(owner));
        request.Validate();
        EnsureCanStartTask();
        _instrumentPresetPreviewOwner = owner;
        try
        {
            if (held)
                FinishInline(StartHeldPreviewCore(window => InstrumentPresetPreviewCompiler.Compile(request, heldWindowEndTick: window),
                    (_, effective) => InstrumentPresetPreviewCompiler.Compile(request, effectiveGateEndTick: effective),
                    InstrumentPresetPreviewCompiler.Tempo, PlaybackTaskKind.InstrumentPresetPreview, false,
                InstrumentPresetPreviewCompiler.TicksPerQuarterNote, cancellationToken: cancellationToken));
            else StartPreview(() => InstrumentPresetPreviewCompiler.Compile(request), PlaybackTaskKind.InstrumentPresetPreview,
                cancellationToken);
        }
        catch
        {
            _instrumentPresetPreviewOwner = null;
            throw;
        }
    }

    public void StopInstrumentPresetPreview(Guid owner)
    {
        if (_instrumentPresetPreviewOwner != owner) return;
        try
        {
            if (ActiveTaskKind == PlaybackTaskKind.InstrumentPresetPreview)
                FinishInline(StopCore(StopReason.Preview, asynchronous: false));
        }
        finally { _instrumentPresetPreviewOwner = null; }
    }

    public void ReleaseInstrumentPresetPreviewKey(Guid owner)
    {
        if (_instrumentPresetPreviewOwner == owner && ActiveTaskKind == PlaybackTaskKind.InstrumentPresetPreview
            && IsHeldPreviewGateOpen) EndHeldPreviewGate();
    }

    public void BeginPitchAudition(int pitch, int velocity)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pitch is < 0 or > 127 || velocity is < 1 or > 127)
        {
            throw new ArgumentOutOfRangeException(nameof(pitch));
        }
        if (State != PlaybackState.Stopped || ActiveTaskKind != PlaybackTaskKind.None)
        {
            throw new InvalidOperationException(
                "Pitch audition is unavailable while a formal audio task is active.");
        }
        _ = RequireEffectiveSoundFont("Pitch audition");
        if (_backend is not ISimplePitchAuditionRealtimePlaybackBackend auditionBackend)
        {
            throw new NotSupportedException(
                "The selected realtime backend does not support simple pitch audition.");
        }
        lock (_backendPreparationSync)
        {
            auditionBackend.BeginPitchAudition(pitch, velocity, _masterConfiguration);
            if (_backend.ActualSampleRate > 0) ObserveSampleRate(_backend.ActualSampleRate);
        }
    }

    public void EndPitchAudition()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State is PlaybackState.Stopping or PlaybackState.Preparing) return;
        if (_backend is ISimplePitchAuditionRealtimePlaybackBackend auditionBackend)
        {
            auditionBackend.EndPitchAudition();
        }
    }

    public void StartHeldEventInstrumentPreview(EventInstrumentPreviewRequest request) =>
        FinishInline(StartKeyboardGate(request, asynchronous: false));

    public Task StartHeldEventInstrumentPreviewAsync(EventInstrumentPreviewRequest request, CancellationToken cancellationToken = default) =>
        StartKeyboardGate(request, asynchronous: true, cancellationToken);

    private Task StartKeyboardGate(EventInstrumentPreviewRequest request, bool asynchronous, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.GateLengthTicks.HasValue)
        {
            throw new ArgumentException(
                "A held-preview Gate Start must not carry a final Gate Length.",
                nameof(request));
        }
        decimal previewTempo = ResolvePreviewTempo(_session.Project, request);
        request = request with { Tempo = previewTempo };
        return StartHeldPreviewCore(
            windowEndTick => new PreviewCompiler().CompileHeldEventInstrumentGateOpen(
                _session.Project,
                request,
                windowEndTick),
            (finalGateLength, effectiveGateEndTick) =>
                new PreviewCompiler().CompileHeldEventInstrumentGateEnd(
                    _session.Project,
                    request,
                    finalGateLength,
                    effectiveGateEndTick),
            previewTempo,
            request.SubVoiceId.HasValue
                ? PlaybackTaskKind.SubVoicePreview
                : PlaybackTaskKind.EventInstrumentPreview,
            releaseEditLockAtGateEnd: false, asynchronous: asynchronous, cancellationToken: cancellationToken);
    }

    public void StartHeldSegmentPitchRulerPreview(
        MidoraId trackId,
        MidoraId segmentId,
        int pitch,
        int velocity,
        decimal previewTempo)
    {
        LogicalTrack track = _session.Project.Tracks.FirstOrDefault(value => value.Id == trackId)
            ?? throw new ArgumentOutOfRangeException(nameof(trackId));
        Segment segment = track.Segments.FirstOrDefault(value => value.Id == segmentId)
            ?? throw new ArgumentOutOfRangeException(nameof(segmentId));
        MidoraId instrumentId = _session.Project.ResolveEventInstrumentDefinitionId(track)
            ?? throw new InvalidOperationException(
                "Pitch Ruler preview requires a bound Event Instrument.");
        if (!_session.Project.EventInstruments.Any(value => value.Id == instrumentId))
        {
            throw new InvalidOperationException(
                "The Pitch Ruler preview Event Instrument binding is missing or damaged.");
        }
        StartHeldEventInstrumentPreview(new EventInstrumentPreviewRequest(
            instrumentId,
            Pitch: pitch,
            Velocity: velocity,
            Tempo: previewTempo,
            CursorTick: segment.ProjectStartTick));
    }

    public void StartHeldSegmentNotePreview(SegmentNotePreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        LogicalTrack track = _session.Project.Tracks.FirstOrDefault(
            value => value.Id == request.TrackId)
            ?? throw new ArgumentOutOfRangeException(nameof(request));
        Segment segment = track.Segments.FirstOrDefault(value => value.Id == request.SegmentId)
            ?? throw new ArgumentOutOfRangeException(nameof(request));
        long projectStartTick = checked(
            segment.ProjectStartTick + (request.StartTick - segment.ContentOffsetTick));
        decimal previewTempo = ResolvePreviewTempo(_session.Project, projectStartTick);
        FinishInline(StartHeldPreviewCore(
            windowLengthTicks => new PreviewCompiler().CompileHeldSegmentNoteGateOpen(
                _session.Project,
                request,
                windowLengthTicks),
            (finalGateLength, effectiveGateEndTick) =>
                new PreviewCompiler().CompileHeldSegmentNoteGateEnd(
                    _session.Project,
                    request,
                    finalGateLength,
                    effectiveGateEndTick),
            previewTempo,
            PlaybackTaskKind.EventInstrumentPreview,
            releaseEditLockAtGateEnd: true));
    }

    private async Task StartHeldPreviewCore(
        Func<long, CanonicalCompiledResult> compileOpen,
        Func<long, long, CanonicalCompiledResult> compileEnd,
        decimal previewTempo,
        PlaybackTaskKind taskKind,
        bool releaseEditLockAtGateEnd,
        int? ticksPerQuarterNote = null,
        bool asynchronous = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compileOpen);
        ArgumentNullException.ThrowIfNull(compileEnd);
        EnsureCanStartTask();
        if (_backend is not IHeldPreviewRealtimePlaybackBackend)
        {
            throw new NotSupportedException(
                "The selected realtime backend does not support causal held Preview.");
        }
        _ = RequireEffectiveSoundFont("Held Preview");

        using var work = new Preparation(cancellationToken);
        var token = work.Cancellation.Token;
        token.ThrowIfCancellationRequested();
        _editLockLease = asynchronous ? _session.AcquirePlaybackReadLock() : _session.AcquireProjectEditLock();
        ActiveTaskKind = taskKind;
        if (asynchronous) _preparing = work;
        Exception? failure = null;
        bool buffering = false;
        try
        {
            SetState(PlaybackState.Preparing);
            string soundFont = RequireEffectiveSoundFont("Held Preview");
            long initialWindowEndTick = CalculateHeldPreviewWindowTicks(
                ticksPerQuarterNote ?? _session.Project.TicksPerQuarterNote, previewTempo, HeldPreviewWindowSeconds);
            PreparedRange Prepare()
            {
                if (asynchronous) _session.WaitForSourcePublication(token);
                token.ThrowIfCancellationRequested();
                CanonicalCompiledResult result = compileOpen(initialWindowEndTick);
                RequireConsumablePreview(result);
                token.ThrowIfCancellationRequested();
                int rate = PrepareTaskOutput(taskKind, token);
                token.ThrowIfCancellationRequested();
                var plan = MidiRenderPlanAdapter.CreateRealtime(result, rate, token);
                return new(result, plan, new(result.TicksPerQuarterNote, result.Tempos));
            }
            PreparedRange range = asynchronous ? await Task.Run(Prepare, token) : Prepare();
            token.ThrowIfCancellationRequested();
            _activeResult = range.Result;
            _activePlan = range.Plan!;
            _activeTempoMap = range.TempoMap;
            void Start() => StartBackend(range.Result, range.Plan!, soundFont, token, RealtimePlaybackCacheMode.Disabled);
            if (asynchronous) await Task.Run(Start, token);
            else Start();
            token.ThrowIfCancellationRequested();
            buffering = _backend.IsBuffering;
            _heldPreviewOpenCompiler = compileOpen;
            _heldPreviewEndCompiler = compileEnd;
            _heldPreviewTempo = previewTempo;
            _heldPreviewWindowEndTick = initialWindowEndTick;
            _releaseEditLockAtHeldGateEnd = releaseEditLockAtGateEnd;
        }
        catch (Exception error) { failure = error; }
        await PublishPreparedTask(work, failure, asynchronous, buffering, held: true);
    }

    public HeldPreviewGateEndReport EndHeldPreviewGate(long? finalGateLengthTicks = null) =>
        EndHeldGateCore(finalGateLengthTicks, asynchronous: false).GetAwaiter().GetResult();

    public Task<HeldPreviewGateEndReport> EndHeldPreviewGateAsync(long? finalGateLengthTicks = null) =>
        EndHeldGateCore(finalGateLengthTicks, asynchronous: true);

    private async Task<HeldPreviewGateEndReport> EndHeldGateCore(long? finalGateLengthTicks, bool asynchronous)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Key-up can arrive inside the renewal's acknowledgement wait. Retain
        // the original input length, not the dispatcher resumption time.
        HeldCommand? renewal = asynchronous && _heldCommand is { Renewing: true } pending ? pending : null;
        if (renewal is not null)
        {
            if (await renewal.Released.Task is { } error)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            if (renewal.Generation != _generation) throw new HeldPreviewInterruptedException();
        }
        if (!_heldPreviewGateOpen
            || _heldPreviewEndCompiler is null
            || _activeResult is null
            || _activePlan is null
            || _activeTempoMap is null
            || _backend is not IHeldPreviewRealtimePlaybackBackend heldBackend
            || State is not PlaybackState.Playing and not PlaybackState.Buffering)
        {
            throw new InvalidOperationException("No held-preview Gate is active.");
        }
        if (finalGateLengthTicks.HasValue && finalGateLengthTicks.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(finalGateLengthTicks));
        }

        HeldCommand command = BeginHeldCommand(renewing: false, renewal);
        HeldPreviewGateEndReport result;
        try
        {
            result = ApplyGateEnd();
        }
        catch (Exception exception)
        {
            if (ReleaseHeldCommand(command, exception, asynchronous) is { } cleanup) await cleanup;
            throw;
        }
        _ = ReleaseHeldCommand(command, null, asynchronous);
        return result;

        HeldPreviewGateEndReport ApplyGateEnd()
        {
            long consumedFrame = _backend.PositionFrames;
            long producerFrontier = heldBackend.PauseHeldPreviewAtProducerFrontier(
                HeldPreviewBackendTimeout);
            long frozenGateLength = finalGateLengthTicks
                ?? Math.Max(
                    1,
                    _activeTempoMap.SampleFrameToTick(
                        consumedFrame,
                        _activeResult.StartTick,
                        _backend.ActualSampleRate,
                        _activeResult.EndTick) - _activeResult.StartTick);
            long effectiveGateEndTick = Math.Max(
                1,
                FirstTickAtOrAfterFrame(
                    _activeTempoMap,
                    producerFrontier,
                    _activeResult.StartTick,
                    _backend.ActualSampleRate,
                    _activeResult.EndTick) - _activeResult.StartTick);
            CanonicalCompiledResult continuation = _heldPreviewEndCompiler(
                frozenGateLength,
                effectiveGateEndTick);
            RequireConsumablePreview(continuation);
            MidiRenderPlan continuationPlan = MidiRenderPlanAdapter.CreateRealtime(
                continuation,
                _backend.ActualSampleRate);
            MidiRenderPlan replacement = MidiRenderPlanSplicer
                .SpliceHeldGateEndAtProducerFrontier(
                    _activePlan,
                    continuationPlan,
                    producerFrontier);
            using IDisposable replacementResultStorage = _session.RetainPreparationStorage(continuation);
            using IDisposable replacementPlanStorage = _session.RetainPreparationStorage(replacement);
            heldBackend.ReplaceHeldPreviewFutureAndResume(
                replacement,
                producerFrontier,
                HeldPreviewBackendTimeout);
            _activeResult = continuation;
            _activePlan = replacement;
            _activeTempoMap = new(
                continuation.TicksPerQuarterNote,
                continuation.Tempos);
            _heldPreviewGateOpen = false;
            _heldPreviewOpenCompiler = null;
            _heldPreviewEndCompiler = null;
            _heldPreviewTempo = 0;
            _heldPreviewWindowEndTick = 0;
            if (_releaseEditLockAtHeldGateEnd && _stopping is null)
            {
                ReleaseEditLock();
            }
            _releaseEditLockAtHeldGateEnd = false;
            long latencyFrames = Math.Max(0, producerFrontier - consumedFrame);
            HeldPreviewGateEndReport report = new(
                frozenGateLength,
                consumedFrame,
                producerFrontier,
                latencyFrames,
                latencyFrames * 1_000d / _backend.ActualSampleRate);
            LastHeldPreviewGateEndReport = report;
            return report;
        }
    }

    public void CancelHeldPreview()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_heldPreviewGateOpen)
        {
            return;
        }
        FinishInline(StopCore(StopReason.Preview, asynchronous: false));
    }

    public void StartSegmentPreview(MidoraId trackId, MidoraId segmentId)
    {
        EnsureCanStartTask();
        StartPreview(
            () => new PreviewCompiler().CompileSegment(_session.Project, trackId, segmentId),
            PlaybackTaskKind.SegmentPreview);
    }

    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FinishInline(StopCore(StopReason.User, asynchronous: false));
    }

    public void SelectOutputDevice(string? deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (deviceId is { Length: 0 })
        {
            throw new ArgumentException(
                "The output device ID must be null for System Default or non-empty.",
                nameof(deviceId));
        }
        if (State != PlaybackState.Stopped || ActiveTaskKind != PlaybackTaskKind.None)
        {
            throw new InvalidOperationException(
                "The playback output device can only be selected while playback is stopped.");
        }

        lock (_backendPreparationSync)
        {
            _backend.SelectOutputDevice(deviceId);
            Volatile.Write(ref _knownSampleRate, 0);
            _knownEndpointId = null;
            _session.InvalidateSampleDomainCaches();
        }
        OutputDeviceSelectionRequired = false;
        LastError = null;
        BeginDefaultPlaybackPreparation();
    }

    public void Seek(long tick) => FinishInline(SeekCore(tick, asynchronous: false));
    public Task SeekAsync(long tick) => SeekCore(tick, asynchronous: true);

    private Task SeekCore(long tick, bool asynchronous)
    {
        RejectDuringTransition();
        if (tick < 0)
            throw new ArgumentOutOfRangeException(nameof(tick));
        if ((State is PlaybackState.Playing or PlaybackState.Buffering)
            && ActiveTaskKind == PlaybackTaskKind.MainTimeline)
        {
            long? end = EffectiveEndTick(_requestedEndTick);
            if (end < tick)
                throw new ArgumentOutOfRangeException(nameof(tick),
                    "The seek target must not follow the effective playback or loop end.");
            return StopCore(StopReason.Restart, asynchronous, new(tick, end));
        }
        if (ActiveTaskKind != PlaybackTaskKind.None)
            throw new InvalidOperationException("Seek is unavailable in the current playback state.");
        _cursorTick = tick;
        return Task.CompletedTask;
    }

    public void SetLoop(TickRange? range) => FinishInline(SetLoopCore(range, asynchronous: false));
    public Task SetLoopAsync(TickRange? range) => SetLoopCore(range, asynchronous: true);

    private Task SetLoopCore(TickRange? range, bool asynchronous)
    {
        RejectDuringTransition();
        if (range.HasValue && (!range.Value.IsValid || range.Value.Length <= 0))
            throw new ArgumentOutOfRangeException(nameof(range));
        if (_loopRange == range) return Task.CompletedTask;
        _loopRange = range;
        if (ActiveTaskKind != PlaybackTaskKind.MainTimeline
            || State is not PlaybackState.Playing and not PlaybackState.Buffering)
            return Task.CompletedTask;

        long tick = CurrentTick;
        if (range is { } loop)
            return StopCore(StopReason.Restart, asynchronous,
                new(tick >= loop.EndTick ? loop.StartTick : tick, loop.EndTick));
        return _requestedEndTick.HasValue && tick >= _requestedEndTick.Value
            ? StopCore(StopReason.Completed, asynchronous)
            : StopCore(StopReason.Restart, asynchronous, new(tick, _requestedEndTick));
    }

    public void Update() => FinishInline(UpdateCore(asynchronous: false));
    public Task UpdateAsync() => UpdateCore(asynchronous: true);

    private Task UpdateCore(bool asynchronous)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State is not PlaybackState.Playing and not PlaybackState.Buffering
            || _stopping is not null || _heldCommand is not null)
            return Task.CompletedTask;
        try
        {
            if (ReadDeviceLoss() is { } loss)
                return StopCore(StopReason.DeviceLost, asynchronous, failure: loss);
            if (_backend.IsFaulted)
                return StopCore(StopReason.Fault, asynchronous, failure: new InvalidOperationException(
                    _backend.FaultDescription ?? "The realtime playback backend reported an unrecoverable fault."));

            // The callback can release and relatch between two UI polls.
            if (_backend is IBufferingRecoveryRealtimePlaybackBackend recoveryBackend)
            {
                if (recoveryBackend.CurrentRecovery is { } status)
                {
                    BeginBufferingRecovery(recoveryBackend, status);
                    SetState(PlaybackState.Buffering);
                    return Task.CompletedTask;
                }
            }
            else if (_backend.IsBuffering)
                throw new NotSupportedException(
                    "The selected realtime backend cannot prepare a complete natural recovery interval.");
            if (_heldPreviewGateOpen)
            {
                try
                {
                    if (ExtendHeldPreviewWindowIfNeeded(asynchronous) is { } stop) return stop;
                }
                catch (Exception ex) { return StopCore(StopReason.CommandFault, asynchronous, failure: ex); }
            }
            SetState(PlaybackState.Playing);
            if (State != PlaybackState.Playing || !_backend.IsCompleted)
                return Task.CompletedTask;
            return _loopRange is { } loop && ActiveTaskKind == PlaybackTaskKind.MainTimeline
                ? StopCore(StopReason.Restart, asynchronous, new(loop.StartTick, loop.EndTick))
                : StopCore(StopReason.Completed, asynchronous);
        }
        catch (Exception ex) when (_stopping is null)
        {
            return StopCore(StopReason.Fault, asynchronous, failure: ex);
        }
    }

    public void SetTrackMuted(MidoraId trackId, bool muted)
    {
        RejectDuringTransition();
        EnsureTrackExists(trackId);
        bool changed = muted ? _mutedTracks.Add(trackId) : _mutedTracks.Remove(trackId);
        if (!changed) return;
        try
        {
            ApplyMonitoringChange();
        }
        catch
        {
            if (muted) _mutedTracks.Remove(trackId);
            else _mutedTracks.Add(trackId);
            RebuildAudibleTracks();
            throw;
        }
    }

    public void SetTrackSolo(MidoraId trackId, bool solo)
    {
        RejectDuringTransition();
        EnsureTrackExists(trackId);
        bool changed = solo ? _soloTracks.Add(trackId) : _soloTracks.Remove(trackId);
        if (!changed) return;
        try
        {
            ApplyMonitoringChange();
        }
        catch
        {
            if (solo) _soloTracks.Remove(trackId);
            else _soloTracks.Add(trackId);
            RebuildAudibleTracks();
            throw;
        }
    }

    public void ResetMonitoringStates() => ReplaceMonitoringStates([], [], [], []);

    /// <summary>Publishes a complete monitoring snapshot in one audible transition, including rollback.</summary>
    public void ReplaceMonitoringStates(
        IReadOnlyCollection<MidoraId> muted, IReadOnlyCollection<MidoraId> solo,
        IReadOnlyCollection<MidoraId> mutedGroups, IReadOnlyCollection<MidoraId> soloGroups)
    {
        RejectDuringTransition();
        if (_mutedTracks.SetEquals(muted) && _soloTracks.SetEquals(solo)
            && _mutedSharedGroups.SetEquals(mutedGroups) && _soloSharedGroups.SetEquals(soloGroups))
            return;

        var project = _session.Project;
        var tracks = project.Tracks.Select(t => t.Id).Concat(project.PureMidiTracks.Select(t => t.Id)).ToHashSet();
        var groups = project.EventInstrumentUsages.Select(g => g.Id)
            .Concat(project.MidiChannelRoots.Select(g => g.Id)).ToHashSet();
        if (!tracks.IsSupersetOf(muted) || !tracks.IsSupersetOf(solo)
            || !groups.IsSupersetOf(mutedGroups) || !groups.IsSupersetOf(soloGroups))
            throw new InvalidOperationException("The monitoring targets have changed.");

        var previous = (_mutedTracks, _soloTracks, _mutedSharedGroups, _soloSharedGroups);
        (_mutedTracks, _soloTracks, _mutedSharedGroups, _soloSharedGroups) =
            (new HashSet<MidoraId>(muted), new HashSet<MidoraId>(solo),
                new HashSet<MidoraId>(mutedGroups), new HashSet<MidoraId>(soloGroups));
        try { ApplyMonitoringChange(); }
        catch
        {
            (_mutedTracks, _soloTracks, _mutedSharedGroups, _soloSharedGroups) = previous;
            RebuildAudibleTracks();
            throw;
        }
    }

    public void SetTrackAudible(MidoraId trackId, bool audible) => SetTrackMuted(trackId, !audible);

    public void ResetPlaybackEngine() => FinishInline(StopCore(StopReason.Reset, asynchronous: false));

    /// <summary>
    /// Initializes the current realtime backend and keeps its persistent audio Worker ready for
    /// subsequent playback and preview. This does not compile Project content or start playback.
    /// </summary>
    public int WarmUpAudioBackend(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State != PlaybackState.Stopped || ActiveTaskKind != PlaybackTaskKind.None)
        {
            throw new InvalidOperationException(
                "The audio Worker can only be initialized while playback is stopped.");
        }
        _ = RequireEffectiveSoundFont("Audio Worker initialization");
        return PrepareBackend(cancellationToken);
    }

    public void RecoverFromError()
    {
        if (State == PlaybackState.Error)
        {
            ResetPlaybackEngine();
        }
    }

    public void Dispose() => FinishInline(DisposeCore(asynchronous: false));
    public ValueTask DisposeAsync() => new(DisposeCore(asynchronous: true));

    private Task? _disposeTask;

    private Task DisposeCore(bool asynchronous)
    {
        lock (_transition)
        {
            if (_disposed) return Task.CompletedTask;
            if (_disposeTask is { } prior) return prior;
            if (!asynchronous && (_stopping is not null || _preparing is not null || _heldCommand is not null))
                throw new InvalidOperationException("Use DisposeAsync to drain a pending playback transition.");
            _closing = true;
            return _disposeTask = DisposeOwnedAsync(asynchronous);
        }
    }

    private async Task DisposeOwnedAsync(bool asynchronous)
    {
        _session.CompilationChanged -= HandleCompilationChangedForPrewarm;
        _session.EffectiveSoundFontChanged -= HandleEffectiveSoundFontChanged;
        // Reserve the stop synchronously. A pending start may itself be
        // awaiting this warm-up: do not let it start the device, or fail its
        // own cleanup because the controller is closing, while we wait.
        Task? drain = _stopping is { } pending ? pending.Released.Task
            : State is not PlaybackState.Stopped and not PlaybackState.Error
                ? StopCore(StopReason.Dispose, asynchronous)
                : null;
        Exception? failure = null;
        TryCleanup(_prewarmCancellation.Cancel, ref failure);
        Task warm;
        lock (_prewarmSync) warm = _prewarmTask;
        try
        {
            if (asynchronous) await warm;
            else warm.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (_prewarmCancellation.IsCancellationRequested) { }
        catch (Exception ex) { failure = CombineStopErrors(failure, ex); }

        if (drain is not null)
        {
            try { await drain; }
            catch { ReleaseEditLock(); } // LastError retains any backend cleanup failure.
        }
        try
        {
            if (asynchronous) await Task.Run(_backend.Dispose);
            else _backend.Dispose();
        }
        catch (Exception ex) { failure = CombineStopErrors(failure, ex); }
        finally
        {
            TryCleanup(() => _activeResult = null, ref failure);
            TryCleanup(() => _activePlan = null, ref failure);
            _prewarmCancellation.Dispose();
            _disposed = true;
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public void SetSharedGroupMuted(MidoraId sharedGroupId, bool muted)
    {
        RejectDuringTransition();
        EnsureSharedGroupExists(sharedGroupId);
        bool changed = muted
            ? _mutedSharedGroups.Add(sharedGroupId)
            : _mutedSharedGroups.Remove(sharedGroupId);
        if (!changed) return;
        try
        {
            ApplyMonitoringChange();
        }
        catch
        {
            if (muted) _mutedSharedGroups.Remove(sharedGroupId);
            else _mutedSharedGroups.Add(sharedGroupId);
            RebuildAudibleTracks();
            throw;
        }
    }

    public void SetSharedGroupSolo(MidoraId sharedGroupId, bool solo)
    {
        RejectDuringTransition();
        EnsureSharedGroupExists(sharedGroupId);
        bool changed = solo
            ? _soloSharedGroups.Add(sharedGroupId)
            : _soloSharedGroups.Remove(sharedGroupId);
        if (!changed) return;
        try
        {
            ApplyMonitoringChange();
        }
        catch
        {
            if (solo) _soloSharedGroups.Remove(sharedGroupId);
            else _soloSharedGroups.Add(sharedGroupId);
            RebuildAudibleTracks();
            throw;
        }
    }

    private void HandleEffectiveSoundFontChanged(object? sender, EventArgs e) =>
        RefreshBackendSoundFontIdentity();

    private void RefreshBackendSoundFontIdentity()
    {
        if (_backend is not IRealtimePlaybackSoundFontBackend soundFontBackend)
        {
            return;
        }
        IReadOnlyList<SoundFontConfiguration> soundFonts =
            _session.EffectiveSoundFontConfigurations;
        string? identity = soundFonts.Count == 0
            ? null
            : _session.EffectiveSoundFontSetCacheIdentity;
        lock (_backendPreparationSync)
        {
            soundFontBackend.SetSoundFontSet(soundFonts, identity);
            Volatile.Write(ref _knownSampleRate, 0);
        }
    }

    private void StartPreview(Func<CanonicalCompiledResult> compile, PlaybackTaskKind taskKind,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(compile);
        if (State != PlaybackState.Stopped || ActiveTaskKind != PlaybackTaskKind.None)
        {
            throw new InvalidOperationException("A playback or preview task is already active.");
        }
        _ = RequireEffectiveSoundFont("Preview");

        try
        {
            _editLockLease = _session.AcquireProjectEditLock();
            ActiveTaskKind = taskKind;
            SetState(PlaybackState.Preparing);
            string soundFont = RequireEffectiveSoundFont("Preview");
            CanonicalCompiledResult compiled = compile();
            if (!compiled.IsConsumable)
            {
                throw new CompilationRejectedException(compiled.Diagnostics);
            }
            cancellationToken.ThrowIfCancellationRequested();
            int actualSampleRate = PrepareTaskOutput(taskKind, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            bool shortPreview = compiled.EndTick > compiled.StartTick
                && TempoSampleMap.ProjectFrameCount(compiled, actualSampleRate) == 0;
            if (compiled.EndTick <= compiled.StartTick || shortPreview)
            {
                ReleaseUnusedOutput();
                _instrumentPresetPreviewOwner = null;
                LastSkippedRange = shortPreview ? SkippedAudioRange.Preview : null;
                LastError = null;
                ReleaseEditLock();
                ActiveTaskKind = PlaybackTaskKind.None;
                SetState(PlaybackState.Stopped);
                return;
            }
            MidiRenderPlan plan = MidiRenderPlanAdapter.CreateRealtime(compiled, actualSampleRate, cancellationToken);
            _activeResult = compiled;
            _activePlan = plan;
            StartBackend(compiled, plan, soundFont, cancellationToken, taskKind == PlaybackTaskKind.SegmentPreview
                ? RealtimePlaybackCacheMode.UnitPcm
                : RealtimePlaybackCacheMode.Disabled);
            cancellationToken.ThrowIfCancellationRequested();
            _activeTempoMap = new(compiled.TicksPerQuarterNote, compiled.Tempos);
            LastError = null;
            SetState(_backend.IsBuffering ? PlaybackState.Buffering : PlaybackState.Playing);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            FinishInline(StopCore(StopReason.Preview, asynchronous: false));
            throw;
        }
        catch (Exception exception)
        {
            FinishInline(StopCore(StopReason.CommandFault, asynchronous: false, failure: exception));
            throw;
        }
    }

    private Task? ExtendHeldPreviewWindowIfNeeded(bool asynchronous)
    {
        if (!_heldPreviewGateOpen
            || _heldPreviewOpenCompiler is null
            || _activePlan is null
            || _backend is not IHeldPreviewRealtimePlaybackBackend heldBackend)
        {
            return null;
        }
        long thresholdFrames = checked(
            (long)_backend.ActualSampleRate * HeldPreviewRenewalThresholdSeconds);
        if (_activePlan.TotalFrameCount - _backend.RenderPositionFrames > thresholdFrames)
        {
            return null;
        }

        HeldCommand command = BeginHeldCommand(renewing: true);
        Exception? error = null;
        try { ExtendHeldPreviewWindow(heldBackend); }
        catch (Exception ex) { error = ex; }
        return ReleaseHeldCommand(command, error, asynchronous);
    }

    private void ExtendHeldPreviewWindow(IHeldPreviewRealtimePlaybackBackend heldBackend)
    {
        long producerFrontier = heldBackend.PauseHeldPreviewAtProducerFrontier(
            HeldPreviewBackendTimeout);
        long extensionTicks = CalculateHeldPreviewWindowTicks(
            _activeResult?.TicksPerQuarterNote ?? _session.Project.TicksPerQuarterNote,
            _heldPreviewTempo,
            HeldPreviewWindowSeconds);
        long replacementWindowEndTick = _heldPreviewWindowEndTick >= long.MaxValue - extensionTicks
            ? long.MaxValue
            : _heldPreviewWindowEndTick + extensionTicks;
        if (replacementWindowEndTick == _heldPreviewWindowEndTick)
        {
            heldBackend.ResumeHeldPreviewFromProducerFrontier();
            return;
        }
        CanonicalCompiledResult expanded = _heldPreviewOpenCompiler!(
            replacementWindowEndTick);
        RequireConsumablePreview(expanded);
        MidiRenderPlan expandedPlan = MidiRenderPlanAdapter.CreateRealtime(
            expanded,
            _backend.ActualSampleRate);
        MidiRenderPlan replacement = MidiRenderPlanSplicer.SpliceAtProducerFrontier(
            _activePlan!,
            expandedPlan,
            producerFrontier);
        using IDisposable replacementResultStorage = _session.RetainPreparationStorage(expanded);
        using IDisposable replacementPlanStorage = _session.RetainPreparationStorage(replacement);
        heldBackend.ReplaceHeldPreviewFutureAndResume(
            replacement,
            producerFrontier,
            HeldPreviewBackendTimeout);
        _activeResult = expanded;
        _activePlan = replacement;
        _activeTempoMap = new(expanded.TicksPerQuarterNote, expanded.Tempos);
        _heldPreviewWindowEndTick = replacementWindowEndTick;
    }

    private static long CalculateHeldPreviewWindowTicks(
        int ticksPerQuarterNote,
        decimal tempo,
        int seconds)
    {
        if (tempo <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tempo), "Preview Tempo must be positive.");
        }
        try
        {
            decimal ticks = decimal.Ceiling(
                checked(tempo * ticksPerQuarterNote * seconds / 60m));
            return ticks >= long.MaxValue ? long.MaxValue : Math.Max(1, checked((long)ticks));
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    private static decimal ResolvePreviewTempo(
        MidoraProject project,
        EventInstrumentPreviewRequest request) => request.Tempo
        ?? ResolvePreviewTempo(project, request.CursorTick);

    private static decimal ResolvePreviewTempo(
        MidoraProject project,
        long tick)
    {
        var snapshot = project.Conductor.Tempos.CaptureQuerySnapshot();
        return snapshot.TryGetAtOrBeforeTick(tick, out var value) ? value.BeatsPerMinute
            : snapshot.Count != 0 ? snapshot.GetByOrdinal(0).BeatsPerMinute : 120m;
    }

    private static long FirstTickAtOrAfterFrame(
        TempoSampleMap map,
        long frame,
        long originTick,
        int sampleRate,
        long maximumTick)
    {
        long tick = map.SampleFrameToTick(frame, originTick, sampleRate, maximumTick);
        if (tick < maximumTick
            && map.TickToSampleFrame(tick, originTick, sampleRate) < frame)
        {
            tick++;
        }
        return tick;
    }

    private static void RequireConsumablePreview(CanonicalCompiledResult compiled)
    {
        if (!compiled.IsConsumable)
        {
            throw new CompilationRejectedException(compiled.Diagnostics);
        }
    }

    private void ClearHeldPreviewState()
    {
        _heldPreviewOpenCompiler = null;
        _heldPreviewEndCompiler = null;
        _heldPreviewTempo = 0;
        _heldPreviewWindowEndTick = 0;
        _heldPreviewGateOpen = false;
        _releaseEditLockAtHeldGateEnd = false;
    }

    private long? EffectiveEndTick(long? requested) => _loopRange?.EndTick ?? requested;

    private void SetNextPlaybackCacheMode(RealtimePlaybackCacheMode mode)
    {
        if (_backend is IRealtimePlaybackCacheBackend cacheBackend)
        {
            cacheBackend.SetNextPlaybackCacheMode(mode);
        }
    }

    private void ConfigureNextBufferingRecovery(
        CanonicalCompiledResult compiled,
        MidiRenderPlan plan)
    {
        _requestedUnderrunCount = 0;
        _bufferingRecoveryStartFrame = -1;
        _bufferingRecoveryEndFrame = -1;
        _recoveryStorageFailure = null;
        if (_backend is not IBufferingRecoveryRealtimePlaybackBackend recoveryBackend)
        {
            return;
        }

        long maximumFrames = CalculateMaximumRecoveryFrameCount(compiled, plan);
        try
        {
            AudioCacheSessionStore.AudioRecoverySpool spool =
                _session.CreateBufferingRecoverySpool(checked(
                    maximumFrames * 2L * sizeof(float)));
            try { recoveryBackend.SetNextBufferingRecoveryStorage(spool, maximumFrames); }
            catch { spool.Dispose(); throw; }
        }
        catch (AudioRecoveryStorageUnavailableException exception)
        {
            _recoveryStorageFailure = exception;
            recoveryBackend.SetNextBufferingRecoveryStorage(null, maximumFrames);
        }
    }

    private static long CalculateMaximumRecoveryFrameCount(
        CanonicalCompiledResult compiled,
        MidiRenderPlan plan)
    {
        decimal minimumTempo = compiled.Tempos.ToArray()
            .Select(value => value.BeatsPerMinute)
            .DefaultIfEmpty(120m)
            .Min();
        decimal upperBound = decimal.Ceiling(
            BufferingRecoveryPlanner.MaximumQuarterNoteCount
            * 60m
            * plan.SampleRate
            / minimumTempo) + 2m;
        long frames = upperBound >= long.MaxValue
            ? long.MaxValue
            : decimal.ToInt64(upperBound);
        return Math.Max(1, Math.Min(frames, plan.TotalFrameCount));
    }

    private void BeginBufferingRecovery(
        IBufferingRecoveryRealtimePlaybackBackend recoveryBackend,
        BufferingRecoveryStatus status)
    {
        if (_requestedUnderrunCount > 0 && status.UnderrunCount == _requestedUnderrunCount
            && status.FailureFrame == _bufferingRecoveryStartFrame)
        {
            return;
        }
        CanonicalCompiledResult compiled = _activeResult
            ?? throw new InvalidOperationException(
                "The active canonical playback result is unavailable during Buffering.");
        TempoSampleMap map = _activeTempoMap
            ?? throw new InvalidOperationException(
                "The active Tempo map is unavailable during Buffering.");
        if (!recoveryBackend.HasBufferingRecoveryStorage)
        {
            throw _recoveryStorageFailure
                ?? new AudioRecoveryStorageUnavailableException(
                    "The complete Buffering recovery interval has no reserved storage.",
                    new IOException("No recovery spool is active."));
        }

        if (status.UnderrunCount <= _requestedUnderrunCount)
        {
            throw new InvalidDataException("The latched audio underrun sequence did not advance.");
        }
        long failureFrame = status.FailureFrame;
        long failureTick = map.SampleFrameToTick(
            failureFrame,
            compiled.StartTick,
            _backend.ActualSampleRate,
            compiled.EndTick);
        if (failureTick >= compiled.EndTick)
        {
            return;
        }
        BufferingRecoveryInterval interval = BufferingRecoveryPlanner.Plan(
            compiled,
            failureTick,
            compiled.EndTick);
        long recoveryEndFrame = map.TickToSampleFrame(
            interval.EndTick,
            compiled.StartTick,
            _backend.ActualSampleRate);
        if (recoveryEndFrame <= failureFrame)
        {
            throw new InvalidDataException(
                "The natural Buffering recovery interval did not advance a sample frame.");
        }
        _bufferingRecoveryStartFrame = failureFrame;
        _bufferingRecoveryEndFrame = recoveryEndFrame;
        recoveryBackend.BeginBufferingRecovery(recoveryEndFrame, status.UnderrunCount);
        _requestedUnderrunCount = status.UnderrunCount;
    }

    private string RequireEffectiveSoundFont(string operation)
    {
        string soundFont = _session.EffectiveSoundFontPath
            ?? throw new InvalidOperationException(
                $"{operation} requires at least one enabled application SoundFont.");
        string? missing = _session.EffectiveSoundFontPaths.FirstOrDefault(path => !File.Exists(path));
        if (missing is not null)
        {
            throw new FileNotFoundException(
                "An enabled application SoundFont does not exist.",
                missing);
        }
        _session.RefreshEffectiveSoundFontCacheIdentity();
        return soundFont;
    }

    private void ApplyMonitoringChange()
    {
        bool active = ActiveTaskKind == PlaybackTaskKind.MainTimeline
            && (State is PlaybackState.Playing or PlaybackState.Buffering);
        HashSet<MidoraId> previouslyAudible = new(_audibleTracks);
        RebuildAudibleTracks();
        if (!active)
        {
            return;
        }

        CanonicalCompiledResult compiled = _activeResult
            ?? throw new InvalidOperationException("The active canonical playback result is unavailable.");
        MidiRenderPlan plan = _activePlan
            ?? throw new InvalidOperationException("The active sample-domain playback plan is unavailable.");
        // PositionFrames is the first unconsumed frame. Never fold its earlier
        // ticks into the restore or into the count of already pressed keys.
        long renderTick = _activeTempoMap!.LowerBoundTick(
            _backend.PositionFrames,
            compiled.StartTick,
            _backend.ActualSampleRate,
            compiled.EndTick);
        MidoraId[] newlyDisabled = previouslyAudible.Except(_audibleTracks).OrderBy(value => value).ToArray();
        MidoraId[] newlyEnabled = _audibleTracks.Except(previouslyAudible).OrderBy(value => value).ToArray();
        if (newlyDisabled.Length == 0 && newlyEnabled.Length == 0)
        {
            return;
        }

        CanonicalCompiledResult? restoreResult = newlyEnabled.Length == 0 || renderTick >= compiled.EndTick
            ? null
            : _session.CompileForPlayback(renderTick, EffectiveEndTick(_requestedEndTick));
        if (restoreResult is not null && !restoreResult.IsConsumable)
        {
            throw new InvalidOperationException("A monitoring cold-start state could not be compiled.");
        }
        ChannelUnitAllocation[] activeAllocations = compiled.Allocations.ToArray()
            .Where(value => value.StartTick <= renderTick && value.EndTick > renderTick)
            .ToArray();
        Dictionary<(MidoraId TrackId, MidoraId InstanceId, MidoraId SubVoiceId), ChannelUnitAllocation>
            activeLogicalRouting = activeAllocations
                .Where(value => value.MidiChannelRootId == default)
                .Where(value => value.StartTick <= renderTick && value.EndTick > renderTick)
                .ToDictionary(
                    value => (value.TrackId, value.InstanceId, value.SubVoiceId),
                    value => value);
        Dictionary<MidoraId, ChannelUnitAllocation> activeRootRouting = activeAllocations
            .Where(value => value.MidiChannelRootId != default)
            .GroupBy(value => value.MidiChannelRootId)
            .ToDictionary(
                value => value.Key,
                value => value.OrderBy(item => item.StartTick).ThenBy(item => item.EndTick).First());

        List<MidiMonitoringCommand> commands = [];
        foreach (MidoraId trackId in newlyDisabled)
        {
            int sourceIndex = plan.FindSourceIndex(trackId.Value);
            if (sourceIndex < 0) continue;
            commands.Add(MidiMonitoringCommand.DisableSource(sourceIndex));
            AppendTrackCleanup(commands, compiled, trackId, renderTick);
        }
        // Read the joint checkpoint once, even when a group Solo changes many
        // sources. Retain only the commands we must dispatch, in source order.
        if (newlyEnabled.Length != 0)
        {
            Dictionary<MidoraId, List<MidiMonitoringCommand>> restores = new(newlyEnabled.Length);
            foreach (MidoraId trackId in newlyEnabled)
            {
                int sourceIndex = plan.FindSourceIndex(trackId.Value);
                if (sourceIndex >= 0)
                    restores.Add(trackId, [MidiMonitoringCommand.EnableSource(sourceIndex)]);
            }
            if (restoreResult is not null && restores.Count != 0)
            {
                foreach (CanonicalMidiEvent value in restoreResult.EnumerateRangeRestores())
                {
                    if (value.Tick != restoreResult.StartTick || value.Role != CanonicalEventRole.RangeRestore
                        || !restores.TryGetValue(value.Source.TrackId, out var target))
                        continue;
                    ChannelUnitAllocation activeAllocation;
                    bool routed = value.Source.MidiChannelRootId != default
                        ? activeRootRouting.TryGetValue(
                            value.Source.MidiChannelRootId,
                            out activeAllocation)
                        : activeLogicalRouting.TryGetValue(
                            (
                                value.Source.TrackId,
                                value.Source.LogicalNoteId,
                                value.Source.SubVoiceId),
                            out activeAllocation);
                    if (!routed)
                    {
                        throw new InvalidOperationException(
                            "A monitoring restore event could not be routed to its active canonical Channel Unit.");
                    }
                    // Range restores bypass the render plan. Apply the same NOFX
                    // projection to Pure MIDI (including generated defaults), but
                    // keep the source enable even if no messages remain.
                    if (value.Source.MidiChannelRootId != default
                        && MidiRenderPlanAdapter.IsIgnoredByNoFx(value.Message))
                        continue;
                    target.Add(MidiMonitoringCommand.Send(
                        activeAllocation.ZeroBasedPort,
                        WithChannel(value.Message, activeAllocation.ZeroBasedChannel)));
                }
            }
            foreach (MidoraId trackId in newlyEnabled)
                if (restores.TryGetValue(trackId, out var group)) commands.AddRange(group);
        }
        if (commands.Count != 0)
        {
            _backend.ApplyMonitoringCommands(CollectionsMarshal.AsSpan(commands));
        }
    }

    private static MidiMessage WithChannel(MidiMessage message, byte channel)
    {
        if (!message.IsChannelVoiceMessage)
        {
            throw new InvalidOperationException(
                "Monitoring state restore accepts only canonical MIDI channel messages.");
        }
        uint packed = message.PackedValue & ~MidiMessage.ChannelNumberMask | channel;
        return MidiMessage.FromPackedValue(packed);
    }

    private readonly MonitoringNoteBalance _monitoringNoteBalance = new();

    private void AppendTrackCleanup(
        List<MidiMonitoringCommand> commands,
        CanonicalCompiledResult compiled,
        MidoraId trackId,
        long tick)
    {
        Dictionary<(byte Port, byte Channel, byte Key), int> activeNotes =
            _monitoringNoteBalance.Read(compiled, trackId, tick);

        foreach (((byte port, byte channel, byte key), int count) in activeNotes
            .OrderBy(value => value.Key.Port)
            .ThenBy(value => value.Key.Channel)
            .ThenBy(value => value.Key.Key))
        {
            for (int index = 0; index < count; index++)
            {
                commands.Add(MidiMonitoringCommand.Send(
                    port,
                    MidiMessage.NoteOff(channel, key, 0)));
            }
        }
    }

    /// <summary>Incremental prefix counts, not retained MIDI events or live source readers.</summary>
    private sealed class MonitoringNoteBalance
    {
        private WeakReference<CanonicalCompiledResult>? _source;
        private long _tick;
        private readonly Dictionary<(MidoraId Track, byte Port, byte Channel, byte Key), int> _counts = [];

        public Dictionary<(byte Port, byte Channel, byte Key), int> Read(
            CanonicalCompiledResult source, MidoraId track, long tick)
        {
            if (_source is null || !_source.TryGetTarget(out var previous)
                || !ReferenceEquals(previous, source) || tick < _tick)
            {
                _source = new(source); _tick = source.StartTick; _counts.Clear();
            }
            try
            {
                foreach (CanonicalMidiEvent value in source.EnumerateResidentAndLogicalEvents(_tick, tick, false))
                {
                    MidiMessage message = value.Message;
                    bool on = message.MessageType == MidiMessageType.NoteOn && message.Byte2 != 0;
                    bool off = message.MessageType == MidiMessageType.NoteOff
                        || message.MessageType == MidiMessageType.NoteOn && message.Byte2 == 0;
                    if (!on && !off) continue;
                    var key = (value.Source.TrackId, value.ZeroBasedPort, value.ZeroBasedChannel, message.Byte1);
                    int count = _counts.GetValueOrDefault(key);
                    if (on) _counts[key] = checked(count + 1);
                    else if (count > 1) _counts[key] = count - 1;
                    else _counts.Remove(key);
                }
                _tick = tick;
            }
            catch { _source = null; _counts.Clear(); throw; }
            Dictionary<(byte Port, byte Channel, byte Key), int> result = [];
            foreach (var (key, count) in _counts)
                if (key.Track == track) result[(key.Port, key.Channel, key.Key)] = count;
            return result;
        }
    }

    private void RebuildAudibleTracks()
    {
        _audibleTracks.Clear();
        MidoraProject project = _session.Project;
        if (_mutedTracks.Count + _soloTracks.Count > 0)
        {
            var ids = project.Tracks.Select(t => t.Id).Concat(project.PureMidiTracks.Select(t => t.Id)).ToHashSet();
            _mutedTracks.IntersectWith(ids);
            _soloTracks.IntersectWith(ids);
        }
        if (_mutedSharedGroups.Count + _soloSharedGroups.Count > 0)
        {
            var groups = project.EventInstrumentUsages.Select(g => g.Id)
                .Concat(project.MidiChannelRoots.Select(g => g.Id)).ToHashSet();
            _mutedSharedGroups.IntersectWith(groups);
            _soloSharedGroups.IntersectWith(groups);
        }
        bool groupSolo = _soloSharedGroups.Count != 0;
        bool trackSolo = _soloTracks.Count != 0;
        foreach (var track in project.Tracks)
            if (track.EventInstrumentUsageId is { } group) Include(track.Id, group);
        foreach (var track in project.PureMidiTracks) Include(track.Id, track.MidiChannelRootId);

        void Include(MidoraId id, MidoraId group)
        {
            if (!_mutedTracks.Contains(id) && !_mutedSharedGroups.Contains(group)
                && (groupSolo ? _soloSharedGroups.Contains(group) : !trackSolo || _soloTracks.Contains(id)))
                _audibleTracks.Add(id);
        }
    }

    private void EnsureTrackExists(MidoraId trackId)
    {
        if (!_session.Project.Tracks.Any(value => value.Id == trackId)
            && !_session.Project.PureMidiTracks.Any(value => value.Id == trackId))
        {
            throw new ArgumentOutOfRangeException(nameof(trackId));
        }
    }



    private void EnsureSharedGroupExists(MidoraId sharedGroupId)
    {
        if (!_session.Project.EventInstrumentUsages.Any(value => value.Id == sharedGroupId)
            && !_session.Project.MidiChannelRoots.Any(value => value.Id == sharedGroupId))
        {
            throw new ArgumentOutOfRangeException(nameof(sharedGroupId));
        }
    }

    private void EnsureCanStartTask()
    {
        RejectDuringTransition();
        if (OutputDeviceSelectionRequired)
        {
            throw new OutputDeviceSelectionRequiredException(
                "The active output device became unavailable. Select an output device explicitly before starting playback or preview again.");
        }
        if (State == PlaybackState.Error)
        {
            ResetPlaybackEngine();
        }
        if (State != PlaybackState.Stopped || ActiveTaskKind != PlaybackTaskKind.None)
        {
            throw new InvalidOperationException("A playback or preview task is already active.");
        }
    }

    // Publication and format negotiation can finish in either order.
    // Never make the foreground open/settings workflow wait for a plan.
    public void ScheduleDefaultPlanIfReady() => HandleCompilationChangedForPrewarm(this, EventArgs.Empty);

    private void HandleCompilationChangedForPrewarm(object? sender, EventArgs eventArgs)
    {
        if (_disposed || _closing) return;
        if (!_session.IsCompilationCurrent || _session.CompilationState != ProjectCompilationState.Succeeded)
        {
            SupersedeDefaultPreparation();
            return;
        }
        if (State == PlaybackState.Stopped && Volatile.Read(ref _knownSampleRate) != 0)
            RequestDefaultPreparation(requireKnownRate: true);
    }

    private void RequestDefaultPreparation(bool requireKnownRate)
    {
        lock (_prewarmSync)
        {
            if (_closing || State != PlaybackState.Stopped || requireKnownRate && _knownSampleRate == 0) return;
            _prewarmRequestGeneration++;
            _prewarmRequiresKnownRate = requireKnownRate;
            if (_prewarmRunning)
            {
                if (_prewarmDomain != _session.SampleDomainGeneration) _prewarmRequest?.Cancel();
                return;
            }
            _prewarmRunning = true;
            _prewarmTask = Task.Run(RunDefaultPlaybackPreparationLoop);
        }
    }

    private void RunDefaultPlaybackPreparationLoop()
    {
        while (true)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_prewarmCancellation.Token);
            var token = request.Token;
            long generation;
            bool requireKnown;
            lock (_prewarmSync)
            {
                generation = _prewarmRequestGeneration;
                _prewarmRequest = request;
                _prewarmDomain = _session.SampleDomainGeneration;
                requireKnown = _prewarmRequiresKnownRate;
                if (generation <= _supersededDefault || State is not (PlaybackState.Stopped or PlaybackState.Preparing) || _closing) request.Cancel();
            }
            try
            {
                token.ThrowIfCancellationRequested();
                int rate = Volatile.Read(ref _knownSampleRate);
                if (rate == 0 && !requireKnown)
                {
                    lock (_backendPreparationSync)
                    {
                        token.ThrowIfCancellationRequested();
                        if (_knownSampleRate != 0) rate = _knownSampleRate;
                        else if (State is PlaybackState.Stopped or PlaybackState.Preparing)
                            rate = PrepareBackend(token);
                    }
                }
                if (rate > 0) _session.PrewarmDefaultRealtimeRenderPlan(rate, token);
            }
            catch
            {
                // Speculative work never supplies the diagnostics or permission
                // for actual playback; that request must validate independently.
            }
            lock (_prewarmSync)
            {
                _prewarmRequest = null;
                if (_closing || generation == _prewarmRequestGeneration || State != PlaybackState.Stopped)
                {
                    _prewarmRunning = false;
                    return;
                }
            }
        }
    }

    private Task DefaultPreparationFor(long cursorTick, long? endTick)
    {
        lock (_prewarmSync)
        {
            if (cursorTick == 0 && endTick is null &&
                (_prewarmDomain < 0 || _prewarmDomain == _session.SampleDomainGeneration) &&
                _prewarmRequest?.IsCancellationRequested != true)
                return _prewarmTask;
            SupersedeDefaultPreparation();
            return Task.CompletedTask;
        }
    }

    private void SupersedeDefaultPreparation()
    {
        lock (_prewarmSync)
        {
            _supersededDefault = _prewarmRequestGeneration;
            _prewarmRequest?.Cancel();
        }
    }


    private int PrepareTaskOutput(PlaybackTaskKind kind, CancellationToken token)
    {
        if (_backend is not IRealtimePlaybackOutputReservation reservation)
            return PrepareBackend(token);
        lock (_backendPreparationSync)
        {
            token.ThrowIfCancellationRequested();
            return ObserveSampleRate(reservation.ReserveOutput(kind, token));
        }
    }

    private void ReleaseUnusedOutput()
    {
        lock (_backendPreparationSync)
            (_backend as IRealtimePlaybackOutputReservation)?.ReleaseUnusedOutput();
    }

    private int ObserveSampleRate(int sampleRate)
    {
        var endpoint = (_backend as IRealtimePlaybackOutputReservation)?.ActualEndpointId;
        int previous = Interlocked.Exchange(ref _knownSampleRate, sampleRate);
        bool changed = !string.Equals(_knownEndpointId, endpoint, StringComparison.Ordinal);
        _knownEndpointId = endpoint;
        if (previous != 0 && (previous != sampleRate || changed))
        {
            SupersedeDefaultPreparation();
            _session.InvalidateSampleDomainCaches();
        }
        return sampleRate;
    }

    private int PrepareBackend(CancellationToken cancellationToken)
    {
        lock (_backendPreparationSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int sampleRate = _backend is ICancellableRealtimePlaybackPreparationBackend cancellable
                ? cancellable.Prepare(cancellationToken)
                : _backend.Prepare();
            return ObserveSampleRate(sampleRate);
        }
    }

    private void SetState(PlaybackState state)
    {
        if (State == state) return;
        if (state != PlaybackState.Stopped) LastSkippedRange = null;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReleaseEditLock()
    {
        Interlocked.Exchange(ref _editLockLease, null)?.Dispose();
    }
}
