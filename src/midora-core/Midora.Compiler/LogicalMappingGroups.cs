using Midora.Domain;
using Midora.Mapping.Contract.V2;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    // Frozen for one instance and voice. The same tick context is used for ordinary
    // targets and for all three views of the pitch bend range.
    private readonly record struct VoiceMappingInputs(
        EventInstrument Instrument, Segment Segment, SubVoice Voice, int VoiceIndex,
        LogicalNoteSnapshotValue Note, long Start, long GateEndLocal, long GateLength,
        bool Looping, long? ReleaseStart, IReadOnlySet<MidoraId> UsedEnvelopes,
        IReadOnlyDictionary<MidoraId, LogicalParameterDefinition> Definitions,
        MappingTimelines Lanes,
        IReadOnlyDictionary<MidoraId, CSharpMappingFunction> Functions, SourceReference Source)
    {
        public MappingFrame At(long tick)
        {
            long local = tick - Start;
            long content = checked(Segment.ContentOffsetTick + (tick - Segment.ProjectStartTick));
            long template = MapInstanceTickToTemplate(Instrument, local, GateEndLocal, Looping);
            int root = Voice.RootNoteOverride ?? Instrument.RootNote;
            MappingContextV2 context = new(0, Note.Note, Note.Velocity, GateLength,
                Note.Note - root, template, tick, 0, 0)
            {
                EffectiveRootNote = root,
                SegmentLocalTick = content,
                TrackId = ToMappingId(Source.TrackId),
                SegmentId = ToMappingId(Source.SegmentId),
                SubVoiceId = ToMappingId(Voice.Id),
                SubVoiceName = Voice.Name,
                SubVoiceIndex = VoiceIndex,
                SubVoiceEffectiveRootNote = root,
                EventInstrumentId = ToMappingId(Instrument.Id),
                EventInstrumentName = Instrument.Name,
                EventInstrumentRootNote = Instrument.RootNote
            };
            return new(context, EvaluateParameters(Definitions, Lanes, content),
                EvaluateEnvelopes(Instrument, local, ReleaseStart, UsedEnvelopes));
        }
    }

    private readonly record struct MappingFrame(
        MappingContextV2 Context, IReadOnlyDictionary<MidoraId, double> Parameters,
        IReadOnlyDictionary<MidoraId, double> Envelopes);

    private bool TryMapLogicalGroup(in VoiceMappingInputs inputs, in MappingFrame frame,
        LogicalParameterMapping[] mappings, double original, List<CompilerDiagnostic> diagnostics,
        out int normalized, out SourceReference source)
    {
        MidiValueTarget target = mappings[0].Target;
        LogicalParameterMapping currentMapping = mappings[0];
        ValueMappingStep? step = null;
        double current = original;
        try
        {
            foreach (LogicalParameterMapping mapping in mappings)
            {
                currentMapping = mapping;
                double logical = frame.Parameters[mapping.ParameterId];
                MappingContextV2 context = frame.Context with
                {
                    CurrentValue = current,
                    CurrentParameter = MappingTargetParameterV2.LogicalParameterOutput,
                    CurrentEventKind = ToMappingEventKind(target.Kind),
                    LogicalParameterId = ToMappingId(mapping.ParameterId),
                    LogicalParameterName = inputs.Definitions[mapping.ParameterId].Name,
                    LogicalParameterValue = logical,
                    TargetOriginalValue = original
                };
                current = _mapping.ApplySteps(current, mapping.Steps, context, frame.Parameters,
                    frame.Envelopes, inputs.Functions, TargetMaximum(target), DefaultTargetValue(target), out step);
                if (step is null) current = logical;
            }
            normalized = NormalizeTargetValue(target, current, mappings[0].TargetSettings);
        }
        catch (Exception exception) when (exception is MappingException or OverflowException)
        {
            normalized = 0;
            source = AddMappingSource(LogicalSource(inputs.Source, frame.Context.ProjectTick,
                currentMapping, step), exception);
            diagnostics.Add(new("MIDORA2102", DiagnosticSeverity.Error, exception.Message, source));
            return false;
        }
        source = LogicalSource(inputs.Source, frame.Context.ProjectTick, currentMapping, step);
        return true;
    }

    private static SourceReference LogicalSource(SourceReference source, long tick,
        LogicalParameterMapping mapping, ValueMappingStep? step) => source with
    {
        Tick = tick,
        LogicalParameterId = mapping.ParameterId,
        LogicalParameterMappingId = mapping.Id,
        MappingStepId = step?.Id ?? default,
        MappingFunctionId = step?.MappingFunctionId ?? default,
        EnvelopeId = step?.EnvelopeId ?? default,
        Origin = SourceOrigin.LogicalParameterMapping
    };
}
