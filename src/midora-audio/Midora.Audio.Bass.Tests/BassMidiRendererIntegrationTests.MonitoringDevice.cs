using System.Diagnostics;
using System.Runtime.Versioning;
using Midora.Midi;
using Xunit.Sdk;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    private static MidiRenderPlan MonitoringDevicePlan(int rate)
    {
        long end = rate * 4L;
        return new MidiRenderPlan(rate, end,
            [new(0, [
                new(0, MidiMessage.ProgramChange(0, 0), 0),
                new(0, MidiMessage.NoteOn(0, 60, 100), 0),
                new(rate / 4, MidiMessage.NoteOn(0, 60, 40), 1),
                new(rate, MidiMessage.ControlChange(0, 11, 77), 1),
                new(rate * 2, MidiMessage.NoteOff(0, 60, 0), 1),
                new(rate * 3, MidiMessage.NoteOn(0, 60, 40), 1),
                new(end - rate / 20, MidiMessage.NoteOff(0, 60, 0), 1),
                new(end - 1, MidiMessage.NoteOff(0, 60, 0), 0)
            ])], sourceIds: [101, 102], referencedPresetKeys: [0]);
    }

    private static AudioMasterSettings DeviceProbeGain(bool limiter) =>
        new(-90f, AudioMasterSettings.LimiterCeilingV2,
            AudioMasterSettings.LimiterReleaseMillisecondsV2, limiterEnabled: limiter);

    [Fact, SupportedOSPlatform("windows")]
    public void MonitoringDeviceProbeOfflineLevel()
    {
        EnsureEnvironment();
        foreach (bool limiter in new[] { false, true })
        {
            var plan = MonitoringDevicePlan(SampleRate);
            CheckProbeLevel(plan, limiter);
            CheckProbeLevel(new MidiRenderPlan(48_000, 480_000, [new(0, [
                new(0, MidiMessage.ProgramChange(0, 0), 0),
                new(0, MidiMessage.NoteOn(0, 60, 100), 0),
                new(470_000, MidiMessage.NoteOff(0, 60, 0), 0)
            ])], sourceIds: [1]), limiter);
        }
    }

    [SupportedOSPlatform("windows")]
    private void CheckProbeLevel(MidiRenderPlan plan, bool limiter)
    {
        using var r = new BassMidiRenderer(plan, SoundFontPath, new(500, 256), DeviceProbeGain(limiter));
        float[] pcm = new float[2 * plan.TotalFrameCount];
        AdvanceDecoder(r, plan.TotalFrameCount, pcm);
        float peak = pcm.Max(s => Math.Abs(s));
        _stateOutput.WriteLine($"Frames={plan.TotalFrameCount} Limiter={limiter} Peak={peak:G9}");
        Assert.InRange(peak, 0, 0.0001f);
    }

    [RealtimeAudioFact, SupportedOSPlatform("windows")]
    [Trait("Category", "Interactive")]
    [Trait("Device", "RealtimeAudio")]
    public void MonitoringDeviceResumesAndDrainsWhenAlreadyRenderedToEnd()
    {
        InteractiveAudio.Require();
        EnsureEnvironment();
        string? worker = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER");
        if (string.IsNullOrEmpty(worker) || !File.Exists(worker))
            throw SkipException.ForSkip("Set MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER for monitoring.");
        using var host = new PersistentBassMidiAudioWorkerHost(Path.GetFullPath(worker),
            NativeAudioIntegrationEnvironment.RequireNativeDirectory(), SoundFontPath,
            TimeSpan.FromSeconds(30), allowManagedTestWorker: false);
        int rate = host.Probe(null, 50).ActualSampleRate;
        foreach (bool limiter in new[] { true, false })
        {
            var plan = MonitoringDevicePlan(rate);
            CheckProbeLevel(plan, limiter);
            var timeout = TimeSpan.FromSeconds(10);
            using var session = new PersistentBassMidiAudioWorkerSession(host, plan,
                SoundFontSetCacheIdentity, new BassMidiRendererSettings(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                DeviceProbeGain(limiter), 500, 50, null, timeout, audioCache: null,
                bufferingRecoverySpoolPath: null, bufferingRecoveryMemoryFrameCapacity: 0,
                playbackSpanCacheEnabled: false);
            foreach (int ms in new[] { 500, 1350, 3700 })
            {
                const int Source = 1;
                long target = (long)ms * rate / 1000;
                Assert.True(SpinWait.SpinUntil(() => session.Status.PositionFrame >= target
                    || session.Status.State == AudioWorkerState.Faulted, timeout));
                var before = session.Status;
                Assert.Equal(AudioWorkerState.Playing, before.State);
                if (ms == 3700) Assert.Equal(plan.TotalFrameCount, before.RenderPositionFrame);
                long start = Stopwatch.GetTimestamp();
                session.EnqueueMonitoringCommands([ms == 1350
                    ? MidiMonitoringCommand.EnableSource(Source) : MidiMonitoringCommand.DisableSource(Source)]);
                long cut = -1;
                double observed = -1;
                while (true)
                {
                    var status = session.Status;
                    Assert.InRange(status.PositionFrame, 0, plan.TotalFrameCount);
                    Assert.NotEqual(AudioWorkerState.Faulted, status.State);
                    var elapsed = Stopwatch.GetElapsedTime(start);
                    Assert.True(elapsed < timeout, $"Wait at {ms} ms; state={status.State}; {session.StandardError}");
                    if (status.State == AudioWorkerState.MonitoringRebuild && cut < 0)
                    {
                        cut = status.PositionFrame;
                        observed = elapsed.TotalMilliseconds;
                        Assert.Equal(cut, status.RenderPositionFrame);
                    }
                    if (cut >= 0 && status.State == AudioWorkerState.Playing && status.PositionFrame > cut)
                    {
                        _stateOutput.WriteLine($"Limiter={limiter} target={target} before={before.PositionFrame} "
                            + $"prepared={before.RenderPositionFrame} C={cut} resumed={status.PositionFrame} "
                            + $"observedMs={observed:F2} progressedMs={elapsed.TotalMilliseconds:F2}");
                        break;
                    }
                    Assert.NotEqual(AudioWorkerState.Completed, status.State);
                    Thread.Sleep(1);
                }
            }
            Assert.True(SpinWait.SpinUntil(() => session.Status.State is
                AudioWorkerState.Completed or AudioWorkerState.Faulted, timeout));
            session.Stop(flush: false, timeout);
            var final = session.Status;
            Assert.Equal(AudioWorkerState.Completed, final.State);
            Assert.Equal(plan.TotalFrameCount, final.PositionFrame);
            Assert.Equal(plan.TotalFrameCount, final.RenderPositionFrame);
            Assert.Equal(0, final.FaultCode);
            Assert.Equal(0, final.UnderrunCount);
            Assert.Equal(0, final.CallbackAllocatedBytes);
            Assert.Equal(0, final.RenderingAllocatedBytes);
        }
    }
}
