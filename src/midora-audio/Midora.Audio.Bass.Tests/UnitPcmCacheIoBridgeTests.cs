using Midora.AudioDevice;
using Midora.Midi;

namespace Midora.Audio.Bass.Tests;

public sealed class UnitPcmCacheIoBridgeTests
{
    [Fact]
    public unsafe void RepeatedSeekToIdenticalOffsetCannotBeLostAfterConsumingData()
    {
        const int frames = 65_536;
        using var file = new TemporaryFile(SequencePayload(frames));
        var plan = CreateSingleFragmentPlan(frames, cacheHit: true);
        using var reader = new UnitPcmCacheIoBridge(file.Path, plan);
        var fragment = plan.UnitFragments[0];
        float* output = stackalloc float[257 * 2];
        foreach (int start in new[] { 31_200, 31_200, 31_200, 0, 0, 16_380, frames - 257, 8_000, 0 })
        {
            Assert.True(SpinWait.SpinUntil(() => reader.IsReadReady(fragment, start, 257),
                TimeSpan.FromSeconds(3)), $"Seek to {start} lost.");
            Assert.True(reader.TryReadFrames(fragment, start, output, 257));
            Assert.Equal((float)start, output[0]);
            Assert.Equal(-(float)(start + 256), output[513]);
        }
        Assert.False(reader.ReadFaulted);
    }

