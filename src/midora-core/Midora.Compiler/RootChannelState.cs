using System.Collections.Immutable;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    // Compact provenance, independent of the address allocated for this request.
    // Do not retain Track/Segment objects, mutable event facades or decoded pages.
    private readonly record struct ChannelRow(long Tick, MidoraId TrackId, int TrackOrder,
        MidoraId SegmentId, DirectMidiChannelEventValue Value) : IComparable<ChannelRow>
    {
        public int CompareTo(ChannelRow other)
        {
            int order = Tick.CompareTo(other.Tick);
            if (order == 0) order = TrackOrder.CompareTo(other.TrackOrder);
            if (order == 0) order = Value.Order.CompareTo(other.Value.Order);
            if (order == 0) order = Value.Id.CompareTo(other.Value.Id);
            return order;
        }

        public SourceReference Source(MidoraId root) =>
            DirectSource(root, TrackId, SegmentId, Value.Id, Tick, SourceOrigin.DirectMidiChannelEvent);

        public CanonicalMidiEvent Expand(MidoraId root, byte port, byte channel)
        {
            MidiMessage message = ToMidiMessage(Value, channel);
            long order = EncodeDirectMidiStableOrder(message, Value.Id);
            return new(Tick, port, channel, message, CanonicalEventRole.DirectMidi, order,
                SemanticTargetForMessage(message), order, Source(root), TrackId, TrackOrder, Value.Order);
        }
    }

    private sealed class RootChannelState
    {
        private readonly ImmutableDictionary<long, ChannelRow>.Builder _held;
        private ParameterHistory<ChannelRow>? _parameters;
        private ChannelRow? _reset;
        private (ChannelRow? Msb, ChannelRow? Lsb) _atProgram;

        public sealed record Snapshot(ImmutableDictionary<long, ChannelRow> Held,
            ParameterHistory<ChannelRow>.Snapshot? Parameters, ChannelRow? Reset,
            (ChannelRow? Msb, ChannelRow? Lsb) AtProgram);

        public RootChannelState(Snapshot? snapshot = null)
        {
            _held = snapshot?.Held.ToBuilder() ?? ImmutableDictionary.CreateBuilder<long, ChannelRow>();
            if (snapshot?.Parameters is { } parameters) _parameters = new(Message, parameters);
            _reset = snapshot?.Reset;
            _atProgram = snapshot?.AtProgram ?? default;
        }

        private static MidiMessage Message(ChannelRow row) => ToMidiMessage(row.Value, 0);

        public Snapshot Freeze() => new(_held.ToImmutable(), _parameters?.Freeze(), _reset, _atProgram);

        // The activation already emits explicit raw defaults in controller
        // order. Model only the selector bytes that it actually sends. No
        // synthetic value is a source event or a second restore message.
        public static Snapshot? Seed(uint selectors, long[] targets)
        {
            RootChannelState? state = null;
            for (int cc = 98; cc <= 101; cc++, selectors >>= 8)
            {
                int value = (int)(selectors & 255) - 1;
                if (value < 0 || Array.BinarySearch(targets, ControlTargetKey(cc)) < 0) continue;
                state ??= new();
                state.Apply(new(0, default, -1, default,
                    new(default, 0, DirectMidiChannelEventKind.ControlChange, cc, value, cc)));
            }
            return state?.Freeze();
        }

        public void Apply(ChannelRow row)
        {
            MidiMessage message = Message(row);
            long target = SemanticTargetForMessage(message);
            if (target == long.MinValue) return;
            if (message.MessageType == MidiMessageType.ControlChange)
            {
                switch (message.Byte1)
                {
                    case 120 or 123:
                        return;
                    case 121:
                        _reset = row;
                        _parameters?.ResetSelection();
                        return;
                    case 124 or 125:
                        target = ControlTargetKey(124);
                        break;
                    case 126 or 127:
                        target = ControlTargetKey(126);
                        break;
                    case var cc when IsParameterController(cc):
                        (_parameters ??= new(Message)).Apply(row);
                        return;
                }
            }
            if (message.MessageType == MidiMessageType.ProgramChange)
            {
                // Distinguish the components in effect at PC from subsequent
                // pending writes, including in the convergence proof.
                _atProgram = (_held.TryGetValue(ControlTargetKey(0), out var msb) ? msb : null,
                    _held.TryGetValue(ControlTargetKey(32), out var lsb) ? lsb : null);
            }
            _held[target] = row;
        }

        public void ReportUnknown(MidoraId root, ICollection<CompilerDiagnostic> diagnostics, CancellationToken token)
        {
            if (_parameters is null) return;
            ChannelRow? earliest = null;
            long last = -1;
            foreach (var pending in _parameters.Unknown(token))
            {
                if (!earliest.HasValue || pending.First.CompareTo(earliest.Value) < 0) earliest = pending.First;
                last = Math.Max(last, pending.Last.Tick);
            }
            if (earliest is { } first)
                diagnostics.Add(new("MIDORA2252", DiagnosticSeverity.Info,
                    FormattableString.Invariant($"Some earlier MIDI parameter changes (ticks {first.Tick}–{last}) cannot be restored exactly because the parameter or its absolute value is unknown."),
                    first.Source(root)));
        }

        public IEnumerable<CanonicalMidiEvent> Restore(MidoraId root, byte port, byte channel,
            IEnumerable<CanonicalMidiEvent> activation, CancellationToken token)
        {
            CanonicalMidiEvent? initialBend = null;
            CanonicalMidiEvent? msb = null, lsb = null, pc = null;
            foreach (var e in activation)
            {
                if (e.SemanticTargetKey == BankMsbTargetKey) { msb = e; continue; }
                if (e.SemanticTargetKey == BankLsbTargetKey) { lsb = e; continue; }
                if (e.SemanticTargetKey == ProgramTargetKey) { pc = e; continue; }
                if (_held.ContainsKey(e.SemanticTargetKey)) continue;
                if (e.SemanticTargetKey == PitchBendTargetKey && _parameters?.HasBendRange == true)
                    initialBend = e;
                else yield return e;
            }
            // Reuse the same merged checkpoint as the other channels.
            // The activation is authoritative for components not written
            // before the PC, even when the latest bank has both components.
            var program = Current(ProgramTargetKey) ?? pc;
            var timbre = RestoreTimbre(program,
                _atProgram.Msb?.Expand(root, port, channel) ?? msb,
                _atProgram.Lsb?.Expand(root, port, channel) ?? lsb,
                Current(BankMsbTargetKey) ?? msb, Current(BankLsbTargetKey) ?? lsb);
            CanonicalMidiEvent? Current(long key) =>
                _held.TryGetValue(key, out var r) ? r.Expand(root, port, channel) : null;
            var held = _held.Where(e => !IsTimbreTarget(e.Key)).Select(e => e.Value)
                .OrderBy(e => Category(e.Value)).ThenBy(e => SemanticTargetForMessage(Message(e))).ToArray();
            SortedSet<ChannelRow>? writes = null;
            if (_parameters is not null)
            {
                writes = [];
                _parameters.Collect(e => { if (e.Value.Id != default) writes.Add(e); }, token);
            }
            if (_reset is { } reset)
            {
                // A PC and the pending pair are separate dependency groups.
                // Place each on its original side of CC121 without splitting
                // a prepared pair in reverse byte order.
                var rows = timbre.ToArray();
                int cut = 0;
                while (cut < rows.Length && BeforeBarrier(rows[cut], reset)) cut++;
                foreach (var e in rows.Take(cut)) yield return e;
                foreach (var row in Side(true)) yield return row.Expand(root, port, channel);
                if (initialBend is { } earlier) yield return earlier;
                yield return reset.Expand(root, port, channel);
                foreach (var e in rows.Skip(cut)) yield return e;
            }
            else
                foreach (var e in timbre) yield return e;
            foreach (var row in Side(false)) yield return row.Expand(root, port, channel);
            if (_reset is null && initialBend is { } bend) yield return bend;

            IEnumerable<ChannelRow> Side(bool earlier)
            {
                foreach (var row in held)
                    if (BeforeReset(row) == earlier && Category(row.Value) < 7) yield return row;
                if (writes is not null)
                {
                    foreach (var row in writes)
                    {
                        token.ThrowIfCancellationRequested();
                        if (BeforeReset(row) == earlier) yield return row;
                    }
                }
                foreach (var row in held)
                    if (BeforeReset(row) == earlier && Category(row.Value) >= 7) yield return row;
            }

            bool BeforeReset(ChannelRow row) => _reset is { } barrier && row.CompareTo(barrier) < 0;

            static bool BeforeBarrier(CanonicalMidiEvent e, ChannelRow barrier) =>
                e.Role == CanonicalEventRole.Reset || (e.Tick, e.SmfTrackOrder, e.SmfEventOrder, e.Source.DirectMidiObjectId)
                    .CompareTo((barrier.Tick, barrier.TrackOrder, barrier.Value.Order, barrier.Value.Id)) < 0;

            static int Category(DirectMidiChannelEventValue value) => value.Kind switch
            {
                DirectMidiChannelEventKind.ControlChange => 6,
                DirectMidiChannelEventKind.PitchBend => 7,
                _ => 8
            };
        }
    }
}
