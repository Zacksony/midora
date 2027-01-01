using System.Collections.ObjectModel;
using Midora.Midi;
using Midora.OutputPlanning;

namespace Midora.MidiExport;

public enum MidiExportMode
{
    WholeProject = 0,
    // Do not reinterpret the retired value 1 as a port export.
    PerPort = 2
}

public sealed record MidiExportPlannedTarget(
    string SourceKey,
    long SourceOrder,
    string FileName,
    string FullPath,
    bool ExistedAtFreeze);

public sealed record MidiExportOutputPlanDiagnostic(string Code, string Message, string? SourceKey = null);

public sealed class MidiExportFrozenOutputPlan
{
    internal MidiExportFrozenOutputPlan(
        MidiExportMode mode,
        string outputDirectory,
        bool outputDirectoryExistedAtFreeze,
        MidiExportPlannedTarget[] targets,
        MidiExportOutputPlanDiagnostic[] diagnostics)
    {
        Mode = mode;
        OutputDirectory = outputDirectory;
        OutputDirectoryExistedAtFreeze = outputDirectoryExistedAtFreeze;
        Targets = Array.AsReadOnly(targets);
        Diagnostics = Array.AsReadOnly(diagnostics);
    }

    public MidiExportMode Mode { get; }
    public string OutputDirectory { get; }
    public bool OutputDirectoryExistedAtFreeze { get; }
    public bool Succeeded => Diagnostics.Count == 0;
    public bool RequiresOverwriteAuthorization => Targets.Any(target => target.ExistedAtFreeze);
    public ReadOnlyCollection<MidiExportPlannedTarget> Targets { get; }
    public ReadOnlyCollection<MidiExportOutputPlanDiagnostic> Diagnostics { get; }
}

public static class MidiExportOutputPlanner
{
    private const string InvalidPathCode = "MIDORA-MIDI-EXPORT-OUTPUT-PATH";
    private const int MaximumWindowsPathCodeUnits = 32_767;

    public static MidiExportFrozenOutputPlan PlanCompilation(
        MidiExportCompilationResult compilation, string outputDirectory,
        string? projectName, string? currentProjectFileStem, bool includeReadme)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        OutputFileNamePlan names = compilation.Mode == MidiExportMode.WholeProject
            ? InitialReleaseOutputNaming.PlanWholeProjectMidi(projectName, currentProjectFileStem, includeReadme)
            : InitialReleaseOutputNaming.PlanPortMidi(compilation.UsedZeroBasedPorts.Select(p => p + 1),
                includeReadme, compilation.FileLayout.HasUnassignedTracks);
        return Freeze(compilation.Mode, outputDirectory, names, compilation);
    }

    public static MidiExportFrozenOutputPlan PlanWholeProject(
        string outputDirectory,
        string? projectName,
        string? currentProjectFileStem,
        bool includeReadme) =>
        Freeze(
            MidiExportMode.WholeProject,
            outputDirectory,
            InitialReleaseOutputNaming.PlanWholeProjectMidi(
                projectName,
                currentProjectFileStem,
                includeReadme));

    public static MidiExportFrozenOutputPlan PlanPorts(
        string outputDirectory,
        IEnumerable<int> originalOneBasedPorts,
        bool includeReadme) =>
        Freeze(
            MidiExportMode.PerPort,
            outputDirectory,
            InitialReleaseOutputNaming.PlanPortMidi(originalOneBasedPorts, includeReadme));

    private static MidiExportFrozenOutputPlan Freeze(
        MidiExportMode mode,
        string outputDirectory,
        OutputFileNamePlan fileNamePlan,
        MidiExportCompilationResult? compilation = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(fileNamePlan);

        List<MidiExportOutputPlanDiagnostic> diagnostics = fileNamePlan.Diagnostics
            .Select(value => new MidiExportOutputPlanDiagnostic(value.Code, value.Message, value.SourceKey))
            .ToList();
        string normalizedDirectory;
        try
        {
            // Check the spelling before Win32 normalizes e.g. "Folder.\\child"
            // to a different destination than the user entered.
            foreach (var part in outputDirectory[Path.GetPathRoot(outputDirectory)!.Length..].Split(
                         Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (part is not ("" or "." or "..") && !WindowsOutputFileNamePlanner.IsValidDirectoryComponent(part))
                    throw new ArgumentException($"Invalid output directory component: {part}");
            }
            normalizedDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            diagnostics.Add(new(InvalidPathCode, exception.Message));
            return new(mode, outputDirectory, false, [], diagnostics.ToArray());
        }

        for (string? part = normalizedDirectory; part is not null && !Directory.Exists(part);
             part = Path.GetDirectoryName(part))
        {
            if (File.Exists(part))
            {
                diagnostics.Add(new(InvalidPathCode, $"The output directory path is blocked by an existing file: {part}"));
                break;
            }
            if (Path.GetFileName(part).Length == 0)
            {
                diagnostics.Add(new(InvalidPathCode, $"Invalid or unavailable output directory: {part}"));
                break;
            }
        }

        List<MidiExportPlannedTarget> targets = [];
        foreach (PlannedOutputFileName target in fileNamePlan.Targets)
        {
            string fullPath = Path.Combine(normalizedDirectory, target.FileName);
            if (fullPath.Length >= MaximumWindowsPathCodeUnits)
            {
                diagnostics.Add(new(
                    InvalidPathCode,
                    "The legalized MIDI export target exceeds the Windows path representation limit.",
                    target.SourceKey));
                continue;
            }
            if (Directory.Exists(fullPath))
            {
                diagnostics.Add(new(
                    InvalidPathCode,
                    "A planned MIDI export file target is an existing directory.",
                    target.SourceKey));
            }
            targets.Add(new(
                target.SourceKey,
                target.SourceOrder,
                target.FileName,
                fullPath,
                File.Exists(fullPath)));
        }
        if (compilation is not null)
        {
            foreach (var (key, count) in compilation.FileLayout.Files(mode))
            {
                try
                {
                    StandardMidiFile.ValidateEncodingHeader(compilation.CompiledResult.TicksPerQuarterNote, count);
                }
                catch (StandardMidiFileEncodingException error)
                {
                    var diagnostic = MidiExportEncodingErrors.FromException(error);
                    string file = targets.Find(t => t.SourceKey == key)?.FileName ?? key;
                    diagnostics.Add(new(diagnostic.Code, $"{file}: {diagnostic.Message}", key));
                }
            }
        }
        if ((compilation?.Succeeded ?? true)
            && !targets.Any(target => target.FileName.EndsWith(".mid", StringComparison.OrdinalIgnoreCase)))
        {
            diagnostics.Add(new(
                InvalidPathCode,
                "A MIDI export output plan must contain at least one .mid artifact."));
        }

        return new(
            mode,
            normalizedDirectory,
            Directory.Exists(normalizedDirectory),
            targets.ToArray(),
            diagnostics.ToArray());
    }
}
