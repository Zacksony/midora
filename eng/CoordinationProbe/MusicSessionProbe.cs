using System.Diagnostics;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

internal sealed class MusicSessionProbe(Fixtures files, EventWaitHandle barrier, MusicTreeGuard guard)
{
    private readonly List<Peer> _peers = [];
    private readonly MidoraProgramDataPaths _paths = MidoraProgramData.Resolve(files.A);
    private readonly Dictionary<string, List<double>> _times = [];
    private long _peakDisk, _peakReserved;
    private int _round;

    internal static async Task<int> RunAsync(Fixtures files, string mode, string? family)
    {
        MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(files.A));
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
        using var guard = new MusicTreeGuard();
        var session = new MusicSessionProbe(files, barrier, guard);
        try
        {
            switch (mode)
            {
                case "--music-guard":
                    await session.OpenAsync(1);
                    guard.TripForTest();
                    await session._peers[0].Child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                    guard.VerifyTrip();
                    break;
                case "--music-matrix":
                    await session.MatrixAsync();
                    break;
                case "--music-sizes":
                    await session.SizesAsync(family);
                    break;
                case "--music-paste":
                    await session.PasteComparisonAsync(family);
                    break;
                case "--music-smoke":
                case "--music-soak":
                    await session.CycleAsync(mode == "--music-soak");
                    break;
                default: throw new ArgumentException("Unknown session.");
            }
            if (mode != "--music-guard") await session.RestartAsync();
            await session.CloseAsync();
            guard.Check();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"First failure at round {session._round}: {ex}");
            try { await session.CloseAsync(); }
            catch (Exception cleanup) { Console.Error.WriteLine(cleanup); }
            throw;
        }
        MusicProbe.CleanupStorage(files);
        if (mode == "--music-guard") Console.WriteLine("PASS guard stopped the registered participant");
        else session.Results();
        return 0;
    }

    private async Task OpenAsync(int count)
    {
        for (int i = 0; i < count; i++)
        {
            var peer = new Peer(files, 2 * i);
            _peers.Add(peer);
            guard.Register(peer);
        }
        await Task.WhenAll(_peers.Select(p => p.ReadyAsync()));
        if (_peers.Select(p => p.Root).Distinct().Count() != 1 || _peers.Select(p => p.Instance).Distinct().Count() != count)
            throw new IOException("Invalid participant identities.");
    }

    private async Task CloseAsync()
    {
        barrier.Set();
        List<Exception> failures = [];
        foreach (var peer in _peers)
        {
            guard.Unregister(peer);
            try { await peer.DisposeAsync(); }
            catch (Exception ex) { failures.Add(ex); }
        }
        _peers.Clear();
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private async Task RestartAsync()
    {
        await _peers[0].ExpectAsync("music-cut direct", "Cut");
        await CloseAsync();
        Ledger(1, "closed");
        await OpenAsync(1);
        await _peers[0].ExpectAsync("music-paste direct", "Redone");
        await _peers[0].ExpectAsync("music-official maintain", "0/0");
        Ledger(0, "restart");
    }

    private void Ledger(int generations, string? phase = null)
    {
        using var storage = new MusicSlotFiles(_paths);
        using var gate = storage.Enter();
        var (used, reserved) = new MusicStorageBudget(storage, MusicLimits.Quota, false).Check(0);
        int actual = Directory.GetFiles(storage.Data, "*.music").Length;
        if (actual != generations || (phase == "reserved" ? reserved <= 0 : reserved != 0) || generations == 0 && used != 0)
            throw new IOException($"generation count={actual}/{generations} used={used} reserved={reserved}");
        _peakDisk = Math.Max(used, _peakDisk);
        _peakReserved = Math.Max(reserved, _peakReserved);
        if (phase != null) Console.WriteLine($"slot {phase} generations={generations} used={used} reserved={reserved}");
    }

    private static readonly string[] Timeline = ["direct", "logical", "channel", "template-note", "template-point"];
    private static readonly string[] Cases = [
        .. Timeline, "marker",
        .. new[] { "conductor", "opaque", "raw", "inst2", "inst3", "points", "lane" }.Select(s => "event " + s),
        .. Enum.GetValues<Kind>().Where(k => MusicCapability.Query(k).Adapter == MusicAdapter.StructureV3).Select(k => "structure " + k),
        .. Enum.GetValues<Kind>().Where(k => MusicCapability.Query(k).Adapter == MusicAdapter.ArrangementV3).Select(k => "arrangement " + k)
    ];

    private static string Command(string sample, string action) => sample == "marker"
        ? $"music-marker {action} cycle"
        : Timeline.Contains(sample) ? $"music-{action} {sample}" : $"music-{sample} {action}";

    private async Task TimedAsync(Peer peer, string action, string request, string expected)
    {
        guard.Check(request);
        var watch = Stopwatch.StartNew();
        await peer.ExpectAsync(request, expected);
        if (!_times.TryGetValue(action, out var times)) _times.Add(action, times = []);
        times.Add(watch.Elapsed.TotalMilliseconds);
    }

    private void Results()
    {
        foreach (var (name, times) in _times)
        {
            double first = times[0];
            times.Sort();
            double P(double p) => times[(int)Math.Ceiling(p * times.Count) - 1];
            Console.WriteLine($"{name} n={times.Count} first={first:F2} p50={P(.5):F2} p95={P(.95):F2} p99={P(.99):F2} max={times[^1]:F2} ms");
        }
        Console.WriteLine($"PASS rounds={_round} sampledSlot={_peakDisk} maxReserved={_peakReserved}");
    }

    private async Task RoundAsync(Random rng, string sample, bool local = false)
    {
        int i = _round++ % _peers.Count;
        Peer At(int offset) => _peers[(i + offset) % _peers.Count];
        Peer a = At(0), b = At(local ? 0 : 1), c = At(2), d = At(3);
        await TimedAsync(a, "cut", Command(sample, "cut"), "Cut");
        if (!local && Timeline.Contains(sample) && _peers.Count == 4)
        {
            barrier.Reset();
            await b.ExpectAsync("music-read-pinned " + sample, "ARMED");
            await c.ExpectAsync("music-cut logical", "Cut");
            await d.ExpectAsync("music-official maintain", "2/0");
            Ledger(2, _round <= Cases.Length ? "pinned" : null);
            barrier.Set();
            if (await b.ReadAsync() != "Redone") throw new IOException("Pinned reader changed.");
            await d.ExpectAsync("music-official maintain", "1/0");
            await TimedAsync(d, "paste", "music-paste logical", "Redone");
        }
        else
        {
            if (rng.Next(2) != 0) await d.ExpectAsync("music-official maintain", "1/0");
            await TimedAsync(b, "paste", Command(sample, "paste"), "Redone");
        }
        await TimedAsync(c, "reclaim", "music-official maintain", "0/0");
        Ledger(0);
    }

    private async Task ReservationAsync()
    {
        barrier.Reset();
        await _peers[0].ExpectAsync("music-cut direct Reserved", "ARMED");
        Ledger(0, "reserved");
        barrier.Set();
        if (await _peers[0].ReadAsync() != "Cut") throw new IOException("Incomplete cut.");
        await _peers[1].ExpectAsync("music-paste direct", "Redone");
    }

    private async Task BatchAsync(Peer peer, string request, Func<Task>? whilePaused = null)
    {
        guard.Check(request);
        barrier.Reset();
        var watch = Stopwatch.StartNew();
        await peer.ExpectAsync("music-" + request, "ARMED");
        double ready = watch.Elapsed.TotalMilliseconds;
        if (whilePaused != null) await whilePaused();
        barrier.Set();
        string result = await peer.ReadAsync(150);
        if (!result.StartsWith("OK ", StringComparison.Ordinal)) throw new IOException($"{request}: {result}");

        static long Bytes(string directory) => new DirectoryInfo(directory)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);
        long temp = Bytes(_paths.CompilerRunsDirectory), input = Bytes(_paths.SessionContentDirectory);
        Console.WriteLine($"{request} ready={ready:F1} wall={watch.Elapsed.TotalMilliseconds:F1} {result} temp={temp} input={input}");
    }

    private async Task BulkAsync(int index)
    {
        Peer At(int offset) => _peers[(index + offset) % 4];
        string size = index % 2 == 0 ? "400000 dense" : "1000000 sparse";
        await BatchAsync(At(0), "logical-load copy " + size);
        Ledger(1, "current");
        await BatchAsync(At(1), "logical-load cancel " + size);
        await BatchAsync(At(1), "logical-load down " + size);
        await At(2).ExpectAsync("music-official see", "OK");
        await At(3).ExpectAsync("music-cut channel", "Cut");
        await At(2).ExpectAsync("music-official clear", "False");
        await At(0).ExpectAsync("music-paste channel", "Redone");
        await At(3).ExpectAsync("music-official maintain", "0/0");
        Ledger(0);
    }

    private async Task CycleAsync(bool longRun)
    {
        await OpenAsync(4);
        await ReservationAsync();
        foreach (int seed in new[] { 12401, 12402, 12403 })
        {
            var random = new Random(seed);
            for (int i = 0; i < 100; i++)
                await RoundAsync(random, Cases[random.Next(Cases.Length)]);
            guard.Report($"seed={seed} rounds={_round}");
        }
        if (!longRun) return;
        var elapsed = Stopwatch.StartNew();
        var rng = new Random(12404);
        int large = 0, minute = 0;
        while (elapsed.Elapsed.TotalMinutes < 30)
        {
            if (elapsed.Elapsed.TotalMinutes >= large * 5)
            {
                if (large == 3)
                {
                    await RestartAsync();
                    await CloseAsync();
                    await OpenAsync(4);
                }
                await BulkAsync(large++);
            }
            await RoundAsync(rng, Cases[rng.Next(Cases.Length)]);
            if (elapsed.Elapsed.TotalMinutes >= minute)
            {
                guard.Report($"soak={elapsed.Elapsed.TotalSeconds:F1}s rounds={_round} large={large}");
                minute++;
            }
            await Task.Delay(2000);
        }
        if (large != 6) throw new IOException("Incomplete soak.");
        guard.Report($"finished={elapsed.Elapsed.TotalSeconds:F1}s rounds={_round}");
    }

    private async Task PasteComparisonAsync(string? route)
    {
        if (route is not ("local" or "same" or "reopen" or "cross"))
            throw new ArgumentException("Choose local, same, reopen or cross for --music-paste.");

        // Two fresh runs with opposite ordering. Use identical .mpk input and
        // one warm-up per process; keep all heavy operations sequential.
        foreach (bool reverse in new[] { false, true })
        {
            await OpenAsync(route == "cross" ? 2 : 1);
            await Run(4097, "dense");
            await Run(1_000_000, reverse ? "sparse" : "dense");
            await Run(1_000_000, reverse ? "dense" : "sparse");
            guard.Report(route);
            if (!reverse) await CloseAsync();
        }

        async Task Run(int count, string shape)
        {
            string sample = $"{count} {shape} paged";
            if (route is "cross" or "reopen")
            {
                await BatchAsync(_peers[0], "load copy " + sample);
                Ledger(1, "copy");
                await BatchAsync(_peers[^1], "load paste " + sample);
            }
            else await BatchAsync(_peers[0], $"load {route} {sample}");
            if (route != "local")
            {
                Ledger(1, "current");
                await _peers[0].ExpectAsync("music-official see", "OK");
                await _peers[0].ExpectAsync("music-official clear", "True");
            }
            await _peers[^1].ExpectAsync("music-official maintain", "0/0");
            Ledger(0, "released");
            _round++;
        }
    }

    private async Task SizesAsync(string? family)
    {
        string[] families = ["load", "marker-load", "parameter-load", "structure-load", "arrangement-load", "timing-load", "logical-load"];
        if (family != null && !families.Contains(family))
            throw new ArgumentException("Unknown load family.");

        foreach (string adapter in families.Where(s => family == null || s == family))
        {
            // Sequential heavy requests, never four simultaneous million-object builders.
            foreach (int count in new[] { 0, 1, 4095, 4096, 4097, 400000, 1000000 })
            {
                bool holdLargeReader = adapter == "load" && count >= 400000;
                await OpenAsync(count == 4097 || holdLargeReader ? 4 : 2);
                foreach (string shape in count == 0 ? new[] { "dense" } : new[] { "dense", "sparse" })
                {
                    var source = _peers[shape == "dense" ? 0 : 1];
                    var target = _peers[shape == "dense" ? 1 : 0];
                    Task Run(Peer p, string action) => BatchAsync(p, $"{adapter} {action} {count} {shape} paged");
                    if (count == 0)
                    {
                        await Run(source, "empty");
                        continue;
                    }
                    await Run(source, "copy");
                    Ledger(1, "copy");
                    if (adapter == "logical-load")
                    {
                        await Run(target, "equal");
                        await Run(target, "up");
                        await Run(target, "cancel");
                    }
                    if (adapter == "load")
                    {
                        await Run(target, "cancel-page");
                        await Run(target, "cancel-ready");
                    }
                    string receive = adapter == "logical-load" ? "down" : "paste";
                    await Run(target, receive);
                    await Run(source, "cut");
                    await Run(target, receive);
                    if (holdLargeReader)
                    {
                        await BatchAsync(target, $"load pinned {count} {shape} paged", async () =>
                        {
                            await _peers[2].ExpectAsync("music-cut logical", "Cut");
                            await _peers[3].ExpectAsync("music-official maintain", "2/0");
                            Ledger(2, "pinned");
                        });
                        await _peers[3].ExpectAsync("music-official maintain", "1/0");
                        Ledger(1, "released");
                        await _peers[3].ExpectAsync("music-paste logical", "Redone");
                    }
                    else if (_peers.Count == 4)
                    {
                        await _peers[2].ExpectAsync("music-cut logical", "Cut");
                        await _peers[3].ExpectAsync("music-paste logical", "Redone");
                    }
                    else
                    {
                        await source.ExpectAsync("music-official see", "OK");
                        await source.ExpectAsync("music-official clear", "True");
                    }
                    await target.ExpectAsync("music-official maintain", "0/0");
                    Ledger(0);
                    _round++;
                }
                guard.Report($"{adapter} {count}");
                await CloseAsync();
            }
        }
        await OpenAsync(1);
    }

    private async Task SaveDuringTransferAsync()
    {
        // All four processes share the physical root. Never use the user’s project or clipboard.
        using var seed = new Midora.Domain.MidoraProject(480);
        var packages = new Midora.Persistence.MidoraProjectPackageV1("1.0.0");
        await packages.SaveCopyAsync(seed, files.P, overwriteAuthorized: false);
        var (owner, reader, writer, collector) = (_peers[0], _peers[1], _peers[2], _peers[3]);
        await owner.ExpectAsync("editor-open", "Opened");
        await owner.ExpectAsync("editor-dirty", "OK");
        await writer.ExpectAsync("music-cut direct", "Cut");
        await collector.ExpectAsync("music-official see", "OK");
        await owner.ExpectAsync("editor-publish", "BeforePublish");
        await owner.ExpectAsync("resume", "BeforeAtomicReplace");
        barrier.Reset();
        await reader.ExpectAsync("music-read-pinned direct", "ARMED");
        await writer.ExpectAsync("music-cut logical", "Cut");
        await collector.ExpectAsync("music-official clear", "False");
        await collector.ExpectAsync("music-official maintain", "2/0");
        Ledger(2, "saving");
        await collector.ExpectAsync("p-name", "Occupied");
        await collector.ExpectAsync("p-object", "Occupied");
        await collector.ExpectAsync("staged-object", "Occupied");
        await owner.ExpectAsync("resume", "AfterPublish");
        await collector.ExpectAsync("p-object", "Occupied");
        barrier.Set();
        if (await reader.ReadAsync() != "Redone") throw new IOException("Lost reader during project save.");
        await owner.ExpectAsync("resume", "Published");
        await owner.ExpectAsync("editor-status", "P:False");
        await collector.ExpectAsync("music-official maintain", "1/0");
        await collector.ExpectAsync("music-paste logical", "Redone");
        await owner.ExpectAsync("editor-close", "OK");
        await reader.ExpectAsync("editor-open", "Opened");
        await reader.ExpectAsync("editor-close", "OK");
        await collector.ExpectAsync("music-official maintain", "0/0");
        Ledger(0);
        Console.WriteLine("PASS project Replace while reading, replacing and collecting the music slot");
    }

    private async Task MatrixAsync()
    {
        var rng = new Random(12400);
        foreach (int count in new[] { 1, 2, 4 })
        {
            await OpenAsync(count);
            foreach (string sample in Cases)
            {
                if (count == 1 && sample != "marker")
                {
                    await TimedAsync(_peers[0], "in-place", "music-in-place " + sample, "Local");
                    await _peers[0].ExpectAsync("music-official maintain", "0/0");
                    Ledger(0);
                }
                await RoundAsync(rng, sample, local: count == 1);
                Console.WriteLine($"PASS processes={count} {sample}");
            }
            if (count == 4) await SaveDuringTransferAsync();
            guard.Report($"matrix={count}");
            if (count < 4) await CloseAsync();
        }
    }
}
