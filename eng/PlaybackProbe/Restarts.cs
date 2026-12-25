using static Sample;
using static AudioRef;
using Midora.AudioDevice;
static class Restarts
{
    public static void Restart(Spec x, int period)
    {
        InteractiveAudio.Require();
        SessionId = $"restart-{x.Tag}-{period}";
        using var p = x.Build();
        using var s = Session(p);
        using var tap = new Tap(Backend());
        using var ctrl = new PlaybackController(s, tap, new(-90, true));
        var hz = ctrl.WarmUpAudioBackend();
        Require(hz == 48000, "Device rate changed");
        ctrl.SetLoop(new(x.Start, x.End));
        // An already prepared host can answer a probe without accepting playback.
        // Observe the same host across Start. Do not stop a live task to make
        // the terminal-state assertion true; disposal still handles failures.
        using var idle = x.IsZero ? SharedAudioWorkerControl.Open(
            Field<SharedAudioWorkerControl>(Field<object>(tap.Device, "_host"), "_control").Name) : null;
        long accepted = idle?.ReadStatus().PersistentPlaybackAcceptedGeneration ?? 0;
        try
        {
            ctrl.Start(x.Start);
            if (x.IsZero)
            {
                long generation = idle!.ReadStatus().PersistentPlaybackAcceptedGeneration;
                bool loop = ctrl.LoopRange.HasValue;
                Log(new { test = "zero-actual", x.Tag, hz, ctrl.State, locked = s.EditsLocked, observed = "no exception",
                    accepted, generation, tap.Starts, tap.Stops, loop });
                Require(ctrl.State == PlaybackState.Stopped && !s.EditsLocked && !loop
                    && tap.Starts == 0 && tap.Stops == 0 && generation == accepted,
                    "A zero-frame loop retained ownership or started playback.");
                return;
            }
        }
        catch (ArgumentOutOfRangeException ex) when (x.IsZero && ex.ParamName == (x.Tag == "zero" ? "startFrame" : "bufferingRecoveryMemoryFrameCapacity"))
        {
            Log(new { test = "zero-actual", x.Tag, hz, ctrl.State, observed = ex.ParamName, locked = s.EditsLocked });
            CheckHealth(false, SessionId, $"positive tick zero-frame loop: {ex.ParamName}");
            Require(!s.EditsLocked && ctrl.State == PlaybackState.Error, "Unrecovered task ownership");
            ctrl.SetLoop(null); ctrl.RecoverFromError();
            ctrl.Start(0); Thread.Sleep(140); ctrl.Update(); ctrl.Stop();
            Log(new { test = "recover", x.Tag, ctrl.State, locked = s.EditsLocked, total = tap.Plan.TotalFrameCount });
            Require(ctrl.State == PlaybackState.Stopped && !s.EditsLocked && tap.Plan.TotalFrameCount == (x.Tag == "zero" ? 537 : 783), "Recovery failed"); return;
        }
        var original = Field<SharedAudioWorkerControl>(Field<object>(tap.Device, "_host"), "_control");
        using var obs = SharedAudioWorkerControl.Open(original.Name);
        bool stopWatch = false; long total = tap.Plan.TotalFrameCount;
        Require(total == x.Expected(hz), "Loop frame count");
        var first = new double[12]; var last = new double[12]; var end = new double[12]; var reply = new double[12];
        long firstGen = obs.ReadStatus().PersistentPlaybackAcceptedGeneration;
        var gens = new long[12]; var enters = new double[12];
        Exception? fault = null;
        Thread wt = new(() =>
        {
            try
            {
                long generation = firstGen; int current = 0;
                while (!Volatile.Read(ref stopWatch))
                {
                    var v = obs.ReadStatus();
                    double t = Now;
                    if (v.PersistentPlaybackAcceptedGeneration > generation)
                    {
                        current++; generation = v.PersistentPlaybackAcceptedGeneration;
                        if (current > 8) return;
                    }
                    if (generation > 0 && v.PersistentPlaybackAcceptedGeneration == generation)
                    {
                        if (enters[current] == 0) { gens[current] = generation; enters[current] = t; }
                        if (v.PersistentResponseGeneration >= generation && reply[current] == 0) reply[current] = t;
                    }
                    if ((v.State is AudioWorkerState.Playing or AudioWorkerState.Completed) && v.PersistentPlaybackAcceptedGeneration == generation)
                    {
                        if (first[current] == 0 && v.PositionFrame > 0) first[current] = t;
                        if (v.PositionFrame >= total && last[current] == 0) last[current] = t;
                        if (v.State == AudioWorkerState.Completed && end[current] == 0) end[current] = t;
                    }
                    Thread.Sleep(1);
                }
            }
            catch (Exception e) { fault = e; }
        })
        { IsBackground = true };
        double[] s0 = new double[7], s1 = new double[7], s2 = new double[7], s3 = new double[7], s4 = new double[7], s5 = new double[7]; long[] written = new long[7];
        int n = x.Tag == "long" ? 2 : 5;
        wt.Start();
        try
        {
            double t0 = Now;
            for (int i = 0; i < n;)
            {
                if (Now - t0 > 1000 * total / hz * (n + 2) + 65000 || ctrl.State == PlaybackState.Error) throw new InvalidOperationException("restarts timeout");
                var prev = tap.LeaveStart;
                var t = Now; ctrl.Update();
                if (prev != tap.LeaveStart)
                {
                    s0[i] = t; s1[i] = tap.EnterStop; s2[i] = tap.LeaveStop; s3[i] = tap.EnterStart; s4[i] = tap.LeaveStart; s5[i] = Now;
                    written[i] = tap.LastFrame;
                    Require(tap.LastFrame == total && tap.Under == 0 && tap.Alloc1 == 0 && tap.Alloc2 == 0, "Incomplete loop or callback allocation");
                    i++;
                }
                Thread.Sleep(period);
            }
            Thread.Sleep(80);
        }
        finally { Volatile.Write(ref stopWatch, true); wt.Join(); }
        ctrl.Stop();
        if (fault is not null) throw fault;
        Require(!s.EditsLocked && ctrl.State == PlaybackState.Stopped, "Stop after wrap failed");
        for (int i = 0; i < n; i++)
        {
            Log(new
            {
                test = "restart",
                x.Tag,
                period,
                i,
                hz,
                total,
                gen = gens[i] > 0 ? (long?)gens[i] : null,
                next = gens[i + 1] > 0 ? (long?)gens[i + 1] : null,
                stopAt = s1[i],
                endAt = end[i],
                lastAt = last[i],
                nextAt = first[i + 1],
                nextEnter = enters[i + 1],
                frames = written[i],
                deviceBuffer = tap.Device.ActualDeviceBufferFrameCount,
                stop = s2[i] - s1[i],
                prepare = s3[i] - s2[i],
                start = s4[i] - s3[i],
                update = s5[i] - s0[i],
                poll = end[i] > 0 ? s1[i] - end[i] : (double?)null,
                stopReply = reply[i] > 0 ? reply[i] - s1[i] : (double?)null,
                softwareGap = first[i + 1] > 0 && last[i] > 0 ? first[i + 1] - last[i] : (double?)null,
                roundMs = first[i + 1] > 0 && first[i] > 0 ? first[i + 1] - first[i] : (double?)null
            });
        }
    }
}