    [Fact]
    public unsafe void EmptyRingAndRepositionCannotInvalidateAReadyPairOfParallelHits()
    {
        const int frames = 1_048_576;
        byte[] payload = SequencePayload(frames);
        using var file = new TemporaryFile([.. payload, .. payload]);
        MidiSegmentRenderPlan[] segments =
        [
            new(1, 3, 0, 0, frames, new string('a', 64), new string('c', 64), 0, true),
            new(2, 4, 1, 0, frames, new string('b', 64), new string('d', 64), payload.Length, true)
        ];
        MidiRenderPlan plan = new(48_000, frames,
            [new MidiPortRenderPlan(0, [new(0, MidiMessage.ProgramChange(0, 0), 0),
                new(0, MidiMessage.ProgramChange(1, 0), 1)])], [1, 2], segments: segments);
        using var bridge = new SegmentPcmCacheIoBridge(file.Path, null, plan);
        float* output = stackalloc float[512];
        TestReadPair(bridge, segments, output, 0, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        TestReadPair(bridge, segments, output, 1, frames);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        // A second reposition may race the first request. Only the final
        // demand is consumed, and a fully ready pair is stable until copied.
        _ = bridge.IsReadReady(segments[0], 222, 64);
        _ = bridge.IsReadReady(segments[1], 333, 64);
        TestReadPair(bridge, segments, output, 16_372, 65_539);
        Assert.False(bridge.ReadFaulted);
    }

    private static unsafe void TestReadPair(SegmentPcmCacheIoBridge bridge,
        MidiSegmentRenderPlan[] segments, float* output, int start, int end)
    {
        for (int pos = start; pos < end;)
        {
            int n = Math.Min(256, end - pos);
            long deadline = Environment.TickCount64 + 5_000;
            while (!(bridge.IsReadReady(segments[0], pos, n) & bridge.IsReadReady(segments[1], pos, n)))
            {
                if (bridge.ReadFaulted || Environment.TickCount64 >= deadline)
                    throw new TimeoutException($"No progress at {pos}.", bridge.ReadFault);
                Thread.Yield();
            }
            foreach (var segment in segments)
            {
                if (!bridge.TryReadFrames(segment, pos, output, n))
                    throw new InvalidOperationException($"Lost ready source {segment.SourceIndex} at {pos}.");
                for (int i = 0; i < n; i++)
                {
                    if (output[2 * i] != pos + i || output[2 * i + 1] != -(pos + i))
                        throw new InvalidOperationException($"Incorrect sample at {pos + i}.");
                }
            }
            pos += n;
        }
    }

    private static byte[] SequencePayload(int frames)
    {
        float[] samples = new float[2 * frames];
        for (int i = 0; i < frames; i++)
        {
            samples[2 * i] = i;
            samples[2 * i + 1] = -i;
        }
        return AudioPcmCachePayload.Encode(new(48_000, 2, AudioSampleFormat.Float32), samples);
    }

    [Fact]
    public unsafe void ReadAheadSwitchesSequentialFragmentsWithoutRenderThreadFileIoOrAllocation()
    {
        AudioFormat format = new(48_000, 2, AudioSampleFormat.Float32);
        float[] firstSamples = [1, -1, 2, -2, 3, -3, 4, -4];
        float[] secondSamples = [5, -5, 6, -6, 7, -7, 8, -8];
        byte[] firstPayload = AudioPcmCachePayload.Encode(format, firstSamples);
        byte[] secondPayload = AudioPcmCachePayload.Encode(format, secondSamples);
        using TemporaryFile file = new(firstPayload.Concat(secondPayload).ToArray());
        MidiRenderPlan plan = CreateTwoFragmentPlan(
            firstPayload.LongLength,
            cacheHit: true);
        using UnitPcmCacheIoBridge bridge = new(file.Path, plan);
        float* output = stackalloc float[16];
        MidiUnitFragmentRenderPlan first = plan.UnitFragments[0];
        MidiUnitFragmentRenderPlan second = plan.UnitFragments[1];

        WaitUntilReady(bridge, first, globalFrame: 0, frameCount: 4);
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool firstRead = bridge.TryReadFrames(first, 0, output, 4);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        bool secondRead = bridge.TryReadFrames(second, 4, output + 8, 4);

        Assert.True(firstRead);
        Assert.True(secondRead);
        Assert.Equal(0, allocated);
        Assert.Equal(
            firstSamples.Concat(secondSamples).ToArray(),
            new ReadOnlySpan<float>(output, 16).ToArray());
        Assert.False(bridge.ReadFaulted);
    }

    [Fact]
    public unsafe void DemandReadAheadHandlesDenseTinyFragmentSequenceWithoutBoundaryStalls()
    {
        const int fragmentCount = 512;
        AudioFormat format = new(48_000, 2, AudioSampleFormat.Float32);
        List<byte> stagedPayload = [];
        MidiUnitFragmentRenderPlan[] fragments = new MidiUnitFragmentRenderPlan[fragmentCount];
        for (int index = 0; index < fragmentCount; index++)
        {
            long payloadOffset = stagedPayload.Count;
            stagedPayload.AddRange(AudioPcmCachePayload.Encode(
                format,
                [index, -index]));
            fragments[index] = CreateFragment(
                start: index,
                end: index + 1,
                instanceId: 1_000 + index,
                subVoiceId: 2_000 + index,
                payloadOffset,
                cacheHit: true);
        }
        MidiPortRenderPlan port = new(0,
        [
            new ScheduledMidiMessage(0, MidiMessage.NoteOn(0, 60, 100), 0),
            new ScheduledMidiMessage(fragmentCount, MidiMessage.NoteOff(0, 60, 0), 0)
        ]);
        MidiRenderPlan plan = new(
            48_000,
            fragmentCount,
            [port],
            [101],
            [],
            fragments);
        using TemporaryFile file = new(stagedPayload.ToArray());
        using UnitPcmCacheIoBridge bridge = new(file.Path, plan);
        float* output = stackalloc float[fragmentCount * 2];

        bool allReady = true;
        for (int index = 0; index < fragmentCount; index++)
        {
            WaitUntilReady(
                bridge,
                fragments[index],
                globalFrame: index,
                frameCount: 1);
            bool read = false;
            for (int attempt = 0; attempt < 100_000 && !read; attempt++)
            {
                read = bridge.TryReadFrames(
                    fragments[index],
                    index,
                    output + (index * 2),
                    1);
                if (!read)
                {
                    Thread.Yield();
                }
            }
            allReady &= read;
        }

        Assert.True(allReady);
        for (int index = 0; index < fragmentCount; index++)
        {
            Assert.Equal(index, output[index * 2]);
            Assert.Equal(-index, output[(index * 2) + 1]);
        }
        Assert.False(bridge.ReadFaulted);
    }

    [Fact]
    public unsafe void BoundedWriterDrainsAcrossQueueWrapWithoutProducerAllocation()
    {
        const int frameCount = 5_000;
        AudioFormat format = new(48_000, 2, AudioSampleFormat.Float32);
        byte[] payload = AudioPcmCachePayload.Encode(format, new float[frameCount * 2]);
        using TemporaryFile file = new(payload);
        MidiRenderPlan plan = CreateSingleFragmentPlan(frameCount, cacheHit: false);
        using UnitPcmCacheIoBridge bridge = new(file.Path, plan);
        MidiUnitFragmentRenderPlan fragment = plan.UnitFragments[0];
        float* sample = stackalloc float[2];

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool everyWriteWasReady = true;
        bool everyWriteWasQueued = true;
        for (int frame = 0; frame < frameCount; frame++)
        {
            sample[0] = frame;
            sample[1] = -frame;
            everyWriteWasReady &= bridge.CanWriteFrames(fragment, frame, 1);
            everyWriteWasQueued &= bridge.TryQueueWrite(
                fragment,
                frame,
                sample,
                1);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        bridge.CompleteWritesAndWait();

        Assert.True(everyWriteWasReady);
        Assert.True(everyWriteWasQueued);
        Assert.Equal(0, allocated);
        Assert.False(bridge.WriteFaulted);
        byte[] written = new byte[payload.Length];
        using (FileStream reader = new(
            file.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite))
        {
            reader.ReadExactly(written);
        }
        float[] samples = new float[frameCount * 2];
        Buffer.BlockCopy(
            written,
            AudioPcmCachePayload.HeaderByteCount,
            samples,
            0,
            samples.Length * sizeof(float));
        Assert.Equal(0f, samples[0]);
        Assert.Equal(1_234f, samples[1_234 * 2]);
        Assert.Equal(-1_234f, samples[(1_234 * 2) + 1]);
        Assert.Equal(4_999f, samples[^2]);
        Assert.Equal(-4_999f, samples[^1]);
    }

    [Fact]
    public unsafe void BoundedWriterCrossesSequentialMissFragmentsWithoutReadinessStall()
    {
        AudioFormat format = new(48_000, 2, AudioSampleFormat.Float32);
        byte[] firstPayload = AudioPcmCachePayload.Encode(format, new float[8]);
        byte[] secondPayload = AudioPcmCachePayload.Encode(format, new float[8]);
        using TemporaryFile file = new(firstPayload.Concat(secondPayload).ToArray());
        MidiRenderPlan plan = CreateTwoFragmentPlan(
            firstPayload.LongLength,
            cacheHit: false);
        using UnitPcmCacheIoBridge bridge = new(file.Path, plan);
        float* samples = stackalloc float[16]
        {
            1, -1, 2, -2, 3, -3, 4, -4,
            5, -5, 6, -6, 7, -7, 8, -8
        };
        MidiUnitFragmentRenderPlan first = plan.UnitFragments[0];
        MidiUnitFragmentRenderPlan second = plan.UnitFragments[1];

        Assert.True(bridge.CanWriteFrames(first, 0, 4));
        Assert.True(bridge.TryQueueWrite(first, 0, samples, 4));
        Assert.True(bridge.CanWriteFrames(second, 4, 4));
        Assert.True(bridge.TryQueueWrite(second, 4, samples + 8, 4));
        bridge.CompleteWritesAndWait();

        byte[] written = new byte[firstPayload.Length + secondPayload.Length];
        using (FileStream reader = new(
            file.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite))
        {
            reader.ReadExactly(written);
        }
        float[] firstWritten = new float[8];
        float[] secondWritten = new float[8];
        Buffer.BlockCopy(
            written,
            AudioPcmCachePayload.HeaderByteCount,
            firstWritten,
            0,
            firstWritten.Length * sizeof(float));
        Buffer.BlockCopy(
            written,
            checked((int)(firstPayload.LongLength + AudioPcmCachePayload.HeaderByteCount)),
            secondWritten,
            0,
            secondWritten.Length * sizeof(float));
        Assert.Equal(new float[] { 1, -1, 2, -2, 3, -3, 4, -4 }, firstWritten);
        Assert.Equal(new float[] { 5, -5, 6, -6, 7, -7, 8, -8 }, secondWritten);
        Assert.False(bridge.WriteFaulted);
    }

    private static void WaitUntilReady(
        UnitPcmCacheIoBridge bridge,
        MidiUnitFragmentRenderPlan fragment,
        long globalFrame,
        int frameCount)
    {
        for (int attempt = 0; attempt < 100_000; attempt++)
        {
            if (bridge.IsReadReady(fragment, globalFrame, frameCount))
            {
                return;
            }
            Thread.Yield();
        }
        throw new TimeoutException("The Unit PCM read-ahead test did not become ready.");
    }

    private static MidiRenderPlan CreateTwoFragmentPlan(long secondPayloadOffset, bool cacheHit)
    {
        MidiUnitFragmentRenderPlan first = CreateFragment(
            start: 0,
            end: 4,
            instanceId: 201,
            subVoiceId: 301,
            payloadOffset: 0,
            cacheHit);
        MidiUnitFragmentRenderPlan second = CreateFragment(
            start: 4,
            end: 8,
            instanceId: 202,
            subVoiceId: 302,
            payloadOffset: secondPayloadOffset,
            cacheHit);
        MidiPortRenderPlan port = new(0,
        [
            new ScheduledMidiMessage(0, MidiMessage.NoteOn(0, 60, 100), 0),
            new ScheduledMidiMessage(8, MidiMessage.NoteOff(0, 60, 0), 0)
        ]);
        return new MidiRenderPlan(48_000, 8, [port], [101], [], [first, second]);
    }

    private static MidiRenderPlan CreateSingleFragmentPlan(long frameCount, bool cacheHit)
    {
        MidiUnitFragmentRenderPlan fragment = CreateFragment(
            0,
            frameCount,
            201,
            301,
            0,
            cacheHit);
        MidiPortRenderPlan port = new(0,
            [new ScheduledMidiMessage(0, MidiMessage.NoteOn(0, 60, 100), 0)]);
        return new MidiRenderPlan(48_000, frameCount, [port], [101], [], [fragment]);
    }

    private static MidiUnitFragmentRenderPlan CreateFragment(
        long start,
        long end,
        long instanceId,
        long subVoiceId,
        long payloadOffset,
        bool cacheHit) => new(
            canonicalZeroBasedPortNumber: 0,
            canonicalZeroBasedChannelNumber: 0,
            trackId: 101,
            segmentId: 102,
            eventInstrumentId: 103,
            instanceGroupId: instanceId,
            subVoiceId,
            sourceIndex: 0,
            startFrame: start,
            endFrame: end,
            semanticFingerprint: new string('a', 64),
            [new ScheduledMidiMessage(start, MidiMessage.NoteOn(0, 60, 100), 0)],
            pcmCacheKey: new string('b', 64),
            pcmCachePayloadOffset: payloadOffset,
            pcmCacheHit: cacheHit);

    private sealed class TemporaryFile : IDisposable
    {
        public TemporaryFile(byte[] bytes)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"midora-unit-io-{Guid.NewGuid():N}.bin");
            File.WriteAllBytes(Path, bytes);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }
}
