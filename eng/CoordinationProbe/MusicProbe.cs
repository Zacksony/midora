using System.Diagnostics;
using Midora.Application.MusicClipboard;
using Midora.Common;

namespace Midora.CoordinationProbe;

internal static class MusicProbe
{
    internal static async Task<int> RunAsync(Fixtures files, bool timeline, bool transactions, bool load, bool markerLoad, bool parameterLoad, bool structureLoad, bool arrangementLoad, bool timingLoad, bool logical)
    {
        var paths = MidoraProgramData.Resolve(files.A);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
        try
        {
            if (load) return await MusicLoadProbe.RunAsync(files, barrier, markerLoad, parameterLoad, structureLoad, arrangementLoad, timingLoad, logical);
            if (timeline) return await TimelineProbe.RunAsync(files);
            if (transactions) return await TimelineProbe.TransactionsAsync(files, barrier);
            await CrashAsync(files, barrier);
            await RacesAsync(files, barrier);
            ExerciseBounds(paths);
            foreach (int group in new[] { 1, 2, 4 })
                await MeasureAsync(files, barrier, group);
            await using var restart = new Peer(files, 0);
            await restart.ReadyAsync();
            await restart.ExpectAsync("music-collect", "1/0");
            if (!(await restart.SendAsync("music-read")).StartsWith("end", StringComparison.Ordinal))
                throw new InvalidDataException("Last generation not retained.");
            Console.WriteLine("PASS after all participants exit: one generation, no preparation; independent reader");
            return 0;
        }
        finally
        {
            CleanupStorage(files);
        }
    }

