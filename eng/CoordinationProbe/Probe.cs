using System.ComponentModel;
using System.Diagnostics;
using Midora.Application;
using Midora.Application.Coordination;
using Midora.Common.Coordination;

namespace Midora.CoordinationProbe;

internal sealed class Probe(Fixtures files)
{
    private const string Taken = "Occupied";
    private const string Won = "Acquired";
    private int _unavailable;
    private long _peak;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private void Report(string message) => Console.WriteLine($"+{_clock.ElapsedMilliseconds}ms {message}");

    private static void Check(bool condition, string step)
    {
        if (!condition)
            throw new InvalidOperationException(step);
    }

    private void Missing(string scenario, string error)
    {
        Report($"UNVERIFIED {scenario} {error}");
        _unavailable++;
    }

    internal async Task<int> RunAsync(bool projectsOnly)
    {
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier, out bool created);
        Check(created, "Barrier collision");
        files.PrepareProject();
        Report($"runtime={Environment.Version} filesystem={new DriveInfo(Path.GetPathRoot(files.Base)!).DriveFormat}");
        await using var a = new Peer(files, 0);
        await using var c = new Peer(files, 2);
        await Task.WhenAll(a.ReadyAsync(), c.ReadyAsync());
        Check(a.Instance != c.Instance && a.Root == c.Root, "Two processes in one test root required");
        if (!projectsOnly)
        {
            await a.ExpectAsync("legacy", "Primary");
            await c.ExpectAsync("legacy-marker", "Present");
            string legacy = await c.SendAsync("legacy");
            if (legacy == "ERROR UnauthorizedAccessException 5")
                Missing("same-user legacy v1 forwarding", legacy);
            else
            {
                Check(legacy == "Forwarded", legacy);
                await a.ExpectAsync("received", "test");
                Report("PASS two real processes: original v1 forwarding on the same application key");
            }
        }

