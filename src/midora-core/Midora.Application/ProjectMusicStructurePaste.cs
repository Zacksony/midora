using System.Text;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application;

public static partial class ProjectDomainEditCommands
{
    internal static void ValidateStructureCurve(MidiValueTarget target) => _ = ValueCurveTargetRange(target);

    internal static void ValidateStructureParameter(LogicalParameterClipboardSnapshot value)
    {
        ValidateLogicalParameterDefinitionCreation(value.Type, value.Minimum, value.Maximum,
            value.DisplayMinimum, value.DisplayMaximum, value.DefaultValue);
        if (value.Type != LogicalParameterType.Enum && value.EnumItems.Length != 0)
            throw new InvalidDataException("Only an Enum parameter may contain items.");
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        HashSet<int> numbers = [];
        for (int i = 0; i < value.EnumItems.Length; i++)
        {
            var item = value.EnumItems[i];
            int n = value.UsesExplicitEnumValues ? item.Value : i;
            if (!names.Add(item.Name.Trim()) || !numbers.Add(n) || n < value.Minimum || n > value.Maximum)
                throw new InvalidDataException("Duplicate or out-of-range Logical Parameter enum item.");
        }
    }

    internal static void ValidateStructureEnvelope(InstrumentEnvelopeClipboardSnapshot value) =>
        ValidateEnvelopeValue(new(value.Name, value.DelayTicks, value.AttackTicks, value.HoldTicks, value.DecayTicks,
            value.StartValue, value.PeakValue, value.SustainValue, value.ReleaseTicks, value.EndValue));

