using System.ComponentModel;
using System.Diagnostics;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Common.Coordination;

namespace Midora.CoordinationProbe;

// Observe before MusicRead.Dispose can collect anything. Synthetic payloads, real
// publication, leases and collector; no installation or user paths are accepted.
internal static class MusicBaselineProbe
{
    private enum Case { Writer, Reader, RetainedClaim, OpenTicket, OpenOldBody }

    internal static async Task<int> RunAsync()
    {
        var files = new Fixtures(Guid.NewGuid());
        files.Create();
        try
        {
            MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(files.A));
            using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
            Console.WriteLine($"fixture=c1-{files.Id:N} observer={Environment.ProcessId}");
            foreach (var scenario in Enum.GetValues<Case>())
            {
                barrier.Reset();
                await ObserveAsync(files, scenario);
                // All participating processes and the observer's file pins have closed.
                await using var restart = new Peer(files, 2);
                await restart.ReadyAsync();
                await restart.ExpectAsync("music-read", "next:D");
                await restart.ExpectAsync("music-collect", "1/0");
                Console.WriteLine($"PASS {scenario} restart={restart.ProcessId} current=next state=1/0");
            }
        }
        catch
        {
            Console.Error.WriteLine($"Preserved failed fixture c1-{files.Id:N}; do not reuse it.");
            throw;
        }
        MusicProbe.CleanupStorage(files);
        files.Cleanup();
        return 0;
    }

    private static async Task ObserveAsync(Fixtures files, Case scenario)
    {
        bool reader = scenario is Case.Reader or Case.OpenOldBody;
        await using var survivor = new Peer(files, 0);
        await using var victim = new Peer(files, 1);
        await Task.WhenAll(survivor.ReadyAsync(), victim.ReadyAsync());
        await survivor.ExpectAsync("music-write base", "Copied");
        using var view = new MusicSlotFiles(MidoraProgramData.Resolve(files.A));
        Guid previous = Current(view);
        if (reader)
        {
            await victim.ExpectAsync("music-hold", "HELD");
            await survivor.ExpectAsync("music-write next", "Copied");
        }
        else
        {
            await victim.ExpectAsync("music-wait next Switched", "ARMED");
        }

        var clock = Stopwatch.StartNew();
        Guid current = Current(view);
        if (current == previous) throw new InvalidDataException("Generation did not change.");
        var key = view.Claim(reader ? previous : current);
        string target = reader ? view.Snapshot(previous) : view.Ticket(current);
        Console.WriteLine($"case={scenario} survivor={survivor.ProcessId} kill={victim.ProcessId} barrier={(reader ? "HELD+published" : "Switched")}");

        // Keep another handle to the *existing* object, not a newly manufactured
        // lease or a fake ticket. File sharing and marker lifetime are independent.
        using (IDisposable? extra = scenario switch
        {
            Case.RetainedClaim => Mutex.OpenExisting(@"Global\Midora.Claim." + key.Digest),
            Case.OpenTicket or Case.OpenOldBody => view.Open(target),
            _ => null
        })
        {
            Check(Sample("armed"), reader ? "2/0" : "2/1");
            await victim.AbortAsync();
            Check(Sample("exited"), reader ? "2/0" : "2/1");
            if (scenario == Case.Writer)
                await ObserveReleaseAsync(view, current);
            // Instrument just one synchronous pass through the real collector.
            // Never cross an await with the thread-affine storage gate held.
            bool retry;
            bool occupied, sharing;
            using (view.Enter())
            {
                var budget = new MusicStorageBudget(view, MusicLimits.Quota, fixture: true);
                budget.Collect(current);
                retry = budget.NeedsRetry;
                occupied = budget.Occupied;
                sharing = budget.SharingConflict;
            }
            string immediate = Sample($"first retry={retry} occupied={occupied} sharing={sharing}");
            string maintained = await survivor.SendAsync("music-maintain");
            Check(Sample("maintained"), maintained);
            if (extra is not null)
            {
                string retained = reader ? "2/0" : "1/1";
                Check(immediate, retained);
                Check(maintained, retained);
                if (!File.Exists(target) || !retry || !(occupied || sharing))
                    throw new InvalidDataException("Missing protection or retry for a blocked object.");
                // A dying process can still hold the claim on the first sample.
                // Once it is gone the isolated blocker must match exactly.
                using (view.Enter())
                {
                    var stable = new MusicStorageBudget(view, MusicLimits.Quota, fixture: true);
                    if (stable.Collect(current) != 0 || !stable.NeedsRetry ||
                        stable.Occupied != (scenario == Case.RetainedClaim) ||
                        stable.SharingConflict != (scenario != Case.RetainedClaim) || stable.Unverified)
                        throw new InvalidDataException("Unexpected final blocker or retry classification.");
                }
            }
            else
            {
                // For the last reader the production gate is bounded maintenance.
                // The unheld writer has a strict immediate gate as in --music.
                if (!reader || immediate != "2/0") Check(immediate, "1/0");
                Check(maintained, "1/0");
            }
        }
        Sample("released");
        await survivor.ExpectAsync("music-maintain", "1/0");
        Check(Sample("final"), "1/0");
        await survivor.ExpectAsync("music-read", "next:D");

        string Sample(string step)
        {
            using var gate = view.Enter();
            if (Current(view) != current) throw new InvalidDataException("Unexpected slot switch.");
            var claim = CoordinationLease.TryAcquire(key);
            claim.Lease?.Dispose();
            var data = Directory.GetFiles(view.Data, "*.music");
            var work = Directory.GetFiles(view.Work);
            var budget = new MusicStorageBudget(view, MusicLimits.Quota, fixture: true);
            var (used, reserved) = budget.Check(0);
            string state = $"{data.Length}/{work.Length}";
            string sizes = string.Join(',', data.Concat(work).Append(view.Index).Select(path =>
                $"{(path == view.Index ? "current" : Path.GetExtension(path))}:{new FileInfo(path).Length}"));
            int error = 0;
            if (File.Exists(target))
            {
                try { using var test = view.Open(target, reclaim: true); }
                catch (IOException ex) when (ex.InnerException is Win32Exception native) { error = native.NativeErrorCode; }
            }
            Console.WriteLine($"  t={clock.Elapsed.TotalMilliseconds:F2}ms {step} state={state} bytes={sizes} " +
                $"claim={claim.Status} exclusiveError={error} used={used} reserved={reserved}");
            if (step == "maintained" && scenario is Case.RetainedClaim or Case.OpenTicket or Case.OpenOldBody)
            {
                bool marker = scenario == Case.RetainedClaim;
                if (claim.Status != (marker ? ClaimStatus.Occupied : ClaimStatus.Acquired)
                    || !(marker ? error == 0 : error is 32 or 33))
                    throw new InvalidDataException("Did not isolate the intended marker or file sharing conflict.");
            }
            if (step == "final" && claim.Status != ClaimStatus.Acquired)
                throw new InvalidDataException("Claim still held after release.");
            if (claim.Status == ClaimStatus.Indeterminate || !data.Contains(view.Snapshot(current))
                || used != data.Sum(path => new FileInfo(path).Length) || reserved != 0)
                throw new InvalidDataException("Unverified current body, claim or budget.");
            return state;
        }
    }

    // Process signalling precedes final closure of some kernel objects. Prove
    // quiescence without running any cleanup or changing the expected file set.
    internal static async Task ObserveReleaseAsync(MusicSlotFiles files, Guid generation)
    {
        long started = Stopwatch.GetTimestamp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        int attempt = 0;
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var claim = CoordinationLease.TryAcquire(files.Claim(generation));
            if (claim.Status == ClaimStatus.Indeterminate) throw new IOException("Unverified writer.", claim.Error);
            string blocked = "claim";
            if (claim.Lease != null)
            {
                using (claim.Lease)
                {
                    try
                    {
                        foreach (var name in new[] { files.Ticket(generation), files.Pending(generation),
                                     files.Snapshot(generation), files.Proposal(generation) })
                        {
                            blocked = Path.GetExtension(name);
                            try { using var probe = files.Open(name, reclaim: true); }
                            catch (FileNotFoundException) { }
                        }
                        Console.WriteLine($"  last handles closed: probes={attempt + 1}, ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}");
                        return;
                    }
                    catch (IOException ex) when (MusicStorageBudget.IsSharingConflict(ex)) { }
                }
            }
            if (attempt++ == 0) Console.WriteLine($"  process already exited; still blocked by {blocked}");
            await Task.Delay(Math.Min(attempt, 20), timeout.Token);
        }
    }

    private static Guid Current(MusicSlotFiles view)
    {
        using var index = view.Open(view.Index);
        return MusicCodec.ReadIndex(index, view.Scope).Generation;
    }

    private static void Check(string observed, string expected)
    {
        if (observed != expected)
            throw new InvalidDataException($"Expected snapshots/preparation={expected}; observed {observed}.");
    }
}
