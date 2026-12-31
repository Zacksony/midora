using Midora.Domain;

namespace Midora.Compiler;

// Only the effective channel state has aliases. Never change a source target
// (its expression context, mapping chain, editor or Instrument Change identity).
internal static class BankComponents
{
    public static MidiValueTarget Effective(MidiValueTarget target) => target switch
    {
        { Kind: MidiValueKind.ControlChange, Number: 0 } => MidiValueTarget.BankMsb,
        { Kind: MidiValueKind.ControlChange, Number: 32 } => MidiValueTarget.BankLsb,
        _ => target
    };

    public static int? Read(MidiInitialState state, int cc) =>
        (cc == 0 ? state.BankMsb : state.BankLsb)
        ?? (state.Controllers.TryGetValue(cc, out int value) ? value : null);

    public static void Collapse(HashSet<MidiValueTarget> targets)
    {
        if (targets.Remove(MidiValueTarget.ControlChange(0))) targets.Add(MidiValueTarget.BankMsb);
        if (targets.Remove(MidiValueTarget.ControlChange(32))) targets.Add(MidiValueTarget.BankLsb);
    }
}

public static partial class SemanticValidator
{
    private const string ConflictingBankInputs = "MIDORA1278";

    private static string BankError(int cc, string layer) =>
        $"{layer}: CC{cc} and Bank {(cc == 0 ? "MSB" : "LSB")} both set the same component. Keep only one of these inputs.";

    private static void ValidateBankFields(MidiInitialState state, SourceReference source, string layer,
        List<CompilerDiagnostic> diagnostics)
    {
        if (source.Origin == SourceOrigin.Unspecified)
            source = source with { Origin = SourceOrigin.MergedInitialState };
        if (state.BankMsb.HasValue && state.Controllers.ContainsKey(0))
            AddError(ConflictingBankInputs, BankError(0, layer), source, diagnostics, MidiValueTarget.BankMsb);
        if (state.BankLsb.HasValue && state.Controllers.ContainsKey(32))
            AddError(ConflictingBankInputs, BankError(32, layer), source, diagnostics, MidiValueTarget.BankLsb);
    }

    private static readonly (string Control, string Bank)[] TemplateErrors =
        [ConflictMessages(0, "Template"), ConflictMessages(32, "Template")];

    private static (string Control, string Bank) ConflictMessages(int cc, string layer)
    {
        string description = BankError(cc, layer);
        return ($"{description} (CC{cc})", $"{description} (Bank)");
    }

    internal static CompilerDiagnostic TemplateBankConflict(int cc, bool component, SourceReference source)
    {
        var messages = TemplateErrors[cc == 0 ? 0 : 1];
        return new(ConflictingBankInputs, DiagnosticSeverity.Error, component ? messages.Bank : messages.Control, source);
    }

    private static void ReportBankConflict(int cc, string layer, SourceReference controller,
        SourceReference dedicated, List<CompilerDiagnostic> diagnostics)
    {
        var messages = layer == "Template" ? TemplateErrors[cc == 0 ? 0 : 1] : ConflictMessages(cc, layer);
        AddError(ConflictingBankInputs, messages.Control, controller, diagnostics);
        AddError(ConflictingBankInputs, messages.Bank, dedicated, diagnostics);
    }

    // Only the last mapping of an enabled exact group writes its accumulated
    // result. Steps before it in the same group aren't separate writers.
    private static void ValidateBankMappings(EventInstrument instrument, SourceReference source,
        List<CompilerDiagnostic> diagnostics)
    {
        Dictionary<(MidoraId, MidiValueTarget), LogicalParameterMapping>? writers = null;
        foreach (var m in instrument.ParameterMappings)
        {
            if (m.Steps.IsEnabled && m.Target is { Kind: MidiValueKind.BankMsb or MidiValueKind.BankLsb }
                or { Kind: MidiValueKind.ControlChange, Number: 0 or 32 })
                (writers ??= [])[(m.SubVoiceId, m.Target)] = m;
        }
        if (writers == null) return;
        foreach (var voice in instrument.SubVoices)
        {
            Check(voice.Id, 0, MidiValueTarget.BankMsb);
            Check(voice.Id, 32, MidiValueTarget.BankLsb);
        }

        void Check(MidoraId id, int cc, MidiValueTarget bank)
        {
            if (writers.TryGetValue((id, MidiValueTarget.ControlChange(cc)), out var a)
                && writers.TryGetValue((id, bank), out var b))
                ReportBankConflict(cc, "Logical parameter mappings", Location(a), Location(b), diagnostics);
        }

        SourceReference Location(LogicalParameterMapping m) => source with
        {
            SubVoiceId = m.SubVoiceId, LogicalParameterId = m.ParameterId,
            LogicalParameterMappingId = m.Id, Origin = SourceOrigin.LogicalParameterMapping
        };
    }

    // Fold equal-tick edits within each entrance before comparing the two.
    // Most voices have no Bank inputs, or use just one representation: avoid
    // allocating a per-event map or sorting the note stream for this check.
    private struct BankInputs
    {
        private int _bank, _cc;
        private readonly record struct Point(long Tick, int Order, MidoraId Id, bool Controller);

        public void Observe(TemplateEventSnapshotValue e)
        {
            if (e.Kind == TemplateEventKind.Bank)
            {
                if (e.HasBankMsb) _bank |= 1;
                if (e.HasBankLsb) _bank |= 2;
            }
            else if (e.Kind == TemplateEventKind.ControlChange && e.Number is 0 or 32) _cc |= e.Number == 0 ? 1 : 2;
        }

