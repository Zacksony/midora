using static Sample;
using System.Runtime.CompilerServices;
using Midora.Compiler;

// Compare the actual messages, including provenance, not just the musical checksum.
// This sample has an independently checked positive 24 frames/tick. Do not use a
// single wide query as the oracle for sub-frame timing (see BoundaryCases).
static class QueryCost
{
    public static Func<MidiRenderEventDemandSnapshot> Demand(MidiRenderPlan plan) => Midora.PlaybackChecks.Prefetch.Capture(plan);
    public static void Run(int round)
    {
        const int seconds = 3;
        var sorter = typeof(CanonicalCompiledResult).Assembly.GetType("Midora.Compiler.BoundedCanonicalMidiRenderEventSorter")!;
        var record = sorter.GetNestedType("SortRecord", BindingFlags.NonPublic)!;
        var sortSize = (int)typeof(Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(record).Invoke(null, null)!;
        int pageSize = Unsafe.SizeOf<CanonicalMidiRenderEvent>();
        Log(new { test = "size", pageSize, sortSize, minPageCount = CanonicalMidiRenderEventPage.MaximumRecordCount, floor = sortSize * 4096 + pageSize * 2 * CanonicalMidiRenderEventPage.MaximumRecordCount });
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
                foreach (int step in steps)
                {
                    var one = Snapshot.Of(proc);
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    int c = 0, q = 0;
                    double total = 0, peak = 0;
                    for (long i = 0; i < plan.TotalFrameCount; i += step)
                    {
                        long end = Math.Min(i + step, plan.TotalFrameCount);
                        var x = Now;
                        foreach (var m in provider.Query(i, end, demand()))
                        {
                            if (c == reference.Length || m != reference[c] || m.Scheduled.SampleFrame < i || m.Scheduled.SampleFrame >= end)
                                throw new InvalidDataException($"Wrong event {c} in [{i},{end})");
                            c++;
                        }
                        double dur = Now - x;
                        total += dur; peak = Math.Max(peak, dur);
                        q++;
                    }
                    long alloc = GC.GetAllocatedBytesForCurrentThread() - bytes; var b = Snapshot.Of(proc);
                    Require(c == reference.Length, "Missing events");
                    Log(new { test = "query", rate, tracks = n, kind, round, step, c, q, total, peak, alloc, sig.Musical, sig.Exact, io = b.Minus(one) });
                }
            }
    }
}
