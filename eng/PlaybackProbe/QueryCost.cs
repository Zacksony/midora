using static Sample;
using System.Runtime.CompilerServices;
using Midora.Compiler;

// Compare the actual messages, including provenance, not just the musical checksum.
// This sample has an independently checked positive 24 frames/tick. Do not use a
// single wide query as the oracle for sub-frame timing (see BoundaryCases).
static class QueryCost
{
    public static Func<MidiRenderEventDemandSnapshot> Demand(MidiRenderPlan plan) => Midora.PlaybackChecks.Prefetch.Capture(plan);
    // A single-owner rolling reader exists only on newer candidates. Bind
    // once per series, not by reflection in the measurement loop. Compile
    // the exact same probe against the old paired product for both sides.
    private delegate IEnumerable<ScheduledPortMidiMessage> Read(long from, long to,
        MidiRenderEventDemandSnapshot demand, int sources, CancellationToken token);

    private static object? Scratch(Type element)
    {
        var pool = element.Assembly.GetType("Midora.Compiler.CanonicalReadBuffer`1")?.MakeGenericType(element);
        if (pool is null) return null;
        var (leases, capacity, retained) = ((long, int, int))pool
            .GetProperty("Snapshot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Require(retained <= 8192, "Oversized idle workspace");
        return new { leases, capacity, retained };
    }

    private static (Read Query, Func<object?> Stats) Reader(IMidiRenderEventDemandAwarePageProvider provider,
        long lifetime, int capacity)
    {
        if (lifetime == 0)
            return ((lo, hi, mask, _, token) => provider.Query(lo, hi, mask, token), () => null);

        var type = provider.GetType().GetNestedType("RollingReader", BindingFlags.NonPublic)
            ?? throw new NotSupportedException("This product predates the rolling reader. Use -Suite query.");
        var reader = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [provider, lifetime, capacity], null)!;
        return (type.GetMethod("Query")!.CreateDelegate<Read>(reader),
            () => type.GetProperty("Statistics")!.GetValue(reader));
    }

    public static void Run(int round, bool compare = false)
    {
        const int seconds = 3;
        var sorter = typeof(CanonicalCompiledResult).Assembly.GetType("Midora.Compiler.BoundedCanonicalMidiRenderEventSorter")!;
        var record = sorter.GetNestedType("SortRecord", BindingFlags.NonPublic)!;
        var sortSize = (int)typeof(Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(record).Invoke(null, null)!;
        int pageSize = Unsafe.SizeOf<CanonicalMidiRenderEvent>();
        // Report the historical floor as a reference, not as the cost of a
        // pure-only reader which can now omit the second merge page.
        Log(new { test = "size", pageSize, sortSize, minPageCount = CanonicalMidiRenderEventPage.MaximumRecordCount,
            legacyFloor = sortSize * 4096 + pageSize * 2 * CanonicalMidiRenderEventPage.MaximumRecordCount });
        using var proc = Process.GetCurrentProcess();
        foreach (var rate in new[] { 1600, 16000 })
            foreach (var (n, kind) in Matrix.Layouts)
            {
                int count = seconds * rate / 16;
                SessionId = $"query-{round}-{rate}-{n}-{kind}";
                using var p = Source.Midi(seconds, n, count, 16, kind);
                using var s = Session(p, false);
                var plan = s.GetOrCreateRealtimeRenderPlan(s.CompileForPlayback(0, null), 48000, p.PureMidiTracks.Select(t => t.Id).ToHashSet());
                var provider = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
                var demand = Demand(plan);
                var sig = Source.Check(plan, seconds, rate, n, kind);
                var reference = provider.Query(0, plan.TotalFrameCount).ToArray();
                Require(reference.Length == rate * seconds * 2 + 16, "Incomplete wide query");
                int[] steps = round % 2 == 0 ? [512, 2400, 12000] : [12000, 2400, 512];
                var packs = Trial.Packs(p);
                string[] modes = !compare ? ["direct"] : round % 2 == 0
                    ? ["direct", "adaptive", "fixed", "seven"] : ["seven", "fixed", "adaptive", "direct"];
                foreach (int step in steps)
                foreach (var mode in modes)
                {
                    var (query, counters) = Reader(provider, mode switch
                    {
                        "direct" => 0,
                        "adaptive" => Math.Min(12000, step * 4),
                        _ => 12000
                    }, mode == "seven" ? 7 : 8192);
                    long accesses = packs.Sum(p => p.PageCacheHitCount + p.PageCacheMissCount);
                    long misses = packs.Sum(p => p.PageCacheMissCount);
                    var durations = new double[checked((int)((plan.TotalFrameCount + step - 1) / step))];
                    var one = Snapshot.Of(proc);
                    var gcStart = GC.GetTotalPauseDuration();
                    var jitStart = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    int c = 0, q = 0;
                    double total = 0, peak = 0;
                    for (long i = 0; i < plan.TotalFrameCount; i += step)
                    {
                        long end = Math.Min(i + step, plan.TotalFrameCount);
                        var x = Now;
                        var mask = demand();
                        foreach (var m in query(i, end, mask, compare ? mask.CountDemandedSources(i, end) : 0, default))
                        {
                            if (c == reference.Length || m != reference[c] || m.Scheduled.SampleFrame < i || m.Scheduled.SampleFrame >= end)
                                throw new InvalidDataException($"Wrong event {c} in [{i},{end})");
                            c++;
                        }
                        double dur = Now - x;
                        total += dur; peak = Math.Max(peak, dur);
                        durations[q++] = dur;
                    }
                    long alloc = GC.GetAllocatedBytesForCurrentThread() - bytes; var b = Snapshot.Of(proc);
                    // Record costs after the measured queries. These are diagnostics;
                    // do not subtract runtime work from the release timings.
                    double gc = (GC.GetTotalPauseDuration() - gcStart).TotalMilliseconds;
                    double jit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jitStart).TotalMilliseconds;
                    Require(c == reference.Length && q == durations.Length, "Missing events or windows");
                    Array.Sort(durations);
                    Log(new { test = "query", rate, tracks = n, kind, round, step, mode, c, q, total, peak, alloc, sig.Musical, sig.Exact,
                        rolling = counters(), sortScratch = Scratch(record), mergeScratch = Scratch(typeof(CanonicalMidiRenderEvent)),
                        packRequests = packs.Sum(p => p.PageCacheHitCount + p.PageCacheMissCount) - accesses,
                        packMisses = packs.Sum(p => p.PageCacheMissCount) - misses,
                        io = b.Minus(one), gc, jit, median = (durations[(q - 1) / 2] + durations[q / 2]) * .5, p95 = durations[(q * 95 - 1) / 100],
                        overPeriod = durations.Count(ms => ms * 48 > step) });
                }
            }
    }
}
