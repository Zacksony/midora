using Midora.AudioDevice.BassWasapi.Internals;

namespace Midora.AudioDevice.BassWasapi.Tests;

public sealed unsafe class OutputDrainTests
{
    private static readonly AudioFormat Format = new(48_000, 2, AudioSampleFormat.Float32);

    [Theory]
    [InlineData(0, 480)]
    [InlineData(1, 960)]
    [InlineData(24, 480)]
    [InlineData(479, 480)]
    [InlineData(480, 480)]
    [InlineData(481, 480)]
    [InlineData(4_097, 257)]
    public void CountOnlyValidContentThroughTheExactLastFrame(int frames, int request)
    {
        using var ring = new AudioFrameRingBuffer(Format, Math.Max(16, frames));
        var timeline = new OutputSubmissionTimeline();
        timeline.Enable();
        float* samples = stackalloc float[2 * Math.Max(frames, request)];
        // Entirely silent except the very last sample. The callback must
        // neither infer a length from the signal nor repeat the last frame.
        new Span<float>(samples, 2 * Math.Max(frames, request)).Clear();
        if (frames != 0) samples[2 * frames - 1] = 0.75f;
        Assert.True(ring.TryWriteFrames(samples, frames));
        ring.CompleteProducer();
        int blocks = (frames + request - 1) / request;
        for (int block = 0; block < blocks + 4; ++block)
        {
            new Span<float>(samples, request * 2).Fill(float.NaN);
            Assert.True(timeline.Fill(ring, samples, request));
            for (int i = 0; i < request * 2; ++i)
                Assert.Equal(2 * request * block + i == 2 * frames - 1 ? 0.75f : 0f, samples[i]);
        }
        int physical = (blocks + 4) * request;
        var last = timeline.Snapshot((uint)(physical - frames) * 8);
        Assert.Equal(physical, last.Submitted);
        Assert.Equal(frames, last.LastContentEnd);
        Assert.Equal(frames, last.Content);
        Assert.Equal(frames, ring.ReadPositionFrame);
        Assert.True(last.Drained);
        if (frames > 0)
            Assert.False(timeline.Snapshot((uint)(physical - frames + 1) * 8).Drained);
    }

    [Fact]
    public void RingCanBeEmptyBeforeTheLast480FramesAreSubmitted()
    {
        using var ring = new AudioFrameRingBuffer(Format, 960);
        var t = new OutputSubmissionTimeline();
        t.Enable();
        float* data = stackalloc float[1920];
        Assert.True(ring.TryWriteFrames(data, 960));
        ring.CompleteProducer();
        Assert.True(t.Fill(ring, data, 480));
        AudioPullResult pull = ring.PullFrames(data, 480);
        Assert.Equal(480, pull.FrameCount);
        Assert.True(ring.ProducerCompleted && ring.AvailableFrameCount == 0);
        Assert.Equal(480, t.Consumed);
        OutputDrain drain = default;
        // An incoherent snapshot cannot grant completion. Real ReadProgress
        // excludes this window via the device lock.
        Assert.Throws<InvalidDataException>(() =>
            drain.Observe(960, 960, t.Snapshot(0), 48000, 2400, 480, 1));
        t.Append(480, 480);
        Assert.False(drain.Observe(960, 960, t.Snapshot(480 * 8), 48000, 2400, 480, 2));
        t.Append(480, 0);
        Assert.False(drain.Observe(960, 960, t.Snapshot(481 * 8), 48000, 2400, 480, 11));
        Assert.True(drain.Observe(960, 960, t.Snapshot(480 * 8), 48000, 2400, 480, 12));
    }

    [Fact]
    public void IncludeEarlierWaitSilenceButNotTerminalPadding()
    {
        var timeline = new OutputSubmissionTimeline();
        timeline.Append(480, 480);
        timeline.Append(960, 0);
        timeline.Append(480, 24);
        for (int i = 0; i < 5000; i++) timeline.Append(480, 0);
        OutputProgress p = timeline.Snapshot(4096 * 8);
        Assert.Equal(1464, p.LastContentEnd);
        Assert.Equal(504, p.Content);
        Assert.Equal(480, timeline.ResolveContent(1440));
        Assert.Equal(481, timeline.ResolveContent(1441));
        Assert.Equal(504, timeline.ResolveContent(1464));
        Assert.True(p.Drained);
    }

