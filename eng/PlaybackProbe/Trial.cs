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
    // Both versions already expose the physical Pack counters. Discover a
    // fixture's unique packs outside the timed section; never count the input
    // oracle or one shared pack once per track. Missing ≠ zero.
    internal static PureMidiContentPack[] Packs(MidoraProject project)
    {
        var method = typeof(MidiSegment).GetMethod("TryGetPristineContentPack",
            BindingFlags.Instance | BindingFlags.NonPublic);
        return method is null ? [] : project.PureMidiTracks.SelectMany(t => t.Segments)
            .Select(s => method.Invoke(s, null)).OfType<PureMidiContentPack>().Distinct().ToArray();
    }

    private static object? ReadCounters(MidiRenderEventStreamProducer? producer) =>
        producer?.GetType().GetProperty("ReadStatistics", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(producer);

    static double? D(double a, double b) => a == 0 || b == 0 ? null : Math.Round(a - b, 3);

    // The regular matrix has 16 active Roots, no pending notes or polluted
    // controllers at the end. Protocol 5/6 also sends precisely one terminal
    // CC120 per Root, outside the half-open output interval. Check this on the
    // original plan after timing Stop. Do not extend any IPC file's lifetime.
    // Bind by capability so the very same probe can measure protocol 4.
    private static (int Protocol, int Channels) CheckSuffix(MidiRenderPlan plan)
    {
        var audio = typeof(MidiRenderPlan).Assembly;
        var control = audio.GetType("Midora.Audio.MidiRenderEventStreamControl", throwOnError: true)!;
        int protocol = (int)control.GetField("Version", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        if (protocol == 4) return (4, 0);
        Require(protocol is 5 or 6, "Unknown event stream version");
        var api = audio.GetType("Midora.Audio.IMidiRenderTerminalEventProvider", throwOnError: true)!;
        var suffix = (IEnumerable<ScheduledPortMidiMessage>)api.GetMethod("QueryTerminal")!.Invoke(
            plan.EventPageProvider, [null, CancellationToken.None])!;
        int mask = 0;
        var terminal = typeof(ScheduledPortMidiMessage).GetProperty("IsTerminal")!;
        var ordinal = typeof(ScheduledMidiMessage).GetProperty("EndingFragmentOrdinal")!;
        var byUnit = plan.UnitFragments.ToArray().ToDictionary(f => f.CanonicalUnitNumber);
        foreach (var record in suffix)
        {
            var e = record.Scheduled;
            var m = e.Message;
            int ch = m.ChannelNumber;
            Require(record.ZeroBasedPortNumber == 0 && (bool)terminal.GetValue(record)!
                && e.SampleFrame == plan.TotalFrameCount && (int)ordinal.GetValue(e)! == 1
                && !e.IsChannelModeSystemExclusive && m.Byte0 == 176 + ch && m.Byte1 == 120 && m.Byte2 == 0
                && (mask & (1 << ch)) == 0, $"Wrong terminal cleanup on channel {ch}");
            var fragment = byUnit[ch];
            Require(fragment.EndFrame == plan.TotalFrameCount && fragment.SourceIndex == e.SourceIndex,
                $"Wrong terminal source on channel {ch}");
            mask |= 1 << ch;
        }
        Require(mask == 65535, "Incomplete channel cleanup");
        return (protocol, mask);
    }

    public static void Play(string name, ProjectCompilationSession s, PlaybackController c, Tap tap,
        int seconds, int from, bool hot, int units, int manualMs = 0, bool stay = false, bool observe = true, int? messages = null)
    {
        c.ConfigurePlaybackPreferences(new(-90, true), stay ? StopCursorBehavior.StayAtStoppedTick : StopCursorBehavior.ReturnToPlaybackStart);
        using var me = Process.GetCurrentProcess();
        var child = Worker(tap.Device);
        var prior = s.AudioCacheSnapshot;
        var packs = messages.HasValue ? Packs(s.Project) : [];
        long hits = packs.Sum(p => p.PageCacheHitCount);
        long misses = packs.Sum(p => p.PageCacheMissCount);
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
        // IsCompleted can change between this poll and Update(). Take
        // both counters at the last pre-Stop boundary if the poll missed it.
        // Never fill a missing live reading from the whole-process totals.
        bool lateSplit = false;
        tap.BeforeStop = () =>
        {
            if (ct.HasValue) return;
            lateSplit = true;
            ct = Snapshot.Of(me);
            cw = Snapshot.Of(child);
        };
        try
        {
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
        }
        finally { tap.BeforeStop = null; }
        Require(ct.HasValue && cw.HasValue, "Missing steady-state stop sample");
        double stop = Now;
        var e = Snapshot.Of(me); var f = Snapshot.Of(child);
        watch?.Finish();
        var latest = s.AudioCacheSnapshot;
        var emitted = tap.ProducerAtStop?.EmittedRecordCount;
        // Capture BEFORE the independent cleanup oracle opens the 16 root
        // endpoints itself. That reference work is not part of playback.
        long packHits = packs.Sum(p => p.PageCacheHitCount) - hits;
        long packMisses = packs.Sum(p => p.PageCacheMissCount) - misses;
        var (eventProtocol, cleanupMask) = messages.HasValue ? CheckSuffix(tap.Plan) : (0, 0);
        int expectedSuffix = hot || cleanupMask == 0 ? 0 : 16;
        Log(new
        {
            test = "play",
            eventProtocol,
            cleanupMask,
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
            packCount = packs.Length,
            packHits,
            packMisses,
            rolling = ReadCounters(cache.Producer),
            maxLag = observe ? (long?)maxLag : null,
            lateSplit,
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
            Require(emitted == (hot ? 0 : messages.Value + expectedSuffix),
                $"Emitted {emitted} expected ordinary={(hot ? 0 : messages.Value)} terminal={expectedSuffix}");
        if (hot && packs.Length > 0 && messages.HasValue)
            Require(packHits == 0 && packMisses == 0, "Hot replay opened source pack pages");
        Require(tap.Alloc1 == 0 && tap.Alloc2 == 0, "Unexpected hot-path allocations");
        CheckHealth(tap.Under == 0 && (watch?.Buffers ?? 0) == 0, name, "Unexpected underrun or buffering");
    }
}
