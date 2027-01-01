using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private sealed partial class PureMidiPagedCanonicalSource
    {
        // Allocations are global for a Pure Root. Neither export mode can split
        // siblings across files, and no other Root or Logical Unit can share it.
        public List<CompilerDiagnostic> AppendPureMidiExportCompatibilityDiagnostics(
            PureMidiChannelModeSystemExclusiveEvent[] modes,
            SmfExportPreflight? preflight, CancellationToken token)
        {
            List<CompilerDiagnostic> warnings = [];
            // Compile-local runs follow Root order; an optional final audio-only
            // restore is not a file event. Sort the direct slice in place rather
            // than building a second, unbounded index of every opaque event.
            int next = 0;
            foreach (var root in _plan.Roots)
            {
                token.ThrowIfCancellationRequested();
                int cursor = next;
                while (next < modes.Length && modes[next].RootId == root.Root.Id)
                {
                    token.ThrowIfCancellationRequested();
                    next++;
                }
                if (root.Tracks.Length < 2 || !root.HasParticipatingSegments) continue;
                int end = next;
                if (end > cursor && modes[end - 1].Role == CanonicalEventRole.RangeRestore) end--;
                if (end - cursor > 1)
                    modes.AsSpan(cursor, end - cursor).Sort(CompareChannelModeSystemExclusive);
                int unit = _unitByRoot[root.Root.Id];
                byte channel = (byte)(unit & 15);
                var order = cursor < end
                    ? root.Tracks.ToDictionary(t => t.Track.Id, t => t.TrackOrder) : null;
                using var sorter = new BoundedCanonicalSmfEventSorter(order);
                AppendRootProjection(root, unit, _compiledStartTick, _compiledEndTick, true,
                    new CanonicalSmfSortSink(sorter), token);
                var check = new SmfOrderCheck(_compiledStartTick, root.Tracks.Length,
                    preflight?.Initialization(channel, root.Root.ChannelMode));
                foreach (var page in sorter.ReadPages(token))
                {
                    foreach (var item in page.Items)
                    {
                        while (cursor < end && ModeBefore(modes[cursor], item, order!))
                            ConsumeMode();
                        check.Channel(item.Tick, item.ExportTrackId, item.Message);
                    }
                }
                while (cursor < end) ConsumeMode();
                check.Finish();
                if (check.Canonical.Count > 0) warnings.Add(check.Canonical.Warning(root.Root));
                if (preflight is not null && check.File.Count > 0)
                    preflight.Add(check.File.Warning(root.Root));

                void ConsumeMode()
                {
                    token.ThrowIfCancellationRequested();
                    var m = modes[cursor++];
                    check.Mode(m.Tick, m.TrackId, m.Value.TargetChannel, m.Value.ModeValue, channel);
                }
            }
            if (next != modes.Length)
                throw new InvalidOperationException("The channel mode sequence does not match the export Roots.");
            return warnings;
        }

        private static bool ModeBefore(PureMidiChannelModeSystemExclusiveEvent mode,
            CanonicalSmfTrackChannelEvent voice, Dictionary<MidoraId, int> order)
        {
            if (mode.Tick != voice.Tick) return mode.Tick < voice.Tick;
            if (mode.TrackId != voice.ExportTrackId)
                return mode.SmfTrackOrder < order[voice.ExportTrackId];
            return CanonicalMidiOrdering.OpaqueBeforeChannel(mode.SmfEventOrder, voice);
        }
    }
}
