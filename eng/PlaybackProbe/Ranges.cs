using static Sample;

// Timing outside CompileForPlayback only. We do not instrument the compiler,
// the event producer or any application binary.
static class Ranges
{
    static readonly (int Tracks, int Step)[] Groups = [(16, 0), (400, 0), (400, 512), (400, 12000), (16, 512), (16, 12000)];

    public static void Run(int round)
    {
        using var proc = Process.GetCurrentProcess();
        int[][] orders = [[0, 1, 2, 3, 4, 5], [5, 4, 3, 2, 1, 0], [2, 5, 0, 3, 1, 4]];
        for (int pass = 0; pass < orders.Length; pass++)
            foreach (int slot in orders[pass])
            {
                var (n, win) = Groups[slot];
                SessionId = $"range-{round}-{pass}-{n}-{win}";
                using var p = Source.Midi(10, n, 10000);
                using var s = new ProjectCompilationSession(p, executionMode: ProjectCompilationExecutionMode.Background);
                s.SetEffectiveSoundFontConfigurations(Fonts());
                Require(s.EnsureCurrentCompilationAsync().GetAwaiter().GetResult().IsConsumable, "Initial compile failed");
                var result = s.CompileForPlayback(0, null);
                var plan = s.GetOrCreateRealtimeRenderPlan(result, 48000, p.PureMidiTracks.Select(t => t.Id).ToHashSet());
                var provider = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
                var demand = QueryCost.Demand(plan);
                var records = new List<object>(43);
                using var cts = new CancellationTokenSource();
                using var go = new ManualResetEventSlim(win == 0);
                int pages = 0; long count = 0;
                var reader = win == 0 ? Task.CompletedTask : Task.Factory.StartNew(() =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        long scanned = 0;
                        for (long i = 0; i < plan.TotalFrameCount; i += win)
                        {
                            foreach (var e in provider.Query(i, Math.Min(plan.TotalFrameCount, i + win), demand())) scanned++;
                            if (++pages == 2) go.Set();
                            if (cts.IsCancellationRequested) return;
                        }
                        Require(scanned == 320016, "Unexpected record count");
                        count += scanned;
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                try
                {
                    Require(go.Wait(10000), "No demand progress");
                    for (int k = -3; k < 40; k++)
                    {
                        long tick = (k % 2 == 0 ? 2177 : 4213) + k * 3;
                        var old = s.PlaybackRangeCompilationCount;
                        var z = GC.CollectionCount(2);
                        var gg = GC.GetTotalPauseDuration();
                        var j = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
                        long a = GC.GetAllocatedBytesForCurrentThread();
                        double now = Now;
                        var comp = s.CompileForPlayback(tick, null);
                        double ms = Now - now;
                        long bytes = GC.GetAllocatedBytesForCurrentThread() - a;
                        double jit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - j).TotalMilliseconds;
                        double gc = (GC.GetTotalPauseDuration() - gg).TotalMilliseconds;
                        int g2 = GC.CollectionCount(2) - z;
                        Require(old + 1 == s.PlaybackRangeCompilationCount && comp.IsConsumable, "Unexpected range cache hit");
                        var h = Now;
                        var same = s.CompileForPlayback(tick, null);
                        double hit = Now - h;
                        Require(ReferenceEquals(comp, same) && old + 1 == s.PlaybackRangeCompilationCount, "Missing repeated range cache hit");
                        records.Add(new { k, tick, bytes, ms, hit, gc, g2, jit });
                        if ((k & 7) == 0)
                        {
                            proc.Refresh();
                            Require(proc.PrivateMemorySize64 < 5L << 30, "Range memory guard");
                        }
                    }
                }
                finally { cts.Cancel(); reader.GetAwaiter().GetResult(); }
                proc.Refresh();
                Log(new { test = "range", n, pass, win, pages, count, records, privateBytes = proc.PrivateMemorySize64 });
            }
    }
}
