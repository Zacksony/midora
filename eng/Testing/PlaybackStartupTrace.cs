// Test-only. Compiled into Midora.AudioDevice in an isolated build, never shipped.
// A bounded, per-run page-file section shared by the probe and its own child.
// No formatting, waiting, callbacks to managed listeners or file access on hot paths.
using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Threading;

public static unsafe class StartupTrace
{
    public const int Capacity = 16384, Stride = 8, Header = 64;
    public const long Bytes = (Capacity * Stride + Header) * sizeof(long);
    private static readonly MemoryMappedFile? Section;
    private static readonly MemoryMappedViewAccessor? View;
    private static readonly long* Data;
    private static readonly int Pid;
    private static int block;
    private static long first, lastBefore, releaseAt;
    private static bool crossed;
    private static int mode;

    static StartupTrace()
    {
        string? value = Environment.GetEnvironmentVariable("MIDORA_VI_QPC");
        if (!OperatingSystem.IsWindows() || !Guid.TryParseExact(value, "N", out _)) return;
        Section = MemoryMappedFile.OpenExisting("Local\\VI-" + value);
        View = Section.CreateViewAccessor();
        byte* ptr = null;
        View.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        Data = (long*)ptr;
        Pid = Environment.ProcessId;
        mode = (int)Volatile.Read(ref Data[2]);
        Write(1, Stopwatch.Frequency, mode);
    }

    public static long Read(int n) => Data == null ? 0 : Volatile.Read(ref Data[n]);
    public static void Flag(int n, long x)
    {
        if (Data != null) Volatile.Write(ref Data[n], x);
    }
    public static void Write(int kind, long x = 0, long y = 0, long z = 0)
    {
        if (Data == null || mode == 0 && kind is not (1 or 2 or 29 or 40 or 42 or 52 or 53 or 62)) return;
        long now = Stopwatch.GetTimestamp();
        long i = Interlocked.Increment(ref Data[0]);
        if (i > Capacity) return;
        long* row = &Data[Header + (i - 1) * Stride];
        row[1] = now;
        row[2] = Pid;
        row[3] = kind;
        row[4] = x;
        row[5] = y;
        row[6] = z;
        row[7] = Read(1);
        Volatile.Write(ref row[0], i);
    }

    public static void Arm(long generation)
    {
        block = 0;
        first = lastBefore = -1;
        releaseAt = -1;
        crossed = false;
        Write(29, generation);
    }
    public static void Commit(long through, long records, bool terminal, CancellationToken token)
    {
        if (through <= 400000 || terminal) Write(25, through, records, terminal ? 1 : 0);
        if (Read(3) == 0) return;
        while (Read(3) > 0 && through >= Read(3))
        {
            token.ThrowIfCancellationRequested();
            Thread.Sleep(1);
        }
        if (Read(3) < 0) throw new System.IO.IOException("Startup publication interrupted by fixture");
    }
    public static void Release(long at)
    {
        Volatile.Write(ref releaseAt, at);
        Write(47, at);
    }
    public static void Block(int requested, int count, long submitted, long content)
    {
        int n = block++;
        if (count > 0 && first < 0)
        {
            first = submitted - requested;
            Write(40, requested, count, first);
        }
        if (n < 3) Write(41, requested, count, content);
        long target = Volatile.Read(ref releaseAt);
        if (target >= 0 && content > target && count > 0)
        {
            Write(48, content - count, count, target);
            Volatile.Write(ref releaseAt, -1);
        }
    }
    public static bool Poll => mode > 0 && !crossed && block > 0 && block < 32;
    public static void Observe(long presented, long submitted, long before)
    {
        if (presented <= first || first < 0)
            lastBefore = before;
        else
        {
            Write(42, lastBefore, presented, submitted);
            crossed = true;
        }
    }
}
