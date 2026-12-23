using static Sample;

// Passive readback of already published data. No instrumentation is injected into the shipped Worker.
readonly record struct CacheEvidence(int Bound, int Hits, bool Span, MidiRenderEventStreamProducer? Producer)
{
    public static CacheEvidence Read(BassWasapiChildPlaybackBackend device)
    {
        var session = Field<object>(device, "_session");
        var staging = Field<object?>(session, "_cacheStaging");
        var span = Field<object?>(session, "_playbackSpanCacheStaging");
        var producer = Field<MidiRenderEventStreamProducer?>(session, "_eventStreamProducer");
        bool full = span is not null && (bool)span.GetType().GetProperty("Hit")!.GetValue(span)!;
        int hits = 0, bound = 0;
        if (staging is not null)
        {
            var plan = (MidiRenderPlan)staging.GetType().GetProperty("Plan")!.GetValue(staging)!;
            foreach (var segment in plan.Segments)
            {
                if (segment.PcmCacheKey is not null) bound++;
                if (segment.PcmCacheHit) hits++;
            }
        }
        return new(bound, hits, full, producer);
    }
    public void Check(bool hot, int expected)
    {
        Require(hot ? Span || Bound == expected && Hits == expected :
            !Span && Hits == 0 && Bound == expected, $"Wrong cache group: hot={hot}, bound={Bound}, hits={Hits}, span={Span}");
    }
}

static class Trial
{
    static double? D(double a, double b) => a == 0 || b == 0 ? null : Math.Round(a - b, 3);

