using Midora.AudioDevice;
using Midora.AudioDevice.BassWasapi.Internals;
using Midora.AudioDevice.BassWasapi.Settings;
using Midora.AudioDevice.Wave;
using Midora.Common;
using Midora.Common.Coordination;
using Midora.Midi;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using NativeBass = Midora.NativeInterops.Bass.BASS;
using NativeBassMidi = Midora.NativeInterops.BassMidi.BASSMIDI;
using NativeBassWasapi = Midora.NativeInterops.BassWasapi.BASSWASAPI;

namespace Midora.Audio.Bass.Worker;

[SupportedOSPlatform("windows")]
public static class Program
{
    private const int LegacyMonitoringProtocolMagic = 0x4d43444d;
    private const int LegacyMonitoringProtocolVersion = 1;
    private const int MaximumLegacyMonitoringCommandCount = 1_000_000;
    private const int MonitoringQuiescenceMilliseconds = 40;
    private const int MonitoringMaximumCoalescingMilliseconds = 120;
    private const int MonitoringOutputResumeTimeoutMilliseconds = 2_000;

    public static unsafe int Main(string[] args)
    {
        _ = MidoraWindowsApplicationIdentity.TryApplyToCurrentProcess();
        SharedAudioWorkerControl? control = null;
        try
        {
            if (args.Length == 0)
            {
                throw new ArgumentException("A Midora audio worker mode is required.");
            }

            if (string.Equals(args[0], "probe", StringComparison.Ordinal))
            {
                if (args.Length != 5)
                {
                    throw new ArgumentException("Invalid probe argument count.");
                }
                control = SharedAudioWorkerControl.Open(args[1]);
                _ = RunProbe(args, control);
                return 0;
            }

            if (string.Equals(args[0], "list-output-devices", StringComparison.Ordinal))
            {
                if (args.Length != 2)
                {
                    throw new ArgumentException("Invalid output-device enumeration argument count.");
                }
                return ListOutputDevices(args[1]);
            }

            if (string.Equals(args[0], "play", StringComparison.Ordinal))
            {
                if (args.Length != 23)
                {
                    throw new ArgumentException("Invalid playback argument count.");
                }
                control = SharedAudioWorkerControl.Open(args[1]);
                return RunPlayback(args, control, persistentSoundFont: null, librariesLoaded: false);
            }

            if (string.Equals(args[0], "realtime-host", StringComparison.Ordinal))
            {
                if (args.Length != 7)
                {
                    throw new ArgumentException("Invalid persistent realtime host argument count.");
                }
                control = SharedAudioWorkerControl.Open(args[1]);
                return RunPersistentRealtimeHost(args, control);
            }

            if (string.Equals(args[0], "file-probe", StringComparison.Ordinal))
            {
                if (args.Length != 10)
                {
                    throw new ArgumentException("Invalid file-render probe argument count.");
                }
                control = SharedAudioWorkerControl.Open(args[1]);
                return RunFileProbe(args, control);
            }

            if (string.Equals(args[0], "file-render", StringComparison.Ordinal))
            {
                if (args.Length != 13)
                {
                    throw new ArgumentException("Invalid file-render argument count.");
                }
                control = SharedAudioWorkerControl.Open(args[1]);
                return RunFileRender(args, control);
            }

            // Kept only for the existing sample-equivalence harness. Formal realtime playback
            // exclusively uses the shared-control "play" mode above and never transports PCM.
            if (args.Length == 11)
            {
                return RunLegacyPcmRenderer(args);
            }

            throw new ArgumentException("Unknown Midora audio worker mode.");
        }
        catch (Exception exception)
        {
            control?.PublishFault(GetFaultCode(exception));
            global::System.Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            control?.Dispose();
        }
    }

    private static int GetFaultCode(Exception failure) =>
        failure is OutputDrainException drain ? drain.FaultCode : 1;

    private static string RunProbe(
        string[] args,
        SharedAudioWorkerControl control,
        bool librariesLoaded = false)
    {
        control.PublishState(AudioWorkerState.Preparing);
        string nativeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            args[2],
            "native library");
        string? requestedDeviceId = EmptyToNull(args[3]);
        int deviceBufferRequestMilliseconds = ParseInt32(args[4]);
        if (deviceBufferRequestMilliseconds is < 5 or > 200)
        {
            throw new InvalidDataException("Device Buffer Request must be 5-200 ms.");
        }
        if (!librariesLoaded)
        {
            LoadBassLibraries(nativeDirectory, includeWasapi: true);
        }

        BassWasapiOutputDeviceFactory factory = new(
            new BassWasapiAudioOutputDeviceSettings(deviceBufferRequestMilliseconds));
        AudioOutputDeviceInfo device = SelectDevice(factory, requestedDeviceId);
        using SilentSource source = new(device.AudioFormat);
        BassWasapiOutputDevice probe = (BassWasapiOutputDevice)factory.Open(device, source);
        int actualSampleRate = probe.Info.AudioFormat.SampleRate;
        int actualBufferFrames = checked((int)probe.ActualBufferFrameCount);
        probe.Dispose();
        if (probe.CleanupFaulted)
        {
            throw new MidoraAudioDeviceException(
                $"BASSWASAPI probe cleanup failed with BASS error {probe.CleanupErrorCode}.");
        }

