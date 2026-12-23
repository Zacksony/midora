using static Sample;
using static AudioRef;
using Midora.AudioDevice;

// A callback contract simulator: no clock, hardware, sleep, or production change.
// Drive the real PCM ring by frame counts, not sample amplitude.
static unsafe class SimulatedEndpoint
{
    static readonly int[] Requests = [1, 257, 480, 960, 2400, 4096];
    public static void Run()
    {
        Libraries.Load(false);
        foreach (int hz in new[] { 8000, 44100, 48000, 48001, 96000, 192000 })
        {
            foreach (int frames in new[] { 0, 1, 24, 8195 })
            {
                // Natural silence followed by a nonzero marker in the last valid frame.
                var pcm = new float[2 * frames];
                if (frames > 0) { pcm[^2] = 0.25f; pcm[^1] = -0.5f; }
                Probe($"marker-{frames}", hz, pcm);
            }
            foreach (var spec in Spec.All.Where(x => x.Tag is "odd" or "silent" or "tempo"))
            {
                using var p = spec.Build();
                using var s = Session(p, false);
                var result = s.CompileForPlayback(spec.Start, spec.End);
                Require(result.IsConsumable, "Cannot render reference");
                var plan = MidiRenderPlanAdapter.CreateRealtime(result, hz);
                Require(plan.TotalFrameCount == spec.Expected(hz), "Unexpected sample conversion " + hz + "/" + spec.Tag);
                var pcm = Render(plan, 257);
                Require(pcm.All(float.IsFinite) && pcm.Any(x => x != 0) &&
                    MemoryMarshal.AsBytes(pcm.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(Render(plan, 1301).AsSpan())),
                    "Non-finite, silent or block-dependent PCM");
                Probe(spec.Tag, hz, pcm);
            }
        }
    }

    static void Probe(string tag, int hz, float[] pcm)
    {
        SessionId = $"simulated-{tag}-{hz}";
        int frames = pcm.Length / 2;
        string reference = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(MemoryMarshal.AsBytes(pcm.AsSpan())));
        foreach (int size in Requests)
            foreach (bool stall in new[] { false, true })
            {
                using var ring = new AudioFrameRingBuffer(new(hz, 2, AudioSampleFormat.Float32), Math.Max(16, 2 * size + 1));
                var outBuffer = new float[2 * size + 2];
                int delivered = 0, callbacks = 0, pad = 0, first = -1, submitted = 0;
                long alloc = 0;
                fixed (float* src = pcm, dst = outBuffer)
                {
                    do
                    {
                        // Hold back the final chunk on one pass, even if it is a partial callback.
                        int remaining = frames - delivered;
                        int requested = Math.Min(remaining, size);
                        if (stall && remaining <= size)
                        {
                            for (int i = 0; i < 2; i++)
                            {
                                outBuffer.AsSpan().Fill(float.NaN);
                                long before = GC.GetAllocatedBytesForCurrentThread();
                                var idle = ring.PullFrames(dst, size);
                                alloc += GC.GetAllocatedBytesForCurrentThread() - before;
                                Require(idle.Status == AudioPullStatus.Buffering && idle.FrameCount == 0 &&
                                    ring.ReadPositionFrame == delivered && ring.UnderrunCount == 1 &&
                                    outBuffer.AsSpan(0, 2 * size).IndexOfAnyExcept(0f) < 0 && float.IsNaN(outBuffer[^2]), "Stall advanced clock or damaged padding");
                            }
                        }
                        if (requested > 0) Require(ring.TryWriteFrames(src + 2 * delivered, requested), "Write failed");
                        if (requested == remaining) ring.CompleteProducer();
                        if (ring.IsBuffering) ring.ReleaseBuffering();
                        outBuffer.AsSpan().Fill(float.NaN);
                        long bytes = GC.GetAllocatedBytesForCurrentThread();
                        var result = ring.PullFrames(dst, size);
                        alloc += GC.GetAllocatedBytesForCurrentThread() - bytes;
                        Require(result.FrameCount == requested &&
                            result.Status == (remaining <= size ? AudioPullStatus.EndOfStream : AudioPullStatus.Continue) &&
                            outBuffer.AsSpan(0, 2 * requested).SequenceEqual(pcm.AsSpan(2 * delivered, 2 * requested)) &&
                            outBuffer.AsSpan(2 * requested, 2 * (size - requested)).IndexOfAnyExcept(0f) < 0 &&
                            float.IsNaN(outBuffer[^2]) && float.IsNaN(outBuffer[^1]), "Wrong callback bytes");
                        submitted += size;
                        pad += size - requested;
                        delivered += requested;
                        callbacks++;
                        if (remaining <= size) { first = delivered - requested; break; }
                    } while (delivered < frames);
                }
                Require(delivered == frames && ring.ReadPositionFrame == frames && ring.WritePositionFrame == frames &&
                    alloc == 0 && submitted == frames + pad && first >= 0 && ring.UnderrunCount == (stall ? 1 : 0), "Simulated delivery failed");
                Log(new { test = "sim", tag, hz, size, frames, delivered, submitted, first, pad, callbacks, stall, ring.UnderrunCount, alloc, reference });
            }
    }
}
