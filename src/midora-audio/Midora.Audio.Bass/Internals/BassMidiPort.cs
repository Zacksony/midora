using Midora.Audio.Bass.Internals;
using Midora.AudioDevice;
using Midora.Midi;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NativeBass = Midora.NativeInterops.Bass.BASS;
using NativeBassMidi = Midora.NativeInterops.BassMidi.BASSMIDI;

namespace Midora.Audio.Bass;

public sealed unsafe partial class BassMidiRenderer
    : IMidiRenderer,
      IPlaybackSpanFallbackSource,
      IMonitoringResettableRenderSource
{
    private const int MaximumMidiBatchEventCount = 1_024;
    private const int MaximumPackedMidiBatchByteCount =
        MaximumMidiBatchEventCount * MidiChannelModeSystemExclusive.MaximumEncodedByteCount;
    private const int MonitoringCommandQueueCapacity = 4_096;
    private const int DeterministicNativeDecodeFrameCount = InitialReleaseAudioRuntimePolicy.WorkFrameCount;
    private const float InitialReleaseInterpolationQuality = 1f;
    private const float InitialReleaseCpuLimit = 0f;
    private MidiRenderPlan _plan;
    private readonly BassMidiRendererSettings _settings;
    private readonly BassNativeRuntime.Lease? _runtimeLease;
    private readonly UnitState[] _units;
    private readonly int[] _mixOrder;
    private bool _mixOrderDirty = true;
    private readonly bool[] _ownerAudible;
    private SegmentState[] _segments;
    private int[][] _segmentIndicesBySource;
    private int[] _segmentCursorBySource;
    private int[] _activeSegmentIndexBySource;
    private readonly int[] _unitIndexByCanonicalNumber;
    private readonly bool[] _sourceEnabled;
    private readonly bool[] _sourceCacheBypassed;
    private int[][] _cacheOwnerIndicesBySource;
    private readonly MidiMonitoringCommand[] _monitoringCommands = new MidiMonitoringCommand[MonitoringCommandQueueCapacity];
    private readonly object _monitoringProducerSync = new();
    private readonly float _masterGain;
    private readonly bool _limiterEnabled;
    private readonly StereoLookAheadLimiter _limiter;
    private byte* _packedMidiBuffer;
    private float* _unitScratchBuffer;
    private float* _segmentScratchBuffer;
    private float* _outputStagingBuffer;
    private float* _limiterInputBuffer;
    private readonly int _limiterInputCapacityFrames;
    private int _limiterInputFrameCount;
    private uint[] _soundFontHandles = [];
    private readonly SoundFontConfiguration[] _soundFontConfigurations;
    private readonly PersistentBassMidiSoundFont? _persistentSoundFont;
    private SegmentPcmCacheIoBridge? _cacheIo;
    private ParallelBassMidiDecodeCoordinator? _parallelDecoder;
    private MidiRenderEventStreamReader? _eventStreamReader;
    private long _positionFrames;
    private long _renderPositionFrames;
    private long _nativeSynthesisFrameCount;
    private long _cacheReadWaitCount;
    private long _cacheWriteWaitCount;
    private AudioRenderFault _fault;
    private int _stagedFrameOffset;
    private int _stagedFrameCount;
    private int _pullActive;
    private long _monitoringCommandReadPosition;
    private long _monitoringCommandWritePosition;
    private bool _disposed;
    private bool _cacheCaptureInvalidated;
    private bool _terminalComplete;

    public BassMidiRenderer(
        MidiRenderPlan plan,
        string soundFontPath,
        BassMidiRendererSettings settings,
        AudioMasterSettings masterSettings,
        string? cacheStagingPath = null,
        int segmentProducerConcurrency = 1,
        string? cacheReadManifestPath = null)
        : this(
            plan,
            soundFontPath,
            settings,
            masterSettings,
            cacheStagingPath,
            segmentProducerConcurrency,
            cacheReadManifestPath,
            persistentSoundFont: null)
    {
    }

    public BassMidiRenderer(
        MidiRenderPlan plan,
        IReadOnlyList<string> soundFontPaths,
        BassMidiRendererSettings settings,
        AudioMasterSettings masterSettings,
        string? cacheStagingPath = null,
        int segmentProducerConcurrency = 1,
        string? cacheReadManifestPath = null)
        : this(
            plan,
            soundFontPaths
                .Select(path => new SoundFontConfiguration(path, null))
                .ToArray(),
            settings,
            masterSettings,
            cacheStagingPath,
            segmentProducerConcurrency,
            cacheReadManifestPath,
            persistentSoundFont: null)
    {
    }

    public BassMidiRenderer(
        MidiRenderPlan plan,
        IReadOnlyList<SoundFontConfiguration> soundFonts,
        BassMidiRendererSettings settings,
        AudioMasterSettings masterSettings,
        string? cacheStagingPath = null,
        int segmentProducerConcurrency = 1,
        string? cacheReadManifestPath = null)
        : this(
            plan,
            soundFonts,
            settings,
            masterSettings,
            cacheStagingPath,
            segmentProducerConcurrency,
            cacheReadManifestPath,
            persistentSoundFont: null)
    {
    }

    internal BassMidiRenderer(
        MidiRenderPlan plan,
        string soundFontPath,
        BassMidiRendererSettings settings,
        AudioMasterSettings masterSettings,
        string? cacheStagingPath,
        int segmentProducerConcurrency,
        string? cacheReadManifestPath,
        PersistentBassMidiSoundFont? persistentSoundFont)
        : this(
            plan,
            [new SoundFontConfiguration(soundFontPath, null)],
            settings,
            masterSettings,
            cacheStagingPath,
            segmentProducerConcurrency,
            cacheReadManifestPath,
            persistentSoundFont)
    {
    }

    internal BassMidiRenderer(
        MidiRenderPlan plan,
        IReadOnlyList<string> soundFontPaths,
        BassMidiRendererSettings settings,
        AudioMasterSettings masterSettings,
        string? cacheStagingPath,
        int segmentProducerConcurrency,
        string? cacheReadManifestPath,
        PersistentBassMidiSoundFont? persistentSoundFont)
        : this(
            plan,
            soundFontPaths
                .Select(path => new SoundFontConfiguration(path, null))
                .ToArray(),
            settings,
            masterSettings,
            cacheStagingPath,
            segmentProducerConcurrency,
            cacheReadManifestPath,
            persistentSoundFont)
    {
    }

    internal BassMidiRenderer(
        MidiRenderPlan plan,
        IReadOnlyList<SoundFontConfiguration> soundFonts,
        BassMidiRendererSettings settings,
        AudioMasterSettings masterSettings,
        string? cacheStagingPath,
        int segmentProducerConcurrency,
        string? cacheReadManifestPath,
        PersistentBassMidiSoundFont? persistentSoundFont)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(soundFonts);
        if (soundFonts.Count == 0)
        {
            throw new ArgumentException("At least one enabled SoundFont is required.", nameof(soundFonts));
        }
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(masterSettings);
        if (segmentProducerConcurrency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(segmentProducerConcurrency));
        }

        _soundFontConfigurations = soundFonts
            .Select(value => value.Normalize())
            .ToArray();
        string? missingSoundFontPath = _soundFontConfigurations
            .Select(value => value.Path)
            .FirstOrDefault(path => !File.Exists(path));
        if (missingSoundFontPath is not null)
        {
            throw new FileNotFoundException(
                "An enabled application SoundFont does not exist.",
                missingSoundFontPath);
        }

        _plan = plan;
        _settings = settings;
        _persistentSoundFont = persistentSoundFont;
        _masterGain = MathF.Pow(10f, masterSettings.VolumeDecibels / 20f);
        _limiterEnabled = masterSettings.LimiterEnabled;
        _limiter = new StereoLookAheadLimiter(
            plan.SampleRate,
            masterSettings.LimiterCeiling,
            AudioMasterSettings.LimiterLookAheadMilliseconds,
            AudioMasterSettings.LimiterHoldMilliseconds,
            masterSettings.LimiterReleaseMilliseconds,
            DeterministicNativeDecodeFrameCount);
        _limiterInputCapacityFrames = checked(
            DeterministicNativeDecodeFrameCount + _limiter.RequiredFutureFrameCount);
        _fault = AudioRenderFault.None;
        _units = new UnitState[plan.Units.Length];
        _mixOrder = new int[_units.Length];
        for (int i = 0; i < _mixOrder.Length; i++) _mixOrder[i] = i;
        _ownerAudible = new bool[plan.SourceIds.Length];
        _segments = plan.Segments.ToArray().Select(value => new SegmentState(value)).ToArray();
        (_segmentIndicesBySource, _segmentCursorBySource, _activeSegmentIndexBySource) =
            CreateSegmentSchedule(plan.SourceIds.Length, _segments);
        _unitIndexByCanonicalNumber = new int[16 * 16];
        Array.Fill(_unitIndexByCanonicalNumber, -1);
        _sourceEnabled = new bool[plan.SourceIds.Length];
        _audibleSince = new long[plan.SourceIds.Length];
        _beforeChange = new long[plan.SourceIds.Length];
        _lastNote = new long[plan.SourceIds.Length];
        Array.Fill(_lastNote, -1L);
        _changedOwners = new bool[plan.SourceIds.Length];
        _sourceCacheBypassed = new bool[plan.SourceIds.Length];
        _cacheOwnerIndicesBySource = MidiRenderEventDemandState.CreateCacheOwnerMap(plan, plan.SourceIds.Length);
        Array.Fill(_sourceEnabled, true);
        foreach (int sourceIndex in plan.InitiallyDisabledSourceIndices)
        {
            _sourceEnabled[sourceIndex] = false;
            _audibleSince[sourceIndex] = -1;
            // A merged Pure MIDI Root cache can contain events from this child
            // source. Monitoring-dependent playback must synthesize the filtered
            // event set instead of replaying that unfiltered PCM.
            foreach (int cacheOwnerIndex in _cacheOwnerIndicesBySource[sourceIndex])
            {
                _sourceCacheBypassed[cacheOwnerIndex] = true;
            }
        }
        UpdateOwnerAudibility();
        _runtimeLease = BassNativeRuntime.Acquire();

        try
        {
            _packedMidiBuffer = (byte*)NativeMemory.Alloc(MaximumPackedMidiBatchByteCount);
            nuint scratchByteCount = checked(
                (nuint)DeterministicNativeDecodeFrameCount * 2 * sizeof(float));
            _unitScratchBuffer = (float*)NativeMemory.Alloc(checked(
                scratchByteCount * (nuint)Math.Max(1, _units.Length)));
            _segmentScratchBuffer = (float*)NativeMemory.Alloc(checked(
                scratchByteCount * (nuint)Math.Max(1, plan.SourceIds.Length)));
            _outputStagingBuffer = (float*)NativeMemory.Alloc(scratchByteCount);
            if (_limiterEnabled)
            {
                _limiterInputBuffer = (float*)NativeMemory.Alloc(checked(
                    (nuint)_limiterInputCapacityFrames * 2 * sizeof(float)));
            }
            OpenCacheStaging(cacheStagingPath, cacheReadManifestPath);
            if (plan.EventStreamDescriptor is MidiRenderEventStreamDescriptor eventStreamDescriptor)
            {
                _eventStreamReader = new(eventStreamDescriptor);
            }
            _noteFree = FindNoteFreeSources();
            if (_persistentSoundFont is null)
            {
                CreateSoundFonts(_soundFontConfigurations);
            }
            else
            {
                _soundFontHandles = _persistentSoundFont.Handles;
            }
            PreloadReferencedPresets();
            CreateUnits();
            WarmNativeHotPath();
            if (_units.Length != 0)
            {
                _parallelDecoder = new ParallelBassMidiDecodeCoordinator(
                    _units.Select(value => value.StreamHandle).ToArray(),
                    _unitScratchBuffer,
                    DeterministicNativeDecodeFrameCount,
                    segmentProducerConcurrency);
            }
        }
        catch (Exception preparationFailure)
        {
            Exception? cleanupFailure = ReleaseNativeResources();
            try
            {
                _runtimeLease?.Dispose();
            }
            catch (Exception runtimeFailure)
            {
                cleanupFailure = CombineFailures(cleanupFailure, runtimeFailure);
            }

            if (cleanupFailure is null)
            {
                throw;
            }

            throw new AggregateException(
                "BASS MIDI renderer preparation and native cleanup both failed.",
                preparationFailure,
                cleanupFailure);
        }
    }

    public AudioFormat Format => new(_plan.SampleRate, 2, AudioSampleFormat.Float32);

    internal bool HasStartupEventPrefix() =>
        _eventStreamReader?.HasStartupPrefix(_plan.SampleRate, _plan.TotalFrameCount) ?? true;

    public long PositionFrames => _positionFrames;

    public long RenderPositionFrames => _renderPositionFrames;

    public long TotalFrameCount => _plan.TotalFrameCount;

    public AudioRenderFault Fault => _fault;

    public bool CacheCaptureInvalidated => _cacheCaptureInvalidated;
    internal void MarkInvalidCacheCapture(string path) =>
        AudioSegmentCacheStaging.MarkInvalidCapture(path, _cacheIo?.WriteFaulted == true,
            _cacheIo?.UsesJournal == true);

    internal long NativeSynthesisFrameCountForDiagnostics => _nativeSynthesisFrameCount;
    internal long CacheReadWaitCountForDiagnostics => _cacheReadWaitCount;
    internal long CacheWriteWaitCountForDiagnostics => _cacheWriteWaitCount;

    internal Exception? CacheReadFaultForDiagnostics =>
        _lastCacheReadFault ?? _cacheIo?.ReadFault;

    private Exception? _lastCacheReadFault;
    private string? _lastCacheReadFaultText;

    internal string? CacheReadFaultTextForDiagnostics =>
        _lastCacheReadFaultText ?? _cacheIo?.ReadFaultText;


    internal long ParallelDecodeAllocatedBytesForDiagnostics =>
        _parallelDecoder?.WorkerAllocatedBytes ?? 0;

    internal int UnitStreamCountForDiagnostics => _units.Length;

    // Only polled by the control thread after publishing a monitoring
    // replacement. The render thread releases each slot after applying it.
    internal bool HasPendingMonitoringCommands =>
        Volatile.Read(ref _monitoringCommandReadPosition) != Volatile.Read(ref _monitoringCommandWritePosition);

    internal void FinalizeCacheCapture()
    {
        _cacheIo?.CompleteWritesAndWait(discardJournal: _cacheCaptureInvalidated);
        _cacheCaptureInvalidated |= _cacheIo?.WriteFaulted == true;
    }

    internal uint GetPressedKeyCountForDiagnostics(int zeroBasedPortNumber, int zeroBasedChannel)
        => GetChannelStateForDiagnostics(zeroBasedPortNumber, zeroBasedChannel, NativeBassMidi.MIDI_EVENT_NOTES);

    // Read on the owning decoder thread only, between pulls. Never poll an output callback.
    internal uint GetChannelStateForDiagnostics(int zeroBasedPortNumber, int zeroBasedChannel, uint eventType)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (zeroBasedPortNumber is < 0 or >= 16)
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedPortNumber));
        }
        if (zeroBasedChannel is < 0 or >= 16)
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedChannel));
        }

        int unitIndex = _unitIndexByCanonicalNumber[(zeroBasedPortNumber * 16) + zeroBasedChannel];
        if (unitIndex < 0)
        {
            throw new ArgumentException(
                "The render plan does not use the requested Port/Channel Unit.",
                nameof(zeroBasedChannel));
        }

        uint value = NativeBassMidi.StreamGetEvent(
            _units[unitIndex].StreamHandle,
            0,
            eventType);
        if (value == uint.MaxValue)
        {
            int error = NativeBass.ErrorGetCode();
            throw new MidoraAudioException(
                $"BASS_MIDI_StreamGetEvent({eventType}) failed with BASS error {error}.");
        }

        return value;
    }

    internal float GetStreamAttributeForDiagnostics(int zeroBasedPortNumber, uint attribute)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (zeroBasedPortNumber is < 0 or >= 16)
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedPortNumber));
        }

        int unitIndex = FindFirstUnitIndexForPort(zeroBasedPortNumber);
        if (unitIndex < 0)
        {
            throw new ArgumentException("The render plan does not use the requested Port.", nameof(zeroBasedPortNumber));
        }

        float value;
        if (NativeBass.ChannelGetAttribute(_units[unitIndex].StreamHandle, attribute, &value) == 0)
        {
            ThrowBassPreparationFailure("BASS_ChannelGetAttribute");
        }

        return value;
    }

    public void EnqueueMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands) =>
        QueueMonitoringCommands(commands, resetFrame: null);

    private void QueueMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands, long? resetFrame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateMonitoringCommands(commands);
        lock (_monitoringProducerSync)
        {
            long write = _monitoringCommandWritePosition;
            long read = Volatile.Read(ref _monitoringCommandReadPosition);
            if (commands.Length > MonitoringCommandQueueCapacity - (write - read))
            {
                throw new InvalidOperationException("The bounded MIDI monitoring command queue is full.");
            }

            if (resetFrame.HasValue)
                SeekForMonitoringColdStart(resetFrame.Value, commands);
            foreach (ref readonly var command in commands)
            {
                if (resetFrame.HasValue && command.Kind == MidiMonitoringCommandKind.SetSourceEnabled)
                    continue; // Applied on the paused producer, before private reconstruction.
                _monitoringCommands[(int)(write++ % MonitoringCommandQueueCapacity)] = command;
            }
            Volatile.Write(ref _monitoringCommandWritePosition, write);
            // A cold start owns the paused renderer. At the exclusive end
            // there will be no next raw block to consume this publication.
            if (resetFrame == _plan.TotalFrameCount && !ApplyPendingMonitoringCommands())
                throw new MidoraAudioException($"Terminal monitoring handoff failed ({_fault.Code}).");
        }
    }

    public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
    {
        if (_disposed || destination == null || requestedFrameCount < 0 || Interlocked.Exchange(ref _pullActive, 1) != 0)
        {
            SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, -1);
            return AudioPullResult.Fault();
        }

        int completedFrames = 0;
        try
        {
            if (_fault.Code != AudioRenderFaultCode.None)
            {
                return AudioPullResult.Fault();
            }

            if (requestedFrameCount == 0)
            {
                return _positionFrames == _plan.TotalFrameCount
                    ? AudioPullResult.EndOfStream()
                    : AudioPullResult.Continue(0);
            }

            if (_renderPositionFrames < _positionFrames)
            {
                var progress = AdvancePrivateHistory();
                if (progress == FillOutputResult.Fault) return AudioPullResult.Fault();
                if (progress == FillOutputResult.Buffering) return AudioPullResult.Buffering();
            }
            long availableFrames = _plan.TotalFrameCount - _positionFrames;
            int targetFrameCount = (int)Math.Min(requestedFrameCount, availableFrames);

            while (completedFrames < targetFrameCount)
            {
                if (_stagedFrameCount == 0)
                {
                    FillOutputResult fill = FillOutputStagingBuffer();
                    if (fill == FillOutputResult.Fault)
                    {
                        return AudioPullResult.Fault(completedFrames);
                    }
                    if (fill == FillOutputResult.Buffering)
                    {
                        return completedFrames == 0
                            ? AudioPullResult.Buffering()
                            : AudioPullResult.Continue(completedFrames);
                    }
                }

                // A caller can stop pulling as soon as it has the declared length.
                // Do not hand it the final block before the terminal suffix is drained.
                if (!_terminalComplete && _stagedFrameCount == _plan.TotalFrameCount - _positionFrames)
                {
                    FillOutputResult end = CompleteEndBoundary();
                    if (end == FillOutputResult.Fault) return AudioPullResult.Fault(completedFrames);
                    if (end == FillOutputResult.Buffering)
                        return completedFrames == 0 ? AudioPullResult.Buffering() : AudioPullResult.Continue(completedFrames);
                }

                int copyFrameCount = Math.Min(
                    _stagedFrameCount,
                    targetFrameCount - completedFrames);
                nuint copyByteCount = checked((nuint)copyFrameCount * 2 * sizeof(float));
                Buffer.MemoryCopy(
                    _outputStagingBuffer + (_stagedFrameOffset * 2),
                    destination + (completedFrames * 2),
                    copyByteCount,
                    copyByteCount);
                _directOutputTransition.Apply(destination + completedFrames * 2, copyFrameCount);

                _stagedFrameOffset += copyFrameCount;
                _stagedFrameCount -= copyFrameCount;
                if (_stagedFrameCount == 0)
                {
                    _stagedFrameOffset = 0;
                }
                completedFrames += copyFrameCount;
                _positionFrames += copyFrameCount;
            }

            return _positionFrames == _plan.TotalFrameCount
                ? AudioPullResult.EndOfStream(completedFrames)
                : AudioPullResult.Continue(completedFrames);
        }
        finally
        {
            Volatile.Write(ref _pullActive, 0);
        }
    }

    public void ReplaceFuturePlan(MidiRenderPlan plan, long producerFrontierFrame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(plan);
        if (Volatile.Read(ref _pullActive) != 0
            || _renderPositionFrames != producerFrontierFrame
            || _positionFrames > producerFrontierFrame
            || producerFrontierFrame - _positionFrames
                != _stagedFrameCount + _limiterInputFrameCount)
        {
            throw new InvalidOperationException(
                "The MIDI render plan can only be replaced at a paused producer frontier.");
        }
        if (plan.SampleRate != _plan.SampleRate
            || plan.TotalFrameCount < producerFrontierFrame
            || !plan.SourceIds.SequenceEqual(_plan.SourceIds)
            || !plan.InitiallyDisabledSourceIndices.SequenceEqual(_plan.InitiallyDisabledSourceIndices))
        {
            throw new ArgumentException(
                "The replacement plan is incompatible with the active held-preview renderer.",
                nameof(plan));
        }
        ReadOnlySpan<MidiUnitRenderPlan> plans = plan.Units;
        if (plans.Length != _units.Length)
        {
            throw new ArgumentException(
                "The replacement plan must preserve the active Unit stream set.",
                nameof(plan));
        }
        for (int i = 0; i < plans.Length; i++)
        {
            if (plans[i].CanonicalUnitNumber != _units[i].Plan.CanonicalUnitNumber)
            {
                throw new ArgumentException(
                    "The replacement plan must preserve the active ordered Unit stream set.",
                    nameof(plan));
            }
        }

        PreloadReferencedPresets(plan);
        var (schedule, hits) = CreateFragmentSchedule(plan);
        for (int i = 0; i < plans.Length; i++)
        {
            MidiUnitRenderPlan replacementPlan = plans[i];
            _units[i].Plan = replacementPlan;
            _units[i].EventIndex = MidiRenderPlanSplicer.FindFirstEventAtOrAfter(
                replacementPlan.Events,
                producerFrontierFrame);
            _units[i].Fragments = schedule[replacementPlan.CanonicalUnitNumber];
            _units[i].CacheHits = FindCacheHits(_units[i].Fragments, hits);
            _units[i].FragmentIndex = 0;
            while (_units[i].FragmentIndex < _units[i].Fragments.Length
                && _units[i].Fragments[_units[i].FragmentIndex].EndFrame
                    < producerFrontierFrame)
            {
                _units[i].FragmentIndex++;
            }
            _units[i].FragmentInitialized = _units[i].FragmentIndex
                < _units[i].Fragments.Length
                && _units[i].Fragments[_units[i].FragmentIndex].StartFrame
                    < producerFrontierFrame;
        }
        _segments = plan.Segments.ToArray().Select(value => new SegmentState(value)).ToArray();
        (_segmentIndicesBySource, _segmentCursorBySource, _activeSegmentIndexBySource) =
            CreateSegmentSchedule(plan.SourceIds.Length, _segments);
        _cacheOwnerIndicesBySource = MidiRenderEventDemandState.CreateCacheOwnerMap(plan, plan.SourceIds.Length);
        _plan = plan;
        _terminalComplete = false;
        _mixOrderDirty = true;
        UpdateOwnerAudibility();

        // Held GateEnd can close the replacement exactly at the already
        // delivered frontier (no staged PCM and no limiter lookahead). The
        // paused producer may never pull again; finish its inline releases now.
        if (_positionFrames == plan.TotalFrameCount)
        {
            FillOutputResult end = CompleteEndBoundary();
            if (end != FillOutputResult.Success)
                throw new MidoraAudioException($"Held preview terminal cleanup failed at the producer frontier: {end} ({_fault.Code}).");
        }
    }

    void IPlaybackSpanFallbackSource.ResetForMonitoringColdStart(
        long producerFrontierFrame,
        ReadOnlySpan<MidiMonitoringCommand> commands) =>
        QueueMonitoringCommands(commands, producerFrontierFrame);

    void IMonitoringResettableRenderSource.ResetForMonitoringColdStart(
        long producerFrontierFrame,
        ReadOnlySpan<MidiMonitoringCommand> commands) =>
        QueueMonitoringCommands(commands, producerFrontierFrame);

    private FillOutputResult FillOutputStagingBuffer()
    {
        if (!_limiterEnabled)
        {
            FillOutputResult fill = RenderNextRawBlock(
                _outputStagingBuffer,
                DeterministicNativeDecodeFrameCount,
                out int frameCount);
            if (fill == FillOutputResult.Success)
            {
                _stagedFrameOffset = 0;
                _stagedFrameCount = frameCount;
            }
            return fill;
        }

        int outputFrameCount = (int)Math.Min(
            DeterministicNativeDecodeFrameCount,
            _plan.TotalFrameCount - _positionFrames);
        int requiredInputFrameCount = (int)Math.Min(
            _plan.TotalFrameCount - _positionFrames,
            outputFrameCount + _limiter.RequiredFutureFrameCount);
        while (_limiterInputFrameCount < requiredInputFrameCount)
        {
            int availableFrameCount = requiredInputFrameCount - _limiterInputFrameCount;
            FillOutputResult fill = RenderNextRawBlock(
                _limiterInputBuffer + (_limiterInputFrameCount * 2),
                availableFrameCount,
                out int renderedFrameCount);
            if (fill != FillOutputResult.Success)
            {
                return fill;
            }
            _limiterInputFrameCount += renderedFrameCount;
        }

        if (_limiterInputFrameCount < outputFrameCount
            || !_limiter.Process(
                _limiterInputBuffer,
                _limiterInputFrameCount,
                outputFrameCount,
                _outputStagingBuffer))
        {
            SetFault(AudioRenderFaultCode.NonFiniteSample, 0, -1);
            return FillOutputResult.Fault;
        }

        int remainingInputFrameCount = _limiterInputFrameCount - outputFrameCount;
        if (remainingInputFrameCount > 0)
        {
            new Span<float>(
                _limiterInputBuffer + (outputFrameCount * 2),
                remainingInputFrameCount * 2).CopyTo(
                    new Span<float>(_limiterInputBuffer, remainingInputFrameCount * 2));
        }
        _limiterInputFrameCount = remainingInputFrameCount;
        _stagedFrameOffset = 0;
        _stagedFrameCount = outputFrameCount;
        return FillOutputResult.Success;
    }

    private FillOutputResult CompleteEndBoundary()
    {
        var reader = _eventStreamReader;
        bool complete = reader is null || reader.IsCompleted;
        if (_renderPositionFrames != _plan.TotalFrameCount || reader is { IsFaulted: true })
        {
            SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, -1);
            return FillOutputResult.Fault;
        }
        _enteredRawFrame = true;
        if (!SubmitEventsAtCurrentFrame()) return FillOutputResult.Fault;
        if (!complete) return FillOutputResult.Buffering;
        if (reader is not null && (reader.SafeThroughFrame != _renderPositionFrames || reader.TryPeek(out _)))
        {
            SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, -1);
            return FillOutputResult.Fault;
        }
        _terminalComplete = true;
        return FillOutputResult.Success;
    }

    private FillOutputResult RenderNextRawBlock(
        float* destination,
        int maximumFrameCount,
        out int renderedFrameCount)
    {
        renderedFrameCount = 0;
        if (destination == null || maximumFrameCount <= 0)
        {
            SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, -1);
            return FillOutputResult.Fault;
        }

        MidiRenderEventStreamReader? streamReader = _eventStreamReader;
        if (streamReader is not null)
        {
            long lookAheadFrames = RollingAudioPreparationPolicy.MillisecondsToFrames(
                _plan.SampleRate,
                RollingAudioPreparationPolicy.TargetHighWatermarkMilliseconds);
            long demand = _renderPositionFrames > _plan.TotalFrameCount - Math.Min(
                    _plan.TotalFrameCount,
                    lookAheadFrames)
                ? _plan.TotalFrameCount
                : _renderPositionFrames + lookAheadFrames;
            streamReader.RequestThrough(demand);
            if (streamReader.IsFaulted)
            {
                SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, -1);
                return FillOutputResult.Fault;
            }
        }
        // Acquire the safe frontier *before* consuming the prefix. A concurrent
        // feeder advance cannot authorize decoding past events we haven't read.
        long safeThrough = streamReader?.SafeThroughFrame ?? _plan.TotalFrameCount;
        UpdateActiveSegmentsAtCurrentFrame();
        bool history = _renderPositionFrames < _positionFrames;
        _enteredRawFrame = true;
        if ((!history && !ApplyPendingMonitoringCommands()) || !SubmitEventsAtCurrentFrame())
            return FillOutputResult.Fault;
        if (safeThrough <= _renderPositionFrames)
        {
            if (streamReader is { IsCompleted: true } && streamReader.SafeThroughFrame < _plan.TotalFrameCount)
            {
                SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, -1);
                return FillOutputResult.Fault;
            }
            return FillOutputResult.Buffering;
        }
        // Only a complete same-frame prefix may retire the closing lifetimes.
        for (int i = 0; i < _units.Length; i++)
            if (!PrepareFragment(_units[i], 0)) return FillOutputResult.Fault;

        long nextEventFrame = Math.Min(_nextContinuationBoundary, Math.Min(
            FindNextEventFrameAfterCurrent(),
            FindNextFragmentBoundaryFrame()));
        int frameCount = (int)Math.Min(
            Math.Min(DeterministicNativeDecodeFrameCount, maximumFrameCount),
            _plan.TotalFrameCount - _renderPositionFrames);
        if (nextEventFrame != long.MaxValue)
        {
            frameCount = (int)Math.Min(frameCount, nextEventFrame - _renderPositionFrames);
        }
        frameCount = (int)Math.Min(frameCount, safeThrough - _renderPositionFrames);

        if (frameCount <= 0)
        {
            SetFault(AudioRenderFaultCode.BassMidiEventSubmissionFailed, 0, -1);
            return FillOutputResult.Fault;
        }
        if (!history && !PrepareCacheIoForBlock(frameCount))
        {
            return _fault.Code == AudioRenderFaultCode.None
                ? FillOutputResult.Buffering
                : FillOutputResult.Fault;
        }
        if (!RenderFrames(destination, frameCount, history))
        {
            return _fault.Code == AudioRenderFaultCode.None
                ? FillOutputResult.Buffering
                : FillOutputResult.Fault;
        }

        _renderPositionFrames += frameCount;
        _enteredRawFrame = false;
        if (_renderPositionFrames == _nextContinuationBoundary) UpdateContinuationBoundary();
        renderedFrameCount = frameCount;
        return FillOutputResult.Success;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _continuation = null;
        Exception? cleanupFailure = ReleaseNativeResources();
        try
        {
            _runtimeLease?.Dispose();
        }
        catch (Exception runtimeFailure)
        {
            cleanupFailure = CombineFailures(cleanupFailure, runtimeFailure);
        }
        GC.SuppressFinalize(this);

        if (cleanupFailure is not null)
        {
            throw cleanupFailure;
        }
    }

    ~BassMidiRenderer()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                _ = ReleaseNativeResources();
            }
            catch
            {
                // Finalizers cannot surface cleanup failures. Every failed native call is still
                // checked and its thread-local error code is captured by ReleaseNativeResources.
            }

            try
            {
                _runtimeLease?.Dispose();
            }
            catch
            {
                // Dispose is the reporting path; the finalizer remains non-throwing.
            }
        }
    }

    private void OpenCacheStaging(
        string? cacheStagingPath,
        string? cacheReadManifestPath)
    {
        long requiredLength = 0;
        foreach (MidiSegmentRenderPlan segment in _plan.Segments)
        {
            if (segment.PcmCacheKey is null)
            {
                continue;
            }
            if (segment.PcmCacheHit && segment.PcmCachePayloadOffset < 0)
            {
                continue;
            }
            requiredLength = Math.Max(
                requiredLength,
                checked(segment.PcmCachePayloadOffset + segment.PcmPayloadByteCount));
        }
        if (requiredLength == 0)
        {
            if (string.IsNullOrWhiteSpace(cacheReadManifestPath))
            {
                return;
            }
        }
        if (string.IsNullOrWhiteSpace(cacheStagingPath))
        {
            throw new InvalidDataException(
                "The render plan contains Segment PCM cache bindings without a staging file.");
        }
        string path = Path.GetFullPath(cacheStagingPath);
        bool usesPackJournal = Directory.Exists(
            AudioCachePackJournal.GetDirectoryPath(path));
        long expectedStagingLength = usesPackJournal ? 0 : requiredLength;
        if (!File.Exists(path)
            || new FileInfo(path).Length != expectedStagingLength)
        {
            throw new InvalidDataException(
                "The Segment PCM cache staging file length does not match the render plan.");
        }

        _cacheIo = new SegmentPcmCacheIoBridge(path, cacheReadManifestPath, _plan, _sourceCacheBypassed);
    }

    private void CreateSoundFonts(IReadOnlyList<SoundFontConfiguration> soundFonts)
    {
        _soundFontHandles = new uint[soundFonts.Count];
        for (int index = 0; index < soundFonts.Count; index++)
        {
            SoundFontConfiguration soundFont = soundFonts[index];
            string soundFontPath = soundFont.Path;
            fixed (char* path = soundFontPath)
            {
                uint flags = NativeBass.BASS_UNICODE;
                if (!soundFont.IsSfz)
                {
                    flags |= NativeBassMidi.BASS_MIDI_FONT_MMAP;
                }
                _soundFontHandles[index] = NativeBassMidi.FontInit(
                    path,
                    flags);
            }

            if (_soundFontHandles[index] == 0)
            {
                ThrowBassPreparationFailure("BASS_MIDI_FontInit");
            }
        }
    }

    private void PreloadReferencedPresets() => PreloadReferencedPresets(_plan);

    private void PreloadReferencedPresets(MidiRenderPlan plan)
    {
        if (_persistentSoundFont is not null)
        {
            _persistentSoundFont.EnsureReferencedPresets(plan);
            return;
        }
        for (int fontIndex = 0; fontIndex < _soundFontHandles.Length; fontIndex++)
        {
            SoundFontConfiguration configuration = _soundFontConfigurations[fontIndex];
            if (configuration.Target is not SoundFontTarget target)
            {
                continue;
            }
            LoadPresetOrAll(
                _soundFontHandles[fontIndex],
                configuration.IsSfz ? 0 : target.Program,
                configuration.IsSfz ? 0 : target.BankMsb);
        }
        int[] referencedPresets = CollectReferencedPresetKeys(plan);
        for (int i = 0; i < referencedPresets.Length; i++)
        {
            int key = referencedPresets[i];
            int preset = key & 127;
            int bank = key >> 7;
            for (int fontIndex = 0; fontIndex < _soundFontHandles.Length; fontIndex++)
            {
                SoundFontConfiguration configuration = _soundFontConfigurations[fontIndex];
                if (configuration.Target is not null)
                {
                    continue;
                }
                uint soundFontHandle = _soundFontHandles[fontIndex];
                LoadPresetOrAll(soundFontHandle, preset, bank);
            }
        }
    }

    private static void LoadPresetOrAll(uint soundFontHandle, int preset, int bank)
    {
        if (NativeBassMidi.FontLoad(soundFontHandle, preset, bank) != 0)
        {
            return;
        }
        int error = NativeBass.ErrorGetCode();
        if (error != NativeBass.BASS_ERROR_NOTAVAIL)
        {
            ThrowBassPreparationFailure("BASS_MIDI_FontLoad", error);
        }
        if (NativeBassMidi.FontLoad(soundFontHandle, -1, -1) == 0)
        {
            ThrowBassPreparationFailure("BASS_MIDI_FontLoad(all fallback presets)");
        }
    }

    internal static int[] CollectReferencedPresetKeys(MidiRenderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.ReferencedPresetKeys.ToArray();
    }

    private void CreateUnits()
    {
        ReadOnlySpan<MidiUnitRenderPlan> plans = _plan.Units;
        var (schedule, hits) = CreateFragmentSchedule(_plan);
        for (int i = 0; i < plans.Length; i++)
        {
            MidiUnitRenderPlan unitPlan = plans[i];
            var fragments = schedule[unitPlan.CanonicalUnitNumber];
            _units[i] = CreateUnit(unitPlan, fragments);
            _units[i].CacheHits = FindCacheHits(fragments, hits);
            _unitIndexByCanonicalNumber[unitPlan.CanonicalUnitNumber] = i;
        }
    }

    private static (int[][] BySource, int[] Cursors, int[] Active) CreateSegmentSchedule(
        int sourceCount,
        SegmentState[] segments)
    {
        List<int>?[] lists = new List<int>?[sourceCount];
        for (int i = 0; i < segments.Length; i++)
            (lists[segments[i].Plan.SourceIndex] ??= []).Add(i);
        int[][] bySource = new int[sourceCount][];
        for (int i = 0; i < sourceCount; i++)
            bySource[i] = lists[i]?.ToArray() ?? [];
        int[] active = new int[sourceCount];
        Array.Fill(active, -1);
        return (bySource, new int[sourceCount], active);
    }

    private static (MidiUnitFragmentRenderPlan[][] Fragments, HashSet<(long, long)> Hits)
        CreateFragmentSchedule(MidiRenderPlan plan)
    {
        List<MidiUnitFragmentRenderPlan>?[] lists = new List<MidiUnitFragmentRenderPlan>?[256];
        // The producer recorded the Tick order. Equal frames are not a tie to
        // be broken again by stable ID, and the ending ordinal depends on it.
        foreach (var f in plan.UnitFragments)
            (lists[f.CanonicalUnitNumber] ??= []).Add(f);
        var schedule = new MidiUnitFragmentRenderPlan[256][];
        for (int i = 0; i < schedule.Length; i++)
            schedule[i] = lists[i]?.ToArray() ?? [];
        HashSet<(long, long)> hits = [];
        foreach (var s in plan.Segments)
            if (s.PcmCacheHit) hits.Add((s.TrackId, s.SegmentId));
        return (schedule, hits);
    }

    private static bool[] FindCacheHits(MidiUnitFragmentRenderPlan[] fragments, HashSet<(long, long)> hits)
    {
        if (hits.Count == 0) return [];
        bool[] flags = new bool[fragments.Length];
        for (int i = 0; i < flags.Length; i++)
            flags[i] = hits.Contains((fragments[i].TrackId, fragments[i].SegmentId));
        return flags;
    }

    private void UpdateActiveSegmentsAtCurrentFrame()
    {
        for (int sourceIndex = 0; sourceIndex < _segmentIndicesBySource.Length; sourceIndex++)
        {
            int[] schedule = _segmentIndicesBySource[sourceIndex];
            int cursor = _segmentCursorBySource[sourceIndex];
            while (cursor < schedule.Length
                && _segments[schedule[cursor]].Plan.EndFrame <= _renderPositionFrames)
            {
                cursor++;
            }
            _segmentCursorBySource[sourceIndex] = cursor;
            _activeSegmentIndexBySource[sourceIndex] = cursor < schedule.Length
                && _segments[schedule[cursor]].Plan.StartFrame <= _renderPositionFrames
                ? schedule[cursor]
                : -1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SegmentState? GetActiveSegment(int sourceIndex)
    {
        if ((uint)sourceIndex >= (uint)_activeSegmentIndexBySource.Length)
        {
            return null;
        }
        int index = _activeSegmentIndexBySource[sourceIndex];
        return index >= 0 ? _segments[index] : null;
    }

    private UnitState CreateUnit(
        MidiUnitRenderPlan plan,
        MidiUnitFragmentRenderPlan[] fragments)
    {
        uint flags = BuildStreamFlags(_settings);

        uint streamHandle = NativeBassMidi.StreamCreate(1, flags, (uint)_plan.SampleRate);
        if (streamHandle == 0)
        {
            ThrowBassPreparationFailure("BASS_MIDI_StreamCreate");
        }

        try
        {
            if (_persistentSoundFont is not null)
            {
                _persistentSoundFont.ApplyToStream(streamHandle);
            }
            else
            {
                ApplySoundFontConfigurations(streamHandle);
            }

            if (NativeBass.ChannelSetAttribute(
                streamHandle,
                NativeBassMidi.BASS_ATTRIB_MIDI_SRC,
                InitialReleaseInterpolationQuality) == 0)
            {
                ThrowBassPreparationFailure("BASS_ChannelSetAttribute(BASS_ATTRIB_MIDI_SRC)");
            }

            if (NativeBass.ChannelSetAttribute(
                    streamHandle,
                    NativeBassMidi.BASS_ATTRIB_MIDI_VOICES,
                    _settings.MaximumSampleVoicesPerUnitStream) == 0)
            {
                ThrowBassPreparationFailure("BASS_ChannelSetAttribute(BASS_ATTRIB_MIDI_VOICES)");
            }

            if (NativeBass.ChannelSetAttribute(
                streamHandle,
                NativeBassMidi.BASS_ATTRIB_MIDI_CPU,
                InitialReleaseCpuLimit) == 0)
            {
                ThrowBassPreparationFailure("BASS_ChannelSetAttribute(BASS_ATTRIB_MIDI_CPU)");
            }

            bool isPercussion = fragments.Length != 0 && fragments[0].IsPercussion;
            EstablishCanonicalInitialState(streamHandle, isPercussion);

            return new UnitState(plan, streamHandle, fragments, isPercussion);
        }
        catch (Exception creationFailure)
        {
            if (NativeBass.StreamFree(streamHandle) == 0)
            {
                int error = NativeBass.ErrorGetCode();
                throw new AggregateException(
                    "BASS MIDI Unit preparation and stream cleanup both failed.",
                    creationFailure,
                    new MidoraAudioException($"BASS_StreamFree failed with BASS error {error}."));
            }

            throw;
        }
    }

    private void ApplySoundFontConfigurations(uint streamHandle)
    {
        NativeBassMidi.BASS_MIDI_FONTEX2* fonts = stackalloc NativeBassMidi.BASS_MIDI_FONTEX2[
            _soundFontHandles.Length];
        for (int index = 0; index < _soundFontHandles.Length; index++)
        {
            SoundFontConfiguration configuration = _soundFontConfigurations[index];
            fonts[index] = BassMidiSoundFontMapping.Create(
                _soundFontHandles[index],
                configuration);
        }
        uint count = BassMidiSoundFontMapping.AddExtendedConfigurationFlag(
            _soundFontHandles.Length);
        if (NativeBassMidi.StreamSetFonts(streamHandle, fonts, count) == 0)
        {
            ThrowBassPreparationFailure("BASS_MIDI_StreamSetFonts");
        }
    }

    internal static uint BuildStreamFlags(BassMidiRendererSettings settings)
    {
        uint flags = NativeBass.BASS_SAMPLE_FLOAT
            | NativeBass.BASS_STREAM_DECODE
            | NativeBassMidi.BASS_MIDI_NOFX
            | NativeBassMidi.BASS_MIDI_NOTEOFF1;

        return flags;
    }

    private void WarmNativeHotPath()
    {
        for (int i = 0; i < _units.Length; i++)
        {
            UnitState unit = _units[i];
            uint submitted = NativeBassMidi.StreamEvents(
                unit.StreamHandle,
                NativeBassMidi.BASS_MIDI_EVENTS_RAW | NativeBassMidi.BASS_MIDI_EVENTS_NORSTATUS,
                _packedMidiBuffer,
                0);
            if (submitted == uint.MaxValue)
            {
                ThrowBassPreparationFailure("BASS_MIDI_StreamEvents warm-up");
            }

            uint available = NativeBass.ChannelGetData(unit.StreamHandle, _unitScratchBuffer, 0);
            if (available == uint.MaxValue)
            {
                ThrowBassPreparationFailure("BASS_ChannelGetData warm-up");
            }
        }
    }

    private void EstablishCanonicalInitialState(uint streamHandle, bool isPercussion)
    {
        const uint channel = 0;
        // MIDI_EVENT_RESET is CC121: it resets controllers but deliberately does
        // not release keys. A monitoring cold start can rewind a stream after the
        // rolling producer has already submitted future NoteOns, so kill both the
        // sounding voices and pressed-key state before restoring canonical state.
        SubmitRequiredStreamEvent(
            streamHandle,
            channel,
            NativeBassMidi.MIDI_EVENT_NOTESOFF,
            "MIDI_EVENT_NOTESOFF");
        SubmitRequiredStreamEvent(
            streamHandle,
            channel,
            NativeBassMidi.MIDI_EVENT_SOUNDOFF,
            "MIDI_EVENT_SOUNDOFF");
        SubmitRequiredStreamEvent(
            streamHandle,
            channel,
            NativeBassMidi.MIDI_EVENT_RESET,
            "MIDI_EVENT_RESET");
        // BASS can still be fading the previous channel for ~4 ms after CC120.
        // Consume only those residual native voices, outside the presentation
        // clock. No samples from this drain may reach the mixer or PCM stores.
        long remaining = Math.Max(1, (_plan.SampleRate + 199L) / 200);
        while (true)
        {
            uint active = NativeBassMidi.StreamGetEvent(streamHandle, 0, NativeBassMidi.MIDI_EVENT_VOICES);
            if (active == uint.MaxValue) ThrowBassPreparationFailure("BASS_MIDI_StreamGetEvent(VOICES)");
            if (active == 0) break;
            if (remaining <= 0) throw new MidoraAudioException("A MIDI stream still owns voices after a hard reset.");
            int frames = (int)Math.Min(DeterministicNativeDecodeFrameCount, remaining);
            uint bytes = (uint)(frames * 2 * sizeof(float));
            uint read = NativeBass.ChannelGetData(streamHandle, _unitScratchBuffer, bytes);
            if (read == uint.MaxValue) ThrowBassPreparationFailure("BASS_ChannelGetData(reset)");
            if (read != bytes) throw new MidoraAudioException("A MIDI stream returned a short reset block.");
            remaining -= frames;
        }
        if (NativeBass.ChannelSetPosition(streamHandle, 0, NativeBass.BASS_POS_BYTE) == 0)
            ThrowBassPreparationFailure("BASS_ChannelSetPosition(reset MIDI Unit)");
        SubmitRequiredStreamEvent(
            streamHandle,
            channel,
            NativeBassMidi.MIDI_EVENT_DEFDRUMS,
            "MIDI_EVENT_DEFDRUMS",
            isPercussion ? 1u : 0u);
    }

    private static void SubmitRequiredStreamEvent(
        uint streamHandle,
        uint channel,
        uint midiEvent,
        string eventName,
        uint parameter = 0)
    {
        if (NativeBassMidi.StreamEvent(streamHandle, channel, midiEvent, parameter) == 0)
        {
            ThrowBassPreparationFailure($"BASS_MIDI_StreamEvent({eventName})");
        }
    }

    private bool SubmitEventsAtCurrentFrame()
    {
        for (int unitIndex = 0; unitIndex < _units.Length; unitIndex++)
        {
            UnitState unit = _units[unitIndex];
            ReadOnlySpan<ScheduledMidiMessage> events = unit.Plan.Events;

            while (unit.EventIndex < events.Length
                && events[unit.EventIndex].SampleFrame == _renderPositionFrames)
            {
                int scanIndex = unit.EventIndex;
                int ordinal = events[scanIndex].EndingFragmentOrdinal;
                if (!PrepareFragment(unit, ordinal)) return false;
                int batchCount = 0;
                int packedByteCount = 0;
                MidiChannelModeSystemExclusive? channelModeSystemExclusive = null;

                while (scanIndex < events.Length
                    && batchCount < MaximumMidiBatchEventCount
                    && events[scanIndex].SampleFrame == _renderPositionFrames
                    && events[scanIndex].EndingFragmentOrdinal == ordinal)
                {
                    ScheduledMidiMessage scheduled = events[scanIndex++];
                    if (!ShouldSubmitScheduledEvent(unit, scheduled))
                    {
                        continue;
                    }

                    packedByteCount += WriteRawScheduledEvent(
                        _packedMidiBuffer + packedByteCount,
                        scheduled);

                    batchCount++;
                    if (scheduled.ChannelModeSystemExclusive is { } systemExclusive)
                    {
                        // Keep the formal same-tick order exact. BASS accepts the
                        // normalized vendor SysEx, then receives the equivalent
                        // explicit Unit mode before any later event at this frame.
                        channelModeSystemExclusive = systemExclusive;
                        break;
                    }
                }

                if (batchCount == 0)
                {
                    unit.EventIndex = scanIndex;
                    continue;
                }

                uint submitted = NativeBassMidi.StreamEvents(
                    unit.StreamHandle,
                    NativeBassMidi.BASS_MIDI_EVENTS_RAW | NativeBassMidi.BASS_MIDI_EVENTS_NORSTATUS,
                    _packedMidiBuffer,
                    (uint)packedByteCount);

                if (submitted == uint.MaxValue)
                {
                    int error = NativeBass.ErrorGetCode();
                    SetFault(
                        AudioRenderFaultCode.BassMidiEventSubmissionFailed,
                        error,
                        unit.Plan.CanonicalZeroBasedPortNumber);
                    return false;
                }

                // The return value is the count of events BASS processed, not a RAW-input
                // consumption offset. Controller/RPN sequences can therefore return fewer
                // processed events than the number of MIDI messages supplied. Any result
                // other than uint.MaxValue is success for this complete input buffer; never
                // split and resubmit a suffix based on the processed-event count.
                unit.EventIndex = scanIndex;
                if (channelModeSystemExclusive is { } mode
                    && !ApplyChannelModeSystemExclusive(unit, mode))
                {
                    return false;
                }
            }
        }

        return SubmitStreamingEventsAtCurrentFrame();
    }

    private bool SubmitStreamingEventsAtCurrentFrame()
    {
        MidiRenderEventStreamReader? reader = _eventStreamReader;
        if (reader is null) return true;
        while (reader.TryPeek(out ScheduledPortMidiMessage next))
        {
            if (next.Scheduled.SampleFrame < _renderPositionFrames
                || next.IsTerminal != (next.Scheduled.SampleFrame == _plan.TotalFrameCount)
                || next.Scheduled.SampleFrame > _plan.TotalFrameCount)
            {
                SetFault(
                    AudioRenderFaultCode.BassMidiEventSubmissionFailed,
                    0,
                    next.ZeroBasedPortNumber);
                return false;
            }
            if (next.Scheduled.SampleFrame != _renderPositionFrames) return true;

            int canonicalUnitNumber = next.ZeroBasedPortNumber * 16
                + next.Scheduled.Message.ChannelNumber;
            int unitIndex = _unitIndexByCanonicalNumber[canonicalUnitNumber];
            if (unitIndex < 0)
            {
                SetFault(
                    AudioRenderFaultCode.BassMidiEventSubmissionFailed,
                    0,
                    next.ZeroBasedPortNumber);
                return false;
            }
            UnitState unit = _units[unitIndex];
            int ordinal = next.Scheduled.EndingFragmentOrdinal;
            if (!PrepareFragment(unit, ordinal)) return false;
            int batchCount = 0;
            int packedByteCount = 0;
            MidiChannelModeSystemExclusive? channelModeSystemExclusive = null;
            while (batchCount < MaximumMidiBatchEventCount
                && reader.TryPeek(out next)
                && next.Scheduled.SampleFrame == _renderPositionFrames
                && next.Scheduled.EndingFragmentOrdinal == ordinal
                && next.ZeroBasedPortNumber * 16 + next.Scheduled.Message.ChannelNumber
                    == canonicalUnitNumber)
            {
                _ = reader.TryDequeue(out ScheduledPortMidiMessage scheduledPort);
                ScheduledMidiMessage canonical = scheduledPort.Scheduled;
                MidiMessage unitMessage = MidiMessage.FromPackedValue(
                    canonical.Message.PackedValue & ~MidiMessage.ChannelNumberMask);
                ScheduledMidiMessage scheduled = canonical with
                {
                    Message = unitMessage,
                    ChannelModeSystemExclusive = canonical.ChannelModeSystemExclusive is { } canonicalSystemExclusive
                        ? canonicalSystemExclusive with { TargetChannel = 0 }
                        : null
                };
                if (scheduled.SourceIndex < -1 || scheduled.SourceIndex >= _sourceEnabled.Length)
                {
                    SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, next.ZeroBasedPortNumber);
                    return false;
                }
                if (!ShouldSubmitScheduledEvent(unit, scheduled)) continue;
                packedByteCount += WriteRawScheduledEvent(
                    _packedMidiBuffer + packedByteCount,
                    scheduled);
                batchCount++;
                if (scheduled.ChannelModeSystemExclusive is { } systemExclusive)
                {
                    channelModeSystemExclusive = systemExclusive;
                    break;
                }
            }
            if (batchCount == 0) continue;
            uint submitted = NativeBassMidi.StreamEvents(
                unit.StreamHandle,
                NativeBassMidi.BASS_MIDI_EVENTS_RAW | NativeBassMidi.BASS_MIDI_EVENTS_NORSTATUS,
                _packedMidiBuffer,
                (uint)packedByteCount);
            if (submitted == uint.MaxValue)
            {
                SetFault(
                    AudioRenderFaultCode.BassMidiEventSubmissionFailed,
                    NativeBass.ErrorGetCode(),
                    unit.Plan.CanonicalZeroBasedPortNumber);
                return false;
            }
            if (channelModeSystemExclusive is { } mode
                && !ApplyChannelModeSystemExclusive(unit, mode))
            {
                return false;
            }
        }
        return true;
    }

    private bool ApplyChannelModeSystemExclusive(
        UnitState unit,
        MidiChannelModeSystemExclusive value)
    {
        // The opaque message remains part of the formal event stream and is sent
        // above. Mirror the already-validated semantic result through BASS's
        // explicit Unit mode as well: vendor-SysEx preset remapping varies by
        // SoundFont, while the canonical event has an unambiguous audible mode.
        if (NativeBassMidi.StreamEvent(
            unit.StreamHandle,
            0,
            NativeBassMidi.MIDI_EVENT_DEFDRUMS,
            value.IsPercussion ? 1u : 0u) != 0)
        {
            return true;
        }

        SetFault(
            AudioRenderFaultCode.BassMidiEventSubmissionFailed,
            NativeBass.ErrorGetCode(),
            unit.Plan.CanonicalZeroBasedPortNumber);
        return false;
    }

    private bool ApplyPendingMonitoringCommands()
    {
        bool filterChanged = false;
        long read = _monitoringCommandReadPosition;
        long write = Volatile.Read(ref _monitoringCommandWritePosition);
        while (read < write)
        {
            MidiMonitoringCommand command = _monitoringCommands[
                (int)(read % MonitoringCommandQueueCapacity)];
            if (command.Kind == MidiMonitoringCommandKind.SetSourceEnabled)
            {
                if (_sourceEnabled[command.SourceIndex] == command.SourceEnabled)
                {
                    read++;
                    Volatile.Write(ref _monitoringCommandReadPosition, read);
                    continue;
                }
                _sourceEnabled[command.SourceIndex] = command.SourceEnabled;
                _audibleSince[command.SourceIndex] = command.SourceEnabled ? _renderPositionFrames : -1;
                filterChanged = true;
                foreach (int cacheOwnerIndex in _cacheOwnerIndicesBySource[command.SourceIndex])
                {
                    if (_sourceCacheBypassed[cacheOwnerIndex])
                    {
                        continue;
                    }

                    _sourceCacheBypassed[cacheOwnerIndex] = true;
                    _cacheIo?.BypassReader(cacheOwnerIndex);
                    _cacheCaptureInvalidated |= HasPcmCacheBindings();
                    ResetCachedHitStreamsForSource(cacheOwnerIndex);
                }
            }
            else
            {
                MidiMessage canonicalMessage = command.Message;
                int canonicalUnitNumber =
                    (command.ZeroBasedPortNumber * 16) + canonicalMessage.ChannelNumber;
                int unitIndex = _unitIndexByCanonicalNumber[canonicalUnitNumber];
                MidiMessage unitMessage = MidiMessage.FromPackedValue(
                    canonicalMessage.PackedValue & ~MidiMessage.ChannelNumberMask);
                if (unitIndex < 0 || !SubmitImmediateMessage(_units[unitIndex], unitMessage))
                {
                    return false;
                }
            }

            read++;
            Volatile.Write(ref _monitoringCommandReadPosition, read);
        }
        if (filterChanged) UpdateOwnerAudibility();
        return true;
    }

    private void UpdateOwnerAudibility()
    {
        // A shared Usage may be represented by a disabled Track, while the
        // other members still have audible notes. Controllers are shared.
        _sourceEnabled.CopyTo(_ownerAudible, 0);
        foreach (var b in _plan.CacheSourceBindings)
            _ownerAudible[b.CacheOwnerSourceIndex] |= _sourceEnabled[b.SourceIndex];
    }

    private bool SubmitImmediateMessage(UnitState unit, MidiMessage message)
    {
        _packedMidiBuffer[0] = message.Byte0;
        _packedMidiBuffer[1] = message.Byte1;
        int byteCount = 2;
        if (message.Length == 3)
        {
            _packedMidiBuffer[2] = message.Byte2;
            byteCount = 3;
        }

        uint submitted = NativeBassMidi.StreamEvents(
            unit.StreamHandle,
            NativeBassMidi.BASS_MIDI_EVENTS_RAW | NativeBassMidi.BASS_MIDI_EVENTS_NORSTATUS,
            _packedMidiBuffer,
            (uint)byteCount);
        if (submitted != uint.MaxValue)
        {
            return true;
        }

        int error = NativeBass.ErrorGetCode();
        SetFault(
            AudioRenderFaultCode.BassMidiEventSubmissionFailed,
            error,
            unit.Plan.CanonicalZeroBasedPortNumber);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WriteRawScheduledEvent(
        byte* destination,
        ScheduledMidiMessage scheduled)
    {
        if (scheduled.ChannelModeSystemExclusive is { } systemExclusive)
        {
            Span<byte> target = new(
                destination,
                MidiChannelModeSystemExclusive.MaximumEncodedByteCount);
            return systemExclusive.WriteNormalizedForChannel(0, target);
        }

        MidiMessage message = scheduled.Message;
        destination[0] = message.Byte0;
        destination[1] = message.Byte1;
        if (message.Length == 3) destination[2] = message.Byte2;
        return message.Length;
    }

    private void ValidateMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands)
    {
        foreach (MidiMonitoringCommand command in commands)
        {
            if (command.Kind == MidiMonitoringCommandKind.SetSourceEnabled)
            {
                if ((uint)command.SourceIndex >= (uint)_sourceEnabled.Length)
                {
                    throw new ArgumentException("A monitoring command references an invalid source.", nameof(commands));
                }
                continue;
            }

            MidiMessage message = command.Message;
            if (command.Kind != MidiMonitoringCommandKind.SendMessage
                || command.ZeroBasedPortNumber >= 16
                || _unitIndexByCanonicalNumber[
                    (command.ZeroBasedPortNumber * 16) + message.ChannelNumber] < 0
                || !message.IsChannelVoiceMessage
                || message.Length is < 2 or > 3
                || message.Byte1 > 127
                || message.Byte2 > 127
                || message.MessageType == MidiMessageType.ControlChange && message.Byte1 is 91 or 93)
            {
                throw new ArgumentException("A monitoring command contains an invalid MIDI message or Port.", nameof(commands));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long FindNextEventFrameAfterCurrent()
    {
        long result = long.MaxValue;
        for (int i = 0; i < _units.Length; i++)
        {
            UnitState unit = _units[i];
            ReadOnlySpan<ScheduledMidiMessage> events = unit.Plan.Events;
            int index = unit.EventIndex;
            while (index < events.Length
                && events[index].SampleFrame <= _renderPositionFrames)
            {
                index++;
            }
            if (index < events.Length)
            {
                result = Math.Min(result, events[index].SampleFrame);
            }
        }
        if (_eventStreamReader?.TryPeek(out ScheduledPortMidiMessage streaming) == true
            && streaming.Scheduled.SampleFrame > _renderPositionFrames)
        {
            result = Math.Min(result, streaming.Scheduled.SampleFrame);
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long FindNextFragmentBoundaryFrame()
    {
        long result = long.MaxValue;
        for (int i = 0; i < _units.Length; i++)
        {
            UnitState unit = _units[i];
            if (unit.Fragments.Length == 0 || unit.FragmentIndex >= unit.Fragments.Length)
            {
                continue;
            }
            MidiUnitFragmentRenderPlan fragment = unit.Fragments[unit.FragmentIndex];
            result = Math.Min(
                result,
                _renderPositionFrames < fragment.StartFrame
                    ? fragment.StartFrame
                    : fragment.EndFrame);
        }
        return result;
    }

    // The PCM schedule is half-open. Event ownership isn't: releases, resets
    // and even several complete Tick lifetimes may occur on a single boundary.
    // Split RAW batches before changing streams, including partial ring prefixes.
    private bool PrepareFragment(UnitState unit, int endingOrdinal)
    {
        if (_renderPositionFrames < unit.DecodeFrom) return true;
        var fragments = unit.Fragments;
        if (endingOrdinal != 0)
        {
            int index = endingOrdinal - 1;
            if ((uint)index >= (uint)fragments.Length || fragments[index].EndFrame != _renderPositionFrames)
            {
                SetFault(AudioRenderFaultCode.InvalidPullRequest, 0, unit.Plan.CanonicalZeroBasedPortNumber);
                return false;
            }
            // Canonical resets at an exactly shared Tick can interleave by
            // Track order. Preserve their order; never reinitialize backwards.
            if (index < unit.FragmentIndex) return true;
            if (index != unit.FragmentIndex)
            {
                unit.FragmentIndex = index;
                unit.FragmentInitialized = false;
                _mixOrderDirty = true;
            }
        }
        else
        {
            while (unit.FragmentIndex < fragments.Length
                && fragments[unit.FragmentIndex].EndFrame <= _renderPositionFrames)
            {
                unit.FragmentIndex++;
                unit.FragmentInitialized = false;
                _mixOrderDirty = true;
            }
        }
        if (unit.FragmentIndex >= fragments.Length || unit.FragmentInitialized) return true;
        var fragment = fragments[unit.FragmentIndex];
        if (fragment.StartFrame > _renderPositionFrames) return true;
        unit.IsPercussion = fragment.IsPercussion;
        if (!IsCacheHit(unit, unit.FragmentIndex))
        {
            try
            {
                EstablishCanonicalInitialState(unit.StreamHandle, unit.IsPercussion);
            }
            catch (MidoraAudioException)
            {
                SetFault(AudioRenderFaultCode.BassMidiEventSubmissionFailed, NativeBass.ErrorGetCode(),
                    unit.Plan.CanonicalZeroBasedPortNumber);
                return false;
            }
        }
        unit.FragmentInitialized = true;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsCacheHit(UnitState unit, int index) =>
        unit.CacheHits.Length != 0 && unit.CacheHits[index]
        && !_sourceCacheBypassed[unit.Fragments[index].SourceIndex];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ShouldSubmitScheduledEvent(UnitState unit, ScheduledMidiMessage scheduled)
    {
        if (_renderPositionFrames < unit.DecodeFrom || _renderPositionFrames < unit.ResumeAt) return false;
        if (unit.Fragments.Length != 0)
        {
            int index = scheduled.EndingFragmentOrdinal - 1;
            if (index < 0)
            {
                if (GetActiveFragment(unit) is null) return false;
                index = unit.FragmentIndex;
            }
            if (IsCacheHit(unit, index)) return false;
        }
        if (scheduled.SourceIndex < 0 || !MidiRenderEventDemandSnapshot.IsNote(scheduled.Message)) return true;
        long since = _audibleSince[scheduled.SourceIndex];
        if (since < 0 || scheduled.SampleFrame < since) return false;
        _lastNote[scheduled.SourceIndex] = scheduled.SampleFrame;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private MidiUnitFragmentRenderPlan? GetActiveFragment(UnitState unit)
    {
        if (unit.FragmentIndex >= unit.Fragments.Length)
        {
            return null;
        }
        MidiUnitFragmentRenderPlan fragment = unit.Fragments[unit.FragmentIndex];
        return _renderPositionFrames >= fragment.StartFrame
            && _renderPositionFrames < fragment.EndFrame
            ? fragment
            : null;
    }

    private bool HasPcmCacheBindings()
    {
        for (int i = 0; i < _segments.Length; i++)
        {
            if (_segments[i].Plan.PcmCacheKey is not null)
            {
                return true;
            }
        }
        return false;
    }

    private void ResetCachedHitStreamsForSource(int sourceIndex)
    {
        for (int i = 0; i < _units.Length; i++)
        {
            UnitState unit = _units[i];
            MidiUnitFragmentRenderPlan? fragment = GetActiveFragment(unit);
            SegmentState? segment = fragment is null
                ? null
                : GetActiveSegment(fragment.SourceIndex);
            if (fragment is not null
                && fragment.SourceIndex == sourceIndex
                && segment?.Plan.SegmentId == fragment.SegmentId
                && segment.Plan.PcmCacheHit)
            {
                EstablishCanonicalInitialState(unit.StreamHandle, unit.IsPercussion);
            }
        }
    }

    private void UpdateUnitMixOrder()
    {
        // The slots can change on re-allocation; only the abstract Unit key
        // belongs to the cached stem. At most 256 slots, typically with only
        // one cursor advancing. No allocations or sorting on steady blocks.
        if (!_mixOrderDirty) return;
        _mixOrderDirty = false;
        for (int i = 1; i < _mixOrder.Length; i++)
        {
            int index = _mixOrder[i];
            var key = MixKey(_units[index]);
            int j = i;
            while (j > 0)
            {
                var previous = MixKey(_units[_mixOrder[j - 1]]);
                if (key.Group > previous.Group || key.Group == previous.Group && key.Voice >= previous.Voice)
                    break;
                _mixOrder[j] = _mixOrder[j - 1];
                j--;
            }
            _mixOrder[j] = index;
        }

        static (long Group, long Voice) MixKey(UnitState unit)
        {
            if (unit.FragmentIndex >= unit.Fragments.Length)
                return (0, unit.Plan.CanonicalUnitNumber);
            var current = unit.Fragments[unit.FragmentIndex];
            return (current.InstanceGroupId, current.SubVoiceId);
        }
    }

    private bool RenderFrames(float* destination, int frameCount, bool history)
    {
        nuint sampleCount = checked((nuint)frameCount * 2);
        NativeMemory.Clear(destination, checked(sampleCount * sizeof(float)));
        uint requestedByteCount = checked((uint)(sampleCount * sizeof(float)));

        // All active stems, even with retention disabled, use the same
        // grouping and sum order. Partial hits must not be mixed first.
        for (int sourceIndex = 0; !history && sourceIndex < _activeSegmentIndexBySource.Length; sourceIndex++)
        {
            SegmentState? segment = GetActiveSegment(sourceIndex);
            if (segment is null)
            {
                continue;
            }
            float* segmentScratch = _segmentScratchBuffer
                + checked(sourceIndex * DeterministicNativeDecodeFrameCount * 2);
            if (segment.Plan.PcmCacheHit && !_sourceCacheBypassed[sourceIndex])
            {
                if (!CopyCachedPcmToScratch(segment.Plan, segmentScratch, frameCount))
                {
                    if (_cacheIo?.ReadFaulted == true)
                    {
                        _lastCacheReadFault = _cacheIo.ReadFault;
                        _lastCacheReadFaultText = _cacheIo.ReadFaultText;
                        SetFault(AudioRenderFaultCode.PcmCacheReadFailed, 0, -1);
                        return false;
                    }
                    return false;
                }
            }
            else
            {
                NativeMemory.Clear(segmentScratch, checked(sampleCount * sizeof(float)));
            }
        }

        ParallelBassMidiDecodeCoordinator? decoder = _parallelDecoder;
        Span<bool> decodeRequired = decoder is null
            ? Span<bool>.Empty
            : decoder.Required;
        decodeRequired.Clear();
        for (int unitIndex = 0; unitIndex < _units.Length; unitIndex++)
        {
            UnitState unit = _units[unitIndex];
            if (_renderPositionFrames < unit.DecodeFrom || _renderPositionFrames < unit.ResumeAt) continue;
            MidiUnitFragmentRenderPlan? fragment = GetActiveFragment(unit);
            if (unit.Fragments.Length != 0 && fragment is null)
            {
                continue;
            }
            if (fragment is not null && IsCacheHit(unit, unit.FragmentIndex))
                continue;
            decodeRequired[unitIndex] = true;
        }
        decoder?.Decode(requestedByteCount);

        UpdateUnitMixOrder();
        foreach (int unitIndex in _mixOrder)
        {
            UnitState unit = _units[unitIndex];
            bool carried = !history && _renderPositionFrames < unit.ResumeAt;
            if (!decodeRequired[unitIndex] && !carried) continue;
            float* unitScratch = _unitScratchBuffer
                + checked(unitIndex * DeterministicNativeDecodeFrameCount * 2);
            if (carried)
            {
                CopyContinuation(unitIndex, unitScratch, frameCount, save: false);
            }
            else
            {
                uint receivedByteCount = decoder!.GetResult(unitIndex);
                if (receivedByteCount == uint.MaxValue)
                {
                    SetFault(
                        AudioRenderFaultCode.BassMidiDecodeFailed,
                        decoder.GetError(unitIndex),
                        unit.Plan.CanonicalZeroBasedPortNumber);
                    return false;
                }
                if (receivedByteCount != requestedByteCount)
                {
                    SetFault(
                        AudioRenderFaultCode.BassMidiShortRead,
                        0,
                        unit.Plan.CanonicalZeroBasedPortNumber);
                    return false;
                }
                _nativeSynthesisFrameCount += frameCount;
                if (history) continue;
                if (_continuation is not null) CopyContinuation(unitIndex, unitScratch, frameCount, save: true);
            }

            MidiUnitFragmentRenderPlan? fragment = GetActiveFragment(unit);
            SegmentState? segment = fragment is null
                ? null
                : GetActiveSegment(fragment.SourceIndex);
            if (segment is not null)
            {
                float* segmentScratch = _segmentScratchBuffer
                    + checked(fragment!.SourceIndex * DeterministicNativeDecodeFrameCount * 2);
                MixScratchInto(segmentScratch, unitScratch, sampleCount);
            }
            else if (fragment is null
                || fragment.SourceIndex < 0
                || _ownerAudible[fragment.SourceIndex])
            {
                MixScratchInto(destination, unitScratch, sampleCount);
            }
        }

        if (history) return true;
        for (int sourceIndex = 0; sourceIndex < _activeSegmentIndexBySource.Length; sourceIndex++)
        {
            SegmentState? segment = GetActiveSegment(sourceIndex);
            if (segment is null) continue;
            float* segmentScratch = _segmentScratchBuffer
                + checked(sourceIndex * DeterministicNativeDecodeFrameCount * 2);
            if (segment.Plan.PcmCacheKey is not null
                && !segment.Plan.PcmCacheHit
                && !_sourceCacheBypassed[sourceIndex]
                && !_cacheCaptureInvalidated
                && !CopyScratchToCachedPcm(segment.Plan, segmentScratch, frameCount))
            {
                return false;
            }
            if (_ownerAudible[sourceIndex])
            {
                MixScratchInto(destination, segmentScratch, sampleCount);
            }
        }

        for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            int sampleIndex = frameIndex * 2;
            float left = destination[sampleIndex] * _masterGain;
            float right = destination[sampleIndex + 1] * _masterGain;
            if (!float.IsFinite(left) || !float.IsFinite(right))
            {
                SetFault(AudioRenderFaultCode.NonFiniteSample, 0, -1);
                return false;
            }
            destination[sampleIndex] = left;
            destination[sampleIndex + 1] = right;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MixScratchInto(float* destination, float* source, nuint sampleCount)
    {
        for (nuint sampleIndex = 0; sampleIndex < sampleCount; sampleIndex++)
        {
            destination[sampleIndex] += source[sampleIndex];
        }
    }

    private bool PrepareCacheIoForBlock(int frameCount)
    {
        SegmentPcmCacheIoBridge? cacheIo = _cacheIo;
        if (cacheIo is null)
        {
            return true;
        }

        bool ioReady = true;
        bool readWaited = false;
        bool writeWaited = false;
        for (int sourceIndex = 0; sourceIndex < _activeSegmentIndexBySource.Length; sourceIndex++)
        {
            SegmentState? segment = GetActiveSegment(sourceIndex);
            if (segment?.Plan.PcmCacheKey is null || _sourceCacheBypassed[sourceIndex])
            {
                continue;
            }
            if (segment.Plan.PcmCacheHit)
            {
                bool ready = cacheIo.IsReadReady(
                    segment.Plan,
                    _renderPositionFrames,
                    frameCount);
                ioReady &= ready;
                readWaited |= !ready;
            }
            else
            {
                if (!_cacheCaptureInvalidated)
                {
                    bool ready = cacheIo.CanWriteFrames(
                        segment.Plan,
                        _renderPositionFrames,
                        frameCount);
                    ioReady &= ready;
                    writeWaited |= !ready;
                }
            }
        }
        if (cacheIo.ReadFaulted)
        {
            _lastCacheReadFault = cacheIo.ReadFault;
            _lastCacheReadFaultText = cacheIo.ReadFaultText;
            SetFault(AudioRenderFaultCode.PcmCacheReadFailed, 0, -1);
            return false;
        }
        if (cacheIo.WriteFaulted)
        {
            _cacheCaptureInvalidated = true;
        }
        if (readWaited)
        {
            _cacheReadWaitCount++;
        }
        if (writeWaited)
        {
            _cacheWriteWaitCount++;
        }
        // The rolling preparation ring absorbs normal writer jitter. Once the
        // bounded writer backlog is full, synthesis waits at the same frame so
        // completed Segment generations are not silently discarded and rebuilt
        // on every playback. The device side reaches controlled Buffering only if
        // the prepared high-water window is actually exhausted.
        return ioReady;
    }

    private bool CopyCachedPcmToScratch(
        MidiSegmentRenderPlan segment,
        float* destination,
        int frameCount)
    {
        return _cacheIo?.TryReadFrames(
            segment,
            _renderPositionFrames,
            destination,
            frameCount) == true;
    }

    private bool CopyScratchToCachedPcm(
        MidiSegmentRenderPlan segment,
        float* source,
        int frameCount)
    {
        return _cacheIo?.TryQueueWrite(
            segment,
            _renderPositionFrames,
            source,
            frameCount) == true;
    }

    private void SetFault(AudioRenderFaultCode code, int nativeErrorCode, int zeroBasedPortNumber)
    {
        if (_fault.Code == AudioRenderFaultCode.None)
        {
            _fault = new AudioRenderFault(code, nativeErrorCode, zeroBasedPortNumber, _renderPositionFrames);
        }
    }

    private Exception? ReleaseNativeResources()
    {
        Exception? cleanupFailure = null;
        if (_eventStreamReader is not null)
        {
            try
            {
                _eventStreamReader.Dispose();
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(cleanupFailure, exception);
            }
            _eventStreamReader = null;
        }
        if (_parallelDecoder is not null)
        {
            try
            {
                _parallelDecoder.Dispose();
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(cleanupFailure, exception);
            }
            _parallelDecoder = null;
        }
        for (int i = _units.Length - 1; i >= 0; i--)
        {
            UnitState? unit = _units[i];
            if (unit is not null && unit.StreamHandle != 0)
            {
                if (NativeBass.StreamFree(unit.StreamHandle) == 0)
                {
                    int error = NativeBass.ErrorGetCode();
                    cleanupFailure = CombineFailures(
                        cleanupFailure,
                        new MidoraAudioException(
                            $"BASS_StreamFree for Port {unit.Plan.CanonicalZeroBasedPortNumber}, Channel {unit.Plan.CanonicalZeroBasedChannelNumber} failed with BASS error {error}."));
                }
                unit.StreamHandle = 0;
            }
        }

        if (_persistentSoundFont is null)
        {
            foreach (uint soundFontHandle in _soundFontHandles.Reverse())
            {
                if (soundFontHandle != 0 && NativeBassMidi.FontFree(soundFontHandle) == 0)
                {
                    int error = NativeBass.ErrorGetCode();
                    cleanupFailure = CombineFailures(
                        cleanupFailure,
                        new MidoraAudioException($"BASS_MIDI_FontFree failed with BASS error {error}."));
                }
            }
            _soundFontHandles = [];
        }

        if (_unitScratchBuffer != null)
        {
            NativeMemory.Free(_unitScratchBuffer);
            _unitScratchBuffer = null;
        }
        else
        {
            _soundFontHandles = [];
        }

        if (_segmentScratchBuffer != null)
        {
            NativeMemory.Free(_segmentScratchBuffer);
            _segmentScratchBuffer = null;
        }

        if (_outputStagingBuffer != null)
        {
            NativeMemory.Free(_outputStagingBuffer);
            _outputStagingBuffer = null;
        }

        if (_limiterInputBuffer != null)
        {
            NativeMemory.Free(_limiterInputBuffer);
            _limiterInputBuffer = null;
        }

        if (_packedMidiBuffer != null)
        {
            NativeMemory.Free(_packedMidiBuffer);
            _packedMidiBuffer = null;
        }

        if (_cacheIo is not null)
        {
            try
            {
                _cacheIo.Dispose();
            }
            catch (Exception exception)
            {
                cleanupFailure = CombineFailures(cleanupFailure, exception);
            }
            _cacheCaptureInvalidated |= _cacheIo.WriteFaulted;
            _cacheIo = null;
        }

        return cleanupFailure;
    }

    private static Exception CombineFailures(Exception? previous, Exception next)
    {
        return previous is null
            ? next
            : new AggregateException("Multiple native cleanup operations failed.", previous, next);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBassPreparationFailure(string operation)
    {
        int error = NativeBass.ErrorGetCode();
        throw new MidoraAudioException($"{operation} failed with BASS error {error}.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBassPreparationFailure(string operation, int error)
    {
        throw new MidoraAudioException($"{operation} failed with BASS error {error}.");
    }

    private int FindFirstUnitIndexForPort(int zeroBasedPortNumber)
    {
        int firstCanonicalUnitNumber = zeroBasedPortNumber * 16;
        for (int channel = 0; channel < 16; channel++)
        {
            int unitIndex = _unitIndexByCanonicalNumber[firstCanonicalUnitNumber + channel];
            if (unitIndex >= 0)
            {
                return unitIndex;
            }
        }

        return -1;
    }

    private sealed class UnitState(
        MidiUnitRenderPlan plan,
        uint streamHandle,
        MidiUnitFragmentRenderPlan[] fragments,
        bool isPercussion)
    {
        public MidiUnitRenderPlan Plan { get; set; } = plan;

        public uint StreamHandle { get; set; } = streamHandle;

        public int EventIndex { get; set; }

        public MidiUnitFragmentRenderPlan[] Fragments { get; set; } = fragments;
        public bool[] CacheHits { get; set; } = [];

        public int FragmentIndex { get; set; }

        public bool FragmentInitialized { get; set; }

        public bool IsPercussion { get; set; } = isPercussion;

        public long SavedFrom;
        public long SavedUntil;
        public long DecodeFrom;
        public long ResumeAt;

    }

    private sealed class SegmentState(MidiSegmentRenderPlan plan)
    {
        public MidiSegmentRenderPlan Plan { get; } = plan;

    }

    private enum FillOutputResult : byte
    {
        Success,
        Buffering,
        Fault
    }
}