        control.PublishPrepared(actualSampleRate, actualBufferFrames);
        return probe.Info.Id;
    }

    // Single writer: the idle host loop owns this slot. A generation
    // transfers it to RunPlayback only after the ring is ready. Losing
    // the host, an exception or an empty range closes an unconsumed slot.
    private sealed class PreparedOutput(StoppedOutputSlot<BassWasapiOutputDevice> idle) : IDisposable
    {
        private BassWasapiOutputDevice? _device;
        private string? _selection;
        private int _requestMs;
        private long _generation;
        public bool Pending => _device is not null;
        public string EndpointId => _device!.Info.Id;
        public int DeviceBufferFrames => checked((int)_device!.ActualBufferFrameCount);

        public void Reserve(SharedAudioWorkerControl control, long generation, string? selection,
            int requestMs, OutputPurpose purpose, OutputEndpointHint? handoff)
        {
            if (Pending || requestMs is < 5 or > 200 || purpose is not (OutputPurpose.Playback or OutputPurpose.Preview))
                throw new InvalidDataException("Invalid or overlapping output reservation.");
            _selection = selection;
            _requestMs = requestMs;
            _generation = generation;
            _device = idle.Take(new(selection, requestMs));
            if (_device is null)
            {
                BassWasapiOutputDeviceFactory factory = new(new BassWasapiAudioOutputDeviceSettings(requestMs));
                var endpoint = SelectDevice(factory, selection, handoff);
                _device = (BassWasapiOutputDevice)factory.Open(endpoint, new SilentSource(endpoint.AudioFormat));
            }
            control.PublishPrepared(_device.Info.AudioFormat.SampleRate, checked((int)_device.ActualBufferFrameCount));
        }

        public BassWasapiOutputDevice Take(long generation, string? selection, int requestMs, IAudioRenderSource source)
        {
            Verify(generation);
            if (_selection != selection || _requestMs != requestMs)
                throw new InvalidDataException("The prepared output configuration does not match this task.");
            var device = _device!;
            device.BindPreparedSource(source, selection is null);
            _device = null;
            return device;
        }

        public bool ReturnStopped(BassWasapiOutputDevice output, long stopped) =>
            idle.TryStore(output, new(_selection, _requestMs), stopped);

        public void CheckIdleRelease() => idle.Poll();

        public void Verify(long generation)
        {
            if (!Pending || generation <= 0 || _generation != generation)
                throw new InvalidDataException("The prepared output does not belong to this operation.");
        }

        public void Dispose()
        {
            var output = _device;
            if (output is null) return;
            _device = null;
            output.Dispose();
            if (output.CleanupFaulted)
                throw new MidoraAudioDeviceException($"Prepared WASAPI cleanup failed with BASS error {output.CleanupErrorCode}.");
        }
    }

    private static int RunPersistentRealtimeHost(
        string[] args,
        SharedAudioWorkerControl control)
    {
        string exchangeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            args[2],
            "persistent exchange");
        using var exchangeReader = OwnedWorkDirectory.ProtectReader(exchangeDirectory, WorkArea.Temporary);
        string soundFontSetPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
            args[3],
            "SoundFont set descriptor");
        string nativeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            args[4],
            "native library");
        using var parent = new PersistentWorkerOwner(ParseInt32(args[5]), ParseInt64(args[6]));
        LoadBassLibraries(nativeDirectory, includeWasapi: true);
        SoundFontConfiguration[] soundFonts = SoundFontSetFile.Read(soundFontSetPath);
        using PersistentBassMidiSoundFont soundFont = new(soundFonts);
        using PersistentPitchAudition audition = new(soundFont, parent);
        using StoppedOutputSlot<BassWasapiOutputDevice> idle = new();
        using PreparedOutput prepared = new(idle);
        control.PublishState(AudioWorkerState.Created);
        PublishPersistentResponse(
            control,
            exchangeDirectory,
            0,
            new(true, 0, 0, string.Empty));

        long lastExchange = 0;
        while (true)
        {
            if (parent.HasExited()) return 0;
            idle.Poll();
            if (!control.TryDequeue(out AudioWorkerControlCommand command))
            {
                if (!audition.Pump()) Thread.Sleep(1);
                continue;
            }

            if (command.Kind is AudioWorkerControlCommandKind.Stop
                or AudioWorkerControlCommandKind.BufferingRecoveryPrepare
                or AudioWorkerControlCommandKind.Monitoring
                or AudioWorkerControlCommandKind.HeldPreviewPause
                or AudioWorkerControlCommandKind.HeldPreviewApplyPlan
                or AudioWorkerControlCommandKind.HeldPreviewResume)
            {
                // Playback-only commands can race the terminal publication.
                // They are not idle host requests (payload can even be zero).
                continue;
            }

            if (command.Kind is AudioWorkerControlCommandKind.PitchAuditionUpdate
                or AudioWorkerControlCommandKind.PitchAuditionEnd)
            {
                try
                {
                    if (command.Kind == AudioWorkerControlCommandKind.PitchAuditionUpdate)
                    {
                        int pitch = (int)(command.Payload & 0xff);
                        int velocity = (int)((command.Payload >> 8) & 0xff);
                        audition.Update(pitch, velocity);
                    }
                    else
                    {
                        audition.End();
                    }
                }
                catch (Exception exception)
                {
                    global::System.Console.Error.WriteLine(exception);
                    control.PublishFault(1);
                    return 1;
                }
                continue;
            }

            // The producer retires both files as soon as the response is
            // received. A replay must not touch them or the current output.
            if (command.IsRetiredExchange(lastExchange)) continue;
            long generation = command.Payload;
            lastExchange = generation;
            string[] request;
            try
            {
                request = PersistentAudioWorkerExchange.ReadRequest(
                    exchangeDirectory,
                    generation);
            }
            catch (Exception exception)
            {
                try
                {
                    if (command.Kind != AudioWorkerControlCommandKind.PersistentReleaseOutput)
                    {
                        prepared.Dispose();
                        idle.Release();
                    }
                }
                catch (Exception cleanup) { exception = new AggregateException(exception, cleanup); }
                PublishPersistentResponse(
                    control,
                    exchangeDirectory,
                    generation,
                    new(false, 0, 0, exception.ToString()));
                continue;
            }

            if (command.Kind == AudioWorkerControlCommandKind.PersistentShutdown)
            {
                prepared.Dispose();
                idle.Release();
                PublishPersistentResponse(
                    control,
                    exchangeDirectory,
                    generation,
                    new(true, 0, 0, string.Empty));
                return 0;
            }

            try
            {
                switch (command.Kind)
                {
                    case AudioWorkerControlCommandKind.PersistentProbe:
                        {
                            if (request.Length != 3 || prepared.Pending)
                            {
                                throw new InvalidDataException(
                                    "The persistent audio probe request is invalid.");
                            }
                            OutputPurpose purpose = (OutputPurpose)ParseInt32(request[2]);
                            var next = new OutputRequest(EmptyToNull(request[0]), ParseInt32(request[1]));
                            var handoff = audition.SuspendForFormalPlayback(next);
                            string endpointId;
                            if (purpose is OutputPurpose.Probe)
                            {
                                idle.Release();
                                string[] probeArgs = ["probe", control.Name, nativeDirectory, request[0], request[1]];
                                endpointId = RunProbe(probeArgs, control, librariesLoaded: true);
                            }
                            else
                            {
                                control.PublishState(AudioWorkerState.Preparing);
                                prepared.Reserve(control, generation, next.Selection, next.BufferMilliseconds, purpose, handoff);
                                endpointId = prepared.EndpointId;
                            }
                            AudioWorkerStatus status = control.ReadStatus();
                            PublishPersistentResponse(
                                control,
                                exchangeDirectory,
                                generation,
                                new(
                                    true,
                                    status.ActualSampleRate,
                                    status.ActualDeviceBufferFrameCount,
                                    string.Empty, endpointId));
                            break;
                        }
                    case AudioWorkerControlCommandKind.PersistentReleaseOutput:
                        if (request.Length != 1) throw new InvalidDataException("Invalid output release.");
                        prepared.Verify(ParseInt64(request[0]));
                        prepared.Dispose();
                        control.PublishState(AudioWorkerState.Stopped);
                        PublishPersistentResponse(control, exchangeDirectory, generation, new(true, 0, 0, string.Empty));
                        break;
                    case AudioWorkerControlCommandKind.PersistentStartPlayback:
                        if (request.Length != 24 || prepared.Pending != (ParseInt64(request[23]) != 0)
                            || !string.Equals(
                                Path.GetFullPath(request[3]),
                                soundFonts[0].Path,
                                StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(
                                Path.GetFullPath(request[4]),
                                Path.GetFullPath(nativeDirectory),
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException(
                                "The persistent playback request identity is invalid.");
                        }
                        audition.Dispose();
                        if (!prepared.Pending) idle.Release();
                        // Publish the accepted generation and Preparing state in one
                        // shared-memory transaction. A file marker would introduce a
                        // reader/writer/deleter handle race between the two processes.
                        control.PublishPersistentPlaybackAcceptance(generation);
                        _ = RunPlayback(
                            request,
                            control,
                            soundFont,
                            librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PublishPersistentResponse(
                            control,
                            exchangeDirectory,
                            generation,
                            new(true, 0, 0, string.Empty));
                        break;
                    case AudioWorkerControlCommandKind.PitchAuditionNoteOn:
                        if (request.Length != 8 || prepared.Pending)
                        {
                            throw new InvalidDataException(
                                "The pitch audition NoteOn request is invalid.");
                        }
                        var pitchRequest = new OutputRequest(EmptyToNull(request[0]), ParseInt32(request[1]));
                        audition.Begin(
                            idle.ReleaseForPitch(pitchRequest),
                            pitchRequest.Selection,
                            pitchRequest.BufferMilliseconds,
                            ParseInt32(request[2]),
                            ParseInt32(request[3]),
                            ParseInt32(request[4]),
                            ParseInt32(request[5]),
                            ParseSingle(request[6]),
                            InitialReleaseAudioWorkerProtocolPolicy.ParseBoolean(request[7], "limiterEnabled"));
                        PublishPersistentResponse(
                            control,
                            exchangeDirectory,
                            generation,
                            new(true, audition.SampleRate, audition.BufferFrames, string.Empty, audition.EndpointId));
                        break;
                    case AudioWorkerControlCommandKind.PitchAuditionNoteOff:
                        if (request.Length != 0)
                        {
                            throw new InvalidDataException(
                                "The pitch audition NoteOff request is invalid.");
                        }
                        audition.End();
                        PublishPersistentResponse(
                            control,
                            exchangeDirectory,
                            generation,
                            new(true, 0, 0, string.Empty));
                        break;
                    default:
                        throw new InvalidDataException(
                            "The persistent audio worker received an idle-only command in an invalid state.");
                }
            }
            catch (Exception exception)
            {
                if (parent.HasExited(force: true)) return 0;
                // An invalid or stale release carries no authority over a newer slot.
                try
                {
                    if (command.Kind != AudioWorkerControlCommandKind.PersistentReleaseOutput)
                    {
                        prepared.Dispose();
                        idle.Release();
                    }
                }
                catch (Exception cleanup) { exception = new AggregateException(exception, cleanup); }
                if (command.Kind == AudioWorkerControlCommandKind.PersistentStartPlayback)
                {
                    control.PublishFault(GetFaultCode(exception));
                }
                global::System.Console.Error.WriteLine(exception);
                PublishPersistentResponse(
                    control,
                    exchangeDirectory,
                    generation,
                    new(false, 0, 0, exception.ToString()));
            }
        }
    }

    private static void PublishPersistentResponse(
        SharedAudioWorkerControl control,
        string exchangeDirectory,
        long generation,
        PersistentAudioWorkerResponse response)
    {
        PersistentAudioWorkerExchange.WriteResponse(exchangeDirectory, generation, response);
        control.PublishPersistentResponse(generation);
    }

    private sealed class OutputUse(BassWasapiOutputDevice output) : IDisposable
    {
        internal BassWasapiOutputDevice Device => output;
        internal bool Transferred { get; private set; }

        internal void ReturnTo(PreparedOutput prepared, long stopped)
        {
            Transferred = prepared.ReturnStopped(output, stopped);
        }

        public void Dispose()
        {
            if (!Transferred) output.Dispose();
        }
    }

    private static int RunPlayback(
        string[] args,
        SharedAudioWorkerControl control,
        PersistentBassMidiSoundFont? persistentSoundFont,
        bool librariesLoaded, PreparedOutput? prepared = null, PersistentWorkerOwner? owner = null, long exchange = 0)
    {
        control.PublishState(AudioWorkerState.Preparing);
        string planPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
            args[2],
            "render plan");
        using var planReader = OwnedWorkDirectory.ProtectReader(Path.GetDirectoryName(planPath), WorkArea.Temporary);
        string soundFontPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
            args[3],
            "SoundFont");
        string nativeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            args[4],
            "native library");
        string? requestedDeviceId = EmptyToNull(args[5]);
        int renderAheadMilliseconds = ParseInt32(args[6]);
        int deviceBufferRequestMilliseconds = ParseInt32(args[7]);
        BassMidiRendererSettings rendererSettings = new(
            ParseInt32(args[8]),
            ParseInt32(args[9]));
        AudioMasterSettings masterSettings = new(
            ParseSingle(args[10]),
            ParseSingle(args[11]),
            ParseSingle(args[12]),
            InitialReleaseAudioWorkerProtocolPolicy.ParseBoolean(args[13], "limiterEnabled"));
        InitialReleaseAudioWorkerProtocolPolicy.ValidateRealtimeSettings(
            rendererSettings,
            masterSettings,
            renderAheadMilliseconds,
            deviceBufferRequestMilliseconds);
        int expectedSampleRate = ParseInt32(args[14]);
        if (expectedSampleRate <= 0)
        {
            throw new InvalidDataException("The expected realtime sample rate must be positive.");
        }

        MidiRenderPlan plan = MidiRenderPlanFile.Read(planPath);
        string? cacheStagingPath = EmptyToNull(args[15]);
        if (cacheStagingPath is not null)
        {
            cacheStagingPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
                cacheStagingPath,
                "Segment PCM cache staging");
        }
        string? cacheReadManifestPath = EmptyToNull(args[16]);
        if (cacheReadManifestPath is not null)
        {
            cacheReadManifestPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
                cacheReadManifestPath,
                "reusable-audio read manifest");
        }
        string? bufferingRecoverySpoolPath = EmptyToNull(args[17]);
        if (bufferingRecoverySpoolPath is not null)
        {
            bufferingRecoverySpoolPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
                bufferingRecoverySpoolPath,
                "Buffering recovery spool");
        }
        long bufferingRecoveryMemoryFrameCapacity = ParseInt64(args[18]);
        if (bufferingRecoveryMemoryFrameCapacity < 0
            || bufferingRecoveryMemoryFrameCapacity > plan.TotalFrameCount)
        {
            throw new InvalidDataException(
                "The Buffering recovery memory capacity is incompatible with the render plan.");
        }
        string? playbackSpanCacheStagingPath = EmptyToNull(args[19]);
        if (playbackSpanCacheStagingPath is not null)
        {
            playbackSpanCacheStagingPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
                playbackSpanCacheStagingPath,
                "playback-span cache staging");
        }
        using var cacheReader = ProtectCache(cacheStagingPath ?? playbackSpanCacheStagingPath ?? bufferingRecoverySpoolPath);
        bool playbackSpanCacheHit = InitialReleaseAudioWorkerProtocolPolicy.ParseBoolean(
            args[20],
            "playbackSpanCacheHit");
        if (playbackSpanCacheHit && playbackSpanCacheStagingPath is null)
        {
            throw new InvalidDataException(
                "A playback-span cache hit requires a staging payload.");
        }
        bool rollingPreparationEnabled = InitialReleaseAudioWorkerProtocolPolicy.ParseBoolean(
            args[21],
            "rollingPreparationEnabled");
        long measuredCacheWriteBytesPerSecond = ParseInt64(args[22]);
        if (measuredCacheWriteBytesPerSecond < 0)
        {
            throw new InvalidDataException(
                "The measured cache writer bandwidth cannot be negative.");
        }
        int segmentProducerConcurrency =
            RollingAudioPreparationPolicy.ComputeSegmentProducerConcurrency(
                Environment.ProcessorCount,
                plan.SampleRate,
                measuredCacheWriteBytesPerSecond);
        string planDirectory = Path.GetDirectoryName(planPath)
            ?? throw new InvalidDataException("The render plan path has no parent directory.");
        if (plan.SampleRate != expectedSampleRate)
        {
            throw new InvalidDataException("The frozen render plan does not match the probed device rate.");
        }
        if (!librariesLoaded)
        {
            LoadBassLibraries(nativeDirectory, includeWasapi: true);
        }

        using BassMidiRenderer renderer = new(
            plan,
            persistentSoundFont?.Configurations
                ?? [new SoundFontConfiguration(soundFontPath, null)],
            rendererSettings,
            masterSettings,
            cacheStagingPath,
            segmentProducerConcurrency,
            cacheReadManifestPath,
            persistentSoundFont);
        using PlaybackSpanRenderSource? playbackSpanSource =
            playbackSpanCacheStagingPath is null
                ? null
                : new PlaybackSpanRenderSource(
                    renderer,
                    playbackSpanCacheStagingPath,
                    playbackSpanCacheHit);
        IAudioRenderSource unpreparedRenderSource =
            (IAudioRenderSource?)playbackSpanSource ?? renderer;
        bool StopPending()
        {
            owner?.ThrowIfExited();
            return control.HasPendingStopCommand();
        }
        Func<bool> stopCommandPending = StopPending;
        using RollingPreparationRenderSource? rollingSource = rollingPreparationEnabled
            ? new RollingPreparationRenderSource(
                unpreparedRenderSource,
                plan.TotalFrameCount,
                TimeSpan.FromSeconds(30), stopCommandPending)
            : null;
        IAudioRenderSource primaryRenderSource =
            (IAudioRenderSource?)rollingSource ?? unpreparedRenderSource;
        BufferingRecoveryRenderSource? createdRecoverySource = null;
        Exception? recoveryStorageFailure = null;
        if (bufferingRecoverySpoolPath is not null)
        {
            try
            {
                createdRecoverySource = new BufferingRecoveryRenderSource(
                    primaryRenderSource,
                    bufferingRecoverySpoolPath,
                    InitialReleaseAudioRuntimePolicy.WorkFrameCount,
                    control.PublishBufferingRecoveryProgress);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or InvalidDataException
                or OutOfMemoryException
                or OverflowException)
            {
                recoveryStorageFailure = exception;
            }
        }

        if (createdRecoverySource is null && bufferingRecoveryMemoryFrameCapacity > 0)
        {
            try
            {
                createdRecoverySource = new BufferingRecoveryRenderSource(
                    primaryRenderSource,
                    bufferingRecoveryMemoryFrameCapacity,
                    InitialReleaseAudioRuntimePolicy.WorkFrameCount,
                    control.PublishBufferingRecoveryProgress);
            }
            catch (Exception exception) when (exception is OutOfMemoryException
                or OverflowException)
            {
                recoveryStorageFailure = recoveryStorageFailure is null
                    ? exception
                    : new AggregateException(
                        "Both disk and in-memory Buffering recovery reservations failed.",
                        recoveryStorageFailure,
                        exception);
            }
        }
        using BufferingRecoveryRenderSource? recoverySource = createdRecoverySource;
        IAudioRenderSource renderSource = (IAudioRenderSource?)recoverySource ?? primaryRenderSource;
        int ringCapacityFrames = InitialReleaseAudioRuntimePolicy.BufferMillisecondsToFrameCapacity(
            plan.SampleRate,
            renderAheadMilliseconds);
        int openingFrames = prepared?.DeviceBufferFrames
            ?? InitialReleaseAudioRuntimePolicy.BufferMillisecondsToFrameCapacity(plan.SampleRate, 20);
        using AudioFrameRingBuffer ring = new(renderer.Format, ringCapacityFrames, openingFrames);
        int workFrameCount = InitialReleaseAudioRuntimePolicy.WorkFramesForRingCapacity(ringCapacityFrames);
        using AudioRenderAheadWorker renderWorker = new(
            renderSource,
            ring,
            workFrameCount,
            allowRestartAfterEndOfStream: true);
        renderWorker.Start();

        int prefillThreshold = ring.PrefillFrameCount;
        // A cancellation can arrive as soon as the host accepts the
        // generation. Do not start WASAPI merely to stop it afterwards.
        BassWasapiOutputDevice? boundOutput = null;
        bool CancelBeforeOutput()
        {
            owner?.ThrowIfExited();
            if (!control.TryDequeuePendingStop(out _)) return false;
            control.PublishState(AudioWorkerState.Stopping);
            // Cancellation may arrive on either side of Take. In both
            // cases the reservation must be released, never re-parked.
            prepared?.Dispose();
            if (boundOutput is not null)
            {
                boundOutput.Dispose();
                if (boundOutput.CleanupFaulted)
                    throw new MidoraAudioDeviceException(
                        $"Cancelled WASAPI cleanup failed with BASS error {boundOutput.CleanupErrorCode}.");
            }
            renderWorker.Stop();
            rollingSource?.StopPreparation();
            FinalizeAndMarkCacheCaptures(cacheStagingPath, playbackSpanCacheStagingPath, renderer, playbackSpanSource);
            control.PublishRuntimeStatus(AudioWorkerState.Stopped, 0,
                GetRenderPosition(renderer, playbackSpanSource), ring.UnderrunCount, 0,
                GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
            return true;
        }
        long startupDeadline = Environment.TickCount64 + 30_000;
        while (!ring.ProducerFaulted)
        {
            if (CancelBeforeOutput()) return 0;
            bool pcmReady = ring.AvailableFrameCount >= prefillThreshold || ring.ProducerCompleted;
            if (renderer.HasStartupEventPrefix() && pcmReady) break;
            if (Environment.TickCount64 >= startupDeadline)
                throw new TimeoutException("Preparing timed out waiting for the initial MIDI event prefix or audio prefill.");
            Thread.Sleep(1);
        }
        if (ring.ProducerFaulted)
        {
            throw new MidoraAudioException(
                $"Render-ahead Preparing failed: {DescribeRenderAheadFault(renderWorker, renderer)}");
        }

        if (CancelBeforeOutput()) return 0;
        BassWasapiOutputDevice OpenOutput()
        {
            if (prepared != null)
                return prepared.Take(ParseInt64(args[23]), requestedDeviceId, deviceBufferRequestMilliseconds, ring);
            BassWasapiOutputDeviceFactory factory = new(new BassWasapiAudioOutputDeviceSettings(deviceBufferRequestMilliseconds));
            return (BassWasapiOutputDevice)factory.Open(SelectDevice(factory, requestedDeviceId), ring);
        }
        using OutputUse use = new(OpenOutput());
        BassWasapiOutputDevice output = boundOutput = use.Device;
        if (output.Info.AudioFormat.SampleRate != expectedSampleRate)
        {
            throw new MidoraAudioDeviceException(
                "Device actual sample rate changed after probing; sample-domain state must be rebuilt.");
        }

        control.PublishPrepared(expectedSampleRate, checked((int)output.ActualBufferFrameCount));
        MidiMonitoringCommand[] monitoringCommandBatch =
            new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        bool requiresMonitoringColdStart = rollingSource is not null
            || plan.EventStreamDescriptor is not null;
        WorkerBufferingRecovery recovery = new(
            control, ring, renderWorker, recoverySource, recoveryStorageFailure, requiresMonitoringColdStart, renderer);
        owner?.ThrowIfExited(force: true);
        if (CancelBeforeOutput()) return 0;
        output.Start();
        control.PublishRuntimeStatus(
            AudioWorkerState.Playing,
            output.ConsumedFrameCount,
            GetRenderPosition(renderer, playbackSpanSource),
            ring.UnderrunCount,
            output.CallbackAllocatedBytes,
            GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));

        bool stopRequested = false;
        bool flushOnStop = true;
        bool completed = false;
        OutputDrain drain = default;
        bool heldPreviewPaused = false;
        long heldPreviewPlanGeneration = 0;
        while (!stopRequested && !completed)
        {
            owner?.ThrowIfExited();
            if (control.TryDequeuePendingStop(out bool prioritizedStopFlush))
            {
                stopRequested = true;
                flushOnStop = prioritizedStopFlush;
                break;
            }
            while (control.TryDequeue(out AudioWorkerControlCommand command))
            {
                if (command.IsRetiredExchange(exchange)) continue;
                if (command.Kind == AudioWorkerControlCommandKind.Stop)
                {
                    stopRequested = true;
                    flushOnStop = command.MonitoringCommand.SourceEnabled;
                    break;
                }
                if (command.Kind == AudioWorkerControlCommandKind.HeldPreviewPause)
                {
                    if (heldPreviewPaused)
                    {
                        throw new InvalidDataException("The held-preview producer is already paused.");
                    }
                    renderWorker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
                    // Holding a producer frontier is not an endpoint stall.
                    // Resume can keep the current plan or replace its suffix.
                    drain = default;
                    heldPreviewPaused = true;
                    control.PublishHeldPreviewStatus(
                        AudioWorkerState.HeldPreviewPaused,
                        output.ConsumedFrameCount,
                        GetRenderPosition(renderer, playbackSpanSource),
                        ring.UnderrunCount,
                        output.CallbackAllocatedBytes,
                        GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer),
                        heldPreviewPlanGeneration);
                    continue;
                }
                if (command.Kind == AudioWorkerControlCommandKind.HeldPreviewApplyPlan)
                {
                    if (!heldPreviewPaused)
                    {
                        throw new InvalidDataException(
                            "A held-preview plan can only be applied while the producer is paused.");
                    }
                    string replacementPath = Path.Combine(
                        planDirectory,
                        HeldPreviewPlanExchange.GetFileName(command.Payload));
                    MidiRenderPlan replacement = MidiRenderPlanFile.Read(replacementPath);
                    long frontier = renderer.RenderPositionFrames;
                    renderer.ReplaceFuturePlan(replacement, frontier);
                    if (replacement.TotalFrameCount > frontier)
                        renderWorker.ReopenCompletedProducerAtPausedFrontier(frontier);
                    drain = default;
                    heldPreviewPlanGeneration = command.Payload;
                    renderWorker.ResumeFromProducerFrontier();
                    heldPreviewPaused = false;
                    control.PublishHeldPreviewStatus(
                        AudioWorkerState.Playing,
                        output.ConsumedFrameCount,
                        GetRenderPosition(renderer, playbackSpanSource),
                        ring.UnderrunCount,
                        output.CallbackAllocatedBytes,
                        GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer),
                        heldPreviewPlanGeneration);
                    continue;
                }
                if (command.Kind == AudioWorkerControlCommandKind.HeldPreviewResume)
                {
                    if (!heldPreviewPaused)
                    {
                        throw new InvalidDataException(
                            "The held-preview producer is not paused.");
                    }
                    renderWorker.ResumeFromProducerFrontier();
                    heldPreviewPaused = false;
                    continue;
                }
                if (command.Kind == AudioWorkerControlCommandKind.BufferingRecoveryPrepare)
                {
                    if (!recovery.TryRecover(command, heldPreviewPaused)
                        && TryConsumeRecoveryCancellation(control, ref stopRequested, ref flushOnStop))
                    {
                        break;
                    }
                    continue;
                }
                if (command.Kind != AudioWorkerControlCommandKind.Monitoring)
                {
                    throw new InvalidDataException("The shared audio command kind is invalid.");
                }

                monitoringCommandBatch[0] = command.MonitoringCommand;
                _ = control.TryDequeueMonitoringCommands(
                    monitoringCommandBatch.AsSpan(1),
                    out int additionalMonitoringCommandCount);
                int pendingMonitoringCommandCount = additionalMonitoringCommandCount + 1;
                if (!TryCollectMonitoringCommandsUntilQuiescent(
                        control,
                        monitoringCommandBatch,
                        ref pendingMonitoringCommandCount,
                        ref stopRequested,
                        ref flushOnStop))
                {
                    break;
                }
                if (requiresMonitoringColdStart)
                {
                    // Mute/Solo is an audible-timeline replacement, not merely a
                    // producer-future replacement. Stop and reset WASAPI first so
                    // PCM already submitted to the endpoint cannot leak after the
                    // monitoring command. Rebuild from the best observable audible
                    // frontier, then restart output only after the new generation is
                    // prepared.
                    long consumerFrontierFrame = output.StopAndResetBufferedOutput();
                    drain = default;
                    bool outerProducerPaused = false;
                    try
                    {
                        if (!renderWorker.TryPauseAtProducerFrontier(
                                TimeSpan.FromSeconds(5),
                                stopCommandPending))
                        {
                            ConsumePrioritizedStop(
                                control,
                                ref stopRequested,
                                ref flushOnStop);
                            break;
                        }
                        outerProducerPaused = true;

                        while (!stopRequested)
                        {
                            try
                            {
                                ring.ResetAtFramePosition(consumerFrontierFrame);
                                recoverySource?.DiscardPreparedRecoveryForMonitoring();
                                ReadOnlySpan<MidiMonitoringCommand> pendingCommands =
                                    monitoringCommandBatch.AsSpan(
                                        0,
                                        pendingMonitoringCommandCount);
                                bool resetCompleted;
                                if (rollingSource is not null)
                                {
                                    resetCompleted = rollingSource.TryResetForMonitoringColdStart(
                                        consumerFrontierFrame,
                                        TimeSpan.FromSeconds(5),
                                        pendingCommands,
                                        stopCommandPending);
                                }
                                else
                                {
                                    if (stopCommandPending())
                                    {
                                        resetCompleted = false;
                                    }
                                    else if (unpreparedRenderSource is IMonitoringResettableRenderSource resettable)
                                    {
                                        resettable.ResetForMonitoringColdStart(
                                            consumerFrontierFrame,
                                            pendingCommands);
                                        resetCompleted = true;
                                    }
                                    else
                                    {
                                        throw new InvalidOperationException(
                                            "The streamed MIDI event renderer cannot perform a monitoring cold start.");
                                    }
                                }
                                if (!resetCompleted)
                                {
                                    ConsumePrioritizedStop(
                                        control,
                                        ref stopRequested,
                                        ref flushOnStop);
                                    break;
                                }
                                renderWorker.RestartGenerationAtPausedFrontier();
                            }
                            finally
                            {
                                if (outerProducerPaused)
                                {
                                    renderWorker.ResumeFromProducerFrontier();
                                    outerProducerPaused = false;
                                }
                            }
                            if (stopRequested)
                            {
                                break;
                            }

                            // Mute/Solo may change again while this generation is
                            // being prepared. Do not finish obsolete generations
                            // serially: pause at the same audible frontier and fold
                            // the newer ordered batch into the next replacement.
                            bool superseded = false;
                            long refillDeadline = Environment.TickCount64 + 30_000;
                            while (ring.AvailableFrameCount < prefillThreshold
                                && !ring.ProducerCompleted
                                && !ring.ProducerFaulted)
                            {
                                if (control.TryDequeuePendingStop(out bool resetStopFlush))
                                {
                                    stopRequested = true;
                                    flushOnStop = resetStopFlush;
                                    break;
                                }
                                if (pendingMonitoringCommandCount < monitoringCommandBatch.Length
                                    && control.TryDequeueMonitoringCommands(
                                        monitoringCommandBatch.AsSpan(
                                            pendingMonitoringCommandCount),
                                        out int supersedingCommandCount,
                                        discardRecoveriesThrough: ring.UnderrunCount))
                                {
                                    pendingMonitoringCommandCount += supersedingCommandCount;
                                    if (!renderWorker.TryPauseAtProducerFrontier(
                                            TimeSpan.FromSeconds(5),
                                            stopCommandPending))
                                    {
                                        ConsumePrioritizedStop(
                                            control,
                                            ref stopRequested,
                                            ref flushOnStop);
                                        break;
                                    }
                                    outerProducerPaused = true;
                                    superseded = true;
                                    break;
                                }
                                if (Environment.TickCount64 >= refillDeadline)
                                {
                                    throw new TimeoutException(
                                        "The monitoring replacement did not refill the render-ahead buffer within 30 seconds.");
                                }
                                Thread.Sleep(1);
                            }
                            if (stopRequested)
                            {
                                break;
                            }
                            if (ring.ProducerFaulted)
                            {
                                throw new MidoraAudioException(
                                    "The render-ahead producer faulted while replacing a monitoring future; "
                                    + DescribeRenderAheadFault(renderWorker, renderer));
                            }
                            if (superseded)
                            {
                                continue;
                            }

                            // Require a short quiet interval before restarting the
                            // endpoint. Human rapid-toggle bursts then replace one
                            // audible future instead of repeatedly cycling WASAPI.
                            int finalPreparedCommandCount = pendingMonitoringCommandCount;
                            if (!TryCollectMonitoringCommandsUntilQuiescent(
                                    control,
                                    monitoringCommandBatch,
                                    ref pendingMonitoringCommandCount,
                                    ref stopRequested,
                                    ref flushOnStop,
                                    discardRecoveriesThrough: ring.UnderrunCount))
                            {
                                break;
                            }
                            if (pendingMonitoringCommandCount > finalPreparedCommandCount)
                            {
                                if (!renderWorker.TryPauseAtProducerFrontier(
                                        TimeSpan.FromSeconds(5),
                                        stopCommandPending))
                                {
                                    ConsumePrioritizedStop(
                                        control,
                                        ref stopRequested,
                                        ref flushOnStop);
                                    break;
                                }
                                outerProducerPaused = true;
                                continue;
                            }

                            if (!TryStartOutputAndConfirmMonitoringProgress(
                                    output,
                                    ring,
                                    control,
                                    consumerFrontierFrame,
                                    ref stopRequested,
                                    ref flushOnStop))
                            {
                                break;
                            }
                            break;
                        }
                    }
                    finally
                    {
                        if (outerProducerPaused)
                        {
                            renderWorker.ResumeFromProducerFrontier();
                        }
                    }
                }
                else
                {
                    playbackSpanSource?.RequestMonitoringFallback();
                    renderer.EnqueueMonitoringCommands(
                        monitoringCommandBatch.AsSpan(0, pendingMonitoringCommandCount));
                }
            }

            if (stopRequested)
            {
                break;
            }

            if (output.DeviceLost)
            {
                // A removed/disabled active endpoint cannot be stopped through that endpoint again.
                // Dispose first to detach the native callback and release every owned handle, then
                // publish a non-fault terminal state that requires an explicit main-process choice.
                output.Dispose();
                renderWorker.Stop();
                rollingSource?.StopPreparation();
                FinalizeAndMarkCacheCaptures(
                    cacheStagingPath,
                    playbackSpanCacheStagingPath,
                    renderer,
                    playbackSpanSource);
                control.PublishRuntimeStatus(
                    AudioWorkerState.OutputDeviceUnavailable,
                    output.ConsumedFrameCount,
                    GetRenderPosition(renderer, playbackSpanSource),
                    ring.UnderrunCount,
                    output.CallbackAllocatedBytes,
                    GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
                return 0;
            }

            bool outputSelectionInvalidated = BassWasapiOutputDevice.IsOutputSelectionInvalidated(
                requestedDeviceId is null,
                output.DefaultDeviceChanged,
                deviceLost: false);
            if (output.CallbackFaulted || outputSelectionInvalidated || ring.ProducerFaulted
                || renderer.Fault.Code != AudioRenderFaultCode.None)
            {
                throw new MidoraAudioException(
                    $"Audio worker fault: callback={output.CallbackFaulted}; deviceLost={output.DeviceLost}; "
                    + $"defaultMappingChanged={requestedDeviceId is null && output.DefaultDeviceChanged}; "
                    + $"ring={ring.ProducerFaulted}; "
                    + $"producer={renderWorker.FaultDescription ?? "unspecified"}; "
                    + $"renderer={renderer.Fault}.");
            }

            if (heldPreviewPaused)
            {
                control.PublishHeldPreviewStatus(
                    AudioWorkerState.HeldPreviewPaused,
                    output.ConsumedFrameCount,
                    GetRenderPosition(renderer, playbackSpanSource),
                    ring.UnderrunCount,
                    output.CallbackAllocatedBytes,
                    GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer),
                    heldPreviewPlanGeneration);
                Thread.Sleep(1);
                continue;
            }

            try
            {
                completed = drain.Poll(output, ring, renderer.TotalFrameCount);
            }
            catch (OutputDrainException) when (output.DeviceLost || control.HasPendingStopCommand())
            {
                // The stop/loss path above owns cleanup if it interrupted observation.
                continue;
            }
            if (completed)
            {
                if (control.TryDequeuePendingStop(out flushOnStop))
                    stopRequested = true;
                else if (output.DeviceLost || output.CallbackFaulted
                    || requestedDeviceId is null && output.DefaultDeviceChanged
                    || control.HasQueuedCommands())
                    completed = false;
                continue;
            }
            AudioWorkerState state = ring.IsBuffering && ring.ReadPositionFrame < renderer.TotalFrameCount
                ? AudioWorkerState.Buffering
                : AudioWorkerState.Playing;
            control.PublishRuntimeStatus(
                state,
                state == AudioWorkerState.Buffering ? ring.ReadPositionFrame : output.ConsumedFrameCount,
                state == AudioWorkerState.Buffering ? ring.WritePositionFrame : GetRenderPosition(renderer, playbackSpanSource),
                ring.UnderrunCount,
                output.CallbackAllocatedBytes,
                GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
            Thread.Sleep(1);
        }

        if (stopRequested)
        {
            control.PublishState(AudioWorkerState.Stopping);
        }
        else
        {
            // Publish both positions in the FIRST terminal snapshot, not just
            // in the receipt after device release and cache finalization.
            long submitted = output.ConsumedFrameCount;
            long rendered = GetRenderPosition(renderer, playbackSpanSource);
            if (submitted != renderer.TotalFrameCount || rendered != renderer.TotalFrameCount)
                throw new OutputDrainException(
                    $"Invalid playback end (submitted={submitted}, rendered={rendered}, total={renderer.TotalFrameCount}).");
            control.PublishRuntimeStatus(AudioWorkerState.Completed, submitted, rendered, ring.UnderrunCount,
                output.CallbackAllocatedBytes, GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
        }
        StoppedOutputMetrics? stoppedMetrics = null;
        try
        {
            if (!output.DeviceLost)
            {
                output.Stop(flushOnStop);
                if (prepared is not null && flushOnStop && !ring.ProducerFaulted &&
                    renderer.TotalFrameCount > 0 && renderer.Fault.Code == AudioRenderFaultCode.None)
                {
                    if (output.TryDetachStoppedSource(out var metrics))
                    {
                        stoppedMetrics = metrics;
                        use.ReturnTo(prepared, metrics.StoppedTimestamp);
                    }
                }
            }
        }
        catch (MidoraAudioDeviceException) when (output.DeviceLost)
        {
            // Loss can race the last Stop/SetDevice call. Detach below and
            // report the loss even when the caller requested Stop first.
        }
        if (!use.Transferred && output.DeviceLost)
            output.Dispose();
        renderWorker.Stop();
        rollingSource?.StopPreparation();
        FinalizeAndMarkCacheCaptures(
            cacheStagingPath,
            playbackSpanCacheStagingPath,
            renderer,
            playbackSpanSource);
        if (!use.Transferred) output.Dispose();
        else prepared!.CheckIdleRelease();
        long consumed = stoppedMetrics?.Consumed ?? output.ConsumedFrameCount;
        long callbackBytes = stoppedMetrics?.CallbackAllocatedBytes ?? output.CallbackAllocatedBytes;
        // A detached connection may already have expired on another thread.
        // Its subsequent notifications concern the idle owner, not this task.
        bool deviceLost = !use.Transferred && output.DeviceLost;
        if (!use.Transferred && !deviceLost && (output.CallbackFaulted || output.CleanupFaulted
            || requestedDeviceId is null && output.DefaultDeviceChanged))
            throw new MidoraAudioDeviceException(
                $"WASAPI output failed at stop (callback={output.CallbackFaulted}, defaultChanged={output.DefaultDeviceChanged}, cleanup={output.CleanupErrorCode}).");
        AudioWorkerState terminal = deviceLost ? AudioWorkerState.OutputDeviceUnavailable
            : stopRequested ? AudioWorkerState.Stopped : AudioWorkerState.Completed;
        if (terminal == AudioWorkerState.Completed && consumed != renderer.TotalFrameCount)
            throw new OutputDrainException("The final content position changed after the playback endpoint.");
        control.PublishRuntimeStatus(
            terminal,
            consumed,
            GetRenderPosition(renderer, playbackSpanSource),
            ring.UnderrunCount,
            callbackBytes,
            GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
        return 0;
    }

    private static void ConsumePrioritizedStop(
        SharedAudioWorkerControl control,
        ref bool stopRequested,
        ref bool flushOnStop)
    {
        if (!control.TryDequeuePendingStop(out bool flush))
        {
            throw new InvalidOperationException(
                "A cancelled audio operation has no pending Stop command.");
        }
        stopRequested = true;
        flushOnStop = flush;
    }

    private static bool TryConsumeRecoveryCancellation(
        SharedAudioWorkerControl control,
        ref bool stopRequested,
        ref bool flushOnStop)
    {
        if (control.HasPendingStopCommand())
        {
            ConsumePrioritizedStop(
                control,
                ref stopRequested,
                ref flushOnStop);
            return true;
        }
        if (control.HasPendingMonitoringCommand())
        {
            return false;
        }
        throw new InvalidOperationException(
            "A cancelled Buffering recovery has no pending Stop or Monitoring command.");
    }

    private static bool TryCollectMonitoringCommandsUntilQuiescent(
        SharedAudioWorkerControl control,
        MidiMonitoringCommand[] destination,
        ref int commandCount,
        ref bool stopRequested,
        ref bool flushOnStop,
        long discardRecoveriesThrough = 0)
    {
        long maximumDeadline = Environment.TickCount64
            + MonitoringMaximumCoalescingMilliseconds;
        long quietDeadline = Environment.TickCount64
            + MonitoringQuiescenceMilliseconds;
        while (commandCount < destination.Length
            && Environment.TickCount64 < maximumDeadline
            && Environment.TickCount64 < quietDeadline)
        {
            if (control.TryDequeuePendingStop(out bool stopFlush))
            {
                stopRequested = true;
                flushOnStop = stopFlush;
                return false;
            }
            if (control.TryDequeueMonitoringCommands(
                    destination.AsSpan(commandCount),
                    out int addedCommandCount,
                    discardRecoveriesThrough))
            {
                commandCount += addedCommandCount;
                quietDeadline = Math.Min(
                    maximumDeadline,
                    Environment.TickCount64 + MonitoringQuiescenceMilliseconds);
                continue;
            }
            Thread.Sleep(1);
        }
        return true;
    }

    private static bool TryStartOutputAndConfirmMonitoringProgress(
        BassWasapiOutputDevice output,
        AudioFrameRingBuffer ring,
        SharedAudioWorkerControl control,
        long consumerFrontierFrame,
        ref bool stopRequested,
        ref bool flushOnStop)
    {
        long callbackCountBeforeStart = output.CallbackCount;
        output.Start();
        if (!output.IsProcessingStarted)
        {
            throw new MidoraAudioDeviceException(
                "BASS_WASAPI_Start returned successfully, but the output device is not processing.");
        }

        long deadline = Environment.TickCount64
            + MonitoringOutputResumeTimeoutMilliseconds;
        while (true)
        {
            if (control.TryDequeuePendingStop(out bool stopFlush))
            {
                stopRequested = true;
                flushOnStop = stopFlush;
                return false;
            }
            if (output.DeviceLost || output.CallbackFaulted)
            {
                throw new MidoraAudioDeviceException(
                    "The output device faulted while resuming after a monitoring change.");
            }
            if (output.CallbackCount > callbackCountBeforeStart
                && (output.ConsumedFrameCount > consumerFrontierFrame
                    || ring.IsBuffering
                    || ring.ProducerCompleted && ring.AvailableFrameCount == 0))
            {
                return true;
            }
            if (!output.IsProcessingStarted)
            {
                throw new MidoraAudioDeviceException(
                    "The output device stopped before consuming the monitoring replacement.");
            }
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException(
                    "The output device did not consume prepared PCM within 2 seconds after a monitoring change.");
            }
            Thread.Sleep(1);
        }
    }

    private static void FinalizeAndMarkCacheCaptures(
        string? cacheStagingPath,
        string? playbackSpanCacheStagingPath,
        BassMidiRenderer renderer,
        PlaybackSpanRenderSource? playbackSpanSource)
    {
        playbackSpanSource?.FinalizeCapture();
        renderer.FinalizeCacheCapture();
        if (cacheStagingPath is not null && renderer.CacheCaptureInvalidated)
        {
            renderer.MarkInvalidCacheCapture(cacheStagingPath);
        }
        if (playbackSpanCacheStagingPath is not null
            && playbackSpanSource?.CacheCaptureInvalidated == true)
        {
            File.WriteAllText(
                playbackSpanCacheStagingPath + ".invalidated",
                "cache-io-failure\n");
        }
    }

    private static IDisposable? ProtectCache(string? path) =>
        path is null ? null : OwnedWorkDirectory.ProtectReader(
            Path.GetDirectoryName(Path.GetDirectoryName(path)), WorkArea.AudioCache);

    private static int RunFileProbe(string[] args, SharedAudioWorkerControl control)
    {
        control.PublishState(AudioWorkerState.Preparing);
        string soundFontSetPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
            args[2],
            "SoundFont set descriptor");
        using var reader = OwnedWorkDirectory.ProtectReader(Path.GetDirectoryName(soundFontSetPath), WorkArea.Temporary);
        SoundFontConfiguration[] soundFonts = SoundFontSetFile.Read(soundFontSetPath);
        string nativeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            args[3],
            "native library");
        int sampleRate = ParseInt32(args[4]);
        BassMidiRendererSettings rendererSettings = new(
            ParseInt32(args[5]),
            InitialReleaseAudioRuntimePolicy.WorkFrameCount);
        AudioMasterSettings masterSettings = ParseRequiredFileMasterSettings(args, 6);
        InitialReleaseAudioWorkerProtocolPolicy.ValidateFileSettings(
            rendererSettings,
            masterSettings,
            sampleRate);

        LoadBassLibraries(nativeDirectory, includeWasapi: false);
        MidiRenderPlan plan = new(sampleRate, 0, []);
        using BassMidiRenderer renderer = new(
            plan,
            soundFonts,
            rendererSettings,
            masterSettings);
        control.PublishPrepared(sampleRate, 0);
        control.PublishRuntimeStatus(AudioWorkerState.Completed, 0, 0, 0, 0, 0);
        return 0;
    }

    private static int RunFileRender(string[] args, SharedAudioWorkerControl control)
    {
        control.PublishState(AudioWorkerState.Preparing);
        string planPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
            args[2],
            "render plan");
        using var planReader = OwnedWorkDirectory.ProtectReader(Path.GetDirectoryName(planPath), WorkArea.Temporary);
        string soundFontSetPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
            args[3],
            "SoundFont set descriptor");
        SoundFontConfiguration[] soundFonts = SoundFontSetFile.Read(soundFontSetPath);
        string nativeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            args[4],
            "native library");
        string temporaryOutputPath = InitialReleaseAudioWorkerProtocolPolicy.RequireNewFileTarget(
            args[5],
            "temporary WAV");
        BassMidiRendererSettings rendererSettings = new(
            ParseInt32(args[6]),
            InitialReleaseAudioRuntimePolicy.WorkFrameCount);
        AudioMasterSettings masterSettings = ParseRequiredFileMasterSettings(args, 7);
        string? cacheStagingPath = EmptyToNull(args[11]);
        if (cacheStagingPath is not null)
        {
            cacheStagingPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
                cacheStagingPath,
                "Segment PCM cache staging");
        }
        string? cacheReadManifestPath = EmptyToNull(args[12]);
        if (cacheReadManifestPath is not null)
        {
            cacheReadManifestPath = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingFile(
                cacheReadManifestPath,
                "Segment PCM read manifest");
        }
        using var cacheReader = ProtectCache(cacheStagingPath);

        MidiRenderPlan plan = MidiRenderPlanFile.Read(planPath);
        InitialReleaseAudioWorkerProtocolPolicy.ValidateFileSettings(
            rendererSettings,
            masterSettings,
            plan.SampleRate);
        LoadBassLibraries(nativeDirectory, includeWasapi: false);
        using BassMidiRenderer renderer = new(
            plan,
            soundFonts,
            rendererSettings,
            masterSettings,
            cacheStagingPath,
            cacheReadManifestPath: cacheReadManifestPath);
        FileRenderMonitor monitor = new(control, plan.TotalFrameCount);
        control.PublishPrepared(plan.SampleRate, 0);
        control.PublishRuntimeStatus(AudioWorkerState.Rendering, 0, 0, 0, 0, 0);
        try
        {
            WaveFileRenderResult rendered = WaveFileOutput.Render(
                renderer,
                plan.TotalFrameCount,
                temporaryOutputPath,
                InitialReleaseAudioRuntimePolicy.WorkFrameCount,
                overwrite: false,
                monitor: monitor);
            if (renderer.Fault.Code != AudioRenderFaultCode.None)
            {
                throw new MidoraAudioException($"The BASSMIDI renderer failed: {renderer.Fault}.");
            }
            if (rendered.RenderingThreadAllocatedBytes != 0)
            {
                File.Delete(temporaryOutputPath);
                throw new MidoraAudioException(
                    $"The audio file Rendering hot path allocated {rendered.RenderingThreadAllocatedBytes} managed bytes.");
            }
            FinalizeAndMarkCacheCaptures(
                cacheStagingPath,
                playbackSpanCacheStagingPath: null,
                renderer,
                playbackSpanSource: null);
            control.PublishRuntimeStatus(
                AudioWorkerState.Completed,
                rendered.FrameCount,
                rendered.FrameCount,
                0,
                0,
                rendered.RenderingThreadAllocatedBytes);
            return 0;
        }
        catch (OperationCanceledException) when (monitor.CancellationWasRequested)
        {
            control.PublishRuntimeStatus(
                AudioWorkerState.Cancelled,
                renderer.PositionFrames,
                renderer.PositionFrames,
                0,
                0,
                0);
            return 0;
        }
    }

    private static AudioMasterSettings ParseRequiredFileMasterSettings(
        string[] args,
        int offset)
    {
        AudioMasterSettings result = new(
            ParseSingle(args[offset]),
            ParseSingle(args[offset + 1]),
            ParseSingle(args[offset + 2]),
            InitialReleaseAudioWorkerProtocolPolicy.ParseBoolean(
                args[offset + 3],
                "limiterEnabled"));
        return result;
    }

    private static AudioOutputDeviceInfo SelectDevice(
        BassWasapiOutputDeviceFactory factory,
        string? requestedDeviceId,
        OutputEndpointHint? handoff = null)
    {
        if (BassWasapiOutputDeviceFactory.ResolveHandoff(handoff, requestedDeviceId) is { } resolved)
            return resolved;
        IReadOnlyList<AudioOutputDeviceInfo> devices = factory.GetDevices();
        AudioOutputDeviceInfo? device = requestedDeviceId is null
            ? devices.FirstOrDefault(value => value.IsSystemDefault) ?? devices.FirstOrDefault()
            : devices.FirstOrDefault(value =>
                string.Equals(value.Id, requestedDeviceId, StringComparison.Ordinal));
        return device
            ?? throw new MidoraAudioDeviceException("No enabled output device satisfies the selection.");
    }

    private static int ListOutputDevices(string nativeDirectoryArgument)
    {
        string nativeDirectory = InitialReleaseAudioWorkerProtocolPolicy.RequireExistingDirectory(
            nativeDirectoryArgument,
            "native library");
        LoadBassLibraries(nativeDirectory, includeWasapi: true);
        BassWasapiOutputDeviceFactory factory = new(
            new BassWasapiAudioOutputDeviceSettings(50));
        IReadOnlyList<AudioOutputDeviceInfo> devices = factory.GetDevices();

        // Private, versioned, line-oriented protocol. Base64 prevents device names and endpoint IDs
        // from changing field boundaries; the main process never loads a BASS native library.
        global::System.Console.Out.WriteLine("MIDORA-AUDIO-DEVICES-V1");
        foreach (AudioOutputDeviceInfo device in devices)
        {
            string id = Convert.ToBase64String(Encoding.UTF8.GetBytes(device.Id));
            string name = Convert.ToBase64String(Encoding.UTF8.GetBytes(device.Name ?? string.Empty));
            global::System.Console.Out.WriteLine(string.Join(
                '\t',
                device.IsSystemDefault ? "1" : "0",
                device.AudioFormat.SampleRate.ToString(CultureInfo.InvariantCulture),
                device.AudioFormat.ChannelCount.ToString(CultureInfo.InvariantCulture),
                id,
                name));
        }
        return 0;
    }

    private static unsafe int RunLegacyPcmRenderer(string[] args)
    {
        SharedAudioFrameRingBuffer? ring = null;
        NamedPipeClientStream? controlPipe = null;
        Thread? controlThread = null;
        LegacyControlThreadState? controlState = null;
        try
        {
            string mapName = args[0];
            string controlPipeName = args[1];
            string planPath = args[2];
            using var planReader = OwnedWorkDirectory.ProtectReader(Path.GetDirectoryName(planPath), WorkArea.Temporary);
            string soundFontPath = args[3];
            string nativeDirectory = args[4];
            BassMidiRendererSettings rendererSettings = new(
                ParseInt32(args[5]),
                ParseInt32(args[6]));
            AudioMasterSettings masterSettings = new(
                ParseSingle(args[7]),
                ParseSingle(args[8]),
                ParseSingle(args[9]),
                ParseInt32(args[10]) != 0);

            ring = SharedAudioFrameRingBuffer.Open(mapName);
            controlPipe = new NamedPipeClientStream(
                ".",
                controlPipeName,
                PipeDirection.In,
                PipeOptions.Asynchronous);
            controlPipe.Connect(checked((int)TimeSpan.FromSeconds(30).TotalMilliseconds));
            LoadBassLibraries(nativeDirectory, includeWasapi: false);
            MidiRenderPlan plan = MidiRenderPlanFile.Read(planPath);
            if (ring.Format != new AudioFormat(plan.SampleRate, 2, AudioSampleFormat.Float32))
            {
                throw new InvalidDataException("The legacy IPC plan and shared audio ring formats do not match.");
            }

            using BassMidiRenderer renderer = new(plan, soundFontPath, rendererSettings, masterSettings);
            controlState = new LegacyControlThreadState();
            controlThread = new Thread(() => RunLegacyMonitoringControl(controlPipe, renderer, ring, controlState))
            {
                IsBackground = true,
                Name = "Midora Legacy Audio Monitoring Control"
            };
            controlThread.Start();
            int workFrameCount = Math.Min(rendererSettings.MaximumWorkFrameCount, ring.CapacityFrameCount);
            float* workBuffer = (float*)NativeMemory.Alloc(
                checked((nuint)workFrameCount * (nuint)renderer.Format.BytesPerFrame));
            try
            {
                _ = renderer.PullFrames(workBuffer, 0);
                _ = ring.TryWriteFrames(workBuffer, 0);
                ring.MarkProducerReady();
                long allocatedBeforeRendering = GC.GetAllocatedBytesForCurrentThread();
                while (true)
                {
                    if (ring.ProducerFaulted)
                    {
                        break;
                    }
                    if (ring.FreeFrameCount < workFrameCount)
                    {
                        Thread.Sleep(1);
                        continue;
                    }

                    AudioPullResult result = renderer.PullFrames(workBuffer, workFrameCount);
                    if (result.Status == AudioPullStatus.Fault
                        || result.FrameCount < 0
                        || result.FrameCount > workFrameCount)
                    {
                        ring.FaultProducer();
                        break;
                    }
                    if (result.FrameCount != 0 && !ring.TryWriteFrames(workBuffer, result.FrameCount))
                    {
                        ring.FaultProducer();
                        break;
                    }
                    if (result.Status == AudioPullStatus.EndOfStream)
                    {
                        ring.CompleteProducer(
                            GC.GetAllocatedBytesForCurrentThread() - allocatedBeforeRendering);
                        break;
                    }
                }
            }
            finally
            {
                NativeMemory.Free(workBuffer);
                Volatile.Write(ref controlState.StopRequested, 1);
                controlPipe.Dispose();
                controlPipe = null;
                controlThread.Join();
                controlThread = null;
            }
            return ring.ProducerFaulted ? 1 : 0;
        }
        catch (Exception exception)
        {
            ring?.FaultProducer();
            global::System.Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            if (controlState is not null)
            {
                Volatile.Write(ref controlState.StopRequested, 1);
            }
            controlPipe?.Dispose();
            controlThread?.Join();
            ring?.Dispose();
        }
    }

    private static void RunLegacyMonitoringControl(
        NamedPipeClientStream pipe,
        BassMidiRenderer renderer,
        SharedAudioFrameRingBuffer ring,
        LegacyControlThreadState state)
    {
        try
        {
            using BinaryReader reader = new(pipe, System.Text.Encoding.UTF8, leaveOpen: true);
            while (Volatile.Read(ref state.StopRequested) == 0)
            {
                if (reader.ReadInt32() != LegacyMonitoringProtocolMagic
                    || reader.ReadInt32() != LegacyMonitoringProtocolVersion)
                {
                    throw new InvalidDataException("The legacy monitoring protocol header is invalid.");
                }
                int count = reader.ReadInt32();
                if (count is <= 0 or > MaximumLegacyMonitoringCommandCount)
                {
                    throw new InvalidDataException("The legacy monitoring command count is invalid.");
                }

                MidiMonitoringCommand[] commands = new MidiMonitoringCommand[count];
                for (int i = 0; i < commands.Length; i++)
                {
                    MidiMonitoringCommandKind kind = (MidiMonitoringCommandKind)reader.ReadByte();
                    byte port = reader.ReadByte();
                    bool enabled = reader.ReadBoolean();
                    _ = reader.ReadByte();
                    int sourceIndex = reader.ReadInt32();
                    uint packedMessage = reader.ReadUInt32();
                    commands[i] = new(
                        kind,
                        sourceIndex,
                        port,
                        kind == MidiMonitoringCommandKind.SendMessage
                            ? MidiMessage.FromPackedValue(packedMessage)
                            : default,
                        enabled);
                }
                renderer.EnqueueMonitoringCommands(commands);
            }
        }
        catch (Exception exception) when (
            Volatile.Read(ref state.StopRequested) != 0
            && exception is EndOfStreamException or IOException or ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            global::System.Console.Error.WriteLine(exception);
            ring.FaultProducer();
        }
    }

    private static int ParseInt32(string value) =>
        int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static long ParseInt64(string value) =>
        long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static long GetRenderPosition(
        BassMidiRenderer renderer,
        PlaybackSpanRenderSource? playbackSpanSource) =>
        playbackSpanSource?.PositionFrames ?? renderer.RenderPositionFrames;

    private static long GetRenderingAllocatedBytes(
        AudioRenderAheadWorker realtimeWorker,
        RollingPreparationRenderSource? rollingSource,
        BassMidiRenderer renderer) => checked(
            realtimeWorker.RenderingThreadAllocatedBytes
            + (rollingSource?.RenderingThreadAllocatedBytes ?? 0)
            + renderer.ParallelDecodeAllocatedBytesForDiagnostics);

    private static string DescribeRenderAheadFault(
        AudioRenderAheadWorker renderWorker,
        BassMidiRenderer renderer) =>
        $"producer={renderWorker.FaultDescription ?? "unspecified"}; renderer={renderer.Fault}";

    private static float ParseSingle(string value) =>
        float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string? EmptyToNull(string value) => string.IsNullOrEmpty(value) ? null : value;

    private static void LoadBassLibraries(string nativeDirectory, bool includeWasapi)
    {
        nint bassHandle = NativeLibrary.Load(Path.Combine(nativeDirectory, "bass.dll"));
        nint bassMidiHandle = NativeLibrary.Load(Path.Combine(nativeDirectory, "bassmidi.dll"));
        NativeLibrary.SetDllImportResolver(
            typeof(NativeBass).Assembly,
            (libraryName, _, _) => string.Equals(
                libraryName,
                NativeBass.LibraryName,
                StringComparison.OrdinalIgnoreCase)
                    ? bassHandle
                    : 0);
        NativeLibrary.SetDllImportResolver(
            typeof(NativeBassMidi).Assembly,
            (libraryName, _, _) => string.Equals(
                libraryName,
                NativeBassMidi.LibraryName,
                StringComparison.OrdinalIgnoreCase)
                    ? bassMidiHandle
                    : 0);
        if (includeWasapi)
        {
            nint bassWasapiHandle = NativeLibrary.Load(Path.Combine(nativeDirectory, "basswasapi.dll"));
            NativeLibrary.SetDllImportResolver(
                typeof(NativeBassWasapi).Assembly,
                (libraryName, _, _) => string.Equals(
                    libraryName,
                    NativeBassWasapi.LibraryName,
                    StringComparison.OrdinalIgnoreCase)
                        ? bassWasapiHandle
                        : 0);
        }
    }

    private sealed class LegacyControlThreadState
    {
        public int StopRequested;
    }

    private sealed class FileRenderMonitor(
        SharedAudioWorkerControl control,
        long totalFrameCount) : IWaveFileRenderMonitor
    {
        private bool _cancelled;

        public bool CancellationWasRequested => _cancelled;

        public bool IsCancellationRequested
        {
            get
            {
                while (control.TryDequeue(out AudioWorkerControlCommand command))
                {
                    if (command.Kind != AudioWorkerControlCommandKind.Stop)
                    {
                        throw new InvalidDataException(
                            "File rendering received a command other than cancellation.");
                    }
                    _cancelled = true;
                    control.PublishState(AudioWorkerState.Cancelling);
                }
                return _cancelled;
            }
        }

        public void ReportRenderedFrames(long renderedFrameCount) =>
            control.PublishRuntimeStatus(
                AudioWorkerState.Rendering,
                renderedFrameCount,
                renderedFrameCount,
                0,
                0,
                0);

        public void BeginFinalizing() =>
            control.PublishRuntimeStatus(
                AudioWorkerState.Finalizing,
                totalFrameCount,
                totalFrameCount,
                0,
                0,
                0);
    }

    private sealed unsafe class SilentSource(AudioFormat format) : IAudioRenderSource, IDisposable
    {
        public AudioFormat Format { get; } = format;

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
        {
            NativeMemory.Clear(
                destination,
                checked((nuint)requestedFrameCount * (nuint)Format.BytesPerFrame));
            return AudioPullResult.Continue(requestedFrameCount);
        }

        public void Dispose()
        {
        }
    }

    private sealed class PersistentPitchAudition(PersistentBassMidiSoundFont fonts, PersistentWorkerOwner owner) : IDisposable
    {
        private PitchAuditionSource? _source;
        private BassWasapiOutputDevice? _output;
        private OutputRequest _request;
        private bool FollowsDefault => _request.Selection is null;
        public int SampleRate => _output!.Info.AudioFormat.SampleRate;
        public string EndpointId => _output!.Info.Id;
        public int BufferFrames => checked((int)_output!.ActualBufferFrameCount);

        public void Begin(OutputEndpointHint? handoff, string? selection, int requestMs, int pitch, int velocity,
            int voices, int renderAheadMs, float volumeDecibels, bool limiter)
        {
            Dispose();
            AudioMasterSettings master = new(volumeDecibels, AudioMasterSettings.LimiterCeilingV2,
                AudioMasterSettings.LimiterReleaseMillisecondsV2, limiter);
            var factory = new BassWasapiOutputDeviceFactory(new BassWasapiAudioOutputDeviceSettings(requestMs));
            var endpoint = SelectDevice(factory, selection, handoff);
            _request = new(selection, requestMs);
            try
            {
                _output = (BassWasapiOutputDevice)factory.Open(endpoint, new SilentSource(endpoint.AudioFormat));
                _source = new PitchAuditionSource(fonts, _output.Info.AudioFormat.SampleRate,
                    checked((int)_output.ActualBufferFrameCount), renderAheadMs, voices, master);
                _source.Update(pitch, velocity);
                _output.BindPreparedSource(_source, FollowsDefault);
                owner.ThrowIfExited(force: true);
                _output.Start();
            }
            catch (Exception error)
            {
                try { Dispose(); }
                catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
                throw;
            }
        }

        private void CheckOutput()
        {
            if (_output is null || _output.CallbackFaulted || BassWasapiOutputDevice.IsOutputSelectionInvalidated(
                FollowsDefault, _output.DefaultDeviceChanged, _output.DeviceLost))
                throw new MidoraAudioDeviceException("Pitch audition output is no longer available.");
        }

        public void Update(int pitch, int velocity)
        {
            CheckOutput();
            _output!.ValidateInitializedFormat();
            _source!.Update(pitch, velocity);
        }

        public bool Pump()
        {
            if (_source is null) return false;
            CheckOutput();
            return _source.Pump();
        }

        public void End() => _source?.End();
        public OutputEndpointHint? SuspendForFormalPlayback(OutputRequest request)
        {
            var hint = request == _request ? _output?.EndpointHint : null;
            Dispose();
            return hint;
        }

        public void Dispose()
        {
            var output = _output;
            var source = _source;
            _output = null;
            _source = null;
            Exception? failure = null;
            if (output is not null)
            {
                try
                {
                    output.Dispose(); // flush, stop callbacks and detach before the decoder is released
                    if (output.CleanupFaulted)
                        failure = new MidoraAudioDeviceException(
                            $"Pitch audition WASAPI cleanup failed with BASS error {output.CleanupErrorCode}.");
                }
                catch (Exception error) { failure = error; }
            }
            try { source?.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            if (failure is not null) throw failure;
        }
    }
}
