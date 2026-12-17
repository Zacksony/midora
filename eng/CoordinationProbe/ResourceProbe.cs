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
        try
        {
            MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(files.A));
            MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(files.B));
            CheckLinkedDirectories(files);
            await ExerciseAsync(files);
            await SameRootAsync(files);
            return 0;
        }
        finally
        {
            files.Verify();
            MusicProbe.CleanupStorage(files);
            MusicProbe.CleanupStorage(files, secondInstallation: true);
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

    private static async Task ExerciseAsync(Fixtures files)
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
        await a.ExpectAsync("local-music-send-timeline direct", "Copied");
        await c.ExpectAsync("local-music-empty", "True");
        await c.ExpectAsync("local-music-send-timeline logical", "Copied");
        await Task.WhenAll(b.ExpectAsync("local-music-verify-timeline direct", "Verified"),
            d.ExpectAsync("local-music-verify-timeline logical", "Verified"));
        Console.WriteLine("PASS two installation roots: independent formal Direct/Logical generations, same-root readers");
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
        await b.ExpectAsync("resource-draft", "OK");
        var independent = File.ReadAllBytes(Path.Combine(files.B, "settings.json"));
        var publishedCatalog = File.ReadAllBytes(Path.Combine(files.A, "catalog.json"));
        await a.ExpectAsync("resource-drop-font", "OK");
        await b.ExpectAsync("resource-scan", "PreferenceConflict");
        if (!independent.SequenceEqual(File.ReadAllBytes(Path.Combine(files.B, "settings.json"))) ||
            !publishedCatalog.SequenceEqual(File.ReadAllBytes(Path.Combine(files.A, "catalog.json"))) ||
            new ApplicationPreferencesStore(Path.Combine(files.A, "settings.json")).Load().Preferences.SoundFonts.Count != 0)
            throw new IOException("A pending scan restored a removed font or altered a different installation.");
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
    }

    private static void CheckLinkedDirectories(Fixtures files)
    {
        files.Verify();
        // A real directory link points outside the collector root but never
        // outside this probe's disposable tree. No privilege changes.
        var cases = new (string Name, WorkArea Area, string Purpose)[]
        {
            ("runs", WorkArea.Temporary, "compiler-run"),
            ("exchange", WorkArea.Temporary, "midora-audio-host"),
            ("content", WorkArea.Content, "session"),
            ("cache", WorkArea.AudioCache, "session")
        };
        foreach (var area in cases)
        {
            string root = Directory.CreateDirectory(Path.Combine(files.A, area.Name)).FullName;
            string path;
            using (var owner = OwnedWorkDirectory.Create(root, area.Area, area.Purpose))
            {
                path = owner.DirectoryPath;
                string link = Path.Combine(path, area.Area == WorkArea.AudioCache ? "reusable" : "payload");
                try { Directory.CreateSymbolicLink(link, files.B); }
                catch (Exception e) when (e is UnauthorizedAccessException ||
                    e is IOException && (e.HResult & 0xffff) == 1314)
                {
                    Console.WriteLine("UNVERIFIED directory symlink: creation denied; no elevation attempted.");
                    return;
                }
            }
            try
            {
                if (!Directory.Exists(path) || OwnedWorkDirectory.Clear(root, area.Area) != 0 ||
                    !Directory.Exists(path) || !Directory.Exists(files.B))
                    throw new InvalidDataException("Collector traversed a link.");
            }
            finally
            {
                string link = Path.Combine(path, area.Area == WorkArea.AudioCache ? "reusable" : "payload");
                if (new DirectoryInfo(link).LinkTarget is { } target &&
                    Path.GetFullPath(target).Equals(files.B, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(link, recursive: false);
            }
            if (OwnedWorkDirectory.Clear(root, area.Area) != 1)
                throw new InvalidDataException("Expected cleanup only after removing the test link.");
        }
        Console.WriteLine("PASS directory links in all four areas preserved until unlinked by the test");
    }

    private static async Task SameRootAsync(Fixtures files)
    {
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
        await using var a = new Peer(files, 0);
        await using var b = new Peer(files, 2);
        await using var c = new Peer(files, 4);
        await using var d = new Peer(files, 6);
        Peer[] peers = [a, b, c, d];
        await Task.WhenAll(peers.Select(p => p.ReadyAsync()));
        if (peers.Select(p => p.Root).Distinct().Count() != 1 || peers.Select(p => p.Instance).Distinct().Count() != 4)
            throw new InvalidDataException("Expected four processes sharing one actual root.");
        async Task Together(string command, string expected)
        {
            barrier.Reset();
            await Task.WhenAll(peers.Select(p => p.ExpectAsync("resource-race-" + command, "ARMED")));
            barrier.Set();
            string[] results = await Task.WhenAll(peers.Select(p => p.ReadAsync()));
            if (results.Any(r => r != expected))
                throw new InvalidDataException($"{command}: {string.Join(",", results)}");
        }

        // The reader is in this controller, not in the process that owns these four directories.
        await d.ExpectAsync("resource-hold", "OK");
        await d.ExpectAsync("resource-open", "OK");
        var dirs = new (string Name, WorkArea Kind)[] {
            ("content", WorkArea.Content), ("runs", WorkArea.Temporary),
            ("exchange", WorkArea.Temporary), ("cache", WorkArea.AudioCache)
        }.Select(x => (Path: Directory.EnumerateDirectories(Path.Combine(files.A, x.Name)).Single(), x.Kind)).ToArray();
        var readers = new List<IDisposable>();
        try
        {
            foreach (var dir in dirs)
                readers.Add(OwnedWorkDirectory.ProtectReader(dir.Path, dir.Kind) ?? throw new IOException("Missing reader."));
            await d.ExpectAsync("resource-retire", "OK");
            await Together("clean", "0");
            if (dirs.Any(dir => !Directory.Exists(dir.Path))) throw new IOException("Live reader removed.");
        }
        finally { foreach (var reader in readers) reader.Dispose(); }
        await b.ExpectAsync("resource-clean", "4");
        await Together("hold", "OK");
        await Together("open", "OK");
        await Together("clean", "0");
        await Together("verify", "undomidiexchange");
        Console.WriteLine("PASS four same-root creators/collectors; retained four reader-pinned areas, reclaimed after release");

        await a.ExpectAsync("resource-seed", "True");
        await b.ExpectAsync("resource-read-seed", "Absent");
        barrier.Reset();
        await b.ExpectAsync("resource-cancel", "ARMED");
        await c.ExpectAsync("resource-budget", "600/300");
        barrier.Set();
        if (await b.ReadAsync() != "Cancelled") throw new InvalidDataException("Cancellation did not unwind.");
        await c.ExpectAsync("resource-budget", "600/0");
        await d.ExpectAsync("resource-publish", "True");
        await c.ExpectAsync("resource-measure", "900/0/1000/100/900/0");
        await b.ExpectAsync("resource-limit-500", "OK");
        await c.ExpectAsync("resource-measure", "900/0/500/0/900/400");
        await c.ExpectAsync("resource-publish", "False");
        await b.ExpectAsync("resource-limit-zero", "OK");
        await a.ExpectAsync("resource-publish", "False");
        await a.ExpectAsync("resource-read-seed", "408");
        await b.ExpectAsync("resource-measure", "900/0/0/0/900/900");
        await a.ExpectAsync("resource-close", "OK");
        await d.ExpectAsync("resource-close", "OK");
        await b.ExpectAsync("resource-measure", "0/0/0/0/0/0");
        await b.ExpectAsync("resource-publish", "False");
        await c.ExpectAsync("resource-measure", "0/0/0/0/0/0");
        Console.WriteLine("PASS private PCM, cancelled reservation, quota 1000->500->0, live/physical 900->0, no new writes");
    }
}
