using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.MusicClipboard;

internal sealed record MusicDefinition(string Name, string? Description, MidoraColor Color, int RootNote,
    long Length, long PreRoll, bool Isolation, OverlapPolicy Policy, OverlapScope Scope, ShortNoteLifecycle Short,
    LongNoteLifecycle Long, long? LoopStart, long? LoopEnd, MidiInitialStateClipboardSnapshot InitialState);
internal sealed record MusicVoice(MidoraId SourceId, SubVoiceClipboardSnapshot Value);
internal sealed record MusicRoute(MidoraId Parameter, MidoraId Voice, MidiValueTarget Target,
    IntegerTargetSettingsClipboardSnapshot Settings, MappingChainClipboardSnapshot Steps);
internal enum MusicDependency { Parameter = 1, Envelope = 2, Function = 3, Voice = 4 }
internal readonly record struct MusicReference(MusicDependency Type, MidoraId Id);
internal sealed record MusicStructureQuestion(Kind Kind, int ReplacedSteps, int OmittedRoutes,
    int NewParameters, int NewEnvelopes, int NewFunctions, IReadOnlyList<MusicDependency> Missing);

internal sealed record MusicStructure(
    MusicType Type, LogicalParameterClipboardSnapshot[] Parameters, InstrumentEnvelopeClipboardSnapshot[] Envelopes,
    MappingFunctionClipboardSnapshot[] Functions, MusicVoice[] Voices, MusicRoute[] Routes,
    MusicDefinition? Definition, MappingChainClipboardSnapshot? Chain,
    IntegerTargetSettingsClipboardSnapshot? Settings, ValueCurveContentClipboardData? Curve)
{
    // Measured while validating the incoming stream, never trusted from the header.
    internal long RequiredTemplateLength { get; init; }
    internal bool Projected { get; init; }

    internal IEnumerable<MusicReference> Resources()
    {
        foreach (var item in Parameters) yield return new(MusicDependency.Parameter, item.SourceId);
        foreach (var item in Envelopes) yield return new(MusicDependency.Envelope, item.SourceId);
        foreach (var item in Functions) yield return new(MusicDependency.Function, item.SourceId);
        foreach (var item in Voices) yield return new(MusicDependency.Voice, item.SourceId);
    }

    internal IEnumerable<MusicReference> References()
    {
        foreach (var route in Routes)
        {
            yield return new(MusicDependency.Parameter, route.Parameter);
            yield return new(MusicDependency.Voice, route.Voice);
        }
        foreach (var step in Chains().SelectMany(c => c.Steps))
        {
            if (step.LogicalParameterId is { } p) yield return new(MusicDependency.Parameter, p);
            if (step.EnvelopeId is { } e) yield return new(MusicDependency.Envelope, e);
            if (step.MappingFunctionId is { } f) yield return new(MusicDependency.Function, f);
        }
    }

    internal IEnumerable<MappingChainClipboardSnapshot> Chains()
    {
        if (Chain != null) yield return Chain;
        foreach (var route in Routes) yield return route.Steps;
        foreach (var voice in Voices)
            foreach (var mapping in voice.Value.EventMappings) yield return mapping.Steps;
    }

    // Preserve first formal occurrence, not the enumeration order of a hash set.
    internal MusicReference[] Missing()
    {
        var known = Resources().ToHashSet();
        return References().Where(r => known.Add(r)).ToArray();
    }
}

internal static class MusicStructures
{
    internal static MusicDecision CheckEndpoint(MidoraProject project, MusicEndpoint endpoint)
    {
        if (endpoint.Lane != null || endpoint.ParameterLane != default || endpoint.InsertionIndex < 0
            || (endpoint.Family == Kind.ValueCurveContent) != (endpoint.Curve != default)
            || endpoint.InsertionIndex.HasValue && endpoint.Family is Kind.MappingChain
                or Kind.LogicalParameterMapping or Kind.ValueCurveContent)
            return new("Invalid instrument clipboard target.");
        if (endpoint.Family == Kind.EventInstrument) return default;
        if (!project.EventInstruments.Any(i => i.Id == endpoint.Instrument))
            return new("The Event Instrument is not available.");
        if (endpoint.Family is Kind.MappingStep or Kind.ValueCurveContent && endpoint.Owner == default)
            return new("Choose the owning chain or SubVoice.");
        return default;
    }

    internal static MusicDecision CheckPaste(ProjectDocumentSession doc, MusicEndpoint target,
        MusicCurrent current, MusicObjectDescriptor source, long tick)
    {
        if (target.Family == Kind.EventInstrument) return default;
        var instrument = doc.Project.EventInstruments.Single(i => i.Id == target.Instrument);
        if (target.Family is Kind.MappingChain or Kind.MappingStep or Kind.LogicalParameterMapping or Kind.ValueCurveContent
            && current.IsLocal(doc) && source.Source != target.Instrument.Value)
            return new("Paste this selection within the same Event Instrument.");
        if (target.Family is Kind.MappingChain or Kind.LogicalParameterMapping && target.Owner == default)
            return new("Choose an existing mapping or chain.");
        if (target.Family == Kind.SubVoice && instrument.SubVoices.Count >= 256)
            return new("An Event Instrument cannot contain more than 256 SubVoices.");
        if (target.Family == Kind.EnvelopePreset && !instrument.RequiresChannelIsolation)
            return new("Envelope Presets require Per-Note Instance Isolation.");
        if (target.Family == Kind.ValueCurveContent && (tick + source.LastOffset == long.MaxValue
            || !current.IsLocal(doc) && tick + source.LastOffset >= instrument.TemplateLengthTicks))
            return new("The curve would extend the destination template.");
        return default;
    }

    internal static IProjectEditCommand Delete(MusicEndpoint source, IReadOnlySet<MidoraId> ids, bool confirmed)
    {
        var host = source.Instrument;
        if (source.Family == Kind.ValueCurveContent)
            return ProjectDomainEditCommands.DeleteValueCurvePoints(host, source.Owner, source.Curve, ids);
        var id = ids.Single();
        return source.Family switch
        {
            Kind.EventInstrument => ProjectDomainEditCommands.DeleteEventInstrument(id, confirmed),
            Kind.SubVoice => ProjectDomainEditCommands.DeleteSubVoice(host, id, confirmed),
            Kind.LogicalParameterDefinition => ProjectDomainEditCommands.DeleteLogicalParameter(host, id, confirmed),
            Kind.MappingFunction => ProjectDomainEditCommands.DeleteMappingFunction(host, id, confirmed),
            Kind.EnvelopePreset => ProjectDomainEditCommands.DeleteInstrumentEnvelope(host, id, confirmed),
            Kind.MappingStep => ProjectDomainEditCommands.DeleteMappingStep(host, source.Owner, id),
            Kind.LogicalParameterMapping => ProjectDomainEditCommands.DeleteLogicalParameterMapping(host, id, confirmed),
            Kind.MappingChain => ProjectDomainEditCommands.DeleteMappingChain(host, id, confirmed),
            _ => throw new NotSupportedException()
        };
    }
}
