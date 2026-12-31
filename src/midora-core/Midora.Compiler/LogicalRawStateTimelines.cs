using Midora.Domain;
using Midora.Mapping.Contract.V2;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private readonly record struct OrderedTemplateEvent(TemplateEventSnapshotValue Event, long Ordinal);

    private sealed class OrderedTemplateEventComparer : IComparer<OrderedTemplateEvent>
    {
        public static readonly OrderedTemplateEventComparer Instance = new();
        public int Compare(OrderedTemplateEvent x, OrderedTemplateEvent y)
        {
            int tick = x.Event.Tick.CompareTo(y.Event.Tick);
            return tick != 0 ? tick : x.Ordinal.CompareTo(y.Ordinal);
        }
    }

    // A single compact, spillable stream for all continuously owned targets of
    // this instance. Sort on target first: one cursor, not one run per CC.
    internal sealed record ScalarGroup(MidiValueTarget Target,
        SubVoiceEventMapping? Continuous, LogicalParameterMapping[] Logical);

    internal sealed class ScalarPlan
    {
        public readonly ScalarGroup[] Groups;
        public readonly Dictionary<MidiValueTarget, int> Index = [];

        public ScalarPlan(EventInstrument instrument, SubVoice voice, HashSet<MidiValueTarget> suppressed)
        {
            Dictionary<MidiValueTarget, SubVoiceEventMapping> continuous = [];
            foreach (var mapping in voice.EventMappings)
                if (IsContinuous(mapping) && TemplateEventMidiTargets.TryFromMappingTarget(mapping.Target, out var target)
                    && !IsBendScalar(target))
                    continuous.Add(BankComponents.Effective(target), mapping);

            var logical = instrument.ParameterMappings
                .Where(m => m.Steps.IsEnabled && m.SubVoiceId == voice.Id && !IsBendScalar(m.Target))
                // Cross-entry competition within a layer has already failed
                // semantic validation. Share the held state, not source chains.
                .ToLookup(m => BankComponents.Effective(m.Target));
            Groups = continuous.Keys.Union(logical.Select(g => g.Key))
                .OrderBy(t => t.Kind).ThenBy(t => t.Number)
                .Select(t => new ScalarGroup(t, continuous.GetValueOrDefault(t), logical[t].ToArray()))
                .ToArray();
            for (int i = 0; i < Groups.Length; i++)
            {
                Index.Add(Groups[i].Target, i);
                suppressed.Add(Groups[i].Target);
            }
        }
    }

    internal static bool IsContinuous(SubVoiceEventMapping? mapping) =>
        mapping is { Steps.IsEnabled: true } && mapping.Steps.Any(static step =>
            step.IsEnabled && step.Source == MappingSource.Envelope);

    internal readonly record struct ScalarInput(int Index, long Tick, long Ordinal, int Value,
        MidoraId Id, bool IsCurve);

    internal sealed class ScalarInputs(ScalarPlan plan, CompilerStorageBudget storage,
        CancellationToken token) : IDisposable
    {
        private static readonly IComparer<ScalarInput> Order = Comparer<ScalarInput>.Create((x, y) =>
        {
            int group = x.Index.CompareTo(y.Index);
            if (group != 0) return group;
            int tick = x.Tick.CompareTo(y.Tick);
            return tick != 0 ? tick : x.Ordinal.CompareTo(y.Ordinal);
        });

        private CompilerExternalSorter<ScalarInput>? _sorter;
        private long _ordinal;

        public bool Capture(MidiValueTarget target, long tick, int value, MidoraId id, bool curve)
        {
            if (!plan.Index.TryGetValue(BankComponents.Effective(target), out int index)) return false;
            // Curves are visited before explicit events. Equal-tick inputs are
            // consumed in that order so a discrete point wins (SRS 8.58.6).
            _sorter ??= new(storage, Order, token, runSize: 4096);
            _sorter.Add(new(index, tick, _ordinal++, value, id, curve));
            return true;
        }

        public ScalarGroup[] Groups => plan.Groups;
        public IEnumerator<ScalarInput>? Read() => _sorter?.ReadSorted(token).GetEnumerator();
        public void Dispose() => _sorter?.Dispose();
    }

    private void EmitMappedStates(RawEventBuffer output, in VoiceMappingInputs inputs,
        long end, MidiInitialState initial, ScalarInputs changes, ref long sequence,
        List<CompilerDiagnostic> diagnostics)
    {
        using var reader = changes.Read();
        bool pending = reader?.MoveNext() == true;
        for (int index = 0; index < changes.Groups.Length; index++)
        {
            ScalarGroup group = changes.Groups[index];
            var target = group.Target;
            int? previous = null;
            double held = GetInitialTargetValue(initial, target);
            SourceReference origin = inputs.Source with { Origin = SourceOrigin.MergedInitialState };
            for (long tick = inputs.Start; tick < end; tick++)
            {
                if ((tick & 255) == 0) output.CancellationToken.ThrowIfCancellationRequested();
                bool explicitProgram = false;
                while (pending && reader!.Current.Index == index && reader.Current.Tick <= tick)
                {
                    ScalarInput item = reader.Current;
                    held = item.Value;
                    origin = item.IsCurve
                        ? inputs.Source with { ValueCurveId = item.Id, Origin = SourceOrigin.ValueCurve }
                        : inputs.Source with { SourceEventId = item.Id, Origin = SourceOrigin.TemplateEvent };
                    explicitProgram = !item.IsCurve && target.Kind == MidiValueKind.Program;
                    pending = reader.MoveNext();
                }
                MappingFrame frame = inputs.At(tick);
                SourceReference source = origin with { Tick = tick };
                int current = (int)held;
                if (group.Continuous != null && !TryMapVoiceScalar(inputs, frame, group.Continuous,
                    target, current, true, ref source, diagnostics, out current)) break;
                bool logical = group.Logical.Length != 0;
                if (logical && !TryMapLogicalGroup(inputs, frame, group.Logical,
                    current, diagnostics, out current, out source)) break;
                if (!explicitProgram && previous == current) continue;
                previous = current;
                EmitTarget(output, tick, target, current, source, ref sequence,
                    logical ? CanonicalEventRole.LogicalParameter : null);
            }
            // A failed group need not evaluate again; still advance to the
            // next independent target to retain its diagnostics.
            while (pending && reader!.Current.Index == index) pending = reader.MoveNext();
        }
    }

    private bool TryMapVoiceScalar(in VoiceMappingInputs inputs, in MappingFrame frame,
        SubVoiceEventMapping mapping, MidiValueTarget target, int original, bool continuous,
        ref SourceReference source, List<CompilerDiagnostic> diagnostics, out int result)
    {
        source = source with { Tick = frame.Context.ProjectTick };
        MappingContextV2 context = frame.Context with
        {
            CurrentValue = original,
            CurrentEventId = source.SourceEventId == default ? default : ToMappingId(source.SourceEventId),
            CurrentParameter = mapping.Target.Parameter == TemplateEventMappingParameter.SecondaryValue
                ? MappingTargetParameterV2.SecondaryValue : MappingTargetParameterV2.Value,
            CurrentEventKind = ToMappingEventKind(mapping.Target.EventKind),
            TargetOriginalValue = original,
            TemplateNote = continuous ? mapping.Target.EventNumber : 0,
            TemplateVelocity = continuous ? original : 0
        };
        // Record the last step actually reached, including the one that threw.
        // The configured tail may refer to an unrelated function or envelope.
        ValueMappingStep? reached = null;
        try
        {
            double mapped = _mapping.ApplySteps(original, mapping.Steps, context, frame.Parameters, frame.Envelopes,
                inputs.Functions, TargetMaximum(target), DefaultTargetValue(target), out reached);
            result = NormalizeTargetValue(target, mapped, mapping.TargetSettings);
            if (reached != null) source = WithMappingStep(source, reached);
            return true;
        }
        catch (Exception error) when (error is MappingException or OverflowException)
        {
            if (reached != null) source = WithMappingStep(source, reached);
            diagnostics.Add(new("MIDORA2101", DiagnosticSeverity.Error, error.Message, AddMappingSource(source, error)));
            result = 0;
            return false;
        }
    }
}
