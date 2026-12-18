using System.Diagnostics;
using System.Runtime.CompilerServices;
using Midora.Application;
using Midora.Desktop.Presentation.Rendering;
using Midora.Common;

internal static partial class Program
{
    // These are source fixture checks, not timings. Frozen with ad4e313 before
    // the read-path changes. In particular, a note ending one tick late changes
    // the fingerprint even when its canonical event count stays identical.
    private readonly record struct Expected(long Fingerprint, long Events, long NoteOns);
    private static readonly Expected Original = new(-414397712357404648, 36003450, 18000000);
    private static Expected Golden(string mode, string label) => (mode, label) switch
    {
        (_, "undo") => Original,
        ("boundary", "boundary0") => new(-4609235051771701125, 35469194, 17732872),
        ("boundary", "boundary1") => new(406512235633211042, 35469194, 17732872),
        ("boundary", _) => new(5704826003354498536, 35469192, 17732871),
        ("edge", _) => new(1930725127405117460, 36003450, 18000000),
        ("move", _) => new(-3647268512989438092, 35016696, 17506623),
        ("sparse" or "concurrent" or "unselected" or "burst", _) =>
            new(3704909997788608685, 35373382, 17684966),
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
