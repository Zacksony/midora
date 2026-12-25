using static Sample;

// Test-PlaybackBaseline -Suite endpoint -Drain selects this adapter instead
// of the original direct-device frontier experiment. No product hooks needed.
static class Frontier
{
    public static void Run(Spec spec, MidiRenderPlan plan)
    {
        InteractiveAudio.Require();
        if (Environment.GetEnvironmentVariable("MIDORA_VI_DRAIN_FAULTS") == "1")
        {
            if (spec.Tag == "odd")
                foreach (string fault in new[] { "unaligned", "stalled", "lost", "cancel", "cancelLost" })
                    Inject(spec, plan, fault);
            return;
        }
        using var project = spec.Build();
        using var session = Session(project);
        using var backend = new Tap(Backend());
        using var controller = new PlaybackController(session, backend, new(-90, true));
        int rate = controller.WarmUpAudioBackend();
        Require(rate == 48_000 && plan.TotalFrameCount == spec.Expected(rate), "Device or range changed");
        var ctl = Field<SharedAudioWorkerControl>(Field<object>(backend.Device, "_host"), "_control");
        using var observer = SharedAudioWorkerControl.Open(ctl.Name);
        long previous = 0;
        bool nearEnd = Environment.GetEnvironmentVariable("MIDORA_VI_TAIL_REBUILD") == "1"
            && spec.Tag is "odd" or "silent";
        for (int i = 0; i < (nearEnd ? 6 : 4); i++)
        {
            // A one-frame clip can be past the driver by the time Start()
            // returns. For those clips deliberately race Stop AFTER Completed;
            // use the longer final callbacks for a Stop DURING drain.
            bool interrupt = i == 2 && spec.Tag is "odd" or "silent";
            SessionId = $"endpoint-{spec.Tag}-{i}";
            controller.ResetMonitoringStates();
            controller.Start(spec.Start, spec.End);
            var initial = observer.ReadStatus();
            long generation = initial.PersistentPlaybackAcceptedGeneration;
            long total = backend.Plan.TotalFrameCount;
            Require(generation > previous && total == plan.TotalFrameCount, "Mismatched start");
            previous = generation;
            long at = Stopwatch.GetTimestamp();
            long submission = 0;
            long monitorAt = -1;
            long monitorQpc = 0;
            AudioWorkerStatus first;
            while (true)
            {
                first = observer.ReadStatus();
                if (first.State is AudioWorkerState.Faulted or AudioWorkerState.OutputDeviceUnavailable)
                    throw new Exception("Output failure " + first + " " + backend.FaultDescription);
                Require(first.PersistentPlaybackAcceptedGeneration == generation &&
                    first.PositionFrame <= total && first.RenderPositionFrame <= total, "Position overrun");
                if (first.PositionFrame == total && submission == 0) submission = Stopwatch.GetTimestamp();
                if (i >= 4 && monitorAt < 0 && first.PositionFrame >= total - (i == 4 ? 2400 : 0))
                {
                    Require(first.State == AudioWorkerState.Playing &&
                        (i == 4 ? first.PositionFrame < total : first.PositionFrame == total), "Missed monitoring window");
                    monitorAt = first.PositionFrame;
                    monitorQpc = Stopwatch.GetTimestamp();
                    controller.SetTrackMuted(project.PureMidiTracks[1].Id, true);
                    controller.SetTrackMuted(project.PureMidiTracks[0].Id, true);
                    if (i == 5) controller.ResetMonitoringStates();
                }
                if (first.State == AudioWorkerState.Completed || interrupt && submission > 0) break;
                if (Stopwatch.GetElapsedTime(at).TotalSeconds > 10) throw new TimeoutException(first.ToString());
                if (first.State == AudioWorkerState.Buffering) controller.Update();
                Thread.Sleep(1);
            }
            long handoff = Stopwatch.GetTimestamp();
            if (i == 2) controller.Stop();
            else controller.Update();
            long returned = Stopwatch.GetTimestamp();
            var final = observer.ReadStatus();
            Log(new
            {
                test = "tail", spec.Tag, i, total, generation, interrupt,
                submission, handoff, returned, monitorAt, monitorQpc,
                first = first.State.ToString(), first.PositionFrame, first.RenderPositionFrame,
                backend.LastFrame, backend.Rendered,
                final = final.State.ToString(), finalPos = final.PositionFrame, finalRender = final.RenderPositionFrame,
                final.PersistentResponseGeneration, final.ActualDeviceBufferFrameCount, final.UnderrunCount,
                final.FaultCode, final.CallbackAllocatedBytes, final.RenderingAllocatedBytes,
                released = !session.EditsLocked && controller.State == PlaybackState.Stopped
            });
            Require(first.PositionFrame == total && first.RenderPositionFrame == total
                && first.State == (interrupt ? AudioWorkerState.Playing : AudioWorkerState.Completed)
                && backend.LastFrame == total && backend.Rendered == total
                && final.State == (interrupt ? AudioWorkerState.Stopped : AudioWorkerState.Completed)
                && final.PositionFrame == total && final.RenderPositionFrame == total
                && final.PersistentResponseGeneration == generation
                && final.FaultCode == 0
                && final.CallbackAllocatedBytes == 0 && final.RenderingAllocatedBytes == 0
                && !session.EditsLocked && controller.State == PlaybackState.Stopped, "Playback endpoint " + SessionId);
            CheckHealth(final.UnderrunCount == 0, SessionId, "Unexpected underrun while checking the endpoint");
        }
    }

