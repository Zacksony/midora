using Midora.Compiler;
using System.IO;
using Midora.Domain;
using Midora.MidiExport;

namespace Midora.Desktop;

public sealed record DesktopMidiExportOptions(
    MidiExportMode Mode,
    MidiExportRoutingStrategy Routing,
    string OutputDirectory,
    long StartTick,
    long? EndTick,
    bool IncludeReadme,
    bool TreatWarningsAsErrors,
    IReadOnlySet<MidoraId>? SelectedTrackIds = null);

public sealed class PreparedDesktopMidiExport
{
    public required MidiExportCompilationResult Compilation { get; init; }
    public required MidiExportFrozenOutputPlan OutputPlan { get; init; }
    public MidiExportReadmeRequest? Readme { get; init; }
    public bool Succeeded => Compilation.Succeeded && OutputPlan.Succeeded;
}

public static class DesktopMidiExportService
{
    public static PreparedDesktopMidiExport Prepare(
        MidoraProject project,
        string? currentProjectPath,
        string? createdWithSoftwareVersion,
        string? lastSavedWithSoftwareVersion,
        DesktopMidiExportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        using MidoraCompiler compiler = new();
        MidiExportCompilationResult compilation = new MidiExportCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            Mode = options.Mode,
            Routing = options.Routing,
            StartTick = options.StartTick,
            EndTick = options.EndTick,
            SelectedTrackIds = options.SelectedTrackIds,
            TreatWarningsAsErrors = options.TreatWarningsAsErrors
        }, cancellationToken);

        string? currentStem = currentProjectPath is null
            ? null
            : Path.GetFileNameWithoutExtension(currentProjectPath);
        cancellationToken.ThrowIfCancellationRequested();
        MidiExportFrozenOutputPlan plan = MidiExportOutputPlanner.PlanCompilation(
            compilation, options.OutputDirectory, project.Metadata.ProjectName, currentStem, options.IncludeReadme);

        MidiExportReadmeRequest? readme = null;
        if (options.IncludeReadme && compilation.Succeeded && plan.Succeeded)
        {
            MidiExportRangeSource rangeSource = options.EndTick.HasValue
                ? MidiExportRangeSource.Manual
                : project.Conductor.EndMarker is null
                    ? MidiExportRangeSource.NaturalContentEnd
                    : MidiExportRangeSource.ProjectEndMarker;
            readme = MidiExportReadmeFactory.Create(
                project,
                compilation,
                plan,
                rangeSource,
                createdWithSoftwareVersion ?? MidoraSoftwareVersion.InformationalVersion,
                lastSavedWithSoftwareVersion ?? MidoraSoftwareVersion.InformationalVersion,
                MidoraSoftwareVersion.InformationalVersion,
                DateTimeOffset.UtcNow,
                cancellationToken);
        }

        return new()
        {
            Compilation = compilation,
            OutputPlan = plan,
            Readme = readme
        };
    }
}
