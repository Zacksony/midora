using System.Diagnostics;
using System.IO;
using System.Reflection;
using Midora.Application;

namespace Midora.Desktop;

/// <summary>Start a fresh window in the same installation. Never replay argv.</summary>
internal sealed class DesktopWindowLaunch
{
    private readonly string _executable;
    private readonly string? _managedEntry;
    private readonly string _directory;

    internal DesktopWindowLaunch(string executable, string directory, string entryName)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(directory)
            || string.IsNullOrWhiteSpace(entryName) || Path.GetFileName(entryName) != entryName)
            throw new InvalidOperationException("The application entry path could not be verified.");
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _executable = Path.GetFullPath(executable);
        if (Path.GetFileName(_executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            _managedEntry = Path.Combine(_directory, entryName + ".dll");
        else if (!_executable.Equals(Path.Combine(_directory, entryName + ".exe"),
                     StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The application host does not match the running installation.");
    }

    internal static DesktopWindowLaunch Current() => new(
        Environment.ProcessPath ?? throw new InvalidOperationException("Missing process path."),
        AppContext.BaseDirectory,
        Assembly.GetEntryAssembly()?.GetName().Name ?? throw new InvalidOperationException("Missing entry assembly."));

    internal ProcessStartInfo CreateStartInfo()
    {
        ProcessStartInfo info = new(_executable)
        {
            WorkingDirectory = _directory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (_managedEntry is not null)
            info.ArgumentList.Add(_managedEntry);
        return info;
    }

    internal Process Start()
    {
        if (_managedEntry is not null && !File.Exists(_managedEntry))
            throw new FileNotFoundException("The Midora application entry assembly is missing.", _managedEntry);
        return Process.Start(CreateStartInfo())
            ?? throw new InvalidOperationException("Windows could not start another Midora window.");
    }

    // Locate an existing owner before creating a window or loading preferences.
    // A successful preflight is not a claim: OpenAsync checks again.
    internal static async Task<string?> PrepareStartupAsync(ApplicationStartupRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? project = ResolveProject(request);
        if (project is not null)
            await ProjectWindowActivation.CheckAvailabilityAsync(project, token);
        return project;
    }

    internal static string? ResolveProject(ApplicationStartupRequest request)
    {
        if (request.Arguments.Count == 0) return null;
        if (request.Arguments.Count != 1 ||
            !string.Equals(Path.GetExtension(request.Arguments[0]), ".midora", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Open one .midora project at a time.");
        return Path.GetFullPath(request.Arguments[0], request.WorkingDirectory);
    }
}
