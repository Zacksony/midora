using System.Runtime.InteropServices;
using System.Diagnostics;

[StructLayout(LayoutKind.Sequential)]
record struct Io(ulong Reads, ulong Writes, ulong Others, ulong Read, ulong Write, ulong Other)
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessIoCounters(IntPtr process, out Io io);
    public static Io Get(Process p) => GetProcessIoCounters(p.Handle, out var v) ? v : throw new InvalidOperationException();
}
readonly record struct Snapshot(double Ms, double Cpu, Io Io, long Private, long Working, long? Alloc, int? G0, int? G1, int? G2)
{
    public static Snapshot Of(Process p)
    {
        p.Refresh();
        bool current = p.Id == Environment.ProcessId;
        return new(Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency, p.TotalProcessorTime.TotalMilliseconds, Io.Get(p), p.PrivateMemorySize64, p.WorkingSet64, current ? GC.GetTotalAllocatedBytes() : null, current ? GC.CollectionCount(0) : null, current ? GC.CollectionCount(1) : null, current ? GC.CollectionCount(2) : null);
    }
    public object Minus(Snapshot a) => new { ms = Math.Round(Ms - a.Ms, 2), cpu = Math.Round(Cpu - a.Cpu, 2), read = Io.Read - a.Io.Read, write = Io.Write - a.Io.Write, reads = Io.Reads - a.Io.Reads, writes = Io.Writes - a.Io.Writes, mem = Private, ws = Working, alloc = Alloc - a.Alloc, g0 = G0 - a.G0, g1 = G1 - a.G1, g2 = G2 - a.G2 };
}
