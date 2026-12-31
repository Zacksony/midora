using System.Text;
using Midora.AudioRender;

namespace Midora.Desktop;

public static class AudioRenderResultFormatter
{
    private const int MaximumDiagnosticsPerScope = 12;

    public static string Format(AudioRenderTaskResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        StringBuilder message = new();
        _ = message.AppendLine($"Status: {result.Status}")
            .Append($"Elapsed: {result.Elapsed:g}");

        bool addedDetails = false;
        if (result.Output is { } output)
        {
            _ = message.AppendLine().Append($"WAV: {output.Target.FullPath}");
            if (result.Status == AudioRenderTaskStatus.Failed)
            {
                foreach (var diagnostic in output.CompilerDiagnostics.Take(MaximumDiagnosticsPerScope))
                {
                    _ = message.AppendLine().Append($"Compiler {diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
                    addedDetails = true;
                }
            }
            foreach (AudioRenderDiagnostic diagnostic in output.Diagnostics.Take(MaximumDiagnosticsPerScope))
            {
                _ = message.AppendLine().Append($"{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
                if (diagnostic.TemporaryPath is not null && diagnostic.Severity == AudioRenderDiagnosticSeverity.Warning)
                    _ = message.AppendLine().Append(diagnostic.TemporaryPath);
                addedDetails = true;
            }
        }

        if (result.Diagnostics.Count != 0)
        {
            _ = message.AppendLine().AppendLine().AppendLine("Task diagnostics:");
            foreach (AudioRenderDiagnostic diagnostic in result.Diagnostics.Take(MaximumDiagnosticsPerScope))
            {
                _ = message.AppendLine($"{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
            }
            addedDetails = true;
        }

        if (!addedDetails && result.Status == AudioRenderTaskStatus.Failed)
        {
            _ = message.AppendLine().AppendLine()
                .Append("No task or output diagnostic was returned.");
        }
        return message.ToString().TrimEnd();
    }
}
