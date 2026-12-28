using Midora.AudioDevice;
using System.Runtime.InteropServices;

namespace Midora.Audio.Bass.Tests;

public sealed class AudioFrameRingBufferTests
{
    [Fact]
    public unsafe void PreservesFramesAcrossWrapWithoutAllocating()
    {
        AudioFormat format = new(48_000, 2, AudioSampleFormat.Float32);
        using AudioFrameRingBuffer ring = new(format, 16);
        float* source = stackalloc float[24 * 2];
        float* destination = stackalloc float[24 * 2];

        FillFrames(source, 12, 0);
        Assert.True(ring.TryWriteFrames(source, 12));
        AudioPullResult firstPull = ring.PullFrames(destination, 8);
        Assert.Equal(8, firstPull.FrameCount);

        FillFrames(source, 10, 100);
        Assert.True(ring.TryWriteFrames(source, 10));

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        AudioPullResult secondPull = ring.PullFrames(destination, 14);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.Equal(0, allocated);
        Assert.Equal(14, secondPull.FrameCount);
        for (int frame = 0; frame < 4; frame++)
        {
            Assert.Equal(8 + frame, destination[frame * 2]);
        }

        for (int frame = 0; frame < 10; frame++)
        {
            Assert.Equal(100 + frame, destination[(frame + 4) * 2]);
        }
    }

    [Fact]
    public unsafe void UnderrunOutputsSilenceWithoutAdvancingMusicalFrames()
    {
        using AudioFrameRingBuffer ring = new(
            new AudioFormat(48_000, 2, AudioSampleFormat.Float32),
            16);
        float* source = stackalloc float[4] { 0.25f, -0.25f, 0.5f, -0.5f };
        Assert.True(ring.TryWriteFrames(source, 2));
        float* destination = stackalloc float[8];
        for (int i = 0; i < 8; i++)
        {
            destination[i] = 1;
        }

        AudioPullResult result = ring.PullFrames(destination, 4);

        Assert.Equal(AudioPullStatus.Buffering, result.Status);
        Assert.Equal(0, result.FrameCount);
        Assert.Equal(1, ring.UnderrunCount);
        Assert.Equal(2, ring.AvailableFrameCount);
        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(0, destination[i]);
        }

        AudioPullResult stillLatched = ring.PullFrames(destination, 2);
        Assert.Equal(AudioPullStatus.Buffering, stillLatched.Status);
        Assert.Equal(0, stillLatched.FrameCount);
        Assert.Equal(2, ring.AvailableFrameCount);

