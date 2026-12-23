using static Sample;
using static AudioRef;
using Midora.AudioDevice;
// Bounded reference experiments only. The streaming branch deliberately measures
// the cost of rebuilding a renderer. It is NOT a realtime implementation.
sealed unsafe class Cycle : IDisposable
{
    public const int Prefix = 4096;
    public const int LimitFrames = 48000;
    public const int Budget = 4800;
    public readonly AudioFrameRingBuffer Ring;
    public readonly string Kind;
    public readonly MidiRenderPlan Plan;
    readonly float[]? cache;
    readonly float[] prefix = new float[Prefix * 2];
    readonly float[] work = new float[256 * 2];
    public readonly long Length;
    public readonly long Total;
    readonly float gain;
    long produced;
    BassMidiRenderer? renderer;
    int primed;
    int phase;
    public int Setups;
    public double MaxSetup, TotalSetup;
    public long SetupAlloc;
    public Cycle(string kind, MidiRenderPlan plan, int rounds, float db)
    {
        if (plan.TotalFrameCount < 1 || rounds < 1) throw new ArgumentOutOfRangeException();
        Kind = kind; Plan = plan; gain = db;
        Length = plan.TotalFrameCount; Total = checked(Length * rounds);
        if (kind == "short")
        {
            if (Length > LimitFrames) throw new ArgumentOutOfRangeException("cache bound");
            cache = Render(plan, 256, gain);
        }
        Ring = new(new(plan.SampleRate, 2, AudioSampleFormat.Float32), Budget);
    }
    void Prepare()
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = Now;
        if (renderer != null) throw new Exception("leaked renderer");
        renderer = Renderer(Plan, gain);
        primed = (int)Math.Min(Length, Prefix);
        fixed (float* p = prefix)
        {
            var x = renderer.PullFrames(p, primed);
            if (x.FrameCount != primed || x.Status == AudioPullStatus.Fault) throw new Exception("prefix");
        }
        ++Setups;
        SetupAlloc += GC.GetAllocatedBytesForCurrentThread() - allocated;
        TotalSetup += Now - start; MaxSetup = Math.Max(MaxSetup, Now - start);
    }
    public void Fill()
    {
        fixed (float* buffer = work)
            while (produced < Total && Ring.FreeFrameCount > 0)
            {
                int take = (int)Math.Min(Math.Min(256, Ring.FreeFrameCount), Total - produced);
                int filled = 0;
                while (filled < take)
                {
                    int part = (int)Math.Min(take - filled, Length - phase);
                    if (cache != null) cache.AsSpan(2 * phase, 2 * part).CopyTo(work.AsSpan(2 * filled, 2 * part));
                    else
                    {
                        if (renderer == null) Prepare();
                        if (phase < primed)
                        {
                            part = Math.Min(part, primed - phase);
                            prefix.AsSpan(phase * 2, part * 2).CopyTo(work.AsSpan(2 * filled, 2 * part));
                        }
                        else
                        {
                            var a = renderer!.PullFrames(buffer + 2 * filled, part);
                            if (a.FrameCount != part || a.Status == AudioPullStatus.Fault) throw new Exception("stream");
                        }
                    }
                    filled += part; phase += part;
                    if (phase == Length)
                    {
                        phase = 0;
                        renderer?.Dispose(); renderer = null; primed = 0;
                    }
                }
                if (!Ring.TryWriteFrames(buffer, filled)) throw new Exception("overrun");
                produced += filled;
                if (produced == Total) { Ring.CompleteProducer(); break; }
                if (cache == null && phase == 0 && Ring.AvailableFrameCount > Budget / 2) Prepare();
            }
    }
    public void Dispose() { renderer?.Dispose(); Ring.Dispose(); }
    public static void Offline(Spec spec, MidiRenderPlan plan, float[] reference, string kind, int rounds)
    {
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        var t0 = Now; using var c = new Cycle(kind, plan, rounds, -0.1f);
        var ring = c.Ring;
        int[] blocks = [1, 2, 3, 7, 37, 113, 257, 480, 511, 479, 1024, 2048, 3037];
        var scratch = new float[2 * 4096];
        int requests = 0; long output = 0;
        int split = 0; int mismatch = 0; long firstBad = -1; long pullAlloc = 0;
        fixed (float* p = scratch)
            while (output < c.Total)
            {
                c.Fill();
                int n = Math.Min((int)(c.Total - output), blocks[requests++ % blocks.Length]);
                long before = GC.GetAllocatedBytesForCurrentThread();
                var a = ring.PullFrames(p, n);
                pullAlloc += GC.GetAllocatedBytesForCurrentThread() - before;
                if (a.FrameCount != n || a.Status is AudioPullStatus.Buffering or AudioPullStatus.Fault) throw new Exception("invalid");
                int i = 0;
                while (i < n)
                {
                    int phase = (int)(output % c.Length);
                    int part = Math.Min(n - i, (int)c.Length - phase);
                    if (!MemoryMarshal.AsBytes(scratch.AsSpan(i * 2, part * 2)).SequenceEqual(MemoryMarshal.AsBytes(reference.AsSpan(phase * 2, part * 2))))
                    {
                        mismatch++; if (firstBad < 0) firstBad = output;
                    }
                    i += part; output += part;
                    if (i < n) split++;
                }
            }
        var ms = Ms(t0);
        using var self = Process.GetCurrentProcess();
        var privateMem = self.PrivateMemorySize64;
        Log(new
        {
            test = "offline",
            spec.Tag,
            kind,
            rounds,
            c.Length,
            output,
            requests,
            split,
            ms,
            privateMem,
            alloc = GC.GetAllocatedBytesForCurrentThread() - alloc,
            pullAlloc,
            c.Setups,
            c.TotalSetup,
            c.MaxSetup,
            c.SetupAlloc,
            mismatch,
            firstBad,
            ring.UnderrunCount,
            ring.ReadPositionFrame,
            ring.WritePositionFrame,
            ring.ProducerCompleted
        });
        Require(output == c.Total && pullAlloc == 0 && mismatch == 0 && ring.UnderrunCount == 0 &&
            ring.ReadPositionFrame == output && ring.WritePositionFrame == output && ring.ProducerCompleted, "Broken offline wrap");
    }
}
