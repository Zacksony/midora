using Midora.AudioDevice.BassWasapi.Settings;
using Midora.NativeInterops.BassWasapi;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NativeBass = Midora.NativeInterops.Bass.BASS;

namespace Midora.AudioDevice.BassWasapi.Internals;

public sealed unsafe class BassWasapiOutputDevice : IAudioOutputDevice, IStoppedOutput
{
    private readonly OutputSubmissionTimeline _timeline = new();
    private AudioOutputDeviceInfo _info;
    private IAudioRenderSource? _audioRenderSource;
    private uint _mixChannelCount;
    private long? _flushedAt;
    private int _unexpectedCallback;
    private OutputCallbackOwner<BassWasapiOutputDevice>? _callbacks;
    private int _deviceIndex;
    private bool _isInitialized;
    private bool _isStarted;
    private bool _isDisposed;
    private int _callbackFaulted;
    private long _callbackCount;
    private long _callbackAllocatedBytes;
    private uint _actualBufferFrameCount;
    private int _cleanupErrorCode;
    private bool _cleanupFaulted;
    private int _deviceLost;
    private int _defaultDeviceChanged;
    private int _deviceListChanged;
    private int _lastCallbackFrameCount;
    private bool _notifyInstalled;

    public BassWasapiOutputDevice(AudioOutputDeviceInfo info, BassWasapiAudioOutputDeviceSettings settings, IAudioRenderSource audioRenderSource)
    {
        _info = info;
        _audioRenderSource = audioRenderSource;
        Initialize(settings);
    }

    public AudioOutputDeviceInfo Info => _info;

    public bool CallbackFaulted => Volatile.Read(ref _callbackFaulted) != 0;

    public long CallbackCount => Volatile.Read(ref _callbackCount);

    public bool IsProcessingStarted
    {
        get
        {
            ThrowIfDisposed();
            SetCurrentDeviceOrThrow();
            return BASSWASAPI.IsStarted() != 0;
        }
    }

    public long CallbackAllocatedBytes => Volatile.Read(ref _callbackAllocatedBytes);

    public long ConsumedFrameCount => _timeline.Consumed;

    public uint ActualBufferFrameCount => _actualBufferFrameCount;

    public int CleanupErrorCode => _cleanupErrorCode;

    public bool CleanupFaulted => _cleanupFaulted;

    public bool DeviceLost => Volatile.Read(ref _deviceLost) != 0;

    public bool DefaultDeviceChanged => Volatile.Read(ref _defaultDeviceChanged) != 0;

    public bool DeviceListChanged => Volatile.Read(ref _deviceListChanged) != 0;

    public int LastCallbackFrameCount => Volatile.Read(ref _lastCallbackFrameCount);

    public double LastCallbackPeriodMilliseconds =>
        LastCallbackFrameCount * 1_000d / Info.AudioFormat.SampleRate;

    internal void BindPreparedSource(IAudioRenderSource source, bool followDefault)
    {
        if (source.Format != Info.AudioFormat)
            throw new MidoraAudioDeviceException("The prepared output and source formats differ.");
        ValidateStoppedEndpoint(followDefault);
        Volatile.Write(ref _audioRenderSource, source);
    }

    // Both on checkout (before the format is adopted) and again when
    // binding the real source. The endpoint list may have been reordered.
    private void ValidateStoppedEndpoint(bool followDefault)
    {
        ThrowIfDisposed();
        if (Volatile.Read(ref _unexpectedCallback) != 0 || IsProcessingStarted)
            throw new MidoraAudioDeviceException("The prepared WASAPI output was not stopped.");
        if (_isStarted || _timeline.Enabled || _timeline.Consumed != 0 || CallbackFaulted ||
            CleanupFaulted || IsOutputSelectionInvalidated(followDefault, DefaultDeviceChanged, DeviceLost))
            throw new MidoraAudioDeviceException("The prepared WASAPI output is no longer available.");

        SetCurrentDeviceOrThrow();
        BASSWASAPI.BASS_WASAPI_DEVICEINFO endpoint;
        if (BASSWASAPI.GetDeviceInfo((uint)_deviceIndex, &endpoint) == 0)
            ThrowBassWasapiError("BASS_WASAPI_GetDeviceInfo");
        if (!BassWasapiOutputDeviceFactory.IsEligibleOutputDevice(endpoint.flags)
            || !string.Equals(Marshal.PtrToStringUTF8((nint)endpoint.id), _info.Id, StringComparison.Ordinal)
            || endpoint.mixfreq != _info.AudioFormat.SampleRate || endpoint.mixchans != _mixChannelCount
            || followDefault && _info.IsSystemDefault != ((endpoint.flags & BASSWASAPI.BASS_DEVICE_DEFAULT) != 0))
            throw new MidoraAudioDeviceException("The prepared WASAPI endpoint changed during preparation.");

        ValidateInitializedFormat();
        if (IsOutputSelectionInvalidated(followDefault, DefaultDeviceChanged, DeviceLost))
            throw new MidoraAudioDeviceException("The WASAPI selection changed during validation.");
    }

