using System.Collections.ObjectModel;
using Midora.OutputPlanning;

namespace Midora.AudioRender;

public sealed record AudioRenderPlannedTarget(
    string FileName,
    string FullPath,
    bool ExistedAtFreeze);

public sealed class AudioRenderFrozenOutputPlan
{
    internal AudioRenderFrozenOutputPlan(
        AudioRenderPlannedTarget? target,
        AudioRenderDiagnostic[] diagnostics)
    {
        Target = target;
        Diagnostics = Array.AsReadOnly(diagnostics);
    }

    public AudioRenderPlannedTarget? Target { get; }
    public ReadOnlyCollection<AudioRenderDiagnostic> Diagnostics { get; }
    public bool Succeeded => Target is not null && Diagnostics.All(value => value.Severity != AudioRenderDiagnosticSeverity.Error);
    public bool RequiresOverwriteAuthorization => Target is { ExistedAtFreeze: true };
}

public static class AudioRenderOutputPlanner
{
    private const int MaximumWindowsPathCodeUnits = 32_767;
    private const string PathErrorCode = "MIDORA-AUDIO-RENDER-OUTPUT-PATH";

    public static string SuggestWholeMixFileName(
        string? projectName,
        string? currentProjectFileStem)
    {
        OutputFileNamePlan plan = InitialReleaseOutputNaming.PlanWholeProjectAudio(
            projectName,
            currentProjectFileStem);
        if (!plan.Succeeded)
        {
            throw new InvalidDataException(plan.Diagnostics[0].Message);
        }
        return plan.Targets[0].FileName;
    }

    public static AudioRenderFrozenOutputPlan PlanWholeMix(
        string targetFilePath,
        IEnumerable<string>? forbiddenTargetPaths = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFilePath);
        List<AudioRenderDiagnostic> diagnostics = [];
        string normalizedInput;
        try
        {
            normalizedInput = Path.GetFullPath(targetFilePath);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            diagnostics.Add(Error(exception.Message));
            return new(null, diagnostics.ToArray());
        }

        string extension = Path.GetExtension(normalizedInput);
        if (extension.Length == 0)
        {
            normalizedInput += ".wav";
            extension = ".wav";
        }
        else if (!string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(Error("The Whole Mix target must use the .wav extension."));
        }

        string directory = Path.GetDirectoryName(normalizedInput) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(normalizedInput);
        OutputFileNamePlan legalized = WindowsOutputFileNamePlanner.PlanSingleDirectory(
        [
            new(AudioRenderCompilationCoordinator.WholeMixSourceKey, 0, stem, extension)
        ]);
        diagnostics.AddRange(legalized.Diagnostics.Select(value => new AudioRenderDiagnostic(
            value.Code,
            AudioRenderDiagnosticSeverity.Error,
            value.Message,
            value.SourceKey)));
        if (!legalized.Succeeded)
        {
            return new(null, diagnostics.ToArray());
        }

        string finalPath = Path.Combine(directory, legalized.Targets[0].FileName);
        ValidateTarget(finalPath, forbiddenTargetPaths, diagnostics, AudioRenderCompilationCoordinator.WholeMixSourceKey);
        AudioRenderPlannedTarget target = new(
            legalized.Targets[0].FileName,
            finalPath,
            File.Exists(finalPath));
        return new(target, diagnostics.ToArray());
    }

    private static void ValidateTarget(
        string targetPath,
        IEnumerable<string>? forbiddenTargetPaths,
        List<AudioRenderDiagnostic> diagnostics,
        string sourceKey)
    {
        if (targetPath.Length >= MaximumWindowsPathCodeUnits)
        {
            diagnostics.Add(Error(
                "The legalized audio render target exceeds the Windows path representation limit.",
                sourceKey,
                targetPath));
        }
        if (Directory.Exists(targetPath))
        {
            diagnostics.Add(Error(
                "A planned WAV file target is an existing directory.",
                sourceKey,
                targetPath));
        }
        if (forbiddenTargetPaths is null)
        {
            return;
        }

        foreach (string forbidden in forbiddenTargetPaths)
        {
            if (string.IsNullOrWhiteSpace(forbidden))
            {
                continue;
            }
            string normalized;
            try
            {
                normalized = Path.GetFullPath(forbidden);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                diagnostics.Add(Error(
                    "A forbidden output target path is invalid: " + exception.Message,
                    sourceKey,
                    targetPath));
                continue;
            }
            if (string.Equals(targetPath, normalized, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(Error(
                    "A WAV target cannot overwrite the current Project or an enabled application SoundFont.",
                    sourceKey,
                    targetPath));
            }
        }
    }

    private static AudioRenderDiagnostic Error(
        string message,
        string? sourceKey = null,
        string? finalPath = null) =>
        new(
            PathErrorCode,
            AudioRenderDiagnosticSeverity.Error,
            message,
            sourceKey,
            default,
            finalPath);
}
