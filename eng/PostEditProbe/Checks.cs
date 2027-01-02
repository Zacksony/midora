using System.Diagnostics;
using System.Runtime.CompilerServices;
using Midora.Application;
using Midora.Desktop.Presentation.Rendering;
using Midora.Common;

internal static partial class Program
{
    // 84d2743. GP3 removed 54 synthetic CCs; GP7/8 retained 174 real
    // events at the original EOT (+120 net). Independent fresh Full and
    // session compiles agree at each stage; NoteOn totals did not change.
    private readonly record struct Expected(long Fingerprint, long Events, long NoteOns);
    private static readonly Expected Original = new(1995395820634235343, 36003570, 18000000);
    private static Expected Golden(string mode, string label) => (mode, label) switch
    {
        (_, "undo") => Original,
        ("boundary", "boundary0") => new(8614512521378274103, 35469314, 17732872),
        ("boundary", "boundary1") => new(5544782838507976240, 35469314, 17732872),
        ("boundary", _) => new(-5761603790022862163, 35469312, 17732871),
        ("edge", _) => new(-7532133743306595252, 36003570, 18000000),
        ("move", _) => new(-4285783509639101742, 35016816, 17506623),
        // ORD: stationary attacks precede arrivals from +256-tick moves.
        // All 1,519,818 surviving note IDs, values and times match 84d2743;
        // only endpoint ordering changes. Keep a single expected digest.
        ("sparse" or "concurrent" or "unselected" or "burst", _) =>
            new(-5777388317910413160, 35373502, 17684966),
        _ => throw new ArgumentException(mode)
    };

    private static void CheckEdited(string mode, int count, int selected, long end)
    {
        (int, int, long) expected = mode switch
        {
            "human" or "boundary" => (1557507, 732889, 193536),
            "quant" => (1123412, 298812, 193536),
            "edge" => (1824636, 1382908, 193537),
            "move" => (1345080, 903352, 193792),
            _ => (1519818, 386636, 193792)
        };
        Require((count, selected, end) == expected, "Edit result, selection or extent mismatch");
    }

    private static readonly List<(WeakReference Reference, string Name)> Owners = [];
    private static void Watch(object instance) =>
        Owners.Add((new WeakReference(instance), instance.GetType().Name));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunGuarded(string path, string mode)
    {
        var paths = MidoraProgramData.Resolve(AppContext.BaseDirectory);
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        Run(path, mode, resources);
        var budget = resources.Budget;
        Require(resources.PeakWorkingBytes <= 64L << 20 && resources.PeakResidentBytes <= 64L << 20
            && resources.PeakSpillBytes <= 16L << 30 && budget.PageRecordCount == 4096
            && budget.CancellationCheckInterval == 256 && budget.MaximumRecordCount == 100_000_000
            && budget.MaximumWorkingBytes == 64L << 20 && budget.MaximumResidentBytes == 64L << 20
            && budget.MaximumSpillBytes == 16L << 30, "Edit budget");
        Emit("storage", new { resources.PeakWorkingBytes, resources.PeakResidentBytes, resources.PeakSpillBytes,
            resources.WorkingBytes, resources.ResidentBytes, resources.SpillBytes, resources.BorrowedPayloadBytes });
        Require(resources.WorkingBytes == 0 && resources.ResidentBytes == 0
            && resources.SpillBytes == 0 && resources.BorrowedPayloadBytes == 0, "Retained staging");
    }

    private static void VerifyRelease()
    {
        var elapsed = Stopwatch.StartNew();
        bool drained;
        do
        {
            Pump();
            drained = TimelineRasterCacheSession.InFlightCount == 0 &&
                TimelineRasterCacheSession.RunningCount == 0 &&
                TimelineRasterCacheSession.QueuedCompletionCount == 0 &&
                TimelineRasterCacheSession.ActiveSubscriptionCount == 0;
            if (!drained) Thread.Sleep(10);
        } while (!drained && elapsed.Elapsed.TotalSeconds < 5);
        Require(drained && TimelineRasterCacheSession.CurrentBytes == 0, "Raster work survived close");
        long natural = GC.GetTotalMemory(false);
        long naturalPageBytes = BoundedEditPageCache.ResidentBytes;
        int remaining;
        do
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            remaining = Owners.Count(entry => entry.Reference.IsAlive);
            if (remaining != 0) Thread.Sleep(50);
        } while (remaining != 0 && elapsed.Elapsed.TotalSeconds < 5);
        string[] retained = Owners.Where(entry => entry.Reference.IsAlive).Select(entry => entry.Name).ToArray();
        Emit("closed", new { natural, naturalPageBytes, managed = GC.GetTotalMemory(false),
            committed = GC.GetGCMemoryInfo().TotalCommittedBytes,
            editCache = BoundedEditPageCache.ResidentBytes, watched = Owners.Count, retained,
            drainMs = elapsed.ElapsedMilliseconds });
        Require(BoundedEditPageCache.ResidentBytes == 0 && retained.Length == 0,
            "Retained edit pages or owners: " + string.Join(", ", retained));
    }
}