    [Fact]
    public void ADelayed960FrameCallbackCannotAdvanceAStoppedOrRewoundGeneration()
    {
        using var ring = new AudioFrameRingBuffer(Format, 3840);
        float* data = stackalloc float[2 * 3840];
        var timeline = new OutputSubmissionTimeline();
        Assert.True(ring.TryWriteFrames(data, 3840));
        timeline.Enable();
        Assert.True(timeline.Fill(ring, data, 960));
        Assert.True(timeline.Fill(ring, data, 960));
        long restart = timeline.ResolveContent(timeline.Snapshot(480 * 8).Presented);
        Assert.Equal(1440, restart);
        timeline.Disable();
        timeline.Reset(restart);
        // Before the renderer pauses, a stale callback would have 1,920
        // old frames to read. Then the ring jumps back to the new origin.
        new Span<float>(data, 1920).Fill(1);
        Assert.True(timeline.Fill(ring, data, 960));
        Assert.True(new Span<float>(data, 1920).IndexOfAnyExcept(0f) < 0);
        Assert.Equal(1920, ring.ReadPositionFrame);
        Assert.Equal(1440, timeline.Consumed);
        ring.ResetAtFramePosition(restart);
        Assert.True(ring.TryWriteFrames(data, 2400));
        ring.CompleteProducer();
        Assert.True(timeline.Fill(ring, data, 960));
        Assert.Equal(new OutputProgress(0, 0, 1440, 0, 1440), timeline.Snapshot(0));
        timeline.Enable();
        for (int i = 1; i <= 4; ++i)
        {
            Assert.True(timeline.Fill(ring, data, 960));
            Assert.Equal(Math.Min(3840, 1440 + 960 * i), timeline.Consumed);
            Assert.Equal(ring.ReadPositionFrame, timeline.Consumed);
        }
        Assert.Equal(new OutputProgress(3840, 2400, 3840, 0, 1440), timeline.Snapshot(0));
    }

    [Fact]
    public void RejectMismatchedRingGenerationRatherThanClippingItToTheEnd()
    {
        using var ring = new AudioFrameRingBuffer(Format, 960);
        float* data = stackalloc float[1920];
        var timeline = new OutputSubmissionTimeline();
        timeline.Reset(960);
        timeline.Enable();
        new Span<float>(data, 1920).Fill(1);
        Assert.True(ring.TryWriteFrames(data, 960));
        ring.CompleteProducer();
        Assert.False(timeline.Fill(ring, data, 960));
        Assert.Equal(new OutputProgress(0, 0, 960, 0, 960), timeline.Snapshot(0));
        Assert.True(new Span<float>(data, 1920).IndexOfAnyExcept(0f) < 0);
    }

    [Theory]
    [InlineData(8000, 40, 1)]
    [InlineData(44100, 2205, 257)]
    [InlineData(48000, 9600, 480)]
    [InlineData(48001, 2401, 960)]
    [InlineData(96000, 19200, 2400)]
    [InlineData(192000, 9600, 4096)]
    public void TailUnderrunWaitsForRecoveryAndTheFinalPartialBlock(int rate, int queue, int request)
    {
        var format = Format with { SampleRate = rate };
        using var ring = new AudioFrameRingBuffer(format, Math.Max(16, request * 2 + 1));
        var t = new OutputSubmissionTimeline();
        t.Enable();
        float* data = stackalloc float[request * 4 + 2];
        for (int i = 0; i <= request; i++)
        {
            data[2 * i] = i + 1;
            data[2 * i + 1] = -(i + 1);
        }
        Assert.True(ring.TryWriteFrames(data, request));
        Assert.True(t.Fill(ring, data, request));
        for (int i = 0; i < request; i++)
            Assert.Equal(i + 1, data[2 * i]);
        Assert.True(t.Fill(ring, data, request));
        Assert.True(ring.IsBuffering);
        Assert.Equal(1, ring.UnderrunCount);
        Assert.True(ring.TryWriteFrames(data + 2 * request, 1));
        ring.CompleteProducer();
        Assert.True(t.Fill(ring, data, request));
        Assert.Equal(request, t.Consumed);
        Assert.Equal(request, t.Snapshot(0).LastContentEnd);
        ring.ReleaseBuffering();
        Assert.True(t.Fill(ring, data, request));
        Assert.Equal(request + 1, data[0]);
        Assert.Equal(-(request + 1), data[1]);
        Assert.True(new Span<float>(data + 2, request * 2 - 2).IndexOfAnyExcept(0f) < 0);
        long end = request * 3L + 1;
        OutputDrain drain = default;
        for (int i = 0; i < queue + 2; i++)
        {
            OutputProgress p = t.Snapshot((uint)queue * 8);
            Assert.Equal(end, p.LastContentEnd);
            bool expected = p.Submitted >= end + queue;
            Assert.Equal(expected, drain.Observe(request + 1, request + 1, p, rate, (uint)queue, request, i));
            if (expected) return;
            Assert.True(t.Fill(ring, data, request));
        }
        Assert.Fail("Endpoint failed to reach the last sample.");
    }

    [Fact]
    public void TimeoutCanOnlyRejectNeverProveCompletion()
    {
        OutputDrain drain = default;
        Assert.False(drain.Observe(96, 120, null, 48000, 2400, 480, 1));
        Assert.False(drain.Observe(97, 120, null, 48000, 2400, 480, 901));
        Assert.Throws<TimeoutException>(() => drain.Observe(97, 120, null, 48000, 2400, 480, 1901));
        drain = default;
        var stuck = new OutputProgress(480, 120, 120, 500);
        Assert.False(drain.Observe(120, 120, stuck, 48000, 2400, 480, 1));
        // More padding callbacks and an equally growing queue do not advance presentation.
        Assert.Throws<TimeoutException>(() => drain.Observe(120, 120,
            stuck with { Submitted = 5280, Queued = 5300 }, 48000, 2400, 480, 1001));
        drain = default;
        for (var i = 0; i <= 4; i++)
            Assert.False(drain.Observe(120, 120, stuck with { Queued = 500 - i }, 48000, 2400, 480, 1 + i * 500));
        Assert.Throws<TimeoutException>(() => drain.Observe(120, 120,
            stuck with { Queued = 495 }, 48000, 2400, 480, 2501));
        Assert.Equal(2, new OutputDrainException("read failed").FaultCode);
        Assert.Equal(3, new OutputDrainException("lost progress", new TimeoutException()).FaultCode);
    }

