using System.ComponentModel;
using System.Runtime;
using System.Runtime.InteropServices;

// Isolated desktop diagnostic. Samples at command boundaries on the Dispatcher,
// never from the device or renderer. Compilation times are elapsed effort,
// not CPU time. Several compilation threads may overlap each other.
static partial class StartupCases
{
    sealed partial class ClockWatch
    {
        // One independent writer per channel. Report is called after joining
        // the timer and detaching from Dispatcher; keep the standard first
        // 256 outliers, plus bounded evidence for a late peak in any channel.
        private readonly long[][] peaks = [new long[6], new long[7], new long[6], new long[6], new long[6]];
        // Only one outstanding Input post. The dispatcher copies the value
        // before returning the slot to the timer; later posts cannot overwrite it.
        private long postedPause, inputPause;

        private void PreservePeak(int kind, long start, long end)
        {
            var p = peaks[kind - 1];
            p[0] = kind;
            p[1] = start;
            p[2] = end;
            p[3] = GC.GetTotalPauseDuration().Ticks;
            p[4] = ThreadPool.PendingWorkItemCount;
            p[5] = ThreadPool.ThreadCount;
            if (kind == 2) p[6] = inputPause;
        }
    }

    private readonly record struct WorkPoint(long Stamp, long UiCpu, long AllCpu, long UiJit, long AllJit,
        long Methods, long Pause, long UiBytes, long PoolCompletions)
    {
        public static WorkPoint Sample() => new(Stopwatch.GetTimestamp(),
            CpuTicks(GetCurrentThread(), thread: true), CpuTicks(GetCurrentProcess(), thread: false),
            JitInfo.GetCompilationTime(currentThread: true).Ticks, JitInfo.GetCompilationTime().Ticks,
            JitInfo.GetCompiledMethodCount(), GC.GetTotalPauseDuration().Ticks,
            GC.GetAllocatedBytesForCurrentThread(), ThreadPool.CompletedWorkItemCount);

        private static long CpuTicks(nint handle, bool thread)
        {
            long kernel, user;
            bool ok = thread
                ? GetThreadTimes(handle, out _, out _, out kernel, out user)
                : GetProcessTimes(handle, out _, out _, out kernel, out user);
            if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
            return checked(kernel + user);
        }

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetThreadTimes(nint thread, out long created, out long exited, out long kernel, out long user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);
    }
}