        await using var b = new Peer(files, 1);
        await using var d = new Peer(files, 3);
        Peer[] peers = [a, b, c, d];
        await Task.WhenAll(b.ReadyAsync(), d.ReadyAsync());
        if (!projectsOnly)
        {
            await b.ExpectAsync("legacy-marker", "Missing");
            Report("PASS real legacy startup marker isolation, same/different root");
        }
        Check(a.Root == c.Root && b.Root == d.Root && peers.Select(p => p.Instance).Distinct().Count() == 4,
            "Root isolation");
        foreach (string key in new[] { "quota", "slot" })
        {
            await a.ExpectAsync(key, Won);
            await b.ExpectAsync(key, Won);
            await c.ExpectAsync(key, Taken);
            await d.ExpectAsync(key, Taken);
        }
        await ReleaseAll(peers);
        Report("PASS same-root exclusion, other-root independence (quota/slot keys only)");
        await RaceAsync(peers, barrier);
        await OriginAsync(a, b, barrier);
        await HandoffAsync(a, b, useReplace: true);
        File.Delete(files.Next);
        File.Delete(files.P);
        files.PrepareProject();
        await HandoffAsync(a, b, useReplace: false);
        await FirstSaveAsync(a, b);
        if (!projectsOnly)
        {
            await PinnedAsync(a, c, useReplace: true);
            await PinnedAsync(a, c, useReplace: false);
        }
        await ProjectTransactionsAsync(a, b, c, barrier);
        Sample(peers);
        if (projectsOnly)
        {
            await d.ExpectAsync("editor-open", "Opened");
            await d.ExpectAsync("editor-dirty", "OK");
            await d.ExpectAsync("editor-hold-next", "HANDOFF");
            await a.ExpectAsync("q", Taken);
            await d.ExpectAsync("cancel", "Cancelled");
            await d.ExpectAsync("editor-status", "P:True");
            await b.ExpectAsync("q", Won);
            await b.ExpectAsync("release", "OK");
            await d.ExpectAsync("editor-hold-next", "HANDOFF");
            await c.ExpectAsync("q", Taken);
        }
        else await d.ExpectAsync("p", Won);
        for (int i = 0; i < 10; i++)
        {
            await b.ExpectAsync("p", Taken);
            await a.ExpectAsync("p-object", Taken);
        }
        Report("PASS repeated contenders cannot acquire a live owner's path or ID");
        await d.AbortAsync();
        var recovery = Stopwatch.StartNew();
        int attempts = 0;
        string acquired;
        do
        {
            if (attempts > 0)
                await Task.Delay(20);
            acquired = await b.SendAsync("p");
            attempts++;
        } while (acquired == Taken && recovery.Elapsed < TimeSpan.FromSeconds(2));
        Check(acquired == Won, $"Owner death: {acquired} after {attempts} attempts");
        Report($"reacquired after {attempts} attempts, {recovery.ElapsedMilliseconds}ms");
        await a.ExpectAsync("p", Taken);
        Report("PASS process death releases all handles; new owner still exclusive");
        if (projectsOnly)
        {
            await b.ExpectAsync("release", "OK");
            await Task.WhenAll(a.ExpectAsync("editor-open", "Opened"), c.ExpectAsync("editor-q", "Opened"));
            await Task.WhenAll(b.ExpectAsync("p", Taken), a.ExpectAsync("q", Taken));
            await Task.WhenAll(a.ExpectAsync("editor-status", "P:False"), c.ExpectAsync("editor-status", "Q:False"));
            await Task.WhenAll(a.ExpectAsync("editor-close", "OK"), c.ExpectAsync("editor-close", "OK"));
            Report("PASS cancelled switch kept P; death during detached handoff released both P and Q for reopening");
        }
        Report($"childPeakSumMiB={_peak / 1048576.0:F1} unavailable={_unavailable}");
        return _unavailable == 0 ? 0 : 2;
    }

    private async Task ProjectTransactionsAsync(Peer a, Peer b, Peer c, EventWaitHandle barrier)
    {
        var packages = new Midora.Persistence.MidoraProjectPackageV1("1.0.0");
        using var seed = new Midora.Domain.MidoraProject(192);
        await packages.SaveCopyAsync(seed, files.P, overwriteAuthorized: true);
        await packages.SaveCopyAsync(seed, files.Q, overwriteAuthorized: true);
        async Task Race(string command, string winner, params string[] alternatives)
        {
            barrier.Reset();
            await Task.WhenAll(a.ExpectAsync(command, "ARMED"), b.ExpectAsync(command, "ARMED"));
            barrier.Set();
            var results = await Task.WhenAll(a.ReadAsync(), b.ReadAsync());
            Check(results.Count(x => x == winner) == 1 && results.Count(alternatives.Contains) == 1,
                $"{command}: {string.Join(',', results)}");
        }

        await Race("race-create", "Created", "Rejected");
        await Task.WhenAll(a.ExpectAsync("editor-close", "OK"), b.ExpectAsync("editor-close", "OK"));
        await using var created = await packages.OpenAsync(files.Created);
        await Race("race-open", "Opened", "Located", "InUse");
        await Task.WhenAll(a.ExpectAsync("editor-close", "OK"), b.ExpectAsync("editor-close", "OK"));
        await Task.WhenAll(a.ExpectAsync("editor-open", "Opened"), b.ExpectAsync("editor-q", "Opened"));
        await Task.WhenAll(a.ExpectAsync("editor-dirty", "OK"), b.ExpectAsync("editor-dirty", "OK"));
        await Task.WhenAll(a.ExpectAsync("editor-q", "Located"), b.ExpectAsync("editor-open", "Located"));
        await b.ExpectAsync("editor-relative", "Located");
        await c.ExpectAsync("editor-relative", "Located");
        await Task.WhenAll(a.ExpectAsync("editor-status", "P:True"), b.ExpectAsync("editor-status", "Q:True"));
        // No desktop calls. Record the process the desktop would authorize, including
        // a race caught only by OpenAsync, with two real, separate live owners.
        List<uint> offered = [];
        var opener = new ProjectOpenCoordinator(packages) { OfferOwnerForeground = offered.Add };
        async Task VerifyOwner(string path, Peer expected, bool preflight)
        {
            offered.Clear();
            try
            {
                if (preflight) await ProjectOpenCoordinator.CheckAvailabilityAsync(path, default, offered.Add);
                else await using (await opener.OpenAsync(path)) { }
                throw new InvalidOperationException("Duplicate project acquired.");
            }
            catch (ProjectInUseException occupied)
            {
                Check(occupied.Located && offered.Count == 1 && offered[0] == expected.ProcessId,
                    "Foreground handoff did not target the pipe server.");
            }
        }
        await VerifyOwner(files.P, a, preflight: true);
        await VerifyOwner(files.Q, b, preflight: false);
        Report("PASS process-specific foreground offers at preflight and final claim (recording only)");
        await a.ExpectAsync("editor-busy", "OK");
        await b.ExpectAsync("editor-open", "InUse");
        await a.ExpectAsync("editor-ready", "OK");
        await b.ExpectAsync("editor-copy-p", "Rejected");
        await Race("race-copy", "Copied", "Rejected");
        await using var copied = await packages.OpenAsync(files.Copy);
        Report("PASS real projects: concurrent creation/open/copy, reciprocal locate, busy owner, foreign overwrite denied");

        files.Link();
        await VerifyOwner(files.Alias, a, preflight: true);
        await b.ExpectAsync("editor-alias", "Located");
        await a.ExpectAsync("editor-copy-alias", "Rejected");
        if (files.ShortAlias() is { } shortName)
        {
            Check(WindowsStorageIdentity.Observe(shortName).File == WindowsStorageIdentity.Observe(files.P).File,
                "Short name did not identify the original project.");
            await b.ExpectAsync("editor-short", "Located");
            Report("PASS short and long name identify the same active project");
        }
        else Report("NOT TESTABLE: no distinct short file alias on this volume");
        var previous = WindowsStorageIdentity.Observe(files.P).File;
        await a.ExpectAsync("editor-publish", "BeforePublish");
        string staged = Directory.EnumerateFiles(files.Base, ".*.midora-temp-*").Single();
        var prepared = WindowsStorageIdentity.Observe(staged).File;
        Check(prepared.HasValue && prepared != previous, "Distinct staged project required");
        foreach (var step in new[] { "BeforeAtomicReplace", "AfterPublish", "Published" })
        {
            bool installed = step == "Published";
            Check(WindowsStorageIdentity.Observe(files.P).File == (installed ? prepared : previous)
                && WindowsStorageIdentity.Observe(files.Alias).File == previous, "Unexpected Replace identities");
            // Check each key separately: losing a composite claim only proves one is held.
            foreach (var contender in new[] { b, c })
            {
                await contender.ExpectAsync("p-name", Taken);
                await contender.ExpectAsync("p-object", Taken);
                await contender.ExpectAsync("alias-object", Taken);
                if (!installed) await contender.ExpectAsync("staged-object", Taken);
            }
            await a.ExpectAsync("resume", step);
        }
        await a.ExpectAsync("editor-status", "P:False");
        await b.ExpectAsync("editor-status", "Q:True");
        await b.ExpectAsync("editor-open", "Located");
        await c.ExpectAsync("editor-alias", "Opened");
        await Task.WhenAll(a.ExpectAsync("editor-close", "OK"), b.ExpectAsync("editor-close", "OK"),
            c.ExpectAsync("editor-close", "OK"));
        File.Delete(files.Alias);
        await using var published = await packages.OpenAsync(files.P);
        Report("PASS real Replace: name + old/new IDs protected at all three barriers; old alias independently reopened");
    }

    private static Task ReleaseAll(Peer[] peers) =>
        Task.WhenAll(peers.Select(peer => peer.ExpectAsync("release", "OK")));

    private void Sample(Peer[] peers)
    {
        _peak = Math.Max(_peak, peers.Sum(peer => peer.Sample()));
        Check(_peak < 512L * 1024 * 1024, "Small probe exceeded 512 MiB child memory guard.");
    }

    private async Task RaceAsync(Peer[] peers, EventWaitHandle barrier)
    {
        const int seed = 125;
        var rng = new Random(seed);
        var order = peers.ToArray();
        var wins = new int[peers.Length];
        for (int round = 0; round < 100; round++)
        {
            rng.Shuffle(order);
            barrier.Reset();
            await Task.WhenAll(order.Select(peer => peer.ExpectAsync("race", "ARMED")));
            barrier.Set();
            string[] outcomes = await Task.WhenAll(peers.Select(peer => peer.ReadAsync()));
            Check(outcomes.Count(s => s == Won) == 1 && outcomes.Count(s => s == Taken) == 3,
                $"seed={seed} round={round} result={string.Join(',', outcomes)}");
            wins[Array.IndexOf(outcomes, Won)]++;
            await ReleaseAll(peers);
            Sample(peers);
        }
        Report($"PASS 100 synchronized four-way claims seed={seed} wins={string.Join(',', wins)}");
    }

    private async Task OriginAsync(Peer a, Peer b, EventWaitHandle barrier)
    {
        await a.ExpectAsync("p", Won);
        await b.ExpectAsync("q", Won);
        await a.ExpectAsync("q", Taken);
        await b.ExpectAsync("p", Taken);
        await b.ExpectAsync("unreachable", $"Unreachable {Guid.Empty:N}");
        await b.ExpectAsync("p", Taken);
        barrier.Reset();
        await a.ExpectAsync("listen-for-offer", "Listening");
        var handoff = await OwnerLocator.LocateAsync(WindowsStorageIdentity.Observe(files.P).Name,
            TimeSpan.FromSeconds(3), default, offerForeground: pid =>
            {
                if (pid == a.ProcessId) barrier.Set();
            });
        Check(handoff.Status == LocateStatus.Located, "Server processed location before the foreground offer");
        await a.ExpectAsync("served", "OK");
        barrier.Reset();
        Report("PASS target-specific offer precedes locator request (event barrier, no window)");
        foreach (var (mode, query, expected) in new[]
        {
            ("listen", "locate", "Located"),
            ("busy", "locate", "Busy"),
            ("deny", "locate", "ForegroundDenied"),
            ("listen", "other-version", "Incompatible")
        })
        {
            await a.ExpectAsync(mode, "Listening");
            string actual = await b.SendAsync(query);
            if (actual == "Indeterminate 5")
            {
                await a.ExpectAsync("cancel-listener", "OK");
                await b.ExpectAsync("p", Taken);
                Missing("same-user locator", actual);
                break;
            }
            Check(actual == $"{expected} {a.Instance}", $"Unexpected locator response: {actual}");
            await a.ExpectAsync("served", "OK");
            await b.ExpectAsync("p", Taken);
            Report($"PASS same-user locator response {expected}");
        }
        await ReleaseAll([a, b]);
        Report("PASS P/Q swap and no ownership transfer on unavailable endpoint");
    }

    private async Task HandoffAsync(Peer a, Peer b, bool useReplace)
    {
        static StorageIdentity Id(string path) => WindowsStorageIdentity.Observe(path).File!.Value;
        StorageIdentity original = Id(files.P);
        bool linked = false;
        try
        {
            files.Link();
            Check(Id(files.Alias) == original, "Hard link identity mismatch");
            linked = true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 1 or 5 or 50 or 1314)
        {
            Missing("CreateHardLink", $"Win32={ex.NativeErrorCode}");
        }

        await a.ExpectAsync("p", Won);
        if (linked)
            await b.ExpectAsync("alias", Taken);
        await a.ExpectAsync("next", Won);
        await b.ExpectAsync("next", Taken);
        var replacement = Id(files.Next);
        Check(original != replacement, "Fixture IDs must be distinct");
        await b.ExpectAsync("p-object", Taken);
        try
        {
            if (useReplace)
                File.Replace(files.Next, files.P, null);
            else
                File.Move(files.Next, files.P, true);
            Check(Id(files.P) == replacement && File.ReadAllText(files.P) == "replacement",
                "Replacement did not install prepared identity");
            if (linked)
                Check(Id(files.Alias) == original && File.ReadAllText(files.Alias) == "original",
                    "Old link no longer contains the old bytes");
            await b.ExpectAsync("p-object", Taken);
            await b.ExpectAsync("p", Taken);
            Report($"PASS {(useReplace ? "Replace" : "Move-overwrite")}: new ID preclaimed across publication");
        }
        catch (UnauthorizedAccessException ex)
        {
            Check(Id(files.P) == original && File.ReadAllText(files.P) == "original"
                && Id(files.Next) == replacement, "Denied Replace altered the files");
            Missing(useReplace ? "Replace" : "Move-overwrite", $"Win32={ex.HResult & 0xffff}, old target verified");
        }
        await a.ExpectAsync("release", "OK");
        if (linked)
        {
            await b.ExpectAsync("alias", Won);
            await b.ExpectAsync("release", "OK");
            Report("PASS hard link contention and subsequent release");
            File.Delete(files.Alias);
        }
    }

    private async Task FirstSaveAsync(Peer a, Peer b)
    {
        var vacant = Path.Combine(files.B, "first.midora");
        var reservation = WindowsStorageIdentity.Observe(vacant);
        var prepared = WindowsStorageIdentity.Observe(files.Q);
        Check(!reservation.File.HasValue, "Target should not yet exist");
        await a.ExpectAsync("first", Won);
        await a.ExpectAsync("q", Won);
        await b.ExpectAsync("first", Taken);
        File.Move(files.Q, vacant);
        Check(WindowsStorageIdentity.Observe(vacant) == new ProjectCoordinates(reservation.Name, prepared.File),
            "Unexpected identity after first save");
        await b.ExpectAsync("first", Taken);
        await b.ExpectAsync("first-object", Taken);
        await a.ExpectAsync("release", "OK");
        await b.ExpectAsync("first", Won);
        await b.ExpectAsync("release", "OK");
        Report("PASS same-volume non-replacing Move and reservation across first creation");
    }

    private async Task PinnedAsync(Peer a, Peer c, bool useReplace)
    {
        Check(a.Root == c.Root, "A clipboard reader and publisher must share a root");
        files.PrepareIndex();
        await a.ExpectAsync("pin", "Pinned");
        string operation = useReplace ? "replace-index" : "move-index";
        string replace = await c.SendAsync(operation);
        if (replace == "ERROR UnauthorizedAccessException 5")
        {
            Check(File.ReadAllText(files.Current) == "X" && File.ReadAllText(files.Index) == "Y",
                "Failed index replacement corrupted either generation");
            Missing(operation, replace);
            await a.ExpectAsync("unpin", "first");
            File.Delete(files.Index);
            File.Delete(files.X);
            File.Delete(files.Current);
            return;
        }
        else
            Check(replace == "OK", replace);
        await c.ExpectAsync("read", "second");
        string blocked = await c.SendAsync("reclaim");
        Check(blocked == "ERROR IOException 32", $"Expected sharing violation, saw {blocked}");
        await a.ExpectAsync("unpin", "first");
        await c.ExpectAsync("reclaim", "OK");
        await c.ExpectAsync("read", "second");
        File.Delete(files.Current);
        Report($"PASS {operation} while pinned, delete denied until last reader released");
    }
}
