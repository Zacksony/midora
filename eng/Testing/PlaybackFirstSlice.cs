using static Sample;

// Compiled only into the isolated, silent firstslice probe. Use the *production*
// reader factory, not QueryCost's capacity/lifetime experiment constructor.
static class FirstSlice
{
    private const int Frames = 12000;
    private delegate IEnumerable<ScheduledPortMidiMessage> Read(long from, long to,
        MidiRenderEventDemandSnapshot demand, int sources, CancellationToken token);

    public static void Run(int round)
    {
        (int tracks, int rate)[] cases = [(16, 1600), (400, 16000), (400, 1600), (16, 16000)];
        if ((round & 1) != 0) Array.Reverse(cases);
        var sourceType = typeof(MidiRenderPlan).Assembly.GetType("Midora.Audio.IRollingMidiEventSource", true)!;
        var open = sourceType.GetMethod("OpenReader")!;
        var evict = typeof(PureMidiContentPackDecodedCache).GetMethod("RemoveOwner",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        foreach (var (tracks, rate) in cases)
        {
            SessionId = $"firstslice-{round}-{tracks}-{rate}";
            // Keep low density below the parallel budget even with both
            // endpoints completely evicted; exercise scheduling at high density.
            int seconds = rate == 1600 ? 6 : 18;
            using var project = Source.Midi(seconds, tracks, rate * seconds / 16);
            using var session = Session(project, false);
            var plan = session.GetOrCreateRealtimeRenderPlan(session.CompileForPlayback(0, null), 48000,
                project.PureMidiTracks.Select(t => t.Id).ToHashSet());
            var provider = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
            var demand = QueryCost.Demand(plan)();
            var sig = Source.Check(plan, seconds, rate, tracks, "active");
            var reference = provider.Query(0, 8 * Frames).ToArray();
            Require(reference.Length == 4 * rate + 16, "First 2 seconds");
            var packs = Trial.Packs(project);
            Require(packs.Length > 0, "Missing pack");
            // Do not clear the OS cache or touch packs outside this synthetic project.
            foreach (var pack in packs)
                evict.Invoke(Field<PureMidiContentPackDecodedCache>(pack, "_decodedCache"), [pack]);
            var actual = new ScheduledPortMidiMessage[reference.Length];
            using var source = new CancellationTokenSource();
            var token = source.Token;
            foreach (bool warm in new[] { false, true })
            {
                var reader = open.Invoke(provider, [(long)Frames])!;
                var query = reader.GetType().GetMethod("Query")!.CreateDelegate<Read>(reader);
                var counters = reader.GetType().GetProperty("Statistics")!;
                int offset = 0;
                long fails = packs.Sum(p => p.PageCacheMissCount);
                long hits = packs.Sum(p => p.PageCacheHitCount);
                double[] durations = new double[8];
                for (int i = 0; i < durations.Length; i++)
                {
                    int lo = i * Frames, hi = lo + Frames;
                    double start = Now;
                    foreach (var m in query(lo, hi, demand, demand.CountDemandedSources(lo, hi), token))
                    {
                        if (m.IsTerminal || m.Scheduled.SampleFrame < lo || m.Scheduled.SampleFrame >= hi)
                            throw new InvalidDataException("Wrong frame");
                        actual[offset++] = m;
                    }
                    durations[i] = Now - start;
                    Require(offset == (i + 1) * (rate / 2) + 16, "Wrong slice population");
                }
                long misses = packs.Sum(p => p.PageCacheMissCount) - fails;
                long requests = packs.Sum(p => p.PageCacheHitCount) - hits + misses;
                Require(offset == reference.Length && actual.AsSpan().SequenceEqual(reference), "First-slice records");
                Require(!warm || misses == 0, "Unexpected eviction within 2 seconds");
                Log(new { test = "firstslice", tracks, rate, seconds, warm, durations, requests, misses, records = offset,
                    cores = Environment.ProcessorCount,
                    stats = counters.GetValue(reader), sig.Exact, sig.Musical });
            }
        }
    }
}
