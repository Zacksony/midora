using Midora.Audio;
using Midora.Common;
using Midora.Compiler;
using Midora.Domain;

namespace Midora.Playback;

/// <summary>
/// O(lifetimes), independent of Note count. Lookup is by original Tick: different
/// lifetimes can have identical start and end frames after rounding. Nothing here
/// changes the canonical order, nor does the renderer need a compiler cursor.
/// </summary>
internal sealed class AudioEventBoundaryIndex
{
    private readonly record struct Lifetime(long StartTick, long EndTick, MidiUnitFragmentRenderPlan Fragment);
    private readonly Lifetime[][] _slots;

    public AudioEventBoundaryIndex(MidiUnitFragmentRenderPlan[] fragments,
        Dictionary<(MidoraId InstanceGroupId, MidoraId SubVoiceId), ChannelUnitAllocation> allocations,
        long startTick, long endTick)
    {
        _slots = new Lifetime[256][];
        for (int i = 0; i < fragments.Length;)
        {
            int start = i, slot = fragments[i].CanonicalUnitNumber;
            while (i < fragments.Length && fragments[i].CanonicalUnitNumber == slot) i++;
            var group = new Lifetime[i - start];
            for (int j = start; j < i; j++)
            {
                var f = fragments[j];
                var a = allocations[(new(f.InstanceGroupId), new(f.SubVoiceId))];
                group[j - start] = new(Math.Max(a.StartTick, startTick), Math.Min(a.EndTick, endTick), f);
            }
            _slots[slot] = group;
        }
    }

    public void CollectRetainedStorage(RetainedStorageCollector collector)
    {
        if (!collector.Add(this, 32)) return;
        collector.Array(_slots);
        foreach (var group in _slots)
            if (group is not null) collector.Array(group);
    }

    public int GetEndingOrdinal(in CanonicalMidiRenderEvent value, long frame,
        out MidiUnitFragmentRenderPlan? closing)
    {
        closing = null;
        Lifetime[]? group = _slots[value.ZeroBasedPort * 16 + value.Message.ChannelNumber];
        if (group is null || frame < group[0].Fragment.EndFrame) return 0;
        int lo = 0, hi = group.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (group[mid].EndTick < value.Tick) lo = mid + 1;
            else hi = mid;
        }
        if (lo == group.Length) return 0;
        if (group[lo].EndTick == value.Tick && lo + 1 < group.Length
            && group[lo + 1].StartTick == value.Tick && !value.ClosesAtSharedLogicalBoundary())
            lo++;
        ref readonly var lifetime = ref group[lo];
        if (lifetime.Fragment.EndFrame != frame || lifetime.StartTick > value.Tick) return 0;
        closing = lifetime.Fragment;
        return lo + 1;
    }
}
