using static Sample;
using Midora.PlaybackChecks;

static class PrefetchCases
{
    public static void Run(int pass, bool live)
    {
        const int seconds = 18;
        foreach (int rate in new[] { 1600, 16000 })
            foreach (int n in new[] { 16, 400 })
                foreach (int span in pass % 3 == 0 ? new[] { 0, 12000 } : new[] { 12000, 0 })
                {
                    SessionId = $"{pass}-{rate}-{n}-prefetch{span}";
                    using var p = Source.Midi(seconds, n, seconds * rate / 16);
                    using var s = Session(p, live);
                    var plan = s.GetOrCreateRealtimeRenderPlan(s.CompileForPlayback(0, null), 48000, p.PureMidiTracks.Select(t => t.Id).ToHashSet());
                    var sig = Source.Check(plan, seconds, rate, n, "active");
                    ulong expected = 37; int count = 0;
                    foreach (var message in plan.EventPageProvider!.Query(0, plan.TotalFrameCount))
                    {
                        expected = Prefetch.Mix(expected, message); count++;
                    }
                    Prefetch test = new(plan, span);
                    Log(new { test = "experiment", rate, tracks = n, span, seconds, notes = seconds * rate, observe = true, sig.Exact, sig.Musical, count });
                    if (live)
                    {
                        using var tap = new Tap(Backend());
                        using var ctrl = new PlaybackController(s, tap, new(-90, true));
                        Require(ctrl.WarmUpAudioBackend() == 48000, "Unexpected device rate");
                        tap.Transform = actual => { test = new Prefetch(actual, span); return test.Wrap(); };
                        Trial.Play(SessionId + "-C", s, ctrl, tap, seconds, 0, false, 16, messages: count);
                        Require(test.Hash == expected && test.Returned == count, "Different prefetched MIDI");
                    }
                    else Prefetch.Exercise(plan, test, pass, n);
                    Log(new
                    {
                        test = "pre",
                        rate,
                        n,
                        pass,
                        span,
                        test.Pages,
                        test.Requested,
                        test.Max,
                        test.Ident,
                        test.Fallback,
                        test.Dropped,
                        test.Returned,
                        count,
                        checkedSlices = live ? 0 : 60,
                        agree = live ? (bool?)(expected == test.Hash) : null
                    });
                }
    }
}
