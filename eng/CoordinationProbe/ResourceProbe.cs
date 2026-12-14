using System.Diagnostics;
using Midora.Application;
using Midora.Audio;
using Midora.Common;
using Midora.Common.Coordination;

namespace Midora.CoordinationProbe;

internal static class ResourceProbe
{
    internal static async Task<int> RunAsync(Fixtures files)
    {
        try { return await ExerciseAsync(files); }
        finally
        {
            files.Verify();
            foreach (var root in new[] { files.A, files.B })
            {
                foreach (string file in new[] { "recent.json", "settings.json", "catalog.json" })
                    File.Delete(Path.Combine(root, file));
                foreach (var dir in new[] { "content", "runs", "exchange", "cache" })
                {
                    string path = Path.Combine(root, dir);
                    if (!Directory.Exists(path)) continue;
                    _ = OwnedWorkDirectory.Clear(path, dir switch
                    {
                        "content" => WorkArea.Content, "cache" => WorkArea.AudioCache, _ => WorkArea.Temporary
                    });
                    Directory.Delete(path);
                }
            }
        }
    }

    private static async Task<int> ExerciseAsync(Fixtures files)
    {
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
        await using var a = new Peer(files, 0);
        await using var b = new Peer(files, 2);
        await using var c = new Peer(files, 1);
        await using var d = new Peer(files, 3);
        Peer[] peers = [a, b, c, d];
        await Task.WhenAll(peers.Select(p => p.ReadyAsync()));
        long peak = 0;
        async Task<string[]> Race(string cmd, params Peer[] group)
        {
            barrier.Reset();
            await Task.WhenAll(group.Select(p => p.ExpectAsync("resource-race-" + cmd, "ARMED")));
            barrier.Set();
            var answers = await Task.WhenAll(group.Select(p => p.ReadAsync()));
            peak = Math.Max(peak, group.Sum(p => p.Sample()));
            if (peak >= 512L * 1024 * 1024) throw new InvalidOperationException("Memory guard.");
            return answers;
        }
        await Task.WhenAll(peers.Select(p => p.ExpectAsync("resource-draft", "OK")));
        var replies = await Race("save", peers);
        for (int i = 0; i < 4; i += 2)
            if (!replies[i..(i + 2)].Order().SequenceEqual(["OK", "PreferenceConflict"]))
                throw new InvalidDataException(string.Join(",", replies));
        await b.ExpectAsync("resource-scan", "PreferenceConflict");
        if ((await Race("auto", a, b)).Any(v => v != "OK")) throw new IOException("Picker merge.");
        var settings = new ApplicationPreferencesStore(Path.Combine(files.A, "settings.json")).Load().Preferences;
        if (settings.SoundFonts.Count != 1 || settings.RecentDirectories.AudioRender is null
            || settings.RecentDirectories.OpenProject is null) throw new IOException("Lost settings.");
        await b.ExpectAsync("resource-draft", "OK");
        await b.ExpectAsync("resource-scan", "OK");
        if ((await Race("mru", a, b)).Any(v => v != "Applied")) throw new IOException("MRU merge.");
        await a.ExpectAsync("resource-count", "2");
        await a.ExpectAsync("resource-clear", "Applied");
        await b.ExpectAsync("resource-count", "0");
        await b.ExpectAsync("resource-mru", "Applied");
        await a.ExpectAsync("resource-count", "1");
        Console.WriteLine("PASS two-root stale drafts, scan, disjoint automatic updates and MRU");
        barrier.Reset();
        await a.ExpectAsync("resource-creating", "ARMED");
        await b.ExpectAsync("resource-clean", "0");
        barrier.Set();
        if (await a.ReadAsync() != "OK") throw new IOException("Cleaned a creator.");
        await Task.WhenAll(peers.Select(p => p.ExpectAsync("resource-hold", "OK")));
        if ((await Race("clean", peers)).Any(v => v != "0")) throw new IOException("Unsafe cleanup.");
        await Task.WhenAll(peers.Select(p => p.ExpectAsync("resource-verify", "undomidiexchange")));
        await Task.WhenAll(peers.Select(p => p.ExpectAsync("resource-open", "OK")));
        await c.ExpectAsync("resource-seed", "True");
        barrier.Reset();
        await d.ExpectAsync("resource-blocked", "ARMED");
        await c.ExpectAsync("resource-budget", "600/300");
        await d.AbortAsync();
        long recovery = Stopwatch.GetTimestamp();
        while (true)
        {
            string status = await c.SendAsync("resource-publish");
            if (status == "True") break;
            if (status != "False" || Stopwatch.GetElapsedTime(recovery) > TimeSpan.FromSeconds(8))
                throw new IOException("Unrecovered quota: " + status);
            await Task.Delay(50);
        }
        Console.WriteLine($"Owner death to admission ms={Stopwatch.GetElapsedTime(recovery).TotalMilliseconds:F2}");
        int collected = 0;
        for (int attempt = 0; attempt < 20 && collected < 3; attempt++)
        {
            if (attempt != 0) await Task.Delay(50);
            collected += int.Parse(await c.SendAsync("resource-clean"));
        }
        if (collected != 3) throw new IOException($"Expected three remaining dead directories, got {collected}.");
        await c.ExpectAsync("resource-budget", "900/0");
        string sample = await c.SendAsync("resource-allocation");
        if (!sample.StartsWith("records=900 ", StringComparison.Ordinal)) throw new IOException(sample);
        Console.WriteLine("Disk sample: " + sample);
        await c.ExpectAsync("resource-verify", "undomidiexchange");
        Console.WriteLine("PASS four process cleanup and owner death with pending reservation");
        List<double> times = [];
        Random random = new(126);
        for (int i = 0; i < 100; i++)
        {
            if (i != 0) await Task.WhenAll(a.ExpectAsync("resource-open", "OK"), b.ExpectAsync("resource-open", "OK"));
            await a.ExpectAsync("resource-seed", "True");
            long begin = Stopwatch.GetTimestamp();
            var winners = random.Next(2) == 0 ? await Race("publish", a, b) : await Race("publish", b, a);
            times.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
            if (!winners.Order().SequenceEqual(["False", "True"]))
                throw new InvalidDataException($"Quota seed=126 round={i} result={string.Join(",", winners)}");
            await b.ExpectAsync("resource-budget", "900/0");
            await Task.WhenAll(a.ExpectAsync("resource-close", "OK"), b.ExpectAsync("resource-close", "OK"));
        }
        times.Sort();
        Console.WriteLine($"PASS 100x 600+300+300/1000 seed=126 IPC+race ms p50={times[49]:F2} p95={times[94]:F2} p99={times[98]:F2} max={times[^1]:F2} childrenPeakSum={peak}");
        return 0;
    }
}