    [Fact]
    public void InvalidEvidenceCannotPassEvenIfTheDriverHasNoDataLeft()
    {
        var t = new OutputSubmissionTimeline();
        Assert.Throws<InvalidDataException>(() => t.Snapshot(7));
        Assert.Throws<InvalidDataException>(() => t.Snapshot(uint.MaxValue));
        OutputDrain drain = default;
        Assert.False(drain.Observe(3, 4, null, 48000, 2400, 480, 1));
        Assert.Throws<InvalidDataException>(() => drain.Observe(2, 4, null, 48000, 2400, 480, 2));
        Assert.False(drain.Observe(4, 4, new(20, 4, 4, 21), 48000, 2400, 480, 3));
        OutputProgress[] invalid =
        [
            new(20, 4, 5, 0), new(20, 5, 4, 0), new(3, 4, 4, 0), new(20, 4, 4, -1),
            new(19, 4, 4, 0), new(20, 4, 4, 0, 1), new(20, 0, 4, 0, 4)
        ];
        foreach (OutputProgress p in invalid)
            Assert.Throws<InvalidDataException>(() => drain.Observe(4, 4, p, 48000, 2400, 480, 4));
    }

    [Fact]
    public void OnlyAZeroLengthSuffixMayHaveNoMarker()
    {
        OutputDrain drain = default;
        Assert.Throws<InvalidDataException>(() =>
            drain.Observe(25, 25, new(480, 0, 25, 0), 48000, 2400, 480, 1));
        Assert.Throws<InvalidDataException>(() =>
            drain.Observe(25, 25, new(480, 1, 25, 0, 23), 48000, 2400, 480, 1));
        var t = new OutputSubmissionTimeline();
        t.Reset(25);
        t.Append(480, 0);
        Assert.True(drain.Observe(25, 25, t.Snapshot(600 * 8), 48000, 2400, 480, 1));
    }

    [Fact]
    public void QueueAndRewindMatchAnIndependentPerFrameReferenceAcrossGenerations()
    {
        var random = new Random(24597);
        var t = new OutputSubmissionTimeline();
        long origin = 0;
        for (int epoch = 0; epoch < 120; epoch++)
        {
            t.Reset(origin);
            var prefix = new List<long> { origin };
            int end = 0;
            for (int b = 0; b < 50; ++b)
            {
                int n = random.Next(1, 80);
                int valid = b % 4 == 0 ? 0 : random.Next(n + 1);
                if (valid > 0) end = prefix.Count - 1 + valid;
                t.Append(n, valid);
                for (int i = 0; i < n; i++) prefix.Add(prefix[^1] + (i < valid ? 1 : 0));
            }
            for (int queued = 0; queued < prefix.Count + 20; ++queued)
            {
                var p = t.Snapshot(checked((uint)queued * 8));
                int frontier = Math.Max(0, prefix.Count - 1 - queued);
                Assert.Equal(prefix[frontier], t.ResolveContent(p.Presented));
                Assert.Equal(end <= frontier, p.Drained);
            }
            origin = prefix[random.Next(prefix.Count)];
        }
    }

    [Fact]
    public void WrappedHistoryNeverInventsARewindPosition()
    {
        var t = new OutputSubmissionTimeline();
        t.Reset(300);
        for (int i = 0; i < 5000; i++) t.Append(480, 480);
        Assert.Equal(300, t.ResolveContent(-10));
        Assert.Throws<InvalidDataException>(() => t.ResolveContent(1));
        Assert.Equal(2_399_999 + 300, t.ResolveContent(2_399_999));
    }

    [Fact]
    public void CallbackAndDrainObservationDoNotAllocate()
    {
        using var ring = new AudioFrameRingBuffer(Format, 480);
        float* data = stackalloc float[960];
        var t = new OutputSubmissionTimeline();
        t.Enable();
        Assert.True(ring.TryWriteFrames(data, 24));
        ring.CompleteProducer();
        long start = 0;
        for (int i = 0; i < 20_000; i++)
        {
            if (i == 1_000) start = GC.GetAllocatedBytesForCurrentThread();
            if (!t.Fill(ring, data, 480)) Assert.Fail("Unexpected callback failure.");
            OutputDrain drain = default;
            if (!drain.Observe(24, 24, t.Snapshot(0), 48000, 2400, 480, i))
                Assert.Fail("Unexpected tail.");
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, allocated);
    }
}
