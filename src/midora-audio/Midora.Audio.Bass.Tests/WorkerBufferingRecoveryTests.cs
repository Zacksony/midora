using Midora.AudioDevice;
using Midora.Midi;
using System.Runtime.Versioning;

namespace Midora.Audio.Bass.Tests;

[SupportedOSPlatform("windows")]
public sealed unsafe class WorkerBufferingRecoveryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuccessiveRecoveriesCanWrapExtendAndFinishWithoutLosingAFrame(bool disk)
    {
        string? path = disk ? Path.Combine(Path.GetTempPath(), $"midora-relatch-{Guid.NewGuid():N}.spool") : null;
        const int capacity = 79;
        try
        {
            if (path is not null)
            {
                using FileStream spool = new(path, FileMode.CreateNew);
                spool.SetLength(capacity * 2 * sizeof(float));
            }
            SequenceSource source = new(4301);
            Progress progress = new();
            using BufferingRecoveryRenderSource replay = path is null
                ? new(source, capacity, 16, progress.Report)
                : new(source, path, 16, progress.Report);
            using AudioFrameRingBuffer ring = new(source.Format, 32);
            float* frames = stackalloc float[32 * 2];
            int failures = 0;
            long previousEnd = 0;
            long read = 0;
            // Retain part of each ring. Both the spool and the device ring
            // wrap at different positions. Some new goals fall in the ring.
            while (read < source.Length)
            {
                int step = (int)Math.Min(source.Length - read, 12 + (failures % 17));
                if (ring.AvailableFrameCount < step)
                {
                    int requested = (int)Math.Min(source.Length - ring.WritePositionFrame, 32 - ring.AvailableFrameCount);
                    AudioPullResult filled = replay.PullFrames(frames, requested);
                    Assert.True(filled.IsValidForRequest(requested));
                    Assert.True(ring.TryWriteFrames(frames, filled.FrameCount));
                }
                Assert.Equal(step, ring.PullFrames(frames, step).FrameCount);
                VerifyFrames(frames, read, step);
                read += step;
                if (read == source.Length) break;
                Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 32).Status);
                long end = Math.Min(source.Length, (failures++ % 5) switch
                {
                    1 => read + 2,
                    2 => previousEnd,
                    _ => read + capacity
                });
                progress.Reset(read, end);
                long frontier = source.Position;
                long before = GC.GetAllocatedBytesForCurrentThread();
                replay.PrepareRecovery(ring, end);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.Equal(0, allocated);
                Assert.Equal(Math.Max(frontier, end), source.Position);
                Assert.Equal(end, progress.Last);
                Assert.Equal(read, ring.ReadPositionFrame);
                Assert.True(ring.IsBuffering);
                ring.ReleaseBuffering();
                if (end > previousEnd) previousEnd = end;
            }
            Assert.True(failures > 200);
            Assert.Equal(failures, ring.UnderrunCount);
            Assert.Equal(source.Length, ring.ReadPositionFrame);
            Assert.Equal(source.Length, source.Position);
            Assert.False(replay.IsReplaying);
            Assert.Equal(AudioPullStatus.EndOfStream, replay.PullFrames(frames, 1).Status);
        }
        finally
        {
            if (path != null) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(12)]
    public void CompletedRingSurvivesLateRecoveryRequest(long end)
    {
        SequenceSource source = new(12);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        using BufferingRecoveryRenderSource recovery = new(source, end, 16);
        float* frames = stackalloc float[16 * 2];
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 4).Status);
        Assert.Equal(AudioPullStatus.EndOfStream, recovery.PullFrames(frames, 16).Status);
        Assert.True(ring.TryWriteFrames(frames, 12));
        ring.CompleteProducer();
        recovery.PrepareRecovery(ring, end);
        Assert.False(recovery.IsReplaying);
        Assert.Equal(12, ring.AvailableFrameCount);
        ring.ReleaseBuffering();
        Assert.Equal(AudioPullResult.EndOfStream(12), ring.PullFrames(frames, 16));
        VerifyFrames(frames, 0, 12);
    }

    [Fact]
    public void RecoveryRejectsDiscontinuousRingAndInvalidTargets()
    {
        SequenceSource source = new(64);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        using BufferingRecoveryRenderSource recovery = new(source, 32, 16);
        float* frames = stackalloc float[16 * 2];
        Assert.Throws<InvalidOperationException>(() => recovery.PrepareRecovery(ring, 4));
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 4).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => recovery.PrepareRecovery(ring, 33));
        recovery.PrepareRecovery(ring, 32);
        Assert.Equal(16, recovery.PullFrames(frames, 16).FrameCount);
        // Simulate a lost producer block, not a legitimate relatch.
        Assert.Throws<InvalidDataException>(() => recovery.PrepareRecovery(ring, 16));
        Assert.True(ring.IsBuffering);
        Assert.Equal(0, ring.ReadPositionFrame);
        Assert.Equal(32, source.Position);
    }

    [Fact]
    public void StaleOrDuplicatedRequestCannotReleaseNewUnderrunAtSameFrame()
    {
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create($"Midora.Test.Buffer.{Guid.NewGuid():N}");
        using SharedAudioWorkerControl client = SharedAudioWorkerControl.Open(control.Name);
        SequenceSource source = new(1000);
        using AudioFrameRingBuffer ring = new(source.Format, 32);
        using BufferingRecoveryRenderSource replay = new(source, 100, 16, control.PublishBufferingRecoveryProgress);
        using AudioRenderAheadWorker producer = new(replay, ring, 16, allowRestartAfterEndOfStream: true);
        WorkerBufferingRecovery worker = new(control, ring, producer, replay, null, true);
        float* frames = stackalloc float[32 * 2];
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 32).Status);
        Assert.True(client.TryEnqueueBufferingRecovery(87, 1));
        Assert.True(control.TryDequeue(out var stale));
        ring.ResetAtFramePosition(0);
        replay.DiscardPreparedRecoveryForMonitoring();
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 32).Status);
        control.PublishRuntimeStatus(AudioWorkerState.Buffering, 0, 0, ring.UnderrunCount, 0, 0);
        Assert.Equal(2, ring.UnderrunCount);
        Assert.True(worker.TryRecover(stale, false));
        Assert.True(ring.IsBuffering);
        Assert.Equal(0, source.Position);
        Assert.True(client.TryEnqueueBufferingRecovery(95, client.ReadStatus().UnderrunCount));
        Assert.True(control.TryDequeue(out var active));
        Assert.Throws<InvalidDataException>(() => worker.TryRecover(active with { RecoveryUnderrunCount = 3 }, false));
        producer.Start();
        Assert.True(worker.TryRecover(active, false));
        Assert.False(ring.IsBuffering);
        Assert.Equal(95, client.ReadStatus().RenderPositionFrame);
        Assert.Equal(2, client.ReadStatus().UnderrunCount);
        Assert.True(worker.TryRecover(active, false));
        Assert.Equal(32, ring.PullFrames(frames, 32).FrameCount);
        VerifyFrames(frames, 0, 32);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatedRecoveryCanBeSupersededMidExtension(bool stop)
    {
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create($"Midora.Test.Buffer.{Guid.NewGuid():N}");
        using SharedAudioWorkerControl client = SharedAudioWorkerControl.Open(control.Name);
        SequenceSource source = new(1000);
        using AudioFrameRingBuffer ring = new(source.Format, 32);
        using BufferingRecoveryRenderSource replay = new(source, 112, 16, (start, prepared) =>
        {
            if (prepared != 112) return;
            if (stop) Assert.True(client.TryEnqueueStop(flush: false));
            else Assert.True(client.TryEnqueueMonitoringCommands([MidiMonitoringCommand.DisableSource(2)]));
        });
        float* frames = stackalloc float[32 * 2];
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 32).Status);
        replay.PrepareRecovery(ring, 96);
        ring.ReleaseBuffering();
        Assert.Equal(32, replay.PullFrames(frames, 32).FrameCount);
        Assert.True(ring.TryWriteFrames(frames, 32));
        Assert.Equal(24, ring.PullFrames(frames, 24).FrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 16).Status);
        using AudioRenderAheadWorker producer = new(replay, ring, 16, allowRestartAfterEndOfStream: true);
        WorkerBufferingRecovery worker = new(control, ring, producer, replay, null, true);
        producer.Start();
        Assert.True(client.TryEnqueueBufferingRecovery(128, 2));
        Assert.True(control.TryDequeue(out var request));
        Assert.False(worker.TryRecover(request, false));
        Assert.True(ring.IsBuffering);
        Assert.False(producer.IsPaused);
        Assert.Equal(24, ring.ReadPositionFrame);
        if (stop)
        {
            Assert.True(control.TryDequeuePendingStop(out bool flush));
            Assert.False(flush);
            return;
        }
        Assert.True(control.TryDequeue(out var next));
        Assert.Equal(AudioWorkerControlCommandKind.Monitoring, next.Kind);
        producer.PauseAtProducerFrontier(Timeout);
        ring.ResetAtFramePosition(24);
        replay.DiscardPreparedRecoveryForMonitoring();
        source.Reset(24, 10_000);
        producer.RestartGenerationAtPausedFrontier();
        producer.ResumeFromProducerFrontier();
        Assert.True(SpinWait.SpinUntil(() => ring.AvailableFrameCount >= 16, Timeout));
        Assert.Equal(16, ring.PullFrames(frames, 16).FrameCount);
        VerifyFrames(frames, 10_024, 16);
    }

    [Fact]
    public void MonitoringWithoutColdStartDoesNotAbandonTheLatchedInterval()
    {
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create($"Midora.Test.Buffer.{Guid.NewGuid():N}");
        using SharedAudioWorkerControl client = SharedAudioWorkerControl.Open(control.Name);
        SequenceSource source = new(256);
        using AudioFrameRingBuffer ring = new(source.Format, 32);
        using BufferingRecoveryRenderSource replay = new(source, 128, 16, control.PublishBufferingRecoveryProgress);
        using AudioRenderAheadWorker producer = new(replay, ring, 16, allowRestartAfterEndOfStream: true);
        WorkerBufferingRecovery recovery = new(control, ring, producer, replay, null, monitoringReplacesFuture: false);
        float* frames = stackalloc float[32 * 2];
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 32).Status);
        control.PublishRuntimeStatus(AudioWorkerState.Buffering, 0, 0, ring.UnderrunCount, 0, 0);
        Assert.True(client.TryEnqueueBufferingRecovery(82, 1));
        Assert.True(client.TryEnqueueMonitoringCommands([MidiMonitoringCommand.DisableSource(0)]));
        Assert.True(control.TryDequeue(out var request));
        producer.Start();
        Assert.True(recovery.TryRecover(request, false));
        Assert.False(ring.IsBuffering);
        Assert.Equal(82, client.ReadStatus().RenderPositionFrame);
        Assert.True(control.TryDequeue(out var monitoring));
        Assert.Equal(AudioWorkerControlCommandKind.Monitoring, monitoring.Kind);
        Assert.Equal(32, ring.PullFrames(frames, 32).FrameCount);
        VerifyFrames(frames, 0, 32);
    }

    [Theory]
    [InlineData("controls")]
    [InlineData("controls-during")]
    [InlineData("notes")]
    [InlineData("notes-during")]
    [InlineData("stop")]
    public void RecoveryOnlyYieldsToMonitoringThatActuallyReplacesTheFuture(string action)
    {
        if (!OperatingSystem.IsWindows()) return;
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        MidiRenderPlan plan = new(48_000, 1_000,
            [new MidiPortRenderPlan(0,
            [
                new(0, MidiMessage.ControlChange(0, 11, 48), 0),
                new(200, MidiMessage.NoteOn(0, 60, 110), 1),
                new(700, MidiMessage.NoteOff(0, 60, 0), 1)
            ])], sourceIds: [1, 2]);
        using var renderer = new BassMidiRenderer(plan,
            NativeAudioIntegrationEnvironment.RequireSoundFontPath(), new(128, 256), AudioMasterSettings.LimiterV2);
        using var control = SharedAudioWorkerControl.Create($"Midora.Test.Buffer.{Guid.NewGuid():N}");
        using var client = SharedAudioWorkerControl.Open(control.Name);
        var source = new SequenceSource(1_000);
        using var ring = new AudioFrameRingBuffer(source.Format, 32);
        float* frames = stackalloc float[64];
        bool delayed = action.EndsWith("-during", StringComparison.Ordinal);
        bool notes = action.StartsWith("notes", StringComparison.Ordinal);
        void Queue()
        {
            Assert.True(client.TryEnqueueMonitoringCommands([MidiMonitoringCommand.DisableSource(0)]));
            if (notes) Assert.True(client.TryEnqueueMonitoringCommands([MidiMonitoringCommand.DisableSource(1)]));
            if (action == "stop") Assert.True(client.TryEnqueueStop(false));
        }
        bool queued = false;
        using var replay = new BufferingRecoveryRenderSource(source, 128, 16, (start, prepared) =>
        {
            if (delayed && !queued && prepared >= 48)
            {
                queued = true;
                Queue();
            }
        });
        using var producer = new AudioRenderAheadWorker(replay, ring, 16, allowRestartAfterEndOfStream: true);
        WorkerBufferingRecovery recovery = new(control, ring, producer, replay, null, true, renderer);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 32).Status);
        Assert.True(client.TryEnqueueBufferingRecovery(120, 1));
        Assert.True(control.TryDequeue(out var request));
        if (!delayed) Queue();
        producer.Start();
        bool recovered = recovery.TryRecover(request, false);
        Assert.Equal(delayed, queued);
        Assert.Equal(!notes && action != "stop", recovered);
        Assert.Equal(!recovered, ring.IsBuffering);
        if (recovered)
        {
            Assert.Equal(32, ring.PullFrames(frames, 32).FrameCount);
            VerifyFrames(frames, 0, 32);
        }
        if (action == "stop")
        {
            Assert.True(control.TryDequeuePendingStop(out bool flush));
            Assert.False(flush);
            return;
        }
        var commands = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        Assert.True(control.TryDequeuePlaybackCommand(commands, out _, out int count));
        Assert.Equal(notes ? 2 : 1, count);
        Assert.Equal(!recovered, renderer.RequiresMonitoringReplacement(commands.AsSpan(0, count)));
    }

    [Fact]
    public void LargeVariableCallbackCanRelatchAtTheSameFrameBeforePlaybackContinues()
    {
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create($"Midora.Test.Buffer.{Guid.NewGuid():N}");
        using SharedAudioWorkerControl client = SharedAudioWorkerControl.Open(control.Name);
        SequenceSource source = new(512);
        using AudioFrameRingBuffer ring = new(source.Format, 29);
        using BufferingRecoveryRenderSource replay = new(source, 123, 16, control.PublishBufferingRecoveryProgress);
        using AudioRenderAheadWorker producer = new(replay, ring, 16, allowRestartAfterEndOfStream: true);
        WorkerBufferingRecovery recovery = new(control, ring, producer, replay, null, true);
        float* frames = stackalloc float[48 * 2];
        producer.Start();
        ReadOnlySpan<int> requests = [48, 33, 47, 32];
        long sequence = 0;
        foreach (int request in requests)
        {
            Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, request).Status);
            Assert.Equal(++sequence, ring.UnderrunCount);
            Assert.Equal(0, ring.ReadPositionFrame);
            Assert.Equal(request, ring.UnderrunRequestFrames);
            Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 7).Status);
            control.PublishRuntimeStatus(AudioWorkerState.Buffering, 0, ring.WritePositionFrame, sequence, 0, 0);
            Assert.True(client.TryEnqueueBufferingRecovery(101, sequence));
            Assert.True(control.TryDequeue(out var command));
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool recovered = recovery.TryRecover(command, false);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(recovered);
            Assert.Equal(0, allocated);
            Assert.Equal(0, ring.UnderrunRequestFrames);
            Assert.False(ring.IsBuffering);
            Assert.Equal(29, ring.AvailableFrameCount);
            Assert.Equal(101, source.Position);
        }
        Assert.Equal(29, ring.PullFrames(frames, 29).FrameCount);
        VerifyFrames(frames, 0, 29);
        producer.Stop();
        Assert.Equal(0, producer.RenderingThreadAllocatedBytes);
    }

    [Fact]
    public void UnalignedSmallRingSupportsStartupAndRecoveryPrefillLargerThanOneWorkBlock()
    {
        SequenceSource source = new(500);
        using AudioFrameRingBuffer ring = new(source.Format, 29);
        using AudioRenderAheadWorker producer = new(source, ring, 16);
        producer.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.AvailableFrameCount >= 29 * 3 / 4, Timeout));
        float* frames = stackalloc float[29 * 2];
        producer.PauseAtProducerFrontier(Timeout);
        Assert.Equal(25, ring.PullFrames(frames, 25).FrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(frames, 29).Status);
        Assert.Equal(29, ring.UnderrunRequestFrames);
        producer.ResumeFromProducerFrontier();
        Assert.True(SpinWait.SpinUntil(() => ring.AvailableFrameCount == 29, Timeout));
        ring.ReleaseBuffering();
        Assert.Equal(29, ring.PullFrames(frames, 29).FrameCount);
        VerifyFrames(frames, 25, 29);
        producer.Stop();
        Assert.Equal(0, producer.RenderingThreadAllocatedBytes);
    }

    private static void VerifyFrames(float* samples, long start, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(start + i, samples[i * 2]);
            Assert.Equal(-(start + i), samples[i * 2 + 1]);
        }
    }

    private sealed class Progress
    {
        private long _start;
        private long _end;
        public long Last { get; private set; }

        public void Reset(long start, long end)
        {
            _start = Last = start;
            _end = end;
        }

        public void Report(long start, long prepared)
        {
            if (start != _start || prepared < Last || prepared > _end)
                throw new InvalidOperationException("Recovery progress left its requested interval.");
            Last = prepared;
        }
    }

    private sealed class SequenceSource(long length) : IAudioRenderSource
    {
        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);
        public long Length { get; } = length;
        public long Position { get; private set; }
        private int _offset;

        public void Reset(long position, int offset)
        {
            Position = position;
            _offset = offset;
        }

        public AudioPullResult PullFrames(float* samples, int requestedFrameCount)
        {
            int count = (int)Math.Min(requestedFrameCount, Length - Position);
            for (int i = 0; i < count; i++)
            {
                samples[2 * i] = _offset + Position + i;
                samples[2 * i + 1] = -samples[2 * i];
            }
            Position += count;
            return Position == Length ? AudioPullResult.EndOfStream(count) : AudioPullResult.Continue(count);
        }
    }
}
