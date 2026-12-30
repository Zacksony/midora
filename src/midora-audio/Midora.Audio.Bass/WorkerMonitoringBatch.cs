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
        if (control.TryDequeueMonitoringCommands(
                batch[count..], out int added, out deferred, discardRecoveriesThrough))
        {
            count += added;
            return true;
        }
        if (!deferred || !applied) return false;

        // The renderer has consumed the prior switches. Keep output stopped
        // at the same frontier and take a whole fresh snapshot, even if its
        // size is identical to (or smaller than) the previous one.
        return control.TryDequeueMonitoringCommands(
            batch, out count, out deferred, discardRecoveriesThrough);
    }
}
