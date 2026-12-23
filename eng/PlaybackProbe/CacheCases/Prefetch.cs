using Midora.Audio;
using System.Reflection;
namespace Midora.PlaybackChecks;

// Research-only bounded prefetch for the historic 18 s fixture, not a production data source.
public sealed class Prefetch(MidiRenderPlan plan, int step, int capacity = 8192) : IMidiRenderEventDemandAwarePageProvider
{
    readonly IMidiRenderEventDemandAwarePageProvider src = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
    readonly ScheduledPortMidiMessage[] page = new ScheduledPortMidiMessage[capacity];
    static readonly FieldInfo Enabled = typeof(MidiRenderEventDemandSnapshot).GetField("_sourceEnabled", BindingFlags.NonPublic | BindingFlags.Instance)!;
    static readonly FieldInfo Bypass = typeof(MidiRenderEventDemandSnapshot).GetField("_cacheOwnerBypassed", BindingFlags.NonPublic | BindingFlags.Instance)!;
    public int Ident, Requested, Pages, Max, Fallback, Dropped, Returned;
    private long Txn, Thru;
    int count, idx;
    public ulong Hash = 37;
    bool[]? enabled, bypass;
    public MidiRenderPlan Wrap() => new(plan.SampleRate, plan.TotalFrameCount, plan.Ports, plan.SourceIds, plan.InitiallyDisabledSourceIndices, plan.UnitFragments, plan.Segments, plan.UnitDescriptors, this, plan.EventStreamDescriptor, plan.CacheSourceBindings, plan.ReferencedPresetKeys);
    public IEnumerable<ScheduledPortMidiMessage> Query(long start, long end, CancellationToken token = default) => src.Query(start, end, token);
    public static ulong Mix(ulong h, ScheduledPortMidiMessage m) => unchecked(((h * 1099511628211UL + (uint)m.Scheduled.SourceIndex) * 31 + m.ZeroBasedPortNumber) * 31 + (ulong)m.Scheduled.SampleFrame * 31 + m.Scheduled.Message.PackedValue);
    public IEnumerable<ScheduledPortMidiMessage> Query(long start, long end, MidiRenderEventDemandSnapshot demand, CancellationToken token = default)
    {
        Requested++;
        var e = (bool[])Enabled.GetValue(demand)!; var b = (bool[])Bypass.GetValue(demand)!;
        if (Txn != start || enabled == null || !e.AsSpan().SequenceEqual(enabled) || !b.AsSpan().SequenceEqual(bypass))
        {
            if (enabled != null) Dropped++;
            Thru = start; idx = count = 0;
            enabled = e; bypass = b;
        }
        Txn = -1; // an interrupted enumeration cannot extend the cached frontier
        if (Thru >= end) Ident++;
        for (long p = start; p < end;)
        {
            token.ThrowIfCancellationRequested();
            if (Thru <= p)
            {
                idx = count = 0; Pages++;
                long ceil = Math.Min(plan.TotalFrameCount, p + Math.Max(step, end - p));
                if (step > 0) foreach (var m in src.Query(p, ceil, demand, token))
                {
                    if (count >= capacity) break;
                    page[count++] = m;
                }
                if (step == 0 || count >= capacity)
                {
                    if (step > 0) Fallback++;
                    foreach (var m in src.Query(p, end, demand, token)) { Returned++; Hash = Mix(Hash, m); yield return m; }
                    Thru = end; idx = count = 0; Txn = end; yield break;
                }
                Max = Math.Max(Max, count); Thru = ceil;
            }
            while (idx < count && page[idx].Scheduled.SampleFrame < end)
            {
                if (page[idx].Scheduled.SampleFrame < p) throw new Exception("rewind");
                token.ThrowIfCancellationRequested();
                var msg = page[idx++]; Returned++; Hash = Mix(Hash, msg); yield return msg;
            }
            p = Thru;
        }
        Txn = end;
    }

    public static Func<MidiRenderEventDemandSnapshot> Capture(MidiRenderPlan plan) => new MidiRenderEventDemandState(plan).Capture;

    public static void Exercise(MidiRenderPlan plan, Prefetch test, int pass, int n)
    {
        var original = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
        var demand = new MidiRenderEventDemandState(plan);
        var rng = new Random(pass + 199);
        long from = 0;
        for (int i = 0; i < 60; i++)
        {
            if (i % 7 == 0) demand.ApplyMonitoringCommands([MidiMonitoringCommand.DisableSource(i % n)]);
            if (i % 11 == 0) demand.ApplyMonitoringCommands([MidiMonitoringCommand.EnableSource((i / 11 * 7) % n)]);
            if (i % 13 == 0) from = rng.NextInt64(plan.TotalFrameCount - 100);
            if (i % 29 == 0 || from >= plan.TotalFrameCount) from = 0;
            long end = Math.Min(from + rng.Next(5, 7603), plan.TotalFrameCount);
            var snap = demand.Capture();
            var raw = original.Query(from, end, snap);
            if (!raw.SequenceEqual(test.Query(from, end, demand.Capture()))) throw new Exception($"different messages {n} {i}");
            from = end;
        }
        var cap = new Prefetch(plan, 12000, 7);
        if (!original.Query(0, 2400, demand.Capture()).SequenceEqual(cap.Query(0, 2400, demand.Capture())) || cap.Fallback == 0) throw new Exception("capacity");
        using var token = new CancellationTokenSource(); token.Cancel();
        try { _ = test.Query(20, 21, demand.Capture(), token.Token).ToList(); throw new Exception("cancellation"); } catch (OperationCanceledException) { }
        if (!original.Query(21, 2114, demand.Capture()).SequenceEqual(test.Query(21, 2114, demand.Capture()))) throw new Exception("cancel");
    }
}
