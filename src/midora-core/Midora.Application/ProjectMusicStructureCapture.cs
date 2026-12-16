using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application;

public static partial class ProjectObjectClipboard
{
    internal static FrozenObjects FreezeStructure(ProjectDocumentSession document, long revision,
        MusicEndpoint source, IReadOnlySet<MidoraId> ids, BulkEditPreparationContext context)
    {
        using var capture = ClipboardCaptureScope.Enter();
        var id = source.Family == Kind.ValueCurveContent ? default : ids.Single();
        var instrument = FindClipboardInstrument(document, source.Family == Kind.EventInstrument ? id : source.Instrument);
        MusicType type = source.Family switch
        {
            Kind.EventInstrument => MusicType.EventInstrument,
            Kind.SubVoice => MusicType.SubVoice,
            Kind.LogicalParameterDefinition => MusicType.LogicalParameterDefinition,
            Kind.LogicalParameterMapping => MusicType.LogicalParameterMapping,
            Kind.MappingChain => MusicType.MappingChain,
            Kind.MappingStep => MusicType.MappingStep,
            Kind.MappingFunction => MusicType.MappingFunction,
            Kind.ValueCurveContent => MusicType.ValueCurveContent,
            Kind.EnvelopePreset => MusicType.EnvelopePreset,
            _ => throw new NotSupportedException()
        };
        var root = SnapshotMusicStructure(instrument, type, id, source, ids, document.Project,
            out var anchor, out var lastOffset, out var omitted);
        if (!document.IsMusicRevision(revision)) throw new InvalidOperationException("The source project changed.");
        return MusicStructureCodec.Encode(root, document.MusicSessionId, revision, document.Project.TicksPerQuarterNote,
            anchor, lastOffset, instrument.Id, omitted, context);
    }

    private static MusicStructure SnapshotMusicStructure(EventInstrument instrument, MusicType type,
        MidoraId id, MusicEndpoint source, IReadOnlySet<MidoraId> ids, MidoraProject project,
        out long anchorTick, out long lastOffset, out int omitted)
    {
        MusicDefinition? definition = null;
        MusicVoice[] voices = [];
        MusicRoute[] routes = [];
        MappingChainClipboardSnapshot? chain = null;
        IntegerTargetSettingsClipboardSnapshot? settings = null;
        ValueCurveContentClipboardData? curve = null;
        long anchor = 0;
        lastOffset = 0;
        omitted = 0;
        switch (type)
        {
            case MusicType.EventInstrument:
                ClipboardCaptureScope.ReserveMetadata((long)instrument.SubVoices.Count + instrument.ParameterMappings.Count);
                definition = new(instrument.Name, instrument.Description, instrument.Color, instrument.RootNote,
                    instrument.TemplateLengthTicks, instrument.PreRollTicks, instrument.RequiresChannelIsolation,
                    instrument.OverlapPolicy, instrument.OverlapScope, instrument.ShortLifecycle, instrument.LongLifecycle,
                    instrument.LoopStartTick, instrument.LoopEndTick, SnapshotState(instrument.InitialState));
                voices = instrument.SubVoices.Select(FreezeVoice).ToArray();
                routes = instrument.ParameterMappings.Select(m => new MusicRoute(m.ParameterId, m.SubVoiceId, m.Target,
                    new(m.TargetSettings.Rounding, m.TargetSettings.Overflow), SnapshotMappingChain(m.Steps))).ToArray();
                break;
            case MusicType.SubVoice:
                voices = [FreezeVoice(instrument.SubVoices.Single(v => v.Id == id))];
                omitted = instrument.ParameterMappings.Count(m => m.SubVoiceId == id);
                break;
            case MusicType.MappingChain:
                chain = SnapshotMappingChain(ProjectDomainEditCommands.FindMappingChainForClipboard(instrument, id));
                break;
            case MusicType.LogicalParameterMapping:
                var mapping = instrument.ParameterMappings.Single(m => m.Id == id);
                chain = SnapshotMappingChain(mapping.Steps);
                settings = new(mapping.TargetSettings.Rounding, mapping.TargetSettings.Overflow);
                break;
            case MusicType.MappingStep:
                var owner = ProjectDomainEditCommands.FindMappingChainForClipboard(instrument, source.Owner);
                chain = new(true, [SnapshotMappingStep(owner.Single(v => v.Id == id))]);
                break;
            case MusicType.ValueCurveContent:
                var valueCurve = instrument.SubVoices.Single(v => v.Id == source.Owner).Curves.Single(c => c.Id == source.Curve);
                var selected = ClipboardCaptureScope.Sort(
                    EnumerateClipboardSelection(project, valueCurve.Points.CreateQuerySnapshot(), ids),
                    Comparer<CurvePointSnapshotValue>.Create(static (a, b) => a.Tick.CompareTo(b.Tick)), true);
                if (selected.Count != ids.Count) throw new InvalidOperationException("Invalid curve point selection.");
                anchor = selected[0].Tick;
                lastOffset = checked(selected[^1].Tick - anchor);
                curve = new(instrument.Id, valueCurve.Target,
                    new ProjectedClipboardList<CurvePointSnapshotValue, CurvePointClipboardSnapshot>(selected,
                        p => new(checked(p.Tick - anchor), p.Value, p.Interpolation)));
                break;
        }
        var root = new MusicStructure(type, [], [], [], voices, routes, definition, chain, settings, curve);
        bool all = definition != null;
        HashSet<MusicReference> selectedResources = all ? [] : root.References().ToHashSet();
        if (type is MusicType.LogicalParameterDefinition or MusicType.EnvelopePreset or MusicType.MappingFunction)
            selectedResources.Add(new(type switch
            {
                MusicType.LogicalParameterDefinition => MusicDependency.Parameter,
                MusicType.EnvelopePreset => MusicDependency.Envelope,
                _ => MusicDependency.Function
            }, id));
        ClipboardCaptureScope.ReserveMetadata(all
            ? checked((long)instrument.LogicalParameters.Count + instrument.Envelopes.Count + instrument.MappingFunctions.Count)
            : selectedResources.Count);
        root = root with
        {
            Parameters = instrument.LogicalParameters.Where(p => all || selectedResources.Contains(new(MusicDependency.Parameter, p.Id)))
                .Select(SnapshotLogicalParameter).ToArray(),
            Envelopes = instrument.Envelopes.Where(e => all || selectedResources.Contains(new(MusicDependency.Envelope, e.Id)))
                .Select(SnapshotEnvelope).ToArray(),
            Functions = instrument.MappingFunctions.Where(f => all || selectedResources.Contains(new(MusicDependency.Function, f.Id)))
                .Select(SnapshotMappingFunction).ToArray()
        };
        anchorTick = anchor;
        return root;
    }

    private static MusicVoice FreezeVoice(SubVoice voice)
    {
        ClipboardCaptureScope.ReserveMetadata(checked((long)voice.EventMappings.Count + voice.Curves.Count));
        return new(voice.Id, SnapshotVoiceContent(voice));
    }
}
