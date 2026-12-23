using Midora.AudioDevice;
using static Sample;
using static AudioRef;
static unsafe class Epoch
{
    public static void Run(MidiRenderPlan plan)
    {
        // Offline barriers only: output stopped and writer quiescent before dropping queued future PCM.
        var pm = Render(plan, 257);
        int round = pm.Length / 2;
        var silent = new float[pm.Length];
        int drops = 0, checks = 0, barriers = 0, cross = 0, waits = 0;
        using var ring = new AudioFrameRingBuffer(new(48000, 2, AudioSampleFormat.Float32), 4800);
        float[] data = new float[9600], read = new float[9600];
        int revision = 0;
        bool Try(int ticket, int pos, float[] pcm)
        {
            if (ticket != revision) { drops++; return false; }
            for (int i = 0; i < 4800; i++) pcm.AsSpan(((i + pos) % round) * 2, 2).CopyTo(data.AsSpan(i * 2, 2));
            fixed (float* p = data) return ring.TryWriteFrames(p, 4800);
        }
        Random rng = new(571971);
        for (int k = 0; k < 1024; k++)
        {
            ++barriers;
            long baseFrame = k * 831L;
            ring.ResetAtFramePosition(baseFrame);
            int old = revision;
            int pos = rng.Next(round);
            var current = k % 2 == 0 ? pm : silent;
            var next = k % 2 == 0 ? silent : pm;
            if (!Try(old, pos, current)) throw new Exception("preplay");
            int played = rng.Next(1, 2400);
            fixed (float* p = read) if (ring.PullFrames(p, played).FrameCount != played) throw new Exception("prepull");
            long frontier = ring.ReadPositionFrame;
            if (k % 5 == 0)
            { // injected shortage, does not consume any unavailable block
                fixed (float* p = read) if (ring.PullFrames(p, 4800).Status != AudioPullStatus.Buffering) throw new Exception();
                waits++;
            }
            else ring.BeginControlledBuffering();
            ++revision;
            ring.ResetBufferedFramesAtReadPosition();
            if (Try(old, pos, current)) throw new Exception("stale admission");
            fixed (float* p = read) if (ring.PullFrames(p, 37).Status != AudioPullStatus.Buffering || read.Take(74).Any(f => f != 0) || ring.ReadPositionFrame != frontier) throw new Exception("buffer output");
            int head = k % 3 == 0 ? 0 : (pos + played) % round;
            if (!Try(revision, head, next)) throw new Exception("refill");
            ring.ReleaseBuffering();
            fixed (float* p = read) if (ring.PullFrames(p, 4800).FrameCount != 4800 || ring.ReadPositionFrame != frontier + 4800) throw new Exception("resume");
            for (int i = 0; i < 4800; i++)
            {
                if (!read.AsSpan(i * 2, 2).SequenceEqual(next.AsSpan((head + i) % round * 2, 2))) throw new Exception("stale data");
                if ((head + i) % round == 0 && i != 0) cross++;
                ++checks;
            }
        }
        Log(new { test = "epoch", barriers, checks, cross, waits, ring.UnderrunCount, drops });
        Require(checks == 4915200 && drops == 1024 && waits == 205 && cross == 419, "Epoch fixture changed");
    }
}