    private static string WithCopySuffix(string name, string suffix)
    {
        int remaining = ProjectTextRules.ShortTextMaximumScalars - suffix.Length;
        int n = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (remaining-- == 0) break;
            n += rune.Utf16SequenceLength;
        }
        return string.Concat(name.AsSpan(0, n), suffix);
    }

    internal sealed record StructurePlan(bool KeepReferences, MusicReference[] Missing, long? ExpandedLength = null);

    internal static bool MusicStepDestinationEnabled(MidoraProject project, MusicEndpoint endpoint) =>
        endpoint.Family != Kind.MappingStep ||
        FindMappingChain(FindEventInstrument(project, endpoint.Instrument), endpoint.Owner).IsEnabled;

    internal static StructurePlan PlanMusicStructure(MidoraProject project, MusicStructure source, MusicObjectDescriptor info,
        MusicEndpoint endpoint, bool local, Func<MusicStructureQuestion, bool>? confirm, MusicProjection? timing)
    {
        EventInstrument? host = source.Definition != null ? null : FindEventInstrument(project, endpoint.Instrument);
        long? expanded = null;
        if (!local && endpoint.Family == Kind.SubVoice && source.RequiredTemplateLength > host!.TemplateLengthTicks)
        {
            if (timing == null) throw new InvalidOperationException("The SubVoice would extend the destination template.");
            expanded = source.RequiredTemplateLength;
            var scope = BulkEditPreparationContext.Current!;
            var token = scope.Token;
            using var budget = scope.Resources.ReserveWorking(64L * project.EventInstrumentUsages.Count);
            HashSet<MidoraId> usages = new(project.EventInstrumentUsages.Count);
            foreach (var usage in project.EventInstrumentUsages)
            {
                token.ThrowIfCancellationRequested();
                if (usage.EventInstrumentId == host.Id) usages.Add(usage.Id);
            }
            int tracks = 0;
            foreach (var track in project.Tracks)
            {
                token.ThrowIfCancellationRequested();
                if (track.EventInstrumentUsageId is { } id && usages.Contains(id)) tracks++;
            }
            timing.Risks.Expansion = new(host.Name, host.TemplateLengthTicks, expanded.Value, host.SubVoices.Count, tracks);
        }
        int replaced = endpoint.Family switch
        {
            Kind.LogicalParameterMapping => FindLogicalParameterMapping(host!, endpoint.Owner).Steps.Count,
            Kind.MappingChain => FindMappingChain(host!, endpoint.Owner).Count,
            _ => 0
        };
        bool keep = local && host?.Id.Value == info.Source && (source.Chain != null || endpoint.Family == Kind.SubVoice);
        var missing = source.Missing();
        if (keep)
        {
            // In the same live owner, a resource may have been deleted since Copy.
            var live = new HashSet<MusicReference>();
            foreach (var p in host!.LogicalParameters) live.Add(new(MusicDependency.Parameter, p.Id));
            foreach (var e in host.Envelopes) live.Add(new(MusicDependency.Envelope, e.Id));
            foreach (var f in host.MappingFunctions) live.Add(new(MusicDependency.Function, f.Id));
            missing = source.References().Where(live.Add).ToArray();
        }
        int omitted = local ? 0 : info.Omitted;
        if (replaced != 0 || omitted != 0 || missing.Length != 0)
        {
            var question = new MusicStructureQuestion(endpoint.Family, replaced, omitted, keep ? 0 : source.Parameters.Length,
                keep ? 0 : source.Envelopes.Length, keep ? 0 : source.Functions.Length, missing.Select(r => r.Type).ToArray());
            if (timing != null) timing.Risks.Dependencies = question;
            else
            {
                if (confirm is null) throw new InvalidOperationException("Review the instrument paste summary before continuing.");
                if (!confirm(question)) throw new OperationCanceledException("Instrument paste cancelled.");
            }
        }
        return new(keep, missing, expanded);
    }

    internal static IProjectEditCommand PasteMusicStructure(MusicStructure source, MusicEndpoint endpoint,
        StructurePlan plan, MidoraId[] selection) =>
        Command("Paste instrument content", project =>
        {
            var scope = BulkEditPreparationContext.Current!;
            MidoraId targetId = source.Definition != null ? default : endpoint.Instrument;
            IDisposable? budget = BoundedProjectDirectoryBudget.Reserve(project, scope, targetId);
            MidoraProject? draft = null;
            try
            {
                // Stage page adoption, object allocation and route changes privately.
                // Publish a single catalog swap, preserving unrelated live owners.
                draft = new MidoraProject(project.TicksPerQuarterNote, project.NextStableId);
                foreach (var item in project.EventInstruments)
                {
                    scope.Token.ThrowIfCancellationRequested();
                    draft.EventInstruments.Add(item.Id == targetId
                        ? ProjectCompilationSnapshot.CloneInstrument(draft, item, scope.Token) : item);
                }
                var target = source.Definition is { } definition
                    ? CreateMusicDefinition(draft, definition, endpoint.InsertionIndex)
                    : FindEventInstrument(draft, endpoint.Instrument);
                if (plan.ExpandedLength is { } length) target.TemplateLengthTicks = length;
                selection[0] = InstallMusicStructure(draft, target, source, endpoint, plan);
                if (selection[0] == default) throw new InvalidDataException("Missing instrument paste result.");
                scope.Token.ThrowIfCancellationRequested();
                var prepared = DetachedProjectRootPreparedEdit.Instrument(project, draft, target.Id, budget);
                budget = null;
                draft = null;
                return prepared;
            }
            finally
            {
                draft?.Dispose();
                budget?.Dispose();
            }
        });

    private static EventInstrument CreateMusicDefinition(MidoraProject project, MusicDefinition d, int? insertionIndex)
    {
        int index = insertionIndex ?? project.EventInstruments.Count;
        ValidateInsertionIndex(index, project.EventInstruments.Count, nameof(insertionIndex));
        var names = project.EventInstruments.Select(i => i.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name;
        int copy = 1;
        do { name = WithCopySuffix(d.Name, $" Copy {copy++}"); } while (names.Contains(name));
        EventInstrument target = new(project)
        {
            Name = name, Description = d.Description, Color = d.Color, RootNote = d.RootNote,
            TemplateLengthTicks = d.Length, PreRollTicks = d.PreRoll, RequiresChannelIsolation = d.Isolation,
            OverlapPolicy = d.Policy, OverlapScope = d.Scope, ShortLifecycle = d.Short, LongLifecycle = d.Long,
            LoopStartTick = d.LoopStart, LoopEndTick = d.LoopEnd
        };
        ApplyState(target.InitialState, d.InitialState);
        project.EventInstruments.Insert(index, target);
        return target;
    }

    private static MidoraId InstallMusicStructure(MidoraProject project, EventInstrument host,
        MusicStructure source, MusicEndpoint endpoint, StructurePlan plan,
        Dictionary<MidoraId, MidoraId>? parameterMap = null,
        Dictionary<MusicReference, MidoraId>? missingMap = null)
    {
        var cancel = BulkEditPreparationContext.Current!.Token;
        Dictionary<MidoraId, MidoraId> parameters = parameterMap ?? [], envelopes = [], functions = [], voices = [];
        MidoraId result = host.Id;
        int Index(Kind kind, int count)
        {
            int index = endpoint.Family == kind ? endpoint.InsertionIndex ?? count : count;
            ValidateInsertionIndex(index, count, nameof(endpoint.InsertionIndex));
            return index;
        }

        if (!plan.KeepReferences)
        {
            var names = host.LogicalParameters.Select(v => v.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in source.Parameters)
            {
                cancel.ThrowIfCancellationRequested();
                var copy = CreateParameterCopy(project, p, parameters, names);
                host.LogicalParameters.Insert(Index(Kind.LogicalParameterDefinition, host.LogicalParameters.Count), copy);
                if (endpoint.Family == Kind.LogicalParameterDefinition) result = copy.Id;
            }
            foreach (var e in source.Envelopes)
            {
                cancel.ThrowIfCancellationRequested();
                var copy = CreateEnvelopeCopy(project, e, envelopes);
                host.Envelopes.Insert(Index(Kind.EnvelopePreset, host.Envelopes.Count), copy);
                if (endpoint.Family == Kind.EnvelopePreset) result = copy.Id;
            }
            names = host.MappingFunctions.Select(v => v.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in source.Functions)
            {
                cancel.ThrowIfCancellationRequested();
                var copy = CreateFunctionCopy(project, f, functions, names);
                host.MappingFunctions.Insert(Index(Kind.MappingFunction, host.MappingFunctions.Count), copy);
                if (endpoint.Family == Kind.MappingFunction) result = copy.Id;
            }
            foreach (var missing in plan.Missing)
            {
                cancel.ThrowIfCancellationRequested();
                var map = missing.Type switch
                {
                    MusicDependency.Parameter => parameters,
                    MusicDependency.Envelope => envelopes,
                    MusicDependency.Function => functions,
                    MusicDependency.Voice => voices,
                    _ => throw new InvalidDataException()
                };
                if (missingMap == null || !missingMap.TryGetValue(missing, out var reserved))
                {
                    reserved = project.AllocateStableId();
                    missingMap?.Add(missing, reserved);
                }
                map.Add(missing.Id, reserved);
            }
        }

        foreach (var v in source.Voices)
        {
            cancel.ThrowIfCancellationRequested();
            EnsureSubVoiceCapacity(host);
            var copy = CreateSubVoiceCopy(project, v.Value, parameters, envelopes, functions, source.Projected);
            voices.Add(v.SourceId, copy.Id);
            host.SubVoices.Insert(Index(Kind.SubVoice, host.SubVoices.Count), copy);
            if (endpoint.Family == Kind.SubVoice) result = copy.Id;
        }
        MappingChainClipboardSnapshot RemapSteps(MappingChainClipboardSnapshot chain) =>
            RemapChain(chain, parameters, envelopes, functions);

        foreach (var route in source.Routes)
        {
            cancel.ThrowIfCancellationRequested();
            LogicalParameterMapping copy = new(project)
            {
                ParameterId = parameters[route.Parameter], SubVoiceId = voices[route.Voice], Target = route.Target
            };
            SetTargetSettings(copy.TargetSettings, new(route.Settings.Rounding, route.Settings.Overflow));
            ApplyMappingChainClipboard(project, copy.Steps, RemapSteps(route.Steps));
            host.ParameterMappings.Add(copy);
        }

        if (source.Chain == null) return result;
        var steps = RemapSteps(source.Chain);
        ValidateMappingChainClipboard(steps);
        if (endpoint.Family == Kind.MappingStep)
        {
            var chain = FindMappingChain(host, endpoint.Owner);
            var value = steps.Steps.Single();
            ValueMappingStep copy = new(project) { IsEnabled = value.IsEnabled };
            SetMappingStep(copy, ToMappingStepValue(value));
            chain.Insert(Index(Kind.MappingStep, chain.Count), copy);
            return copy.Id;
        }
        MappingChain replacement = new(project);
        ApplyMappingChainClipboard(project, replacement, steps);
        if (source.Settings is { } settings)
        {
            var mapping = FindLogicalParameterMapping(host, endpoint.Owner);
            mapping.Steps = replacement;
            SetTargetSettings(mapping.TargetSettings, new(settings.Rounding, settings.Overflow));
            return mapping.Id;
        }
        ReplaceMappingChain(host, FindMappingChain(host, endpoint.Owner), replacement);
        return replacement.Id;
    }
}