        public readonly void Validate(SubVoice voice, SourceReference source,
            List<CompilerDiagnostic> diagnostics, CancellationToken token)
        {
            if (_bank == 0 && !voice.EventMappings.Any(static m =>
                m.Target.EventKind == TemplateEventKind.Bank && MidoraCompiler.IsContinuous(m))) return;
            if (_cc == 0 && voice.Curves.Count == 0 && !voice.EventMappings.Any(static m =>
                m.Target.EventKind == TemplateEventKind.ControlChange && m.Target.EventNumber is 0 or 32
                    && MidoraCompiler.IsContinuous(m))) return;

            Check(voice, 0, 1, source, diagnostics, token);
            Check(voice, 32, 2, source, diagnostics, token);
        }

        private readonly void Check(SubVoice voice, int cc, int mask, SourceReference source,
            List<CompilerDiagnostic> diagnostics, CancellationToken token)
        {
            var control = MidiValueTarget.ControlChange(cc);
            var component = BankComponents.Effective(control);
            var curve = voice.Curves.FirstOrDefault(c => c.Target == control && c.Points.Count != 0);
            var controlChain = Continuous(control);
            var bankChain = Continuous(component);
            if (((_bank & mask) == 0 && bankChain is null)
                || ((_cc & mask) == 0 && controlChain is null && curve is null)) return;
            if (bankChain != null && controlChain != null)
            {
                ReportBankConflict(cc, "Shared continuous mappings", Chain(controlChain), Chain(bankChain), diagnostics);
                return;
            }

            var budget = new CompilerStorageBudget();
            using var sorted = new CompilerExternalSorter<Point>(budget,
                Comparer<Point>.Create(static (x, y) => x.Tick != y.Tick
                    ? x.Tick.CompareTo(y.Tick) : x.Order.CompareTo(y.Order)), token, runSize: 4096);
            int order = 0;
            foreach (var point in voice.Events.CreateQuerySnapshot().EnumerateAll())
            {
                if ((order++ & 255) == 0) token.ThrowIfCancellationRequested();
                if (point.Kind == TemplateEventKind.Bank && (cc == 0 ? point.HasBankMsb : point.HasBankLsb))
                    sorted.Add(new(point.Tick, order, point.Id, false));
                if (point.Kind == TemplateEventKind.ControlChange && point.Number == cc)
                    sorted.Add(new(point.Tick, order, point.Id, true));
            }

            using var points = curve == null ? null : new MidoraCompiler.OrderedPoints(
                curve.Points.CreateQuerySnapshot(), budget, token);
            using var reader = sorted.ReadSorted(token).GetEnumerator();
            bool more = reader.MoveNext();
            // A continuous chain actively controls its own target from the
            // start. A static chain alone, or an earlier held value, does not.
            if (bankChain != null && points != null)
            {
                ReportBankConflict(cc, "Template", Curve(points.FirstTick), Chain(bankChain, points.FirstTick), diagnostics);
                return;
            }
            while (more)
            {
                long tick = reader.Current.Tick;
                MidoraId ordinary = default, dedicated = default;
                do
                {
                    var item = reader.Current;
                    if (item.Controller) ordinary = item.Id;
                    else dedicated = item.Id;
                    more = reader.MoveNext();
                } while (more && reader.Current.Tick == tick);

                if (dedicated == default && bankChain == null) continue;
                SourceReference controller;
                if (ordinary != default) controller = Event(ordinary, tick);
                else if (controlChain != null) controller = Chain(controlChain, tick);
                else if (points != null && IsCurveWrite(points, curve!, tick)) controller = Curve(tick);
                else continue;
                ReportBankConflict(cc, "Template", controller, dedicated != default
                    ? Event(dedicated, tick) : Chain(bankChain!, tick), diagnostics);
            }

            ValueMappingStep? Continuous(MidiValueTarget target) => voice.EventMappings
                .FirstOrDefault(m => m.Target == TemplateEventMidiTargets.ToMappingTarget(target)
                    && MidoraCompiler.IsContinuous(m))?.Steps.First(s => s.IsEnabled && s.Source == MappingSource.Envelope);
            SourceReference Event(MidoraId id, long tick) => source with
                { SourceEventId = id, Tick = tick, Origin = SourceOrigin.TemplateEvent };
            SourceReference Curve(long tick) => source with
                { ValueCurveId = curve!.Id, Tick = tick, Origin = SourceOrigin.ValueCurve };
            SourceReference Chain(ValueMappingStep step, long tick = 0) => source with
                { MappingStepId = step.Id, EnvelopeId = step.EnvelopeId ?? default, Tick = tick };
        }

        private static bool IsCurveWrite(MidoraCompiler.OrderedPoints points, ValueCurve curve, long tick)
        {
            if (tick < 0 || !points.TryCurve(tick, out var value)) return false;
            if (tick == 0 || !points.TryCurve(tick - 1, out var previous)) return true;
            try
            {
                return MidoraCompiler.NormalizeTargetValue(curve.Target, value, curve.TargetSettings)
                    != MidoraCompiler.NormalizeTargetValue(curve.Target, previous, curve.TargetSettings);
            }
            catch (Exception error) when (error is MappingException or OverflowException)
            {
                // Invalid curve data/settings are reported by the regular checks.
                return false;
            }
        }
    }
}
