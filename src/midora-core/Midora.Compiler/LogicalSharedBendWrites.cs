using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    // In a non-isolated activation cluster, one instance may write the
    // entire range while a follower addresses just one half at the same
    // tick. Resolve data slots, not five/six already expanded wire bytes.
    private sealed class SharedBendWrites(CompilerStorageBudget budget, CancellationToken token) : IDisposable
    {
        private readonly record struct ByteWrite(CompactCanonicalEvent Row, CanonicalEventRole Priority);

        private static int CompareDestination(in CompactCanonicalEvent a, in CompactCanonicalEvent b)
        {
            int order = a.Tick.CompareTo(b.Tick);
            if (order == 0) order = a.ZeroBasedPort.CompareTo(b.ZeroBasedPort);
            if (order == 0) order = a.ZeroBasedChannel.CompareTo(b.ZeroBasedChannel);
            return order;
        }

        private static readonly IComparer<ByteWrite> Order = Comparer<ByteWrite>.Create((x, y) =>
        {
            var a = x.Row;
            var b = y.Row;
            int order = CompareDestination(a, b);
            if (order == 0) order = x.Priority.CompareTo(y.Priority);
            if (order == 0) order = a.SmfTrackOrder.CompareTo(b.SmfTrackOrder);
            if (order == 0) order = a.StableOrder.CompareTo(b.StableOrder);
            return order;
        });

        private CompilerExternalSorter<ByteWrite>? _writes;

        public void Add(in CompactCanonicalEvent row, CanonicalSourceTable.Reader sources)
        {
            if (row.Message.Byte1 is not (6 or 38)) return;
            _writes ??= new(budget, Order, token, runSize: 4096);
            var source = sources.Pattern(row.SourceIndex);
            var priority = source.Origin switch
            {
                SourceOrigin.LogicalParameterMapping => CanonicalEventRole.LogicalParameter,
                SourceOrigin.MergedInitialState when source.MappingStepId == default => CanonicalEventRole.InitialState,
                _ => CanonicalEventRole.Parameter
            };
            _writes.Add(new(row, priority));
        }

        public void Flush(CompilerExternalSorter<CompactCanonicalEvent> output)
        {
            if (_writes is null) return;
            CompactCanonicalEvent high = default, low = default, carrier = default;
            BendParts written = BendParts.None;
            foreach (var item in _writes.ReadSorted(token))
            {
                var row = item.Row;
                if (written != 0 && CompareDestination(row, carrier) != 0)
                {
                    Emit();
                    written = BendParts.None;
                }
                carrier = row;
                if (row.Message.Byte1 == 6)
                {
                    high = row;
                    written |= BendParts.Semitones;
                }
                else
                {
                    low = row;
                    written |= BendParts.Cents;
                }
            }
            if (written != 0) Emit();

            void Emit()
            {
                long key = written switch
                {
                    BendParts.Semitones => PitchBendRangeSemitoneTargetKey,
                    BendParts.Cents => PitchBendRangeCentsTargetKey,
                    _ => PitchBendRangeTargetKey
                };
                // Preserve the original transaction's selector/Null ownership
                // when the two data bytes still belong to the same write.
                var origin = written == BendParts.Both && high.SemanticGroup == low.SemanticGroup
                    && high.SmfTrackOrder == low.SmfTrackOrder
                    ? high : carrier;
                long order = origin.SemanticGroup;
                var start = origin with { SemanticTargetKey = key };
                Control(101, 0);
                Control(100, 0);
                if ((written & BendParts.Semitones) != 0) Data(high);
                if ((written & BendParts.Cents) != 0) Data(low);
                Control(101, 127);
                Control(100, 127);

                void Control(byte cc, byte value) => output.Add(start with
                {
                    StableOrder = order++, Message = MidiMessage.ControlChange(start.ZeroBasedChannel, cc, value)
                });
                void Data(in CompactCanonicalEvent source) => output.Add(start with
                {
                    StableOrder = order++, Message = source.Message,
                    SourceIndex = source.SourceIndex, SourceEventId = source.SourceEventId,
                    SourceTick = source.SourceTick, LogicalNoteId = source.LogicalNoteId
                });
            }
        }

        public void Dispose() => _writes?.Dispose();
    }
}
