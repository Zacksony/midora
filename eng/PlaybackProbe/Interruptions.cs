using static Sample;

static class Interruptions
{
    public static void Run(int round)
    {
        InteractiveAudio.Require();
        Run(round, true);
        Run(round, false);
    }
    static void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); }
    static void Run(int pass, bool imported)
    {
        SessionId = $"interruption-{pass}-{imported}";
        int n = imported ? 64 : 16;
        using var p = imported ? Source.Midi(4, 64, 400) : Project(4, 16, 400);
        using var s = Session(p);
        using var backend = new Tap(Backend());
        using var c = new PlaybackController(s, backend, new(-90, true));
        int aborts = 0;
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            try { _ = c.WarmUpAudioBackend(cancel.Token); } catch (OperationCanceledException) { aborts++; }
        }
        Check(aborts == 1 && !s.EditsLocked, "cancel before prepare");
        Check(c.WarmUpAudioBackend() == 48000, "device");
        var id = p.PureMidiTracks[0].Id;
        using var worker = System.Diagnostics.Process.GetProcessById(Worker(backend.Device).Id);
        _ = worker.Handle;
        int buffering = 0;
        int waiting = 0;
        int[] rebuilds = new int[4];
        // Compile the same probe against the old reference. v10 has no
        // rebuild state, and no wait may be exempted there.
        bool canRebuild = Enum.TryParse<AudioWorkerState>("MonitoringRebuild", out var rebuilding);
        var control = Field<SharedAudioWorkerControl>(Field<object>(backend.Device, "_host"), "_control");
        void State(bool active, string step)
        {
            Check(s.EditsLocked == active && c.State == (active ? PlaybackState.Playing : PlaybackState.Stopped) && c.ActiveTaskKind == (active ? PlaybackTaskKind.MainTimeline : PlaybackTaskKind.None), step + ": " + c.State + "/" + c.ActiveTaskKind + " " + c.LastError);
        }
        void Pump(long frames, int change = -1)
        {
            double start = Now;
            int generation = backend.Starts;
            while (backend.PositionFrames < frames || c.State == PlaybackState.Buffering)
            {
                if (Now - start > 10000 || c.State == PlaybackState.Error || generation != backend.Starts) throw new Exception("pump: " + c.State + " " + c.LastError);
                var before = control.ReadStatus();
                c.Update();
                if (c.State == PlaybackState.Buffering)
                {
                    waiting++;
                    var after = control.ReadStatus();
                    if (change >= 0 && canRebuild
                        && before.PersistentPlaybackAcceptedGeneration == after.PersistentPlaybackAcceptedGeneration
                        && before.PersistentPlaybackAcceptedGeneration > 0
                        && before.UnderrunCount == 0 && after.UnderrunCount == 0
                        && before.State != AudioWorkerState.Buffering && after.State != AudioWorkerState.Buffering
                        && (before.State == rebuilding || after.State == rebuilding))
                        rebuilds[change]++;
                    else
                        buffering++;
                }
                Task.Delay(4).Wait();
            }
            State(true, "pump");
        }
        List<double> bumps = [];
        void Restart(Action a, bool expect)
        {
            int starts = backend.Starts, stops = backend.Stops;
            double clock = Now;
            a();
            bumps.Add(Ms(clock));
            Check(backend.Starts == starts + (expect ? 1 : 0) && backend.Stops == stops + (expect ? 1 : 0), "unexpected restart");
            State(true, "restart");
        }
        // Seek into the loop. In-flight mute/solo must not cause a device restart.
        c.SetLoop(new TickRange(400, 2400));
        c.Start(400);
        Check(backend.Plan.TotalFrameCount == 48000, "initial span");
        Pump(2400);
        Restart(() => c.SetTrackMuted(id, true), false);
        Pump(6000, 0);
        Restart(() => c.SetTrackMuted(id, false), false);
        Pump(9600, 1);
        Restart(() => c.SetTrackSolo(id, true), false);
        Pump(13200, 2);
        Restart(() => c.SetTrackSolo(id, false), false);
        Pump(16320, 3);
        Restart(() => c.Seek(1250), true);
        Check(backend.Plan.TotalFrameCount == 27600, "seek remaining");
        Pump(4320);
        // A range wholly behind the current cursor must restart at its own left edge.
        Restart(() => c.SetLoop(new TickRange(200, 1000)), true);
        Check(backend.Plan.TotalFrameCount == 19200, "range change");
        double limit = Now + 10000;
        while (!backend.Device.IsCompleted)
        {
            Check(!backend.Device.IsFaulted && Now < limit, "ring not drained");
            Task.Delay(4).Wait();
        }
        Restart(c.Update, true);
        Check(backend.LastFrame == 19200 && backend.Plan.TotalFrameCount == 19200, "wrap");
        Pump(3360);
        Restart(() => c.SetLoop(null), true);
        Check(backend.Plan.TotalFrameCount >= 168000 && backend.Plan.TotalFrameCount <= 187200, "loop release");
        Pump(6240);
        c.Stop(); State(false, "explicit stop");
        // Repeat immediately, deliberately exercise controller device-loss cleanup without unplugging.
        c.Start(300);
        Pump(4800);
        backend.SyntheticDisconnect = true;
        c.Update(); State(false, "lost device");
        Check(c.LastError is OutputDeviceSelectionRequiredException && c.OutputDeviceSelectionRequired, "must reselect");
        try { c.Start(0); throw new Exception("start succeeded before device reselect"); }
        catch (OutputDeviceSelectionRequiredException) { }
        backend.SyntheticDisconnect = false;
        c.SelectOutputDevice(null);
        Check(!c.OutputDeviceSelectionRequired, "new selection not applied");
        // Short natural end -> immediate replay -> dispose while active -> load next project.
        c.Start(7000);
        double t = Now;
        while (c.State != PlaybackState.Stopped)
        {
            Check(Now - t < 10000 && c.State != PlaybackState.Error, "natural " + c.LastError);
            c.Update();
            Task.Delay(5).Wait();
        }
        State(false, "natural");
        Check(backend.LastFrame == 24000, "wrong natural end");
        c.Start(6000);
        Pump(6240);
        double before = Now;
        c.Dispose();
        var exit = worker.WaitForExit(5000);
        Check(!s.EditsLocked && exit && backend.Starts == backend.Stops, "dispose");
        string name = $"{pass}-{n}";
        Log(new
        {
            test = "interrupt",
            name,
            n,
            imported,
            aborts,
            backend.Starts,
            backend.Stops,
            backend.Allocation,
            backend.Underruns,
            buffering,
            waiting, rebuilds,
            exit,
            worker.ExitCode,
            bumps,
            shutdown = Ms(before)
        });
        Require(worker.ExitCode == 0 && backend.Starts == 8 && backend.Allocation == 0, "Worker leak or hot path allocation");
        CheckHealth(backend.Underruns == 0 && buffering == 0, name, "Unexpected starvation in interruption case");
    }


}