    private static void Inject(Spec spec, MidiRenderPlan plan, string fault)
    {
        using var project = spec.Build();
        using var session = Session(project);
        using var backend = new Tap(Backend());
        using var c = new PlaybackController(session, backend, new(-90, true));
        SessionId = $"drain-{fault}";
        Environment.SetEnvironmentVariable("MIDORA_VI_DRAIN_INJECT", fault);
        try { Require(c.WarmUpAudioBackend() == 48000, "Fault test endpoint rate"); }
        finally { Environment.SetEnvironmentVariable("MIDORA_VI_DRAIN_INJECT", null); }
        var ctl = Field<SharedAudioWorkerControl>(Field<object>(backend.Device, "_host"), "_control");
        using var observer = SharedAudioWorkerControl.Open(ctl.Name);
        double started = Now;
        c.Start(spec.Start, spec.End);
        long total = plan.TotalFrameCount;
        var expected = fault switch { "unaligned" => 2, "stalled" => 3, _ => 0 };
        double submitted = 0;
        bool cancel = fault is "cancel" or "cancelLost";
        bool lost = fault is "lost" or "cancelLost";
        while (true)
        {
            var s = observer.ReadStatus();
            Require(s.State != AudioWorkerState.Completed && s.PositionFrame <= total && s.RenderPositionFrame <= total,
                "Fault published false completion");
            if (submitted == 0 && s.PositionFrame == total) submitted = Now;
            if (cancel && submitted > 0 && Now - submitted > 100)
            {
                Require(s.State == AudioWorkerState.Playing, "Stop missed the frozen frontier");
                break;
            }
            if (s.State is AudioWorkerState.OutputDeviceUnavailable or AudioWorkerState.Faulted) break;
            Require(Now - started < 5000, "Unbounded drain");
            Thread.Sleep(1);
        }
        double stop = Now;
        // On error the backend discards the persistent host. Its shutdown
        // has a separate, later receipt; observe the playback receipt first.
        if (!cancel)
        {
            Require(SpinWait.SpinUntil(() =>
            {
                var s = observer.ReadStatus();
                return s.PersistentResponseGeneration == s.PersistentPlaybackAcceptedGeneration;
            }, TimeSpan.FromSeconds(5)), "Missing fault receipt");
        }
        if (cancel) c.Stop();
        else c.Update();
        double wait = Ms(stop);
        AudioWorkerStatus terminal = observer.ReadStatus();
        Require(terminal.State == (lost ? AudioWorkerState.OutputDeviceUnavailable :
                cancel ? AudioWorkerState.Stopped : AudioWorkerState.Faulted) && terminal.FaultCode == expected &&
            terminal.PersistentPlaybackAcceptedGeneration + (expected != 0 ? 1 : 0) == terminal.PersistentResponseGeneration &&
            terminal.CallbackAllocatedBytes == 0 && terminal.RenderingAllocatedBytes == 0 && !session.EditsLocked &&
            c.OutputDeviceSelectionRequired == lost && (c.LastError is null) == (cancel && !lost) &&
            c.State == (expected != 0 ? PlaybackState.Error : PlaybackState.Stopped),
            $"Wrong outcome for {fault}: {terminal}, {c.State}, {c.LastError}");
        c.ResetPlaybackEngine();
        if (lost) c.SelectOutputDevice(null);
        c.Start(spec.Start, spec.End);
        var restart = Now;
        while (!backend.IsCompleted)
        {
            Require(!backend.IsFaulted && !backend.IsBuffering && Ms(restart) < 5000, "Restart failed");
            Thread.Sleep(1);
        }
        c.Update();
        Require(backend.LastFrame == total && c.State == PlaybackState.Stopped && !session.EditsLocked &&
            c.LastError is null && backend.Allocation == 0 && backend.Underruns == 0, "Failed recovery after " + fault);
        Log(new
        {
            test = "drain-fault", fault, total, result = terminal.State.ToString(),
            terminal.FaultCode, elapsed = stop - started, wait,
            terminal.PersistentResponseGeneration, terminal.PersistentPlaybackAcceptedGeneration,
            restartFrames = backend.LastFrame, backend.Allocation, backend.Underruns
        });
    }
}
