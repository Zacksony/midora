using System.Runtime.Versioning;

namespace Midora.Audio.Bass;

// Control thread only. A monitoring publication can retire the event
// generation currently being prefilled. Waiting for that prefill to finish
// before reading the next publication would then deadlock.
[SupportedOSPlatform("windows")]
internal static class WorkerMonitoringBatch
{
    internal static bool TryCollect(
        SharedAudioWorkerControl control,
        Span<MidiMonitoringCommand> batch,
        ref int count,
        long discardRecoveriesThrough,
        bool applied,
        out bool deferred)
    {
        // Once installed, SetSourceEnabled has already taken effect in the
        // renderer. Do not enqueue that same batch again while catching up.
        int start = applied ? 0 : count;
        if (!control.TryDequeueMonitoringCommands(
                batch[start..], out int added, out deferred, discardRecoveriesThrough))
            return false;
        count = start + added;
        return true;
    }
}
