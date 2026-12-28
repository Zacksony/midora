using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Diagnostic copy of Trial only. Read our own child's counters twice, away
// from startup and the tail. Never sample on a product or audio thread.
sealed class PlaybackWorkerCost(Process child, double ready)
{
    readonly record struct Counters(ulong Cycles, long Kernel, long User)
    {
        public Counters Difference(Counters a) => new(
            checked(Cycles - a.Cycles), Kernel - a.Kernel, User - a.User);
        public static Counters operator +(Counters l, Counters r) =>
            new(checked(l.Cycles + r.Cycles), l.Kernel + r.Kernel, l.User + r.User);
    }

    readonly record struct TaskKey(int Id, long Created);
    readonly record struct Meter(string Role, Counters Value);
    sealed record Sample(double Begin, double End, Io Io, Counters Total, Dictionary<TaskKey, Meter> Threads);

    Sample? first, last;

    public void Observe(double now)
    {
        if (first is null)
        {
            if (now - ready >= 300) first = Read();
        }
        else if (last is null && now - ready >= 3500) last = Read();
    }

    Sample Read()
    {
        double begin = NowMs();
        child.Refresh();
        var counters = new Dictionary<TaskKey, Meter>();
        var io = Io.Get(child);
        if (!QueryProcessCycleTime(child.Handle, out ulong cycles) ||
            !GetProcessTimes(child.Handle, out _, out _, out long kernel, out long user))
            throw new Win32Exception();
        foreach (ProcessThread item in child.Threads)
        {
            int id = item.Id;
            using var thread = OpenThread(0x0800, false, id); // THREAD_QUERY_LIMITED_INFORMATION
            if (thread.IsInvalid || GetProcessIdOfThread(thread) != child.Id ||
                !GetThreadTimes(thread, out long creation, out _, out long k, out long u) ||
                !QueryThreadCycleTime(thread, out ulong c))
                throw new Win32Exception();
            counters.Add(new(id, creation), new(Role(thread), new(c, k, u)));
        }
        return new(begin, NowMs(), io, new(cycles, kernel, user), counters);
    }

    static double NowMs() => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    static string Role(SafeWaitHandle thread)
    {
        Marshal.ThrowExceptionForHR(GetThreadDescription(thread, out nint text));
        try
        {
            return Marshal.PtrToStringUni(text) switch
            {
                "Midora Audio Render-Ahead" => "render",
                "Midora Segment PCM Cache I/O" => "cache",
                string s when s.StartsWith("Midora Segment Decode ", StringComparison.Ordinal) => "decode",
                _ => "other"
            };
        }
        finally
        {
            if (LocalFree(text) != 0) throw new Win32Exception();
        }
    }

    public object Finish()
    {
        if (first is not { } l || last is not { } r) throw new InvalidOperationException("Missing worker samples");
        var common = l.Threads.Keys.Intersect(r.Threads.Keys).ToArray();
        var roles = common.GroupBy(id => l.Threads[id].Role, StringComparer.Ordinal).Select(g =>
        {
            var sums = new Counters();
            foreach (var id in g)
            {
                if (r.Threads[id].Role != g.Key) throw new InvalidOperationException("Worker thread role changed");
                sums += r.Threads[id].Value.Difference(l.Threads[id].Value);
            }
            return new { group = g.Key, count = g.Count(), sums };
        }).ToArray();

        return new
        {
            begin = l.Begin - ready, end = r.Begin - ready, firstMs = l.End - l.Begin, lastMs = r.End - r.Begin,
            read = checked(r.Io.Read - l.Io.Read), write = checked(r.Io.Write - l.Io.Write),
            entered = r.Threads.Count - common.Length, exited = l.Threads.Count - common.Length,
            total = r.Total.Difference(l.Total), roles
        };
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryProcessCycleTime(nint h, out ulong cycles);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessTimes(nint h, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeWaitHandle OpenThread(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern int GetProcessIdOfThread(SafeWaitHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryThreadCycleTime(SafeWaitHandle thread, out ulong cycles);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetThreadTimes(SafeWaitHandle thread, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")]
    static extern int GetThreadDescription(SafeWaitHandle thread, out nint text);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint LocalFree(nint pointer);
}
