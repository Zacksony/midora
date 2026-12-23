using Midora.AudioDevice;
using static Sample;
using static AudioRef;
sealed unsafe class CheckSource : IAudioRenderSource
{
    public readonly AudioFrameRingBuffer Ring;
    readonly float[] reference;
    public AudioFormat Format => Ring.Format;
    public long Total, Corrupt, Short, Longest, Calls, Silent, Tail, AtLastBoundary, MaxTicks;
    public bool Finished;
    public CheckSource(AudioFrameRingBuffer ring, float[] source) { Ring = ring; reference = source; }
    public AudioPullResult PullFrames(float* data, int requested)
    {
        long clock = Stopwatch.GetTimestamp();
        var result = Ring.PullFrames(data, requested);
        if (result.Status == AudioPullStatus.Buffering)
        {
            Silent += requested;
            return result;
        }
        if (result.FrameCount == 0) return result;
        ++Calls;
        if (requested > Longest) Longest = requested;
        if (result.FrameCount != requested) { if (result.Status != AudioPullStatus.EndOfStream) Short++; else Tail = requested - result.FrameCount; }
        long frames = Total;
        int period = reference.Length / 2;
        for (int i = 0; i < result.FrameCount;)
        {
            int phase = (int)(frames % period), count = Math.Min(period - phase, result.FrameCount - i);
            if (!MemoryMarshal.AsBytes(reference.AsSpan(phase * 2, count * 2)).SequenceEqual(new ReadOnlySpan<byte>(data + i * 2, count * 8))) Corrupt++;
            frames += count; i += count;
            if (i < result.FrameCount) AtLastBoundary++;
        }
        Volatile.Write(ref Total, frames);
        long dt = Stopwatch.GetTimestamp() - clock;
        MaxTicks = Math.Max(dt, MaxTicks);
        if (result.Status == AudioPullStatus.EndOfStream) Volatile.Write(ref Finished, true);
        return result;
    }
    public static void Live(Spec spec, MidiRenderPlan plan, string kind, int rounds, bool induce)
    {
        InteractiveAudio.Require();
        var pcm = Render(plan, 257, -90);
        using var keep = Renderer(plan, -90);
        var t0 = Now;
        using var c = new Cycle(kind, plan, rounds, -90);
        var ring = c.Ring;
        var probe = new CheckSource(ring, pcm);
        c.Fill(); double first = Ms(t0);
        using var device = Libraries.Open(probe);
        long baseBytes = GC.GetAllocatedBytesForCurrentThread();
        double begin = Now;
        device.Start();
        double maxFill = 0; bool induced = false; long at = -1, resume = -1, rec = 0;
        while (!Volatile.Read(ref probe.Finished))
        {
            if (Now - begin > 60000 + 1000 * c.Total / 48000 || device.DeviceLost || device.CallbackFaulted) throw new Exception("lost");
            if (!induced && induce && volRead() > c.Total / 3) { induced = true; Thread.Sleep(160); }
            var time = Now;
            if (ring.IsBuffering && at < 0) at = ring.ReadPositionFrame;
            c.Fill(); maxFill = Math.Max(Now - time, maxFill);
            if (ring.IsBuffering && (ring.AvailableFrameCount >= ring.PrefillFrameCount || ring.ProducerCompleted))
            {
                resume = ring.ReadPositionFrame;
                ring.ReleaseBuffering(); rec++;
            }
            Thread.Sleep(1);
        }
        double wall = Ms(begin);
        Thread.Sleep(100);
        device.Stop(true);
        long alloc = GC.GetAllocatedBytesForCurrentThread() - baseBytes;
        Log(new
        {
            test = "continuous",
            spec.Tag,
            kind,
            rounds,
            first,
            wall,
            expected = c.Total,
            period = c.Length,
            c.Setups,
            c.SetupAlloc,
            c.MaxSetup,
            maxFill,
            ring.UnderrunCount,
            probe.Total,
            probe.Corrupt,
            probe.Silent,
            probe.Calls,
            probe.Longest,
            probe.AtLastBoundary,
            probe.Tail,
            probe.Short,
            probe.MaxTicks,
            maxUs = probe.MaxTicks * 1e6 / Stopwatch.Frequency,
            device.ConsumedFrameCount,
            device.CallbackCount,
            device.CallbackAllocatedBytes,
            device.ActualBufferFrameCount,
            device.LastCallbackFrameCount,
            alloc,
            induced,
            at,
            resume,
            rec
        });
        Require(device.CallbackAllocatedBytes == 0 && probe.Corrupt == 0 && probe.Short == 0 && probe.Total == c.Total, "Continuous source corrupted");
        if (induce) Require(induced && rec == 1 && at == resume && ring.UnderrunCount == 1 && probe.Silent > 0, "Expected a deliberate pause without frame loss");
        else CheckHealth(ring.UnderrunCount == 0 && probe.Silent == 0, spec.Tag, "Unexpected underrun on prototype");
        long volRead() => Volatile.Read(ref probe.Total);
    }
}
