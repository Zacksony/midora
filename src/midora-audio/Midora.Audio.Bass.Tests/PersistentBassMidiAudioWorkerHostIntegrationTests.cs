using System.Runtime.Versioning;
using Midora.Midi;

namespace Midora.Audio.Bass.Tests;

[SupportedOSPlatform("windows")]
public sealed class PersistentBassMidiAudioWorkerHostIntegrationTests
{
    private const int TestSampleRate = 48_000;

    [Fact]
    public async Task IndependentHostsPublishAcceptanceAndFaultBeforeAnyDeviceAccess()
    {
        // Use only the offline-capable test binary. Deliberately fail the
        // required plan-path check BEFORE device enumeration, opening or audio.
        string native = NativeAudioIntegrationEnvironment.RequireNativeDirectory();
        string font = NativeAudioIntegrationEnvironment.RequireSoundFontPath();
        string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_FILE_WORKER");
        bool managed = string.IsNullOrEmpty(formal);
        string path = managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal!;
        var timeout = TimeSpan.FromSeconds(15);
        PersistentBassMidiAudioWorkerHost Open() =>
            new(path, native, font, timeout, allowManagedTestWorker: managed);
        using var first = Open();
        using var second = Open();
        Assert.NotEqual(first.ProcessId, second.ProcessId);
        Assert.NotEqual(first.Control.Name, second.Control.Name);
        using var ready = new Barrier(2);

        Task Run(PersistentBassMidiAudioWorkerHost host, int count) => Task.Factory.StartNew(() =>
        {
            using var observer = SharedAudioWorkerControl.Open(host.Control.Name);
            Assert.Equal(0, observer.ReadStatus().PersistentResponseGeneration);
            string[] request = Enumerable.Repeat(string.Empty, 23).ToArray();
            request[2] = "not-an-absolute-render-plan";
            request[3] = font;
            request[4] = native;
            Assert.True(ready.SignalAndWait(timeout));
            for (int i = 1; i <= count; i++)
            {
                // Delayed replies for a finished task must not be read as
                // exchange-file generations or poison the next playback.
                Assert.True(host.Control.TryEnqueueBufferingRecovery(91_000 + i, i));
                Assert.True(host.Control.TryEnqueueHeldPreviewPause());
                Assert.True(host.Control.TryEnqueueHeldPreviewApplyPlan(i));
                Assert.True(host.Control.TryEnqueueHeldPreviewResume());
                Assert.True(host.Control.TryEnqueueMonitoringCommands([MidiMonitoringCommand.EnableSource(i)]));
                long generation = host.StartPlayback(request);
                Assert.Equal(i, generation);
                AudioWorkerStatus accepted = observer.ReadStatus();
                Assert.Equal(generation, accepted.PersistentPlaybackAcceptedGeneration);
                if (i > 1)
                {
                    // A session may already have checked its local flags when
                    // Stop wins the race and the host accepts a new exchange.
                    Assert.Throws<InvalidOperationException>(() => host.EnqueueMonitoringCommands(
                        generation - 1, [MidiMonitoringCommand.DisableSource(0)], null));
                    Assert.Throws<InvalidOperationException>(() =>
                        host.BeginBufferingRecovery(generation - 1, 48_000, 1));
                }
                Assert.InRange(accepted.PersistentResponseGeneration, generation - 1, generation);
                Assert.True(accepted.State is AudioWorkerState.Preparing or AudioWorkerState.Faulted);
                PersistentAudioWorkerResponse response = host.CompletePlayback(generation, timeout);
                Assert.False(response.Succeeded);
                Assert.Contains("fully qualified", response.Error, StringComparison.OrdinalIgnoreCase);
                AudioWorkerStatus terminal = observer.ReadStatus();
                Assert.Equal(AudioWorkerState.Faulted, terminal.State);
                Assert.Equal(1, terminal.FaultCode);
                Assert.Equal(generation, terminal.PersistentPlaybackAcceptedGeneration);
                Assert.Equal(generation, terminal.PersistentResponseGeneration);
                Assert.Throws<InvalidOperationException>(() => host.EnqueueMonitoringCommands(
                    generation, [MidiMonitoringCommand.EnableSource(0)], null));
                Assert.False(observer.HasQueuedCommands());
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        await Task.WhenAll(Run(first, 24), Run(second, 39));
        Assert.Equal(24, first.Status.PersistentResponseGeneration);
        Assert.Equal(39, second.Status.PersistentResponseGeneration);
        Assert.False(first.HasExited);
        Assert.False(second.HasExited);
    }

    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void StaleExchangeCannotReleaseAnotherReservationOrExitTheHost()
    {
        InteractiveAudio.Require();
        string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        bool managed = string.IsNullOrWhiteSpace(formal);
        string path = managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal!;
        using var host = new PersistentBassMidiAudioWorkerHost(
            path, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
            NativeAudioIntegrationEnvironment.RequireSoundFontPath(),
            TimeSpan.FromSeconds(15), allowManagedTestWorker: managed);
        int pid = host.ProcessId;
        var device = host.Probe(null, 50, OutputPurpose.Playback);
        Assert.False(string.IsNullOrWhiteSpace(device.EndpointId));
        host.ReleaseOutput();
        long retired = host.Status.PersistentResponseGeneration;
        foreach (var purpose in new[] { OutputPurpose.Preview, OutputPurpose.Playback })
        {
            // Probe the same endpoint by ID and by default policy. No stream is started.
            string? selection = purpose == OutputPurpose.Playback ? null : device.EndpointId;
            Assert.Equal(device, host.Probe(selection, 50, purpose));
            Assert.Throws<InvalidOperationException>(() => host.Probe(selection, 50));
            Assert.Throws<InvalidOperationException>(() => host.BeginPitchAudition(selection, 50, 60, 1, 500, 100, -90, true));
            // Simulate a duplicate command after its files have already been retired.
            // Releasing the current generation is a FIFO fence; no timing guess.
            Assert.True(host.Control.TryEnqueuePersistentReleaseOutput(retired));
            host.ReleaseOutput();
            long after = host.Status.PersistentResponseGeneration;
            Assert.Equal(retired + 2, after);
            Assert.Equal(AudioWorkerState.Stopped, host.Status.State);
            host.ReleaseOutput();
            Assert.Equal(after, host.Status.PersistentResponseGeneration);
            Assert.False(host.HasExited);
            Assert.Equal(pid, host.ProcessId);
            retired = after;
        }

        var rate = host.Probe(null, 50, OutputPurpose.Playback).ActualSampleRate;
        using var session = new PersistentBassMidiAudioWorkerSession(
            host, new MidiRenderPlan(rate, rate * 5L, ports: []), new string('b', 64),
            new BassMidiRendererSettings(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount),
            AudioMasterSettings.LimiterV2, 100, 50, null, TimeSpan.FromSeconds(15), audioCache: null,
            bufferingRecoverySpoolPath: null, bufferingRecoveryMemoryFrameCapacity: 0,
            playbackSpanCacheEnabled: false);
        var timeout = TimeSpan.FromSeconds(4);
        var progress = WaitForProgress(session, 0, timeout);
        Assert.True(host.Control.TryEnqueuePersistentReleaseOutput(retired));
        Assert.True(host.Control.TryEnqueuePersistentProbe(retired));
        Assert.True(host.Control.TryEnqueuePersistentStartPlayback(retired));
        Assert.True(host.Control.TryEnqueuePersistentShutdown(retired));
        // A finished dequeue plus new content proves the playback loop made
        // progress on the same generation. Do not rely on Stop overtaking it.
        Assert.True(SpinWait.SpinUntil(() => !host.Control.HasQueuedCommands(), timeout));
        var stillPlaying = WaitForProgress(session, progress.PositionFrame, timeout);
        Assert.Equal(progress.PersistentPlaybackAcceptedGeneration, stillPlaying.PersistentPlaybackAcceptedGeneration);
        session.Stop(flush: true, timeout);
        Assert.Equal(0, session.Status.FaultCode);
        Assert.False(host.HasExited);

        // The next exchange is not a replay. Its missing plan must still
        // reach validation, report failure, and release its own reservation.
        host.Probe(null, 50, OutputPurpose.Playback);
        string[] invalid = Enumerable.Repeat(string.Empty, 23).ToArray();
        invalid[2] = Path.Combine(host.NativeDirectory, $"missing-plan-{Guid.NewGuid():N}");
        invalid[3] = host.SoundFontPath;
        invalid[4] = host.NativeDirectory;
        long next = host.StartPlayback(invalid);
        Assert.False(host.CompletePlayback(next, timeout).Succeeded);
        Assert.Equal(device, host.Probe(null, 50, OutputPurpose.Playback));
        host.ReleaseOutput();
        Assert.Equal(pid, host.ProcessId);
        Assert.False(host.HasExited);
    }

    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void IndependentWorkersKeepTheirOwnExchangeAndPlaybackAcrossPeerFailure()
    {
        InteractiveAudio.Require();
        string native = NativeAudioIntegrationEnvironment.RequireNativeDirectory();
        string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        bool managed = string.IsNullOrEmpty(formal);
        string path = managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal!;
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", $"dual-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string sfz = Path.Combine(folder, "silent.sfz");
        string sample = Path.Combine(folder, "tone.wav");
        var timeout = TimeSpan.FromSeconds(15);
        PersistentBassMidiAudioWorkerHost Open() => new(path, native,
            [new SoundFontConfiguration(sfz, new(11, 22, 33))], timeout, allowManagedTestWorker: managed);
        try
        {
            WriteTestWave(sample);
            File.WriteAllText(sfz, "<region> sample=tone.wav key=60 volume=-144");
            using var first = Open();
            using var survivor = Open();
            Assert.NotEqual(first.ProcessId, survivor.ProcessId);
            int survivorId = survivor.ProcessId;
            var device = survivor.Probe(null, 50);
            var plan = new MidiRenderPlan(device.ActualSampleRate, device.ActualSampleRate * 15L, ports: []);
            using var session = new PersistentBassMidiAudioWorkerSession(
                survivor, plan, new string('b', 64),
                new BassMidiRendererSettings(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                AudioMasterSettings.LimiterV2, 100, 50, null, timeout, audioCache: null,
                bufferingRecoverySpoolPath: null, bufferingRecoveryMemoryFrameCapacity: 0,
                playbackSpanCacheEnabled: false);
            var before = WaitForProgress(session, 0, TimeSpan.FromSeconds(4));
            var pitchFormat = first.BeginPitchAudition(null, 50, 60, 1, 500, 100, -90, true);
            Assert.True(pitchFormat.ActualSampleRate > 0 && pitchFormat.ActualDeviceBufferFrameCount > 0);
            Assert.Equal(pitchFormat, first.BeginPitchAudition(null, 50, 61, 1, 500, 100, -90, true));
            first.EndPitchAudition();
            _ = Midora.Common.MidoraOwnedTemporaryDirectoryLease.ClearInactiveDirectories(
                Midora.Common.MidoraProgramData.Current.AudioWorkerExchangeDirectory);
            first.Dispose();
            var afterClose = WaitForProgress(session, before.PositionFrame, TimeSpan.FromSeconds(4));
            using var replacement = Open();
            using (var owned = System.Diagnostics.Process.GetProcessById(replacement.ProcessId))
            {
                Assert.False(replacement.HasExited);
                owned.Kill();
                Assert.True(owned.WaitForExit(5000));
            }
            Assert.True(replacement.HasExited);
            _ = WaitForProgress(session, afterClose.PositionFrame, TimeSpan.FromSeconds(4));
            Assert.Equal(survivorId, survivor.ProcessId);
            session.Stop(flush: true, timeout);
            Assert.Equal(0, session.Status.FaultCode);
            Assert.False(survivor.HasExited);
        }
        finally
        {
            File.Delete(sample);
            File.Delete(sfz);
            Directory.Delete(folder);
        }
    }

    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void MappedSfzConfigurationSurvivesPersistentFormalPlaybackPreparation()
    {
        InteractiveAudio.Require();
        string nativeDirectory = NativeAudioIntegrationEnvironment.RequireNativeDirectory();
        string? configuredFormalWorker = Environment.GetEnvironmentVariable(
            "MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        bool useManagedWorker = string.IsNullOrWhiteSpace(configuredFormalWorker);
        string workerPath = useManagedWorker
            ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath()
            : Path.GetFullPath(configuredFormalWorker!);
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"midora-persistent-sfz-integration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string samplePath = Path.Combine(directory, "tone.wav");
            string sfzPath = Path.Combine(directory, "tone.sfz");
            WriteTestWave(samplePath);
            File.WriteAllText(
                sfzPath,
                "<region> sample=tone.wav key=60 pitch_keycenter=60 ampeg_release=0.01");
            using PersistentBassMidiAudioWorkerHost host = new(
                workerPath,
                nativeDirectory,
                [new SoundFontConfiguration(sfzPath, new(11, 22, 33))],
                TimeSpan.FromSeconds(30),
                allowManagedTestWorker: useManagedWorker);
            BassMidiAudioWorkerProbeResult probe = host.Probe(
                deviceId: null,
                deviceBufferRequestMilliseconds: 50);
            MidiRenderPlan plan = new(
                probe.ActualSampleRate,
                totalFrameCount: Math.Max(1, probe.ActualSampleRate / 100),
                ports: []);

            using PersistentBassMidiAudioWorkerSession session = new(
                host,
                plan,
                new string('a', 64),
                new BassMidiRendererSettings(
                    BassMidiPolyphonyConfiguration.DefaultMaximumSampleVoicesPerUnitStream,
                    InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                AudioMasterSettings.LimiterV2,
                renderAheadMilliseconds: 100,
                deviceBufferRequestMilliseconds: 50,
                deviceId: null,
                preparingTimeout: TimeSpan.FromSeconds(30),
                audioCache: null,
                bufferingRecoverySpoolPath: null,
                bufferingRecoveryMemoryFrameCapacity: 0,
                playbackSpanCacheEnabled: false);
            session.Stop(flush: true, TimeSpan.FromSeconds(30));

            Assert.Equal(0, session.ExitCode);
            Assert.Equal(0, session.Status.FaultCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void HeldPreviewCanReleaseAtThePausedFrontierWithAndWithoutLookahead()
    {
        InteractiveAudio.Require();
        string font = NativeAudioIntegrationEnvironment.RequireSoundFontPath();
        string? configured = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        bool managed = string.IsNullOrWhiteSpace(configured);
        using var host = new PersistentBassMidiAudioWorkerHost(
            managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : Path.GetFullPath(configured!),
            NativeAudioIntegrationEnvironment.RequireNativeDirectory(), font,
            TimeSpan.FromSeconds(30), allowManagedTestWorker: managed);
        int rate = host.Probe(null, 50).ActualSampleRate;
        MidiRenderPlan open = new(rate, rate * 8L,
            [new MidiPortRenderPlan(0, [new(0, MidiMessage.NoteOn(0, 60, 80), 0)])],
            sourceIds: [101], referencedPresetKeys: [0]);
        foreach (bool limiter in new[] { false, true })
        {
            using var session = new PersistentBassMidiAudioWorkerSession(
                host, open, NativeAudioIntegrationEnvironment.RequireSoundFontSetCacheIdentity(font),
                new BassMidiRendererSettings(BassMidiPolyphonyConfiguration.DefaultMaximumSampleVoicesPerUnitStream,
                    InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                new AudioMasterSettings(-90f, AudioMasterSettings.LimiterCeilingV2,
                    AudioMasterSettings.LimiterReleaseMillisecondsV2, limiterEnabled: limiter),
                renderAheadMilliseconds: 500, deviceBufferRequestMilliseconds: 50, deviceId: null,
                preparingTimeout: TimeSpan.FromSeconds(30), audioCache: null,
                bufferingRecoverySpoolPath: null, bufferingRecoveryMemoryFrameCapacity: 0,
                playbackSpanCacheEnabled: false);
            TimeSpan timeout = TimeSpan.FromSeconds(5);
            var initial = WaitForProgress(session, 0, timeout);
            long edge = session.PauseHeldPreviewAtProducerFrontier(timeout);
            Assert.InRange(edge, initial.PositionFrame, open.TotalFrameCount - 1);
            MidiRenderPlan closed = new(rate, edge, [new MidiPortRenderPlan(0, [])],
                sourceIds: [101], unitFragments: [new(0, 0, 101, 102, 103, 104, 105, 0, 0, edge, new string('f', 64), [])],
                referencedPresetKeys: [0]);
            var replacement = MidiRenderPlanSplicer.SpliceHeldGateEndAtProducerFrontier(open, closed, edge);
            session.ReplaceHeldPreviewFutureAndResume(replacement, edge, timeout);
            Assert.True(SpinWait.SpinUntil(
                () => session.Status.State is AudioWorkerState.Completed or AudioWorkerState.Faulted, timeout));
            var done = session.Status;
            Assert.Equal(AudioWorkerState.Completed, done.State);
            Assert.Equal(0, done.FaultCode);
            Assert.Equal(edge, done.PositionFrame);
            Assert.Equal(edge, done.RenderPositionFrame);
            Assert.Equal(0, done.UnderrunCount);
            Assert.Equal(0, done.CallbackAllocatedBytes);
            Assert.Equal(0, done.RenderingAllocatedBytes);
            session.Stop(flush: true, TimeSpan.FromSeconds(30));
            Assert.Equal(0, session.ExitCode);
            Assert.False(host.HasExited);
        }
    }

    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void OneWorkerProcessCompletesTwoFormalSilentPlaybackTasks()
    {
        InteractiveAudio.Require();
        string soundFontPath = NativeAudioIntegrationEnvironment.RequireSoundFontPath();
        string nativeDirectory = NativeAudioIntegrationEnvironment.RequireNativeDirectory();
        string? configuredFormalWorker = Environment.GetEnvironmentVariable(
            "MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        bool useManagedWorker = string.IsNullOrWhiteSpace(configuredFormalWorker);
        string workerPath = useManagedWorker
            ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath()
            : Path.GetFullPath(configuredFormalWorker!);
        if (!File.Exists(workerPath))
        {
            throw new FileNotFoundException(
                "The configured persistent audio Worker does not exist.",
                workerPath);
        }
        using PersistentBassMidiAudioWorkerHost host = new(
            workerPath,
            nativeDirectory,
            soundFontPath,
            TimeSpan.FromSeconds(30),
            allowManagedTestWorker: useManagedWorker);
        int processId = host.ProcessId;

        BassMidiAudioWorkerProbeResult probe = host.Probe(
            deviceId: null,
            deviceBufferRequestMilliseconds: 50);
        Assert.True(probe.ActualSampleRate > 0);
        Assert.True(probe.ActualDeviceBufferFrameCount > 0);

        MidiRenderPlan plan = new(
            probe.ActualSampleRate,
            totalFrameCount: Math.Max(1, probe.ActualSampleRate / 100),
            ports: []);
        for (int iteration = 0; iteration < 2; iteration++)
        {
            using PersistentBassMidiAudioWorkerSession session = new(
                host,
                plan,
                new string('a', 64),
                new BassMidiRendererSettings(
                    BassMidiPolyphonyConfiguration.DefaultMaximumSampleVoicesPerUnitStream,
                    InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                AudioMasterSettings.LimiterV2,
                renderAheadMilliseconds: 100,
                deviceBufferRequestMilliseconds: 50,
                deviceId: null,
                preparingTimeout: TimeSpan.FromSeconds(30),
                audioCache: null,
                bufferingRecoverySpoolPath: null,
                bufferingRecoveryMemoryFrameCapacity: 0,
                playbackSpanCacheEnabled: false);
            if (iteration == 0)
            {
                Assert.True(SpinWait.SpinUntil(() => session.Status.State == AudioWorkerState.Completed,
                    TimeSpan.FromSeconds(5)));
                var failure = Assert.Throws<MidoraAudioException>(() =>
                    session.PauseHeldPreviewAtProducerFrontier(TimeSpan.FromSeconds(1)));
                Assert.Contains("Completed", failure.Message, StringComparison.Ordinal);
                Assert.Equal(AudioWorkerState.Completed, session.Status.State);
            }
            session.Stop(flush: true, TimeSpan.FromSeconds(30));

            Assert.Equal(processId, host.ProcessId);
            Assert.Throws<InvalidOperationException>(() => session.BeginBufferingRecovery(1024, 1));
            Assert.Throws<InvalidOperationException>(() =>
                session.EnqueueMonitoringCommands([MidiMonitoringCommand.EnableSource(0)]));
            Assert.Throws<InvalidOperationException>(() =>
                session.PauseHeldPreviewAtProducerFrontier(TimeSpan.FromSeconds(1)));
            Assert.False(host.HasExited);
            Assert.Equal(0, session.ExitCode);
        }
    }

    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void PagedPersistentPlaybackResumesAfterSourceIsReenabled()
    {
        InteractiveAudio.Require();
        string soundFontPath = NativeAudioIntegrationEnvironment.RequireSoundFontPath();
        string nativeDirectory = NativeAudioIntegrationEnvironment.RequireNativeDirectory();
        string? configuredFormalWorker = Environment.GetEnvironmentVariable(
            "MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        bool useManagedWorker = string.IsNullOrWhiteSpace(configuredFormalWorker);
        string workerPath = useManagedWorker
            ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath()
            : Path.GetFullPath(configuredFormalWorker!);
        using PersistentBassMidiAudioWorkerHost host = new(
            workerPath,
            nativeDirectory,
            soundFontPath,
            TimeSpan.FromSeconds(30),
            allowManagedTestWorker: useManagedWorker);
        BassMidiAudioWorkerProbeResult probe = host.Probe(
            deviceId: null,
            deviceBufferRequestMilliseconds: 50);
        long totalFrameCount = checked((long)probe.ActualSampleRate * 8);
        MidiRenderPlan plan = new(
            probe.ActualSampleRate,
            totalFrameCount,
            [],
            sourceIds: [1],
            unitDescriptors: [new MidiRenderUnitDescriptor(0, 0)],
            eventPageProvider: new PeriodicControllerPageProvider(probe.ActualSampleRate),
            referencedPresetKeys: [0]);
        using PersistentBassMidiAudioWorkerSession session = new(
            host,
            plan,
            NativeAudioIntegrationEnvironment.RequireSoundFontSetCacheIdentity(soundFontPath),
            new BassMidiRendererSettings(
                BassMidiPolyphonyConfiguration.DefaultMaximumSampleVoicesPerUnitStream,
                InitialReleaseAudioRuntimePolicy.WorkFrameCount),
            AudioMasterSettings.LimiterV2,
            renderAheadMilliseconds: 100,
            deviceBufferRequestMilliseconds: 50,
            deviceId: null,
            preparingTimeout: TimeSpan.FromSeconds(30),
            audioCache: null,
            bufferingRecoverySpoolPath: null,
            bufferingRecoveryMemoryFrameCapacity: 0,
            playbackSpanCacheEnabled: false);

        AudioWorkerStatus initial = WaitForProgress(session, 0, TimeSpan.FromSeconds(3));
        session.EnqueueMonitoringCommands([MidiMonitoringCommand.DisableSource(0)]);
        AudioWorkerStatus muted = WaitForProgress(
            session,
            initial.PositionFrame,
            TimeSpan.FromSeconds(3));
        session.EnqueueMonitoringCommands([MidiMonitoringCommand.EnableSource(0)]);
        AudioWorkerStatus resumed = WaitForProgress(
            session,
            muted.PositionFrame,
            TimeSpan.FromSeconds(3));
        Thread.Sleep(250);
        AudioWorkerStatus sustained = session.Status;

        Assert.Equal(0, resumed.FaultCode);
        Assert.Equal(AudioWorkerState.Playing, sustained.State);
        Assert.True(
            sustained.PositionFrame > resumed.PositionFrame,
            $"Paged playback resumed only transiently; resumed={resumed.PositionFrame}; "
                + $"after={sustained.PositionFrame}; render={sustained.RenderPositionFrame}; "
                + $"state={sustained.State}; stderr={session.StandardError}.");
        session.Stop(flush: true, TimeSpan.FromSeconds(30));
        Assert.Equal(AudioWorkerState.Stopped, session.Status.State);
    }

    // Only generated SFZ + empty plans. Never change the OS default or
    // open a second endpoint on the ordinary realtime test permission.
    [RealtimeAudioFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public async Task StoppedOutputHandoffsKeepFrameAndReservationOwnership()
    {
        InteractiveAudio.Require();
        await WithEmptyPlaybackHost((host, _) =>
        {
            ExerciseHandoffs(host, [null]);
            return Task.CompletedTask;
        });
    }

    [DualEndpointFact]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public async Task SameRateEndpointSwitchDoesNotReuseThePreviousEndpoint()
    {
        InteractiveAudio.Require();
        Assert.Equal("1", Environment.GetEnvironmentVariable(DualEndpointFactAttribute.OptIn));
        await WithEmptyPlaybackHost(async (host, worker) =>
        {
            var start = new System.Diagnostics.ProcessStartInfo(worker)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                ArgumentList = { "list-output-devices", host.NativeDirectory }
            };
            using var list = System.Diagnostics.Process.Start(start)!;
            var stdout = list.StandardOutput.ReadToEndAsync();
            Assert.True(list.WaitForExit(15000));
            Assert.Equal(0, list.ExitCode);
            var rows = (await stdout).Split(
                ['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("MIDORA-AUDIO-DEVICES-V1", rows[0]);
            var devices = rows.Skip(1).Select(r => r.Split('\t')).ToArray();
            string[] primary = devices.Single(d => d[0] == "1");
            string[]? secondary = devices.FirstOrDefault(d => d[0] == "0" && d[1] == primary[1]);
            Assert.True(secondary is not null, "This opt-in case requires two outputs at the same sample rate.");
            static string Id(string[] row) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(row[3]));
            ExerciseHandoffs(host, [null, Id(primary), Id(secondary), Id(primary), null]);
        });
    }

    private static async Task WithEmptyPlaybackHost(Func<PersistentBassMidiAudioWorkerHost, string, Task> test)
    {
        string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        string worker = string.IsNullOrWhiteSpace(formal)
            ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal;
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", $"handoff-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string sfz = Path.Combine(folder, "empty.sfz");
        string sample = Path.Combine(folder, "tone.wav");
        try
        {
            WriteTestWave(sample);
            File.WriteAllText(sfz, "<region> sample=tone.wav key=60 volume=-144");
            using var host = new PersistentBassMidiAudioWorkerHost(
                worker, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                [new SoundFontConfiguration(sfz, new(11, 22, 33))], TimeSpan.FromSeconds(15),
                allowManagedTestWorker: string.IsNullOrWhiteSpace(formal));
            await test(host, worker);
        }
        finally
        {
            File.Delete(sample);
            File.Delete(sfz);
            Directory.Delete(folder);
        }
    }

    private static void ExerciseHandoffs(PersistentBassMidiAudioWorkerHost host, string?[] selections)
    {
        int pid = host.ProcessId;
        TimeSpan timeout = TimeSpan.FromSeconds(8);
        long generation = 0;
        string? defaultId = null;
        foreach (string? id in selections)
        {
            foreach (int pass in new[] { 0, 1, 2, 3, 4 })
            {
                int request = pass == 3 ? 25 : 50;
                var device = host.Probe(id, request,
                    pass % 2 == 0 ? OutputPurpose.Playback : OutputPurpose.Preview);
                Assert.False(string.IsNullOrWhiteSpace(device.EndpointId));
                defaultId ??= device.EndpointId;
                Assert.True(device.EndpointId == (id ?? defaultId), "Worker reported a different endpoint.");
                if (pass == 2)
                {
                    host.ReleaseOutput();
                    continue;
                }
                bool stop = pass is 1 or 3;
                long count = stop ? device.ActualSampleRate * 10L : pass == 0 ? 1 : 773;
                using var session = new PersistentBassMidiAudioWorkerSession(
                    host, new MidiRenderPlan(device.ActualSampleRate, count, ports: []),
                    new string('b', 64),
                    new BassMidiRendererSettings(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                    AudioMasterSettings.LimiterV2, 100, request, id, timeout,
                    audioCache: null, bufferingRecoverySpoolPath: null,
                    bufferingRecoveryMemoryFrameCapacity: 0, playbackSpanCacheEnabled: false);
                if (stop)
                {
                    _ = WaitForProgress(session, 0, timeout);
                }
                else
                {
                    Assert.True(SpinWait.SpinUntil(() => session.Status.State is
                        AudioWorkerState.Completed or AudioWorkerState.Faulted, timeout));
                }
                session.Stop(flush: pass != 3, timeout);
                var status = session.Status;
                Assert.Equal(stop ? AudioWorkerState.Stopped : AudioWorkerState.Completed, status.State);
                Assert.Equal(0, status.FaultCode);
                Assert.Equal(0, status.UnderrunCount);
                Assert.Equal(0, status.CallbackAllocatedBytes);
                Assert.Equal(0, status.RenderingAllocatedBytes);
                Assert.True(status.PersistentPlaybackAcceptedGeneration > generation);
                generation = status.PersistentPlaybackAcceptedGeneration;
                if (!stop)
                {
                    Assert.Equal(count, status.PositionFrame);
                    Assert.Equal(count, status.RenderPositionFrame);
                }
                Assert.Equal(pid, host.ProcessId);
            }
        }
    }

    private static AudioWorkerStatus WaitForProgress(
        PersistentBassMidiAudioWorkerSession session,
        long positionBefore,
        TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + checked((long)timeout.TotalMilliseconds);
        AudioWorkerStatus status = session.Status;
        while ((status.PositionFrame <= positionBefore || status.State == AudioWorkerState.MonitoringRebuild)
            && status.State is AudioWorkerState.Playing or AudioWorkerState.Buffering or AudioWorkerState.MonitoringRebuild
            && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(5);
            status = session.Status;
        }
        Assert.Contains(
            status.State,
            new[] { AudioWorkerState.Playing, AudioWorkerState.Buffering });
        Assert.Equal(0, status.FaultCode);
        Assert.True(
            status.PositionFrame > positionBefore,
            $"Paged playback did not advance; before={positionBefore}; "
                + $"after={status.PositionFrame}; render={status.RenderPositionFrame}; "
                + $"state={status.State}; stderr={session.StandardError}.");
        return status;
    }

    private static void WriteTestWave(string path)
    {
        const int channelCount = 1;
        const int bitsPerSample = 16;
        const int sampleCount = 4_800;
        const int byteRate = TestSampleRate * channelCount * bitsPerSample / 8;
        const int blockAlign = channelCount * bitsPerSample / 8;
        const int dataLength = sampleCount * blockAlign;
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using BinaryWriter writer = new(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)channelCount);
        writer.Write(TestSampleRate);
        writer.Write(byteRate);
        writer.Write((ushort)blockAlign);
        writer.Write((ushort)bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataLength);
        for (int index = 0; index < sampleCount; index++)
        {
            double phase = (2d * Math.PI * 440d * index) / TestSampleRate;
            writer.Write((short)Math.Round(Math.Sin(phase) * 16_000d));
        }
    }

    private sealed class PeriodicControllerPageProvider(int sampleRate)
        : IMidiRenderEventPageProvider
    {
        private readonly long _stepFrames = Math.Max(1, sampleRate / 100);

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default)
        {
            long first = checked(((startFrame + _stepFrames - 1) / _stepFrames) * _stepFrames);
            for (long frame = first; frame < endFrame; frame += _stepFrames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new(
                    0,
                    new(
                        frame,
                        MidiMessage.ControlChange(0, 7, 100),
                        0));
            }
        }
    }
}
