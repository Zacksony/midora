using Midora.AudioDevice;
using static Sample;
using static AudioRef;
static unsafe class Frontier
{
    public static void Run(Spec spec, MidiRenderPlan plan)
    {
        InteractiveAudio.Require();
        using var keep = Renderer(plan, -90);
        var pcm = Render(plan, 257, -90);
        for (int i = 0; i < 6; i++)
        {
            using var c = new Cycle("short", plan, 1, -90);
            var ring = c.Ring;
            c.Fill();
            var probe = new CheckSource(ring, pcm);
            double a = Now;
            using var device = Libraries.Open(probe);
            double setup = Ms(a); a = Now;
            device.Start(); double start = Ms(a);
            while (!ring.ProducerCompleted || ring.AvailableFrameCount != 0)
            {
                if (device.DeviceLost || device.CallbackFaulted || Now - a > 5000) throw new Exception("incomplete");
                c.Fill();
                Thread.Sleep(1);
            }
            double done = Ms(a); int delay = i >= 3 ? 80 : 0;
            if (delay > 0) Thread.Sleep(delay);
            long consumed = device.ConsumedFrameCount;
            long frontier = device.StopAndResetBufferedOutput();
            Log(new
            {
                test = "frontier",
                spec.Tag,
                i,
                period = c.Length,
                setup,
                start,
                done,
                delay,
                consumed,
                frontier,
                queued = consumed - frontier,
                device.CallbackCount,
                device.CallbackAllocatedBytes,
                device.ActualBufferFrameCount,
                device.LastCallbackFrameCount,
                probe.Corrupt,
                probe.Total
            });
            Require(probe.Corrupt == 0 && probe.Total == c.Total && device.CallbackAllocatedBytes == 0 && frontier >= 0 && frontier <= consumed, "Endpoint reference mismatch");
        }
    }
}
