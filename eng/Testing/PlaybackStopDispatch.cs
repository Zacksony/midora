// Only compiled into the synchronous-cache stop experiment, never the
// product or the paired time series. The original input stamp is unchanged.
using System.Windows.Threading;
using static Sample;

sealed partial class Timing
{
    private readonly struct Slice(DispatcherPriority priority, double begin, double end)
    {
        public DispatcherPriority Priority { get; } = priority;
        public double Begin { get; } = begin;
        public double End { get; } = end;
    }

    private readonly Slice[] slices = new Slice[4096];
    private DispatcherOperation? running;
    private int sliceCount;
    private bool overlap, overflow, watching;
    private double entered;
    private readonly record struct Checkpoint(double Time, long Alloc, int FullCollections, double GcMs, double JitMs)
    {
        public static Checkpoint Read() => new(Now, GC.GetAllocatedBytesForCurrentThread(), GC.CollectionCount(2),
            GC.GetTotalPauseDuration().TotalMilliseconds,
            System.Runtime.JitInfo.GetCompilationTime(currentThread: true).TotalMilliseconds);
    }
    private Checkpoint before, unlocked, input;
    private double sampledAt;
    private (double At, double Gap, long Consumed, long Rendered) firstUnder;

    // Called only on the existing host-side sampling thread. This records an
    // observation, not the instant of the WASAPI callback or a playback clock.
    private void ObserveSupply(double at, in AudioWorkerStatus status)
    {
        if (firstUnder.At == 0 && status.UnderrunCount > 0)
            firstUnder = (at, at - (sampledAt == 0 ? T0 : sampledAt), status.PositionFrame, status.RenderPositionFrame);
        sampledAt = at;
    }

    private void Enter(PlaybackState state)
    {
        if (state == PlaybackState.Stopping)
        {
            before = Checkpoint.Read();
            d.Hooks.OperationStarted += BeginDispatch;
            d.Hooks.OperationCompleted += EndDispatch;
            watching = true;
        }
        if (state == PlaybackState.Stopped) unlocked = Checkpoint.Read();
    }

    private void BeginDispatch(object? sender, DispatcherHookEventArgs e)
    {
        if (running is not null) overlap = true;
        entered = Now;
        running = e.Operation;
    }

    private void EndDispatch(object? sender, DispatcherHookEventArgs e)
    {
        if (running == e.Operation)
        {
            if (sliceCount == slices.Length) overflow = true;
            else slices[sliceCount++] = new Slice(running.Priority, entered, Now);
        }
        // The timer which notified Stopping entered before our hooks.
        running = null;
    }

    private void EndWatch()
    {
        if (!watching) return;
        input = Checkpoint.Read();
        watching = false;
        d.Hooks.OperationStarted -= BeginDispatch;
        d.Hooks.OperationCompleted -= EndDispatch;
    }

    private object DescribeStop()
    {
        object Interval(Checkpoint first, Checkpoint last)
        {
            double Time(Slice s) => Math.Max(0, Math.Min(s.End, last.Time) - Math.Max(s.Begin, first.Time));
            var tasks = slices.Take(sliceCount).Where(t => Time(t) > 0).ToArray();
            return new
            {
                wall = last.Time - first.Time,
                uiBytes = last.Alloc - first.Alloc,
                fullCollections = last.FullCollections - first.FullCollections,
                pauses = last.GcMs - first.GcMs, jit = last.JitMs - first.JitMs,
                calls = tasks.Length, max = tasks.Select(Time).DefaultIfEmpty().Max(),
                occupied = tasks.Sum(Time),
                groups = tasks.GroupBy(t => t.Priority).OrderBy(g => g.Key)
                    .Select(g => new { priority = g.Key.ToString(), calls = g.Count(), spent = g.Sum(Time), max = g.Max(Time) })
                    .ToArray()
            };
        }
        Require(before.Time > 0 && before.Time <= unlocked.Time && unlocked.Time <= input.Time, "Invalid dispatch trace");
        return new
        {
            overlap, overflow, before.Time, untilStopped = Interval(before, unlocked),
            supply = new { firstUnder.At, firstUnder.Gap, firstUnder.Consumed, firstUnder.Rendered },
            afterStopped = Interval(unlocked, input),
            calls = sliceCount
        };
    }
}
