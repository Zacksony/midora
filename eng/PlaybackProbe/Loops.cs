using static Sample;
using static AudioRef;

// The product restart path runs through the frozen Worker. Prototype and
// frontier cases use a direct endpoint, in their own isolated process.
static class Loops
{
    public static void Run(string suite)
    {
        if (suite == "loops") Libraries.Load(false);
        foreach (var x in Spec.All)
        {
            SessionId = suite + "-" + x.Tag;
            if (suite == "restart")
            {
                Restarts.Restart(x, 33);
                if (x.Tag == "odd") Restarts.Restart(x, 1);
                continue;
            }
            if (x.IsZero || suite == "endpoint" && x.Tag is not ("odd" or "tiny" or "silent" or "one")) continue;
            using var p = x.Build();
            using var s = Session(p, false);
            var r = s.CompileForPlayback(x.Start, x.End);
            if (!r.IsConsumable) throw new Exception(string.Join(";", r.Diagnostics.Take(2)));
            var plan = MidiRenderPlanAdapter.CreateRealtime(r, 48000);
            Check(x, plan);
            if (suite == "endpoint") { Frontier.Run(x, plan); continue; }
            if (suite == "prototype")
            {
                if (plan.TotalFrameCount <= Cycle.LimitFrames)
                    CheckSource.Live(x, plan, "short", x.Tag switch { "one" => 120001, "tiny" => 10001, "sub" => 1001, "odd" => 17, _ => 13 }, false);
                if (x.Tag is "odd" or "tempo" or "long" or "limit" or "silent") CheckSource.Live(x, plan, "ahead", x.Tag switch { "long" => 2, "tempo" => 3, _ => 19 }, false);
                if (x.Tag == "odd") CheckSource.Live(x, plan, "short", 19, true);
                continue;
            }
            if (x.Tag == "odd") Epoch.Run(plan);
            var a = Now;
            var pcm = Render(plan, 257);
            var render = Ms(a);
            var pcm2 = Render(plan, 1301);
            bool equal = MemoryMarshal.AsBytes(pcm.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(pcm2.AsSpan()));
            var first = Array.FindIndex(pcm, f => Math.Abs(f) > 0.0000001f);
            var peak = pcm.Max(t => Math.Abs(t));
            Log(new
            {
                test = "ref",
                x.Tag,
                render,
                frames = pcm.Length / 2,
                first = first < 0 ? -1 : first / 2,
                peak,
                equal,
                sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(MemoryMarshal.AsBytes(pcm.AsSpan())))
            });
            Require(equal && pcm.All(float.IsFinite) && peak <= AudioMasterSettings.LimiterCeilingV2 + 0.000001f &&
                (x.Loud ? peak >= 0.89125f : x.Tag == "one" || first >= 0), "Single-cycle PCM mismatch");
            if (plan.TotalFrameCount <= Cycle.LimitFrames) Cycle.Offline(x, plan, pcm, "short", plan.TotalFrameCount < 512 ? 10001 : 3001);
            Cycle.Offline(x, plan, pcm, "ahead", x.Tag switch { "long" => 3, "tempo" => 6, "odd" => 25, _ => 12 });
        }
    }
}