        ring.ReleaseBuffering();
        AudioPullResult resumed = ring.PullFrames(destination, 2);
        Assert.Equal(AudioPullStatus.Continue, resumed.Status);
        Assert.Equal(2, resumed.FrameCount);
        Assert.Equal(0, ring.AvailableFrameCount);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(source[i], destination[i]);
        }
    }

    [Theory]
    [InlineData(960, 1056)]
    [InlineData(882, 970)]
    [InlineData(160, 176)]
    [InlineData(961, 961)]
    public unsafe void FullRingReaderSignalsEveryRefillWithoutAllocating(int capacity, int firstRequest)
    {
        var source = new CountingSource(1_000_000);
        using var ring = new AudioFrameRingBuffer(source.Format, capacity, firstRequest);
        using var worker = new AudioRenderAheadWorker(source, ring, Math.Min(256, capacity));
        float* samples = stackalloc float[capacity * 2];
        worker.Start();
        long read = 0;
        for (int i = 0; i < 128; i++)
        {
            Assert.True(SpinWait.SpinUntil(
                () => ring.AvailableFrameCount == capacity && ring.WaitingForSpace, TimeSpan.FromSeconds(3)));
            int take = (i % 4) switch
            {
                0 => capacity, 1 => Math.Min(capacity, 576), 2 => 1, _ => capacity / 2
            };
            long before = GC.GetAllocatedBytesForCurrentThread();
            AudioPullResult result = ring.PullFrames(samples, take);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.Equal(AudioPullStatus.Continue, result.Status);
            Assert.Equal(take, result.FrameCount);
            for (int j = 0; j < take; j++)
            {
                Assert.Equal(read + j, samples[j * 2]);
                Assert.Equal(-(read + j), samples[j * 2 + 1]);
            }
            read += take;
        }
        Assert.True(SpinWait.SpinUntil(() => ring.WaitingForSpace, TimeSpan.FromSeconds(3)));
        worker.Stop();
        Assert.True(worker.IsFinished);
        Assert.False(ring.WaitingForSpace);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
        Assert.Equal(0, ring.UnderrunCount);
        Assert.Equal(read, ring.ReadPositionFrame);
        Assert.Equal(capacity, ring.CapacityFrameCount);
    }

    [Fact]
    public unsafe void PartialBlockWaitRechecksOnUnderrunPauseAndStop()
    {
        var source = new CountingSource(10_000);
        using var ring = new AudioFrameRingBuffer(source.Format, 960);
        using var worker = new AudioRenderAheadWorker(source, ring, 256);
        float* samples = stackalloc float[960 * 2];
        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.WaitingForSpace, TimeSpan.FromSeconds(3)));
        Assert.Equal(768, ring.AvailableFrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(samples, 960).Status);
        Assert.True(SpinWait.SpinUntil(
            () => ring.WaitingForSpace && ring.AvailableFrameCount == 960, TimeSpan.FromSeconds(3)));
        Assert.Equal(0, ring.ReadPositionFrame);
        Assert.Equal(1, ring.UnderrunCount);
        Assert.Equal(960, ring.UnderrunRequestFrames);
        Assert.True(ring.IsBuffering);
        Assert.False(worker.TryPauseAtProducerFrontier(TimeSpan.FromSeconds(3), () => true));
        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(3));
        ring.ReleaseBuffering();
        Assert.Equal(960, ring.PullFrames(samples, 960).FrameCount);
        Assert.Equal(0, ring.AvailableFrameCount);
        for (int i = 0; i < 960; i++) Assert.Equal(i, samples[2 * i]);
        worker.ResumeFromProducerFrontier();
        Assert.True(SpinWait.SpinUntil(() => ring.WaitingForSpace, TimeSpan.FromSeconds(3)));
        worker.Stop();
        Assert.Equal(768, ring.AvailableFrameCount);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
        Assert.False(ring.ProducerFaulted);
    }

    [Fact]
    public void AProducerAlreadyAsleepCanObserveAFaultWithoutFurtherReaderNotifications()
    {
        var source = new CountingSource(50_000);
        using var ring = new AudioFrameRingBuffer(source.Format, 960, 1056);
        using var worker = new AudioRenderAheadWorker(source, ring, 256);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.WaitingForSpace, TimeSpan.FromSeconds(3)));
        ring.FaultProducer();
        Assert.True(SpinWait.SpinUntil(() => worker.IsFinished, TimeSpan.FromSeconds(3)));
        Assert.False(ring.WaitingForSpace);
        Assert.NotNull(worker.FaultDescription);
        Assert.Equal(960, ring.WritePositionFrame);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
    }

    [Fact]
    public unsafe void ReaderRacesFullRingRegistrationWithoutLosingFramesOrWakes()
    {
        const int blocks = 4096;
        const int size = 64;
        var source = new CountingSource(blocks * size);
        using var ring = new AudioFrameRingBuffer(source.Format, size, size);
        using var worker = new AudioRenderAheadWorker(source, ring, size);
        float* samples = stackalloc float[size * 2];
        worker.Start();
        var deadline = Environment.TickCount64 + 20_000;
        long allocated = 0;
        for (int i = 0; i < blocks; i++)
        {
            // Deliberately consume as soon as the cursor moves, including
            // before registration or before the OS wait has actually begun.
            while (ring.AvailableFrameCount != size)
            {
                if (Environment.TickCount64 > deadline || ring.ProducerFaulted) Assert.Fail("Refill stalled.");
                Thread.Yield();
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            AudioPullResult result = ring.PullFrames(samples, size);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(size, result.FrameCount);
            Assert.Equal(i * size, samples[0]);
            Assert.Equal(-((i + 1) * size - 1), samples[size * 2 - 1]);
        }
        Assert.True(SpinWait.SpinUntil(() => worker.IsFinished, TimeSpan.FromSeconds(3)));
        Assert.True(ring.ProducerCompleted);
        Assert.False(ring.ProducerFaulted);
        Assert.Equal(0, ring.UnderrunCount);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
        Assert.Equal(0, allocated);
        Assert.Equal(blocks * size, ring.ReadPositionFrame);
    }

    [Theory]
    [InlineData(960, 1056, 960)]
    [InlineData(960, 2400, 960)]
    [InlineData(882, 970, 882)]
    [InlineData(160, 176, 160)]
    [InlineData(961, 961, 961)]
    [InlineData(4800, 2400, 3600)]
    [InlineData(4800, 4096, 4096)]
    public unsafe void StartupFillsTheFirstDevicePullEvenWhenLastWriteIsShort(
        int capacity, int deviceFrames, int required)
    {
        var source = new CountingSource(capacity * 5);
        using var ring = new AudioFrameRingBuffer(source.Format, capacity, deviceFrames);
        using var worker = new AudioRenderAheadWorker(source, ring, Math.Min(256, capacity));
        Assert.Equal(capacity, ring.CapacityFrameCount);
        Assert.Equal(required, ring.PrefillFrameCount);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.AvailableFrameCount >= required, TimeSpan.FromSeconds(3)));
        float* output = stackalloc float[required * 2];
        var read = ring.PullFrames(output, required);
        Assert.Equal(required, read.FrameCount);
        Assert.Equal(0, ring.UnderrunCount);
        for (int i = 0; i < required; i++) Assert.Equal(i, output[2 * i]);
        worker.Stop();
        Assert.False(ring.ProducerFaulted);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(191)]
    [InlineData(769)]
    [InlineData(959)]
    public unsafe void DevicePrefillDoesNotPadShortSourcesOrWaitBeyondEof(int total)
    {
        var source = new CountingSource(total);
        using var ring = new AudioFrameRingBuffer(source.Format, 960, 2400);
        using var worker = new AudioRenderAheadWorker(source, ring, 256);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.ProducerCompleted, TimeSpan.FromSeconds(3)));
        float* output = stackalloc float[960 * 2];
        var result = ring.PullFrames(output, 960);
        Assert.Equal(AudioPullStatus.EndOfStream, result.Status);
        Assert.Equal(total, result.FrameCount);
        for (int i = 0; i < 960; i++) Assert.Equal(i < total ? i : 0, output[2 * i]);
        Assert.Equal(0, ring.UnderrunCount);
        worker.Stop();
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
    }

    [Fact]
    public unsafe void RenderAheadWorkerFinishesWithNoManagedAllocation()
    {
        const int totalFrames = 1_024;
        CountingSource source = new(totalFrames);
        using AudioFrameRingBuffer ring = new(source.Format, totalFrames);
        using AudioRenderAheadWorker worker = new(source, ring, 64);

        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => worker.IsFinished, TimeSpan.FromSeconds(5)));

        Assert.False(ring.ProducerFaulted);
        Assert.True(ring.ProducerCompleted);
        Assert.Equal(totalFrames, ring.AvailableFrameCount);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
    }

    [Fact]
    public void RenderAheadWorkerRetriesBufferingWithoutAdvancingOrAllocating()
    {
        BufferOnceSource source = new();
        using AudioFrameRingBuffer ring = new(source.Format, 64);
        using AudioRenderAheadWorker worker = new(source, ring, 64);

        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => worker.IsFinished, TimeSpan.FromSeconds(5)));

        Assert.Equal(2, source.PullCount);
        Assert.False(ring.ProducerFaulted);
        Assert.True(ring.ProducerCompleted);
        Assert.Equal(64, ring.AvailableFrameCount);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
    }

    [Fact]
    public void RenderAheadWorkerFaultsOnUnknownPullStatusWithoutAllocating()
    {
        UnknownStatusSource source = new();
        using AudioFrameRingBuffer ring = new(source.Format, 64);
        using AudioRenderAheadWorker worker = new(source, ring, 64);

        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => worker.IsFinished, TimeSpan.FromSeconds(5)));

        Assert.True(ring.ProducerFaulted);
        Assert.False(ring.ProducerCompleted);
        Assert.Equal(0, ring.AvailableFrameCount);
        Assert.Equal(0, worker.RenderingThreadAllocatedBytes);
    }

    [Fact]
    public unsafe void RecoverySourcePreparesCompleteSpanBeforeRingIsReleased()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"midora-recovery-source-{Guid.NewGuid():N}.spool");
        try
        {
            using (FileStream spool = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                spool.SetLength(32 * 2 * sizeof(float));
            }
            CountingSource source = new(64);
            using BufferingRecoveryRenderSource recovery = new(source, path, 16);
            using AudioFrameRingBuffer ring = new(source.Format, 16);
            float* work = stackalloc float[32 * 2];

            Assert.Equal(8, recovery.PullFrames(work, 8).FrameCount);
            Assert.True(ring.TryWriteFrames(work, 8));
            Assert.Equal(6, ring.PullFrames(work, 6).FrameCount);
            Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 4).Status);
            Assert.Equal(6, ring.ReadPositionFrame);
            Assert.Equal(8, source.Position);

            long before = GC.GetAllocatedBytesForCurrentThread();
            recovery.PrepareRecovery(ring, recoveryEndFrame: 20);
            AudioPullResult replay = recovery.PullFrames(work, 14);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.Equal(20, source.Position);
            Assert.False(recovery.IsReplaying);
            Assert.True(ring.IsBuffering);
            Assert.Equal(0, ring.AvailableFrameCount);
            Assert.Equal(14, replay.FrameCount);
            for (int frame = 0; frame < 14; frame++)
            {
                Assert.Equal(6 + frame, work[frame * 2]);
                Assert.Equal(-(6 + frame), work[(frame * 2) + 1]);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public unsafe void InMemoryRecoveryFallbackPreservesTheSameCompleteSpanSemantics()
    {
        CountingSource source = new(64);
        using BufferingRecoveryRenderSource recovery = new(
            source,
            capacityFrameCount: 32,
            workFrameCount: 16);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        float* work = stackalloc float[32 * 2];

        Assert.Equal(8, recovery.PullFrames(work, 8).FrameCount);
        Assert.True(ring.TryWriteFrames(work, 8));
        Assert.Equal(6, ring.PullFrames(work, 6).FrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 4).Status);

        long before = GC.GetAllocatedBytesForCurrentThread();
        recovery.PrepareRecovery(ring, recoveryEndFrame: 20);
        AudioPullResult replay = recovery.PullFrames(work, 14);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(14, replay.FrameCount);
        Assert.Equal(20, source.Position);
        for (int frame = 0; frame < 14; frame++)
        {
            Assert.Equal(6 + frame, work[frame * 2]);
            Assert.Equal(-(6 + frame), work[(frame * 2) + 1]);
        }
    }

    [Fact]
    public unsafe void RecoveryReplayPublishesItsPrefixWhenUnderlyingTailIsBuffering()
    {
        BufferOnThirdPullSource source = new(totalFrames: 64);
        using BufferingRecoveryRenderSource recovery = new(
            source,
            capacityFrameCount: 32,
            workFrameCount: 16);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        float* work = stackalloc float[32 * 2];

        Assert.Equal(8, recovery.PullFrames(work, 8).FrameCount);
        Assert.True(ring.TryWriteFrames(work, 8));
        Assert.Equal(6, ring.PullFrames(work, 6).FrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 4).Status);
        recovery.PrepareRecovery(ring, recoveryEndFrame: 20);

        AudioPullResult replay = recovery.PullFrames(work, 16);

        Assert.Equal(AudioPullStatus.Continue, replay.Status);
        Assert.Equal(14, replay.FrameCount);
        Assert.Equal(20, source.Position);
        for (int frame = 0; frame < replay.FrameCount; frame++)
        {
            Assert.Equal(6 + frame, work[frame * 2]);
            Assert.Equal(-(6 + frame), work[(frame * 2) + 1]);
        }

        AudioPullResult resumed = recovery.PullFrames(work, 4);
        Assert.Equal(AudioPullStatus.Continue, resumed.Status);
        Assert.Equal(4, resumed.FrameCount);
        Assert.Equal(24, source.Position);
        for (int frame = 0; frame < resumed.FrameCount; frame++)
        {
            Assert.Equal(20 + frame, work[frame * 2]);
            Assert.Equal(-(20 + frame), work[(frame * 2) + 1]);
        }
    }

    [Theory]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(40)]
    public unsafe void RelatchedReplayRetainsRingAndUnplayedFramesAndOnlyRendersMissingTail(int end)
    {
        CountingSource source = new(64);
        using BufferingRecoveryRenderSource recovery = new(source, 32, 16);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        float* work = stackalloc float[16 * 2];
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 4).Status);
        recovery.PrepareRecovery(ring, 32);
        Assert.Equal(16, recovery.PullFrames(work, 16).FrameCount);
        Assert.True(ring.TryWriteFrames(work, 16));
        ring.ReleaseBuffering();
        Assert.Equal(12, ring.PullFrames(work, 12).FrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 8).Status);
        Assert.True(recovery.IsReplaying);

        long before = GC.GetAllocatedBytesForCurrentThread();
        recovery.PrepareRecovery(ring, end);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(ring.IsBuffering);
        Assert.Equal(12, ring.ReadPositionFrame);
        Assert.Equal(Math.Max(32, end), source.Position);
        ring.ReleaseBuffering();
        for (int i = 12; i < 64; i++)
        {
            if (ring.AvailableFrameCount == 0)
            {
                AudioPullResult next = recovery.PullFrames(work, 13);
                Assert.True(next.FrameCount > 0);
                Assert.True(ring.TryWriteFrames(work, next.FrameCount));
            }
            Assert.Equal(1, ring.PullFrames(work, 1).FrameCount);
            Assert.Equal(i, work[0]);
            Assert.Equal(-i, work[1]);
        }
        Assert.False(recovery.IsReplaying);
        Assert.Equal(2, ring.UnderrunCount);
    }

    [Fact]
    public unsafe void MonitoringReplacementDiscardsPreparedRecoveryReplay()
    {
        CountingSource source = new(64);
        using BufferingRecoveryRenderSource recovery = new(
            source,
            capacityFrameCount: 32,
            workFrameCount: 16);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        float* work = stackalloc float[16 * 2];

        Assert.Equal(8, recovery.PullFrames(work, 8).FrameCount);
        Assert.True(ring.TryWriteFrames(work, 8));
        Assert.Equal(6, ring.PullFrames(work, 6).FrameCount);
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 4).Status);
        recovery.PrepareRecovery(ring, recoveryEndFrame: 20);
        Assert.True(recovery.IsReplaying);

        recovery.DiscardPreparedRecoveryForMonitoring();
        AudioPullResult result = recovery.PullFrames(work, 4);

        Assert.False(recovery.IsReplaying);
        Assert.Equal(AudioPullStatus.Continue, result.Status);
        Assert.Equal(4, result.FrameCount);
        Assert.Equal(24, source.Position);
        for (int frame = 0; frame < 4; frame++)
        {
            Assert.Equal(20 + frame, work[frame * 2]);
            Assert.Equal(-(20 + frame), work[(frame * 2) + 1]);
        }
    }

    [Fact]
    public unsafe void RecoveryPreparationCanBeCancelledWhileUnderlyingRemainsBuffering()
    {
        AlwaysBufferingSource source = new();
        using BufferingRecoveryRenderSource recovery = new(
            source,
            capacityFrameCount: 32,
            workFrameCount: 16);
        using AudioFrameRingBuffer ring = new(source.Format, 16);
        float* work = stackalloc float[8 * 2];
        Assert.Equal(AudioPullStatus.Buffering, ring.PullFrames(work, 8).Status);
        int checks = 0;

        bool prepared = recovery.TryPrepareRecovery(
            ring,
            recoveryEndFrame: 16,
            () => ++checks >= 3);

        Assert.False(prepared);
        Assert.False(recovery.IsReplaying);
        Assert.True(ring.IsBuffering);
        Assert.Equal(0, ring.ReadPositionFrame);
        Assert.Equal(0, ring.WritePositionFrame);
    }

    [Fact]
    public unsafe void RenderAheadWorkerPausesAtAStableProducerFrontierAndResumes()
    {
        CountingSource source = new(1_024);
        using AudioFrameRingBuffer ring = new(source.Format, 128);
        using AudioRenderAheadWorker worker = new(source, ring, 64);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.AvailableFrameCount == 128, TimeSpan.FromSeconds(5)));

        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
        long pausedPosition = source.Position;
        Thread.Sleep(20);

        Assert.True(worker.IsPaused);
        Assert.Equal(pausedPosition, source.Position);
        float* consumed = stackalloc float[64 * 2];
        Assert.Equal(64, ring.PullFrames(consumed, 64).FrameCount);
        Assert.Equal(pausedPosition, source.Position);

        worker.ResumeFromProducerFrontier();
        Assert.True(SpinWait.SpinUntil(() => source.Position > pausedPosition, TimeSpan.FromSeconds(5)));
        Assert.False(worker.IsPaused);
    }

    [Fact]
    public void RenderAheadWorkerRejectsInvalidOrRepeatedPauseTransitions()
    {
        CountingSource source = new(1_024);
        using AudioFrameRingBuffer ring = new(source.Format, 128);
        using AudioRenderAheadWorker worker = new(source, ring, 64);

        Assert.Throws<ArgumentOutOfRangeException>(() => worker.PauseAtProducerFrontier(TimeSpan.Zero));
        Assert.Throws<InvalidOperationException>(() => worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(1)));
        worker.Start();
        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
        Assert.Throws<InvalidOperationException>(() => worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(1)));
        worker.ResumeFromProducerFrontier();
        Assert.Throws<InvalidOperationException>(() => worker.ResumeFromProducerFrontier());
    }

    [Fact]
    public void RenderAheadPauseCanBeCancelledBeforeTheProducerFrontier()
    {
        CountingSource source = new(1_024);
        using AudioFrameRingBuffer ring = new(source.Format, 128);
        using AudioRenderAheadWorker worker = new(source, ring, 64);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(
            () => ring.AvailableFrameCount == ring.CapacityFrameCount,
            TimeSpan.FromSeconds(5)));

        Assert.False(worker.TryPauseAtProducerFrontier(
            TimeSpan.FromSeconds(5),
            static () => true));
        Assert.False(worker.IsPaused);

        unsafe
        {
            float* consumed = stackalloc float[64 * 2];
            Assert.Equal(64, ring.PullFrames(consumed, 64).FrameCount);
        }
        Assert.True(SpinWait.SpinUntil(
            () => source.Position > ring.CapacityFrameCount,
            TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public unsafe void RestartableRenderAheadWorkerRemainsPauseableAfterEndOfStream()
    {
        RestartableCountingSource source = new(totalFramesPerGeneration: 32);
        using AudioFrameRingBuffer ring = new(source.Format, 64);
        using AudioRenderAheadWorker worker = new(
            source,
            ring,
            32,
            allowRestartAfterEndOfStream: true);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(
            () => ring.ProducerCompleted,
            TimeSpan.FromSeconds(5)));
        Assert.False(worker.IsFinished);

        float* frames = stackalloc float[32 * 2];
        Assert.Equal(AudioPullStatus.EndOfStream, ring.PullFrames(frames, 32).Status);
        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
        source.BeginNextGeneration();
        Assert.True(worker.RestartCompletedProducerAtPausedFrontier());
        worker.ResumeFromProducerFrontier();

        Assert.True(SpinWait.SpinUntil(
            () => ring.ProducerCompleted,
            TimeSpan.FromSeconds(5)));
        Assert.Equal(AudioPullStatus.EndOfStream, ring.PullFrames(frames, 32).Status);
        Assert.Equal(2f, frames[0]);
        Assert.Equal(2f, frames[1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    [InlineData(32)]
    public unsafe void LatePreviewExtensionPreservesExactlyTheUnplayedPrefix(int alreadyRead)
    {
        var source = new RestartableCountingSource(32);
        using var ring = new AudioFrameRingBuffer(source.Format, 64);
        using var worker = new AudioRenderAheadWorker(source, ring, 32, allowRestartAfterEndOfStream: true);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(() => ring.ProducerCompleted, TimeSpan.FromSeconds(5)));
        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
        float* data = stackalloc float[128];
        if (alreadyRead > 0) Assert.Equal(alreadyRead, ring.PullFrames(data, alreadyRead).FrameCount);
        if (alreadyRead < 32)
            Assert.Throws<InvalidOperationException>(() => worker.RestartCompletedProducerAtPausedFrontier());
        Assert.Throws<InvalidOperationException>(() => worker.ReopenCompletedProducerAtPausedFrontier(33));
        Assert.True(ring.ProducerCompleted);
        source.BeginNextGeneration();
        Assert.True(worker.ReopenCompletedProducerAtPausedFrontier(32));
        Assert.False(worker.ReopenCompletedProducerAtPausedFrontier(32));
        Assert.False(ring.ProducerCompleted);
        worker.ResumeFromProducerFrontier();
        Assert.True(SpinWait.SpinUntil(() => ring.ProducerCompleted, TimeSpan.FromSeconds(5)));
        Assert.Equal(64, ring.WritePositionFrame);
        Assert.Equal(alreadyRead, ring.ReadPositionFrame);
        var result = ring.PullFrames(data, 64);
        Assert.Equal(AudioPullStatus.EndOfStream, result.Status);
        Assert.Equal(64 - alreadyRead, result.FrameCount);
        for (int i = 0; i < 128; i++)
            Assert.Equal((i / 2 + alreadyRead) switch { < 32 => 1f, < 64 => 2f, _ => 0f }, data[i]);
    }

    [Fact]
    public unsafe void RestartableProducerCanReplaceBufferedCompletedFutureAtConsumerFrontier()
    {
        RestartableCountingSource source = new(totalFramesPerGeneration: 64);
        using AudioFrameRingBuffer ring = new(source.Format, 64);
        using AudioRenderAheadWorker worker = new(
            source,
            ring,
            32,
            allowRestartAfterEndOfStream: true);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(
            () => ring.ProducerCompleted && ring.AvailableFrameCount == 64,
            TimeSpan.FromSeconds(5)));

        float* prefix = stackalloc float[16 * 2];
        Assert.Equal(16, ring.PullFrames(prefix, 16).FrameCount);
        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
        ring.BeginControlledBuffering();
        ring.DiscardBufferedFramesAtReadPosition();
        source.BeginNextGeneration();
        Assert.True(worker.RestartCompletedProducerAtPausedFrontier());
        worker.ResumeFromProducerFrontier();

        Assert.True(SpinWait.SpinUntil(
            () => ring.AvailableFrameCount == 64,
            TimeSpan.FromSeconds(5)));
        ring.ReleaseBuffering();
        float* replacement = stackalloc float[16 * 2];
        Assert.Equal(16, ring.PullFrames(replacement, 16).FrameCount);
        Assert.Equal(2f, replacement[0]);
        Assert.Equal(2f, replacement[1]);
        Assert.Equal(0, ring.UnderrunCount);
    }

    [Fact]
    public unsafe void DeviceBufferResetCanRewindRingToAudibleFrontierWithoutUnderrun()
    {
        using AudioFrameRingBuffer ring = new(
            new AudioFormat(48_000, 2, AudioSampleFormat.Float32),
            64);
        float* original = stackalloc float[32 * 2];
        FillFrames(original, 32, 1);
        Assert.True(ring.TryWriteFrames(original, 32));
        float* consumed = stackalloc float[16 * 2];
        Assert.Equal(16, ring.PullFrames(consumed, 16).FrameCount);

        ring.ResetAtFramePosition(8);

        Assert.Equal(8, ring.ReadPositionFrame);
        Assert.Equal(8, ring.WritePositionFrame);
        Assert.Equal(0, ring.AvailableFrameCount);
        Assert.False(ring.IsBuffering);
        Assert.False(ring.ProducerCompleted);
        Assert.Equal(0, ring.UnderrunCount);
    }

    [Fact]
    public unsafe void RestartableProducerCanDiscardAnActiveGenerationAtPausedFrontier()
    {
        RestartableCountingSource source = new(totalFramesPerGeneration: 256);
        using AudioFrameRingBuffer ring = new(source.Format, 64);
        using AudioRenderAheadWorker worker = new(
            source,
            ring,
            32,
            allowRestartAfterEndOfStream: true);
        worker.Start();
        Assert.True(SpinWait.SpinUntil(
            () => ring.AvailableFrameCount == 64,
            TimeSpan.FromSeconds(5)));

        worker.PauseAtProducerFrontier(TimeSpan.FromSeconds(5));
        ring.ResetAtFramePosition(0);
        source.BeginNextGeneration();
        worker.RestartGenerationAtPausedFrontier();
        worker.ResumeFromProducerFrontier();

        Assert.True(SpinWait.SpinUntil(
            () => ring.AvailableFrameCount == 64,
            TimeSpan.FromSeconds(5)));
        float* replacement = stackalloc float[16 * 2];
        Assert.Equal(16, ring.PullFrames(replacement, 16).FrameCount);
        Assert.Equal(2f, replacement[0]);
        Assert.Equal(2f, replacement[1]);
    }

    [Fact]
    public void RenderAheadWorkerRetainsTheSourceExceptionForFaultDiagnostics()
    {
        ThrowingSource source = new();
        using AudioFrameRingBuffer ring = new(source.Format, 64);
        using AudioRenderAheadWorker worker = new(source, ring, 32);

        worker.Start();

        Assert.True(SpinWait.SpinUntil(
            () => ring.ProducerFaulted,
            TimeSpan.FromSeconds(5)));
        Assert.Contains("diagnostic-source-failure", worker.FaultDescription);
    }

    private static unsafe void FillFrames(float* destination, int frameCount, int startValue)
    {
        for (int frame = 0; frame < frameCount; frame++)
        {
            destination[frame * 2] = startValue + frame;
            destination[(frame * 2) + 1] = -(startValue + frame);
        }
    }

    private sealed unsafe class CountingSource(long totalFrames) : IAudioRenderSource
    {
        private long _position;

        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);

        public long Position => Volatile.Read(ref _position);

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
        {
            int frames = (int)Math.Min(requestedFrameCount, totalFrames - _position);
            for (int frame = 0; frame < frames; frame++)
            {
                destination[frame * 2] = _position + frame;
                destination[(frame * 2) + 1] = -(_position + frame);
            }

            _position += frames;
            return _position == totalFrames
                ? AudioPullResult.EndOfStream(frames)
                : AudioPullResult.Continue(frames);
        }
    }

    private sealed unsafe class BufferOnceSource : IAudioRenderSource
    {
        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);
        public int PullCount { get; private set; }

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
        {
            PullCount++;
            if (PullCount == 1)
            {
                return AudioPullResult.Buffering();
            }

            NativeMemory.Clear(
                destination,
                checked((nuint)requestedFrameCount * (nuint)Format.BytesPerFrame));
            return AudioPullResult.EndOfStream(requestedFrameCount);
        }
    }

    private sealed unsafe class ThrowingSource : IAudioRenderSource
    {
        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount) =>
            throw new InvalidOperationException("diagnostic-source-failure");
    }

    private sealed unsafe class RestartableCountingSource(long totalFramesPerGeneration)
        : IAudioRenderSource
    {
        private long _position;
        private int _generation = 1;

        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);

        public void BeginNextGeneration()
        {
            _position = 0;
            _generation++;
        }

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
        {
            int frameCount = (int)Math.Min(
                requestedFrameCount,
                totalFramesPerGeneration - _position);
            for (int index = 0; index < frameCount * Format.ChannelCount; index++)
            {
                destination[index] = _generation;
            }
            _position += frameCount;
            return _position == totalFramesPerGeneration
                ? AudioPullResult.EndOfStream(frameCount)
                : AudioPullResult.Continue(frameCount);
        }
    }

    private sealed unsafe class BufferOnThirdPullSource(long totalFrames) : IAudioRenderSource
    {
        private long _position;
        private int _pullCount;

        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);

        public long Position => Volatile.Read(ref _position);

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
        {
            if (Interlocked.Increment(ref _pullCount) == 3)
            {
                return AudioPullResult.Buffering();
            }

            int frames = (int)Math.Min(requestedFrameCount, totalFrames - _position);
            for (int frame = 0; frame < frames; frame++)
            {
                destination[frame * 2] = _position + frame;
                destination[(frame * 2) + 1] = -(_position + frame);
            }

            _position += frames;
            return _position == totalFrames
                ? AudioPullResult.EndOfStream(frames)
                : AudioPullResult.Continue(frames);
        }
    }

    private sealed unsafe class UnknownStatusSource : IAudioRenderSource
    {
        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount) =>
            new(0, (AudioPullStatus)byte.MaxValue);
    }

    private sealed unsafe class AlwaysBufferingSource : IAudioRenderSource
    {
        public AudioFormat Format => new(48_000, 2, AudioSampleFormat.Float32);

        public AudioPullResult PullFrames(float* destination, int requestedFrameCount) =>
            AudioPullResult.Buffering();
    }
}
