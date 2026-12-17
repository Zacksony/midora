using Midora.Domain;
using Midora.Mapping.Contract.V2;

namespace Midora.Application.MusicClipboard;

internal sealed record MusicTemplateExpansion(string Name, long Previous, long Required, int Voices, int Tracks);
internal sealed record MusicStructureReview(long InstantStages, long LostPreRolls, long LoopChanges,
    long TemplateNotes, long TemplateEvents, long ActiveTimeSources, long PotentialTimeSources,
    int MissingReferences, MusicStructureQuestion? Dependencies, MusicTemplateExpansion? Expansion,
    IReadOnlyList<string> Examples);

internal sealed partial class MusicProjection
{
    private StructureRisks? _structure;
    internal StructureRisks Risks => _structure ??= new();

    // Allocate no per-event messages. Only a bounded set of examples is retained.
    internal sealed class StructureRisks
    {
        internal long InstantStages, LostPreRolls, LoopChanges, TemplateNotes, TemplateEvents;
        internal int MissingReferences;
        internal MusicStructureQuestion? Dependencies;
        internal MusicTemplateExpansion? Expansion;
        private long _active, _potential;
        private readonly List<string> _examples = [];

        internal MusicStructureReview Review() => new(InstantStages, LostPreRolls, LoopChanges,
            TemplateNotes, TemplateEvents, _active, _potential, MissingReferences, Dependencies, Expansion,
            _examples.AsReadOnly());

        internal void Example(string name, string field, long? tick = null)
        {
            if (_examples.Count < 5)
                _examples.Add(tick == null ? $"{name}: {field}" : $"{name}: {field} at tick {tick}");
        }

        internal void TimeSource(bool active, string name, string field)
        {
            if (active) _active++;
            else _potential++;
            if (_examples.Count < 5) Example(name, $"{field} ({(active ? "active" : "potential")})");
        }
    }

    private void InspectMappings(MusicStructure source, bool destinationEnabled, BulkEditPreparationContext scope)
    {
        // The codec already verified ABI and exact field lists by static inspection.
        // Walk all upstream steps, not just the last operation. CustomCSharp reads
        // the accumulator directly, so its nominal Source is not a dependency.
        var cancel = scope.Token;
        var label = source.Definition?.Name ?? source.Voices.FirstOrDefault()?.Value.Name ?? "Mapping";
        using var budget = source.Functions.Length == 0 ? null :
            scope.Resources.ReserveWorking(64L * source.Functions.Length);
        Dictionary<MidoraId, bool>? used = null;
        foreach (var function in source.Functions)
        {
            cancel.ThrowIfCancellationRequested();
            (used ??= new(source.Functions.Length)).Add(function.SourceId, false);
        }
        foreach (var chain in source.Chains())
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var step in chain.Steps)
            {
                cancel.ThrowIfCancellationRequested();
                bool active = destinationEnabled && chain.IsEnabled && step.IsEnabled;
                if (step.Operation == MappingOperation.CustomCSharp)
                {
                    if (active && step.MappingFunctionId is { } id && used?.ContainsKey(id) == true) used[id] = true;
                }
                else if (step.Source is MappingSource.GateLength or MappingSource.TemplateTick or MappingSource.ProjectTick)
                    Risks.TimeSource(active, label, step.Source.ToString());
            }
        }
        foreach (var function in source.Functions)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var field in function.DeclaredContextFields)
                if (field is nameof(MappingContextV2.GateLength) or nameof(MappingContextV2.TemplateTick)
                    or nameof(MappingContextV2.ProjectTick) or nameof(MappingContextV2.SegmentLocalTick))
                    Risks.TimeSource(used![function.SourceId], function.Name, field);
        }
    }
}