    // Control/producer thread only. Do not allocate, enumerate endpoints or
    // resolve names on the continuous pitch-update path.
    internal void ValidateInitializedFormat()
    {
        SetCurrentDeviceOrThrow();
        BASSWASAPI.BASS_WASAPI_INFO actual;
        if (BASSWASAPI.GetInfo(&actual) == 0)
            ThrowBassWasapiError("BASS_WASAPI_GetInfo");
        if (!MatchesPreparedFormat(actual, Info.AudioFormat.SampleRate, _actualBufferFrameCount))
            throw new MidoraAudioDeviceException("Device format changed; rebuild sample-domain state.");
    }

    internal static bool MatchesPreparedFormat(BASSWASAPI.BASS_WASAPI_INFO actual, int sampleRate, uint frames) =>
        BassWasapiInitializationPolicy.IsSupportedRuntimeFormat(actual.initflags, actual.freq, actual.chans, actual.format)
        && BassWasapiInitializationPolicy.TryGetBufferFrameCount(actual.buflen, out uint actualFrames)
        && actualFrames == frames && actual.freq == sampleRate;

    public void Start()
    {
        ThrowIfDisposed();
        if (_isStarted)
        {
            return;
        }

        if (_audioRenderSource is null || Volatile.Read(ref _unexpectedCallback) != 0)
            throw new MidoraAudioDeviceException("A detached WASAPI output cannot start.");
        _flushedAt = null;
        SetCurrentDeviceOrThrow();
        _timeline.Enable();
        if (0 == BASSWASAPI.Start())
        {
            _timeline.Disable();
            ThrowBassWasapiError("BASS_WASAPI_Start");
        }

        _isStarted = true;
    }

    public void Stop(bool flush)
    {
        ThrowIfDisposed();
        if (!_isStarted)
        {
            return;
        }

        SetCurrentDeviceOrThrow();
        _timeline.Disable();
        if (0 == BASSWASAPI.Stop(flush ? 1 : 0))
        {
            ThrowBassWasapiError("BASS_WASAPI_Stop");
        }

        _flushedAt = flush ? TimeProvider.System.GetTimestamp() : null;
        _isStarted = false;
    }

    OutputEndpointHint? IStoppedOutput.EndpointHint => EndpointHint;
    internal OutputEndpointHint? EndpointHint => ReuseInvalidated || _isDisposed ? null :
        new OutputEndpointHint(_deviceIndex, _info, _mixChannelCount);

    bool IStoppedOutput.ReuseInvalidated => ReuseInvalidated;
    private bool ReuseInvalidated => DeviceLost || DefaultDeviceChanged || DeviceListChanged ||
        CallbackFaulted || CleanupFaulted || Volatile.Read(ref _unexpectedCallback) != 0;

    // Only the final Stop(true) of an actual Start qualifies. A monitor
    // reset (or a redundant Stop on a fresh reservation) is not evidence.
    internal bool TryDetachStoppedSource(out StoppedOutputMetrics metrics)
    {
        ThrowIfDisposed();
        metrics = default;
        if (_flushedAt is not { } stopped || _isStarted || _timeline.Enabled || ReuseInvalidated)
            return false;
        _flushedAt = null;
        SetCurrentDeviceOrThrow();
        if (BASSWASAPI.Lock(1) == 0)
            ThrowBassWasapiError("BASS_WASAPI_Lock(detach)");
        try
        {
            if (BASSWASAPI.IsStarted() != 0 || ReuseInvalidated) return false;
            metrics = new(stopped, ConsumedFrameCount, CallbackAllocatedBytes, CallbackCount);
            Volatile.Write(ref _audioRenderSource, null);
            _timeline.Reset(0);
            _callbackCount = _callbackAllocatedBytes = _lastCallbackFrameCount = 0;
            return true;
        }
        finally
        {
            if (BASSWASAPI.Lock(0) == 0)
                ThrowBassWasapiError("BASS_WASAPI_Unlock(detach)");
        }
    }

