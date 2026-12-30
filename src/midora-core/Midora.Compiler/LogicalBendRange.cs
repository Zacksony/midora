using Midora.Domain;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private static bool IsBendScalar(MidiValueTarget target) => MidiParameterRules.IsBendRange(target)
        || target.Kind is MidiValueKind.PitchBendRangeSemitones or MidiValueKind.PitchBendRangeCents;

    [Flags]
    private enum BendParts : byte { None, Semitones, Cents, Both = Semitones | Cents }

    private sealed class BendLane
    {
        public readonly MidiValueTarget Target;
        public readonly SubVoiceEventMapping? Mapping;
        public readonly bool Continuous;
        public readonly LogicalParameterMapping[] Logical;

        public BendLane(MidiValueTarget target, EventInstrument instrument, SubVoice voice)
        {
            Target = target;
            var key = TemplateEventMidiTargets.ToMappingTarget(target);
            Mapping = voice.EventMappings.FirstOrDefault(m => m.Target == key && m.Steps.IsEnabled
                && m.Steps.Any(s => s.IsEnabled));
            Continuous = IsContinuous(Mapping);
            Logical = instrument.ParameterMappings.Where(m => m.SubVoiceId == voice.Id
                && m.Steps.IsEnabled && m.Target == target).ToArray();
        }
    }

    // One plan per definition/voice, not per trigger. These are three distinct
    // chains and still have three independent target policies.
    private sealed class BendPlan(EventInstrument instrument, SubVoice voice)
    {
        public readonly BendLane Whole = new(MidiValueTarget.Rpn(0), instrument, voice);
        public readonly BendLane Semi = new(MidiValueTarget.PitchBendRangeSemitones, instrument, voice);
        public readonly BendLane Cent = new(MidiValueTarget.PitchBendRangeCents, instrument, voice);
        public BendParts Logical => Parts(Whole.Logical.Length != 0, Semi.Logical.Length != 0, Cent.Logical.Length != 0);
        public BendParts Continuous => Parts(Whole.Continuous, Semi.Continuous, Cent.Continuous);

        private static BendParts Parts(bool all, bool high, bool low) => all ? BendParts.Both
            : (high ? BendParts.Semitones : 0) | (low ? BendParts.Cents : 0);
    }

    private enum BendInputKind : byte { CurveWhole, CurveSemi, CurveCent, TemplateWhole, TemplatePair }

    private readonly record struct BendInput(long Tick, long Order, MidoraId Id, int Value, BendInputKind Kind);

    private sealed class BendInputs(RawEventBuffer output) : IDisposable
    {
        private static readonly IComparer<BendInput> Comparer = Comparer<BendInput>.Create((x, y) =>
        {
            int tick = x.Tick.CompareTo(y.Tick);
            if (tick != 0) return tick;
            // Lower layer first. Keep the template collision order across both entry points.
            int layer = Math.Min((byte)x.Kind, (byte)BendInputKind.TemplateWhole)
                .CompareTo(Math.Min((byte)y.Kind, (byte)BendInputKind.TemplateWhole));
            return layer != 0 ? layer : x.Order.CompareTo(y.Order);
        });

        private CompilerExternalSorter<BendInput>? _sorter;
        private long _ordinal;

        public void Add(long tick, MidoraId id, int value, BendInputKind kind)
        {
            _sorter ??= new(output.Storage, Comparer, output.CancellationToken, runSize: 4096);
            _sorter.Add(new(tick, _ordinal++, id, value, kind));
        }

        public IEnumerator<BendInput>? Read() => _sorter?.ReadSorted(output.CancellationToken).GetEnumerator();
        public void Dispose() => _sorter?.Dispose();
    }

    private struct BendValue(int packed, SourceReference source)
    {
        public int Semitones = packed >> 7;
        public int Cents = packed & 127;
        public SourceReference SemiSource = source;
        public SourceReference CentSource = source;
        public int Packed => (Semitones << 7) | Cents;

        public void Set(BendParts parts, int value, SourceReference origin)
        {
            if ((parts & BendParts.Semitones) != 0)
            {
                Semitones = parts == BendParts.Both ? value >> 7 : value;
                SemiSource = origin;
            }
            if ((parts & BendParts.Cents) != 0)
            {
                Cents = parts == BendParts.Both ? value & 127 : value;
                CentSource = origin;
            }
        }
    }

    private bool TryMapBendEvent(in VoiceMappingInputs inputs, in MappingFrame frame,
        BendLane lane, BendParts part, ref BendValue value, List<CompilerDiagnostic> diagnostics)
    {
        SubVoiceEventMapping mapping = lane.Mapping!;
        int original = part switch
        {
            BendParts.Semitones => value.Semitones,
            BendParts.Cents => value.Cents,
            _ => value.Packed
        };
        SourceReference source = part == BendParts.Cents ? value.CentSource : value.SemiSource;
        if (!TryMapVoiceScalar(inputs, frame, mapping, lane.Target, original, lane.Continuous,
            ref source, diagnostics, out int mapped)) return false;
        value.Set(part, mapped, source);
        return true;
    }

    private bool TryMapBendLogical(in VoiceMappingInputs inputs, in MappingFrame frame,
        BendLane lane, BendParts part, ref BendValue value, List<CompilerDiagnostic> diagnostics)
    {
        if (lane.Logical.Length == 0) return true;
        int original = part switch
        {
            BendParts.Semitones => value.Semitones,
            BendParts.Cents => value.Cents,
            _ => value.Packed
        };
        if (!TryMapLogicalGroup(inputs, frame, lane.Logical, original, diagnostics,
            out int normalized, out SourceReference source)) return false;
        value.Set(part, normalized, source);
        return true;
    }

    // RPN 0 and its dedicated entry are one device state, not three
    // independently deduplicated CC streams. Resolve one Tick at a time.
    private BendParts EmitBendState(RawEventBuffer output, in VoiceMappingInputs inputs,
        long end, MidiInitialState initial, BendPlan plan, BendInputs changes, ref long sequence,
        List<CompilerDiagnostic> diagnostics)
    {
        BendValue held = new(EffectiveBendRange(initial),
            inputs.Source with { Origin = SourceOrigin.MergedInitialState });
        using var reader = changes.Read();
        bool pending = reader?.MoveNext() == true;
        BendParts continuouslyMapped = plan.Continuous | plan.Logical;
        BendParts startParts = BendParts.None;
        int previous = -1;
        for (long tick = inputs.Start; tick < end;
            tick = continuouslyMapped != 0 ? tick + 1 : pending ? reader!.Current.Tick : end)
        {
            output.CancellationToken.ThrowIfCancellationRequested();
            BendParts written = BendParts.None;
            BendInputKind? discrete = null;
            while (pending && reader!.Current.Tick == tick)
            {
                var input = reader.Current;
                bool isTemplate = input.Kind >= BendInputKind.TemplateWhole;
                if (isTemplate) discrete = input.Kind;
                var parts = input.Kind switch
                {
                    BendInputKind.CurveSemi => BendParts.Semitones,
                    BendInputKind.CurveCent => BendParts.Cents,
                    _ => BendParts.Both
                };
                held.Set(parts, input.Value, isTemplate
                    ? inputs.Source with { SourceEventId = input.Id, Tick = tick, Origin = SourceOrigin.TemplateEvent }
                    : inputs.Source with { ValueCurveId = input.Id, Tick = tick, Origin = SourceOrigin.ValueCurve });
                written |= parts;
                pending = reader.MoveNext();
            }

            bool whole = plan.Whole.Continuous || discrete == BendInputKind.TemplateWhole && plan.Whole.Mapping != null;
            bool semi = plan.Semi.Continuous || discrete == BendInputKind.TemplatePair && plan.Semi.Mapping != null;
            bool cent = plan.Cent.Continuous || discrete == BendInputKind.TemplatePair && plan.Cent.Mapping != null;
            BendValue value = held;
            if (whole || semi || cent || plan.Logical != 0)
            {
                MappingFrame frame = inputs.At(tick);
                if (whole && !TryMapBendEvent(inputs, frame, plan.Whole, BendParts.Both, ref value, diagnostics)) break;
                // Only discrete results become held state. Continuous mappings always
                // restart from the basis, never from their own previous output.
                if (whole && !plan.Whole.Continuous) held = value;
                if (semi && !TryMapBendEvent(inputs, frame, plan.Semi, BendParts.Semitones, ref value, diagnostics)) break;
                if (cent && !TryMapBendEvent(inputs, frame, plan.Cent, BendParts.Cents, ref value, diagnostics)) break;
                if (semi && !plan.Semi.Continuous && !plan.Whole.Continuous)
                    held.Set(BendParts.Semitones, value.Semitones, value.SemiSource);
                if (cent && !plan.Cent.Continuous && !plan.Whole.Continuous)
                    held.Set(BendParts.Cents, value.Cents, value.CentSource);
                if (!TryMapBendLogical(inputs, frame, plan.Whole, BendParts.Both, ref value, diagnostics)
                    || !TryMapBendLogical(inputs, frame, plan.Semi, BendParts.Semitones, ref value, diagnostics)
                    || !TryMapBendLogical(inputs, frame, plan.Cent, BendParts.Cents, ref value, diagnostics)) break;
            }

            bool first = tick == inputs.Start;
            if (first) startParts = written | continuouslyMapped;
            var role = plan.Logical != 0 ? CanonicalEventRole.LogicalParameter
                : first && startParts == 0 ? CanonicalEventRole.InitialState : CanonicalEventRole.Parameter;
            BendParts changed = (value.Semitones != previous >> 7 ? BendParts.Semitones : 0)
                | (value.Cents != (previous & 127) ? BendParts.Cents : 0);
            if (!first && changed == 0 && (written & ~continuouslyMapped) == 0) continue;

            bool fullWrite = first || plan.Whole.Logical.Length != 0 || plan.Whole.Continuous
                || written == BendParts.Both || (changed | written) == BendParts.Both;
            if (fullWrite)
            {
                EmitPitchBendRange(output, tick, value.Semitones, value.Cents,
                    value.SemiSource, ref sequence, role, value.CentSource);
            }
            else
            {
                bool high = (changed | written) == BendParts.Semitones;
                EmitPitchBendRangeComponent(output, tick, high, high ? value.Semitones : value.Cents,
                    high ? value.SemiSource : value.CentSource, ref sequence, role);
                // One slot remains for the other half if an overlapping
                // instance supplies it on this shared channel.
                if (!inputs.Instrument.RequiresChannelIsolation) sequence++;
            }
            previous = value.Packed;
        }
        return startParts;
    }
}
