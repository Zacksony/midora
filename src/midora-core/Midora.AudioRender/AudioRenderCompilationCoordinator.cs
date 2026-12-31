using System.Collections.ObjectModel;
using Midora.Compiler;
using Midora.Domain;

namespace Midora.AudioRender;

public sealed class AudioRenderCompilationRequest
{
    public required MidoraProject Project { get; init; }
    public long StartTick { get; init; }
    public long? EndTick { get; init; }
    public IReadOnlySet<MidoraId>? SelectedTrackIds { get; init; }
    public bool TreatWarningsAsErrors { get; init; }
}

public sealed class AudioRenderCompilationResult
{
    internal AudioRenderCompilationResult(
        CanonicalCompiledResult? compiledResult,
        AudioRenderDiagnostic[] diagnostics)
    {
        CompiledResult = compiledResult;
        Diagnostics = Array.AsReadOnly(diagnostics);
    }

    // No canonical result is produced if the selection has no renderable source.
    public CanonicalCompiledResult? CompiledResult { get; }
    public ReadOnlyCollection<AudioRenderDiagnostic> Diagnostics { get; }
    public bool HasGlobalError => Diagnostics.Any(value => value.Severity == AudioRenderDiagnosticSeverity.Error);
    public bool HasRenderableOutput => !HasGlobalError && CompiledResult is { IsConsumable: true, IsPartial: false };
}

public sealed class AudioRenderCompilationCoordinator
{
    public const string WholeMixSourceKey = "whole-project-audio";

    private readonly MidoraCompiler _compiler;

    public AudioRenderCompilationCoordinator(MidoraCompiler compiler)
    {
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
    }

    public AudioRenderCompilationResult Compile(AudioRenderCompilationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);
        if (request.StartTick < 0
            || request.EndTick.HasValue && request.EndTick.Value <= request.StartTick)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The audio render range is invalid.");
        }

        HashSet<MidoraId>? selected = request.SelectedTrackIds?.ToHashSet();
        HashSet<MidoraId> included = [];
        List<AudioRenderDiagnostic> diagnostics = [];
        foreach (LogicalTrack track in request.Project.LogicalTracksInArrangementOrder())
        {
            if (selected is not null && !selected.Contains(track.Id)) continue;

            // Only skip a genuinely unbound empty shell. Validate all other
            // bindings together, including damaged parents, in the compiler.
            if (track.EventInstrumentUsageId is null && track.Segments.Count == 0)
            {
                diagnostics.Add(new(
                    "MIDORA-AUDIO-RENDER-TRACK-UNBOUND",
                    AudioRenderDiagnosticSeverity.Info,
                    "The selected empty Logical Track has no Event Instrument binding and is ignored.",
                    track.Id.ToString(),
                    track.Id));
                continue;
            }
            included.Add(track.Id);
        }
        foreach (PureMidiTrack track in request.Project.PureMidiTracks)
            if (selected is null || selected.Contains(track.Id))
                included.Add(track.Id);

        if (included.Count == 0)
        {
            diagnostics.Add(new(
                "MIDORA-AUDIO-RENDER-NO-TARGETS",
                AudioRenderDiagnosticSeverity.Error,
                "At least one selected Logical Track or Pure MIDI Track with a valid parent is required."));
            return new(null, diagnostics.ToArray());
        }

        CanonicalCompiledResult compiled = _compiler.CompileFull(request.Project, new CompilationRequest
        {
            Purpose = CompilationPurpose.AudioRender,
            StartTick = request.StartTick,
            EndTick = request.EndTick,
            IncludedTrackIds = included,
            TreatWarningsAsErrors = request.TreatWarningsAsErrors
        });
        if (!compiled.IsConsumable || compiled.IsPartial)
        {
            // Preserve the first structural error without walking the potentially
            // enormous overlap sequence. Full diagnostics stay on the result.
            CompilerDiagnostic? error = compiled.FailureStage == CompilationFailureStage.SemanticValidation
                ? compiled.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error)
                : null;
            diagnostics.Add(error is null
                ? new("MIDORA-AUDIO-RENDER-NO-COMPILABLE-OUTPUT",
                    AudioRenderDiagnosticSeverity.Error, "The selected mix could not be compiled.")
                : new(error.Code, AudioRenderDiagnosticSeverity.Error, error.Message, WholeMixSourceKey,
                    error.Source.TrackId != default ? error.Source.TrackId : error.Source.PureMidiTrackId));
        }
        else if (compiled.EndTick <= request.StartTick)
        {
            diagnostics.Add(new(
                "MIDORA-AUDIO-RENDER-EMPTY-RANGE",
                AudioRenderDiagnosticSeverity.Error,
                "The compiled audio render range has no positive duration."));
        }
        return new(compiled, diagnostics.ToArray());
    }
}