    internal static void CleanupStorage(Fixtures files, bool secondInstallation = false)
    {
        files.Verify();
        var paths = MidoraProgramData.Resolve(secondInstallation ? files.B : files.A);
        foreach (string root in new[] { paths.DataRoot, paths.TemporaryRoot })
        {
            if (!Directory.Exists(root)) continue;
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected probe root.");
            Directory.Delete(root, recursive: true);
        }
    }
    internal static async Task<int> AfterReleaseAsync(Fixtures files)
    {
        MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(files.A));
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
        try
        {
            await CrashAsync(files, barrier, observeRelease: true);
            return 0;
        }
        finally { CleanupStorage(files); }
    }

    private static async Task CrashAsync(Fixtures files, EventWaitHandle barrier, bool observeRelease = false)
    {
        await using var survivor = new Peer(files, 0);
        await survivor.ReadyAsync();
        await survivor.ExpectAsync("music-write base", "Copied");
        foreach (var stage in new[] { MusicStage.Reserved, MusicStage.FirstPage, MusicStage.Flushed,
            MusicStage.Verified, MusicStage.Placed, MusicStage.BeforeSwitch, MusicStage.Switched })
        {
            barrier.Reset();
            await using var victim = new Peer(files, 1);
            await victim.ReadyAsync();
            await victim.ExpectAsync("music-wait next " + stage, "ARMED");
            if (observeRelease)
            {
                using var view = new MusicSlotFiles(MidoraProgramData.Resolve(files.A));
                string ticket = Directory.GetFiles(view.Work, "*.hold").Single();
                Guid writer = Guid.ParseExact(Path.GetFileNameWithoutExtension(ticket), "N");
                await victim.AbortAsync();
                Console.WriteLine($"exit at {stage}: work={string.Join(',', Directory.GetFiles(view.Work).Select(Path.GetExtension))}");
                await MusicBaselineProbe.ObserveReleaseAsync(view, writer);
            }
            else await victim.AbortAsync(); // Preserve the original unconditioned C1 gate.
            await survivor.ExpectAsync("music-read", stage == MusicStage.Switched ? "next:D" : "base:D");
            // Process exit and release of Windows file/claim handles can be
            // observed at different times. Keep the immediate gate strict; if
            // it fails, record what remained after the real maintenance path.
            string collected = await survivor.SendAsync("music-collect");
            if (collected != "1/0")
            {
                using var filesAtExit = new MusicSlotFiles(MidoraProgramData.Resolve(files.A));
                var pending = string.Join(",", Directory.GetFiles(filesAtExit.Work).Select(Path.GetExtension));
                string maintained = await survivor.SendAsync("music-maintain");
                throw new InvalidOperationException($"Exit at {stage}: immediate {collected} ({pending}), maintenance {maintained}; expected 1/0.");
            }
            Console.WriteLine($"PASS terminated at {stage}");
        }
    }

    private static async Task RacesAsync(Fixtures files, EventWaitHandle barrier)
    {
        await using var a = new Peer(files, 0);
        await using var b = new Peer(files, 1);
        await using var c = new Peer(files, 2);
        await using var d = new Peer(files, 3);
        await Task.WhenAll(a.ReadyAsync(), b.ReadyAsync(), c.ReadyAsync(), d.ReadyAsync());
        await b.ExpectAsync("music-hold", "HELD");
        await c.ExpectAsync("music-see", "OK");
        await a.ExpectAsync("music-write Y", "Copied");
        await c.ExpectAsync("music-clear", "False");
        await c.ExpectAsync("music-see", "OK");
        await c.ExpectAsync("music-clear", "True");
        await d.ExpectAsync("music-collect", "1/0");
        await b.ExpectAsync("music-release", "next:D");
        await d.ExpectAsync("music-collect", "0/0");
        Console.WriteLine("PASS slow reader / stale and fresh clear / fourth-party collector");

        barrier.Reset();
        await a.ExpectAsync("music-wait slow BeforeSwitch", "ARMED");
        await b.ExpectAsync("music-write fast", "Copied");
        await c.ExpectAsync("music-read", "fast:D");
        barrier.Set();
        if (await a.ReadAsync() != "Copied") throw new IOException("Late writer lost.");
        await d.ExpectAsync("music-read", "slow:D");
        Console.WriteLine("PASS last commit wins, not first/last invocation");

        const int seed = 17501;
        var random = new Random(seed);
        long[] times = new long[100];
        string expected = "slow:D";
        for (int i = 0; i < 100; i++)
        {
            barrier.Reset();
            var first = random.Next(2) == 0 ? a : b;
            var second = first == a ? b : a;
            var stage = random.Next(2) == 0 ? "Verified" : "BeforeSwitch";
            string left = $"a{i}", right = $"b{i}";
            await d.ExpectAsync("music-hold", "HELD");
            await Task.WhenAll(first.ExpectAsync($"music-wait {left} {stage}", "ARMED"),
                second.ExpectAsync($"music-wait {right} BeforeSwitch", "ARMED"));
            long race = Stopwatch.GetTimestamp();
            barrier.Set();
            var answers = await Task.WhenAll(first.ReadAsync(), second.ReadAsync(), c.SendAsync("music-collect"));
            times[i] = Stopwatch.GetElapsedTime(race).Ticks;
            if (answers[0] != "Copied" || answers[1] != "Copied")
                throw new InvalidDataException($"seed={seed}, round={i}: {string.Join(",", answers)}");
            await d.ExpectAsync("music-release", expected);
            expected = await c.SendAsync("music-read");
            if (expected != left + ":D" && expected != right + ":D")
                throw new InvalidDataException($"seed={seed}, round={i}, stale={expected}");
            await c.ExpectAsync("music-collect", "1/0");
        }
        await d.ExpectAsync("music-hold", "HELD");
        await a.ExpectAsync("music-write last", "Copied");
        await b.ExpectAsync("music-collect", "2/0");
        await d.AbortAsync();
        long begin = Stopwatch.GetTimestamp();
        await b.ExpectAsync("music-maintain", "1/0");
        Console.WriteLine($"reader exit maintenance elapsedMs={Stopwatch.GetElapsedTime(begin).TotalMilliseconds:F2}");
        Array.Sort(times);
        Console.WriteLine($"PASS four processes / 100 rounds seed={seed}, terminated reader; post-barrier IPC+race ms p50/p95/p99/max=" +
            string.Join("/", new[] { 49, 94, 98, 99 }.Select(i => TimeSpan.FromTicks(times[i]).TotalMilliseconds.ToString("F2"))));
    }

    private static async Task MeasureAsync(Fixtures files, EventWaitHandle barrier, int group)
    {
        Peer[] peers = Enumerable.Range(0, group).Select(i => new Peer(files, i)).ToArray();
        try
        {
            await Task.WhenAll(peers.Select(p => p.ReadyAsync()));
            long peak = 0;
            Console.WriteLine("n round count shape blob bytes first flush validate switch cleanup acquireDecodeRelease allocated heap private peakWs handles");
            int round = 0;
            foreach (int count in new[] { 1_000_000, 1_000_000, 400_000, 0, 1, 4095, 4096, 4097, 1_000_000 })
            {
                barrier.Reset();
                string shape = count == 400_000 || round == 8 ? "sparse" : "dense";
                int blob = count == 4097 ? 16 * 1024 * 1024 + 1 : 0;
                string label = round == 8 ? "end" : $"r{round:D2}";
                await Task.WhenAll(peers.Select((p, i) => p.ExpectAsync(
                    $"music-measure {label}{i} {count} {shape} {blob}", "ARMED")));
                barrier.Set();
                var replies = await Task.WhenAll(peers.Select(p => p.ReadAsync()));
                foreach (var reply in replies)
                {
                    if (reply.Split(' ').Length != 12) throw new IOException("Measure: " + reply);
                    Console.WriteLine($"{group} {round} {count} {shape} {blob} {reply}");
                }
                using var parent = Process.GetCurrentProcess();
                peak = Math.Max(peak, peers.Sum(p => p.Sample()) + parent.PeakWorkingSet64);
                if (peak >= 1L << 30) throw new InvalidOperationException("Music probe memory guard.");
                await peers[0].ExpectAsync("music-collect", "1/0");
                round++;
            }
            Console.WriteLine($"PASS processes={group} upperPeakWS={peak}");
        }
        finally
        {
            foreach (var peer in peers) await peer.DisposeAsync();
        }
    }

    private sealed class DependencyStress() : MusicSource(new(Guid.NewGuid(), 1, 0, 0, 1,
        1, 0, 1_000_000, 4_000_000))
    {
        internal override MusicEdge EdgeAt(int index) => new(6 + index / 5, 1 + index % 5);
        internal override MusicNote NoteAt(int index) => new(0, 1, 0, 127, 127, 1_000_000);
    }

    private sealed class CancelBytes(CancellationTokenSource cancel) : MusicStaging
    {
        internal long Signal;
        internal override void Bytes(int offset, ReadOnlySpan<byte> bytes)
        {
            if (offset != 4 * 1024 * 1024) return;
            Signal = Stopwatch.GetTimestamp();
            cancel.Cancel();
        }
    }

    private static void ExerciseBounds(MidoraProgramDataPaths paths)
    {
        MusicSlot slot = new(paths, fixture: true);
        long start = Stopwatch.GetTimestamp();
        var result = slot.Publish(new DependencyStress(), () => true);
        if (result.Outcome != MusicOutcome.Copied) throw new IOException("Dependency stress failed.");
        using (var reader = slot.Acquire())
        {
            var layout = reader.Decode();
            if (layout.Edges != 4_000_000 || layout.Nodes != 1_000_000) throw new InvalidDataException();
        }
        Console.WriteLine($"PASS full dependency table publish+read ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}");
        var sample = new SyntheticMusic("cancel", 0, false, 16 * 1024 * 1024);
        if (slot.Publish(sample, () => true).Outcome != MusicOutcome.Copied) throw new IOException();
        using var cancel = new CancellationTokenSource();
        var sink = new CancelBytes(cancel);
        try
        {
            slot.Paste(() => sink, () => true, _ => throw new InvalidDataException(), cancel.Token);
            throw new InvalidDataException("Missed cancellation.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Console.WriteLine($"PASS long field cancel to release ms={Stopwatch.GetElapsedTime(sink.Signal).TotalMilliseconds:F2}");
        }
    }
}