    bool IStoppedOutput.CanReserveAgain(bool followDefault)
    {
        // A "first available" fallback is not proof of the system default.
        // Enumerate again if this connection was such a fallback.
        if (_audioRenderSource is not null || ReuseInvalidated || followDefault && !_info.IsSystemDefault)
            return false;
        try
        {
            ValidateStoppedEndpoint(followDefault);
            return !ReuseInvalidated;
        }
        catch (MidoraAudioDeviceException)
        {
            // Pre-negotiation only. The caller must successfully release
            // this connection before it may open a new one.
            return false;
        }
    }

    /// <summary>
    /// Stops callbacks, discards samples already submitted to WASAPI but not yet
    /// presented by the endpoint, and rewinds the consumer counter to the best
    /// observable audible frontier. The caller must rebuild its prepared PCM at
    /// the returned frame before restarting this output.
    /// </summary>
    public long StopAndResetBufferedOutput()
    {
        ThrowIfDisposed();
        if (!_isStarted)
        {
            return ConsumedFrameCount;
        }

        return ObserveOutput(reset: true).Content;
    }

    internal OutputProgress ReadProgress() => ObserveOutput(reset: false);

    private OutputProgress ObserveOutput(bool reset)
    {
        ThrowIfDisposed();
        if (!_isStarted)
            throw new InvalidOperationException("Cannot read a stopped output's queue.");
        SetCurrentDeviceOrThrow();
        if (0 == BASSWASAPI.Lock(1))
        {
            ThrowBassWasapiError("BASS_WASAPI_Lock");
        }

        Exception? failure = null;
        OutputProgress progress = default;
        try
        {
            // Never hold this lock between observations. It excludes the
            // in-flight callback, including the interval after the ring read.
            if (BASSWASAPI.IsStarted() == 0)
                throw new MidoraAudioDeviceException("The WASAPI endpoint stopped before the output queue could be observed.");
            uint bufferedByteCount = BASSWASAPI.GetData(null, NativeBass.BASS_DATA_AVAILABLE);
            if (bufferedByteCount == uint.MaxValue)
            {
                ThrowBassWasapiError("BASS_WASAPI_GetData(BASS_DATA_AVAILABLE)");
            }
            progress = _timeline.Snapshot(bufferedByteCount);
            if (reset)
            {
                _timeline.Disable();
                if (0 == BASSWASAPI.Stop(1))
                    ThrowBassWasapiError("BASS_WASAPI_Stop(reset)");
                _isStarted = false;
                long origin = _timeline.ResolveContent(progress.Presented);
                _timeline.Reset(origin);
                progress = _timeline.Snapshot(0);
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            if (0 == BASSWASAPI.Lock(0))
            {
                int error = BassErrorCode();
                MidoraAudioDeviceException unlockFailure = new(
                    $"BASS_WASAPI_Lock(unlock) failed with BASS error {error}.");
                failure = failure is null
                    ? unlockFailure
                    : new AggregateException(failure, unlockFailure);
            }
        }
        if (failure is not null)
        {
            throw failure;
        }
        return progress;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _timeline.Disable();
        try { ReleaseNativeDevice(); }
        finally
        {
            _callbacks?.Dispose();
            _callbacks = null;
            _audioRenderSource = null;
            _isDisposed = true;
        }
    }

    private void ReleaseNativeDevice()
    {
        bool deviceSelected = true;
        if (_isStarted || _notifyInstalled || _isInitialized)
        {
            deviceSelected = BASSWASAPI.SetDevice((uint)_deviceIndex) != 0;
            if (!deviceSelected)
            {
                CaptureCleanupError();
            }
        }

        if (_isStarted)
        {
            if (deviceSelected && BASSWASAPI.Stop(1) == 0)
            {
                CaptureCleanupError();
            }

            _isStarted = false;
        }

        if (_notifyInstalled)
        {
            if (deviceSelected && BASSWASAPI.SetNotify(null, null) == 0)
            {
                CaptureCleanupError();
            }

            _notifyInstalled = false;
        }

        if (_isInitialized)
        {
            if (deviceSelected && BASSWASAPI.Free() == 0)
            {
                CaptureCleanupError();
            }

            _isInitialized = false;
        }
    }

    private void Initialize(BassWasapiAudioOutputDeviceSettings settings)
    {
        FindDeviceOrThrow(_info.Id, out var endpoint, out _deviceIndex);
        _mixChannelCount = endpoint.mixchans;
        _callbacks = new(this);

        int initialized;
        try
        {
            initialized = BASSWASAPI.Init(
                device: _deviceIndex,
                freq: BassWasapiInitializationPolicy.RequestedFrequency,
                chans: BassWasapiInitializationPolicy.RequestedChannelCount,
                flags: BassWasapiInitializationPolicy.InitializationFlags,
                buffer: settings.DeviceBufferRequestMilliseconds / 1_000f,
                period: BassWasapiInitializationPolicy.RequestedPeriodSeconds,
                proc: &BassWasapiProc,
                user: (void*)_callbacks.Token);
        }
        catch
        {
            _callbacks.Dispose();
            _callbacks = null;
            throw;
        }
        if (initialized == 0)
        {
            int error = BassErrorCode();
            _callbacks.Dispose();
            _callbacks = null;
            throw new MidoraAudioDeviceException($"BASS_WASAPI_Init failed with BASS error {error}.");
        }

        _isInitialized = true;
        try { SetCurrentDeviceOrThrow(); }
        catch (Exception failure) { throw FinalizeInitializationFailure(failure); }

        if (BASSWASAPI.SetNotify(
            &BassWasapiNotify,
            (void*)_callbacks.Token) == 0)
        {
            int error = BassErrorCode();
            throw FinalizeInitializationFailure(new MidoraAudioDeviceException(
                $"BASS_WASAPI_SetNotify failed with BASS error {error}."));
        }

        _notifyInstalled = true;

        BASSWASAPI.BASS_WASAPI_INFO actualInfo;
        if (BASSWASAPI.GetInfo(&actualInfo) == 0)
        {
            int error = BassErrorCode();
            throw FinalizeInitializationFailure(new MidoraAudioDeviceException(
                $"BASS_WASAPI_GetInfo failed with BASS error {error}."));
        }

        if (!BassWasapiInitializationPolicy.IsSupportedRuntimeFormat(
            actualInfo.initflags,
            actualInfo.freq,
            actualInfo.chans,
            actualInfo.format))
        {
            throw FinalizeInitializationFailure(new MidoraAudioDeviceException(
                $"Unsupported WASAPI runtime policy: flags=0x{actualInfo.initflags:x8}, "
                + $"sampleRate={actualInfo.freq}, format={actualInfo.format}, channels={actualInfo.chans}."));
        }

        AudioFormat actualFormat = new(
            checked((int)actualInfo.freq),
            BassWasapiInitializationPolicy.RequestedChannelCount,
            AudioSampleFormat.Float32);
        if (!BassWasapiInitializationPolicy.TryGetBufferFrameCount(
            actualInfo.buflen,
            out _actualBufferFrameCount))
        {
            throw FinalizeInitializationFailure(new MidoraAudioDeviceException(
                $"Invalid WASAPI runtime buffer byte count {actualInfo.buflen}."));
        }
        _info = _info with { AudioFormat = actualFormat };
        if (_audioRenderSource!.Format != actualFormat)
        {
            throw FinalizeInitializationFailure(new MidoraAudioDeviceException(
                $"The audio source format {_audioRenderSource.Format} does not match the initialized WASAPI format {actualFormat}; rebuild sample-domain state."));
        }
    }

    private Exception FinalizeInitializationFailure(Exception primaryFailure)
    {
        Dispose();
        return CleanupFaulted
            ? new AggregateException(
                "BASSWASAPI initialization and cleanup both failed.",
                primaryFailure,
                new MidoraAudioDeviceException(
                    $"BASSWASAPI cleanup failed with BASS error {CleanupErrorCode}."))
            : primaryFailure;
    }

    private static void FindDeviceOrThrow(
        string id,
        out BASSWASAPI.BASS_WASAPI_DEVICEINFO bassDeviceInfo,
        out int index
    )
    {
        BASSWASAPI.BASS_WASAPI_DEVICEINFO currentDeviceInfo;

        for (uint i = 0; 0 != BASSWASAPI.GetDeviceInfo(i, &currentDeviceInfo); i++)
        {
            if (Marshal.PtrToStringUTF8((nint)currentDeviceInfo.id) == id)
            {
                if (!BassWasapiOutputDeviceFactory.IsEligibleOutputDevice(currentDeviceInfo.flags))
                {
                    throw new MidoraAudioDeviceException(
                        $"The selected output device [{id}] is no longer enabled and present.");
                }
                bassDeviceInfo = currentDeviceInfo;
                index = (int)i;
                return;
            }
        }

        int error = BassErrorCode();
        BassWasapiOutputDeviceFactory.ValidateEnumerationTerminalError(error);
        throw new MidoraAudioDeviceException($"Could not find the device [{id}]");
    }

    private void SetCurrentDeviceOrThrow()
    {
        if (BASSWASAPI.SetDevice((uint)_deviceIndex) == 0)
        {
            ThrowBassWasapiError("BASS_WASAPI_SetDevice");
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    private static int BassErrorCode()
    {
        return Midora.NativeInterops.Bass.BASS.ErrorGetCode();
    }

    private void CaptureCleanupError()
    {
        int error = BassErrorCode();
        _cleanupFaulted = true;
        if (_cleanupErrorCode == 0)
        {
            _cleanupErrorCode = error;
        }
    }

    private static void ThrowBassWasapiError(string operation)
    {
        int error = BassErrorCode();
        throw new MidoraAudioDeviceException($"{operation} failed with BASS error {error}.");
    }

    [UnmanagedCallersOnly]
    private static uint BassWasapiProc(void* buffer, uint length, void* user)
    {
        if (user == null)
        {
            return 0;
        }

        OutputCallbackOwner<BassWasapiOutputDevice>? owner = null;
        BassWasapiOutputDevice? device = null;
        long allocatedBeforeCallback = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            owner = OutputCallbackOwner<BassWasapiOutputDevice>.Enter((nint)user);
            device = owner?.Target;
            if (device is null)
            {
                NativeMemory.Clear(buffer, length);
                return length;
            }

            IAudioRenderSource? source = Volatile.Read(ref device._audioRenderSource);
            if (source is null)
            {
                // A quiescent endpoint should never ask for data. A late
                // native pull cannot account frames or use the next ring.
                Volatile.Write(ref device._unexpectedCallback, 1);
                device = null;
                NativeMemory.Clear(buffer, length);
                return length;
            }
            if (source.Format.BytesPerFrame != BassWasapiInitializationPolicy.BytesPerFrame
                || length % BassWasapiInitializationPolicy.BytesPerFrame != 0)
            {
                Interlocked.Exchange(ref device._callbackFaulted, 1);
                NativeMemory.Clear(buffer, length);
                return length;
            }

            int requestedFrames = checked((int)(length / BassWasapiInitializationPolicy.BytesPerFrame));
            Volatile.Write(ref device._lastCallbackFrameCount, requestedFrames);
            if (!device._timeline.Fill(source, (float*)buffer, requestedFrames))
                Interlocked.Exchange(ref device._callbackFaulted, 1);
            return length;
        }
        catch
        {
            if (device is not null)
            {
                Interlocked.Exchange(ref device._callbackFaulted, 1);
            }

            NativeMemory.Clear(buffer, length);
            return length;
        }
        finally
        {
            if (device is not null)
            {
                Interlocked.Increment(ref device._callbackCount);
                Interlocked.Add(
                    ref device._callbackAllocatedBytes,
                    GC.GetAllocatedBytesForCurrentThread() - allocatedBeforeCallback);
            }
            owner?.Exit();
        }
    }

    internal static bool IsValidCallbackPullResult(AudioPullResult result, int requestedFrames) =>
        result.IsValidForRequest(requestedFrames);

    [UnmanagedCallersOnly]
    private static void BassWasapiNotify(uint notify, uint deviceIndex, void* user)
    {
        if (user == null)
        {
            return;
        }

        OutputCallbackOwner<BassWasapiOutputDevice>? owner = null;
        try
        {
            owner = OutputCallbackOwner<BassWasapiOutputDevice>.Enter((nint)user);
            if (owner?.Target is not { } device)
            {
                return;
            }

            Volatile.Write(ref device._deviceListChanged, 1);
            if (notify == BASSWASAPI.BASS_WASAPI_NOTIFY_DEFOUTPUT)
            {
                Volatile.Write(ref device._defaultDeviceChanged, 1);
            }

            if (IsDeviceLossNotification(notify, deviceIndex, device._deviceIndex))
            {
                Volatile.Write(ref device._deviceLost, 1);
            }
        }
        catch
        {
            // Native notification boundary: no exception may escape.
        }
        finally { owner?.Exit(); }
    }

    internal static bool IsDeviceLossNotification(uint notify, uint deviceIndex, int selectedDeviceIndex) =>
        deviceIndex == (uint)selectedDeviceIndex
        && notify is BASSWASAPI.BASS_WASAPI_NOTIFY_DISABLED or BASSWASAPI.BASS_WASAPI_NOTIFY_FAIL;

    public static bool IsOutputSelectionInvalidated(
        bool followsSystemDefault,
        bool defaultDeviceChanged,
        bool deviceLost) =>
        deviceLost || (followsSystemDefault && defaultDeviceChanged);
}

internal readonly record struct StoppedOutputMetrics(
    long StoppedTimestamp, long Consumed, long CallbackAllocatedBytes, long CallbackCount);
