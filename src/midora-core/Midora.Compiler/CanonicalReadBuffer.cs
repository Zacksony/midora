namespace Midora.Compiler;

// One vacant slot per element type, not one per thread, result or source.
// Only private scratch may be returned here. Output pages own separate arrays.
internal static class CanonicalReadBuffer<T>
{
    internal const int MaximumRetainedCapacity = 8_192;
    private static List<T>? s_spare;
    private static int s_peakCapacity;
    private static int s_peakRetained;
    private static long s_leases;

    internal static (long Leases, int PeakCapacity, int PeakRetained) Snapshot =>
        (Interlocked.Read(ref s_leases), Volatile.Read(ref s_peakCapacity), Volatile.Read(ref s_peakRetained));

    internal static List<T> Rent()
    {
        Interlocked.Increment(ref s_leases);
        return Interlocked.Exchange(ref s_spare, null) ?? [];
    }

    internal static void Return(List<T> values)
    {
        // List.Clear drops all live references, including on interrupted reads.
        values.Clear();
        int capacity = values.Capacity;
        RecordPeak(ref s_peakCapacity, capacity);
        if (capacity is > 0 and <= MaximumRetainedCapacity
            && Interlocked.CompareExchange(ref s_spare, values, null) is null)
            RecordPeak(ref s_peakRetained, capacity);
    }

    private static void RecordPeak(ref int peak, int value)
    {
        int observed;
        while (value > (observed = Volatile.Read(ref peak)))
            if (Interlocked.CompareExchange(ref peak, value, observed) == observed) break;
    }
}