    public static void Play(string name, ProjectCompilationSession s, PlaybackController c, Tap tap,
        int seconds, int from, bool hot, int units, int manualMs = 0, bool stay = false, bool observe = true, int? messages = null)
    {
        c.ConfigurePlaybackPreferences(new(-90, true), stay ? StopCursorBehavior.StayAtStoppedTick : StopCursorBehavior.ReturnToPlaybackStart);
        using var me = Process.GetCurrentProcess();
        var child = Worker(tap.Device);
        var prior = s.AudioCacheSnapshot;
        var one = Snapshot.Of(me); var two = Snapshot.Of(child);
        double start = Now;
        c.Start(from * 2000L, null);
        double ready = Now;
        long total = tap.Plan.TotalFrameCount;
        int hz = tap.ActualSampleRate;
        Require(total == (seconds - from) * (long)hz && tap.Plan.Segments.Length == units, "Wrong playback length or segment count");
        var cache = CacheEvidence.Read(tap.Device);
        cache.Check(hot, units);
        using Watch? watch = observe ? new Watch(tap, total) : null;
        var a = Snapshot.Of(me); var b = Snapshot.Of(child);
        var initialProducer = cache.Producer?.Snapshot;
        long maxLag = 0;
        int updates = 0;
        double finalCall = 0;
        Snapshot? ct = null, cw = null;
        while (c.State != PlaybackState.Stopped)
        {
            if (c.State == PlaybackState.Error || Now > ready + (1000.0 * total / hz) * 1.4 + 60000)
                throw new InvalidOperationException("Timeout or fault: " + c.State + " " + tap.FaultDescription);
            bool manual = manualMs > 0 && tap.PositionFrames >= total - manualMs * (long)hz / 1000;
            if (!ct.HasValue && (manual || tap.Device.IsCompleted))
            {
                ct = Snapshot.Of(me);
                cw = Snapshot.Of(child);
            }
            finalCall = Now;
            if (manual) { c.Stop(); break; }
            c.Update(); updates++;
            if (c.State == PlaybackState.Stopped) break;
            _ = c.CurrentTick;
            if (observe && cache.Producer is { } producer) maxLag = Math.Max(maxLag, producer.Snapshot.ProducerLagFrames);
            Thread.Sleep(15); // Poll only; neither PCM nor transport time is generated here.
        }
        double stop = Now;
        var e = Snapshot.Of(me); var f = Snapshot.Of(child);
        watch?.Finish();
        var latest = s.AudioCacheSnapshot;
        var emitted = tap.ProducerAtStop?.EmittedRecordCount;
        Log(new
        {
            test = "play",
            name,
            seconds,
            from,
            manualMs,
            stay,
            observe,
            hot,
            cache.Hits,
            cache.Bound,
            cache.Span,
            command = watch?.Initial,
            ack = watch is { Seq: > 0 } ? (long?)watch.Seq : null,
            cachePhysical = latest?.PhysicalReusableBytes,
            cachePending = latest?.PendingPublishCount,
            cacheTransient = latest?.TransientBytes,
            retention = latest?.RetentionState.ToString(),
            warning = latest?.Warning.Code.ToString(),
            uiPeakWs = me.PeakWorkingSet64,
            wPeakWs = child.PeakWorkingSet64,
            uiPeakCommit = me.PeakPagedMemorySize64,
            wPeakCommit = child.PeakPagedMemorySize64,
            start,
            ready,
            stop,
            hz,
            buf = tap.Device.ActualDeviceBufferFrameCount,
            mode = tap.Mode.ToString(),
            total,
            startMs = D(ready, start),
            deviceMs = D(tap.LeaveStart, tap.EnterStart),
            wall = D(stop, ready),
            first = D(watch?.First ?? 0, ready),
            endPlay = D(watch?.LastPlay ?? 0, ready),
            complete = D(watch?.Complete ?? 0, ready),
            finalRender = D(watch?.LastRender ?? 0, ready),
            poll = D(tap.Completed, watch?.Complete ?? 0),
            stopMs = D(stop, finalCall),
            deviceStop = D(tap.LeaveStop, tap.EnterStop),
            reply = D(watch?.Reply ?? 0, tap.EnterStop),
            postReply = D(tap.LeaveStop, watch?.Reply ?? 0),
            returnMs = D(stop, tap.LeaveStop),
            buffers = watch?.Buffers,
            bufferMs = watch?.Buffered,
            maxStall = watch?.MaxStall,
            updates,
            tap.LastFrame,
            tap.Rendered,
            tap.Under,
            tap.Alloc1,
            tap.Alloc2,
            c.CurrentTick,
            before = prior?.ReusableBytes,
            after = latest?.ReusableBytes,
            peak = latest?.PeakTransientBytes,
            firstRender = D(watch?.FirstRender ?? 0, ready),
            initialProducer,
            tap.ProducerAtStop,
            maxLag = observe ? (long?)maxLag : null,
            uiStart = a.Minus(one),
            wStart = b.Minus(two),
            uiLive = ct?.Minus(a),
            wLive = cw?.Minus(b),
            uiStop = ct is { } u ? e.Minus(u) : null,
            wStop = cw is { } w ? f.Minus(w) : null,
            uiTotal = e.Minus(one),
            wTotal = f.Minus(two),
            released = !s.EditsLocked
        });
        Require(c.State == PlaybackState.Stopped && !s.EditsLocked && c.LastError == null, "Stop did not release the task");
        Require(manualMs > 0 ? tap.LastFrame < total && tap.LastFrame > 0 : tap.LastFrame == total && tap.Rendered == total, "Incomplete frame count");
        Require(!stay ? c.CurrentTick == from * 2000L : manualMs == 0 ? c.CurrentTick == seconds * 2000L :
                c.CurrentTick >= from * 2000L && c.CurrentTick < seconds * 2000L, "Wrong stop cursor");
        if (messages.HasValue)
            Require(hot ? (emitted ?? 0) == 0 : emitted == messages.Value, $"Emitted {emitted} expected {(hot ? 0 : messages)}");
        Require(tap.Alloc1 == 0 && tap.Alloc2 == 0, "Unexpected hot-path allocations");
        CheckHealth(tap.Under == 0 && (watch?.Buffers ?? 0) == 0, name, "Unexpected underrun or buffering");
    }
}
