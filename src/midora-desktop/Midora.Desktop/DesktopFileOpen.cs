using System.IO;
using Midora.Application;

namespace Midora.Desktop;

internal enum FileOpenSource { Startup, ProjectPicker, MidiPicker, Recent, Drop }
internal enum FileOpenKind { Project, Midi }
internal enum FileOpenOutcome { Opened, OpenedWithWarning, AlreadyHere, Located, ForegroundDenied, Cancelled, Busy, Failed }

internal sealed record FileOpenRequest
{
    internal FileOpenSource Source { get; }
    internal FileOpenKind Kind { get; }
    internal string FullPath { get; }
    internal string Title => Kind == FileOpenKind.Midi ? "Open MIDI as New Project" : "Open Project";

    private FileOpenRequest(FileOpenSource source, FileOpenKind kind, string fullPath)
    {
        Source = source;
        Kind = kind;
        FullPath = fullPath;
    }

    internal static FileOpenRequest FromStartup(IReadOnlyList<string> arguments, string workingDirectory)
    {
        if (arguments.Count != 1 || string.IsNullOrWhiteSpace(arguments[0]))
            throw new ArgumentException("Open exactly one file at a time (.midora, .zip, .mid or .midi).");

        string path = arguments[0];
        return new(FileOpenSource.Startup, ExternalKind(path), Path.GetFullPath(path, workingDirectory));
    }

    internal static FileOpenRequest FromDrop(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Drop a file from a folder, not a relative path.");
        return new(FileOpenSource.Drop, ExternalKind(path), Path.GetFullPath(path));
    }

    private static FileOpenKind ExternalKind(string path)
    {
        // The drive designator is part of the root. URLs and alternate data streams
        // are not filesystem entries delivered by the shell.
        if (path.AsSpan(Path.GetPathRoot(path.AsSpan()).Length).Contains(':'))
            throw new ArgumentException("Specify a file path, not a URL or a named stream.");
        return Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".MIDORA" or ".ZIP" => FileOpenKind.Project,
            ".MID" or ".MIDI" => FileOpenKind.Midi,
            _ => throw new ArgumentException("Choose a Midora project (.midora or .zip) or a MIDI file (.mid or .midi).")
        };
    }

    // The two explicit pickers support All files. Never guess or fall back to another reader.
    internal static FileOpenRequest FromWindow(FileOpenSource source, string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("An absolute file path is required.", nameof(path));
        return new(source, source switch
        {
            FileOpenSource.ProjectPicker or FileOpenSource.Recent => FileOpenKind.Project,
            FileOpenSource.MidiPicker => FileOpenKind.Midi,
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        }, Path.GetFullPath(path));
    }

    internal Task<FileOpenOutcome?> CheckAsync(ProjectPersistenceCoordinator? current, CancellationToken token) =>
        Task.Run<FileOpenOutcome?>(async () =>
        {
            if (Kind == FileOpenKind.Project)
            {
                if (current?.OwnsFile(FullPath) == true) return FileOpenOutcome.AlreadyHere;
                await ProjectWindowActivation.CheckAvailabilityAsync(FullPath, token);
            }
            else
            {
                if ((File.GetAttributes(FullPath) & FileAttributes.Directory) != 0)
                    throw new IOException("Choose a MIDI file, not a folder.");
                // Check read access before prompting to save. Don't claim or scan the MIDI source.
                using var handle = File.OpenHandle(FullPath);
            }
            return null;
        }, token);

    internal async Task<IReadOnlyList<MidiProjectImportDiagnostic>?> OpenAsync(
        DesktopSessionController session, CancellationToken token,
        IReadOnlyDictionary<byte, byte>? portMap = null, IProgress<MidiProjectImportProgress>? progress = null,
        MidiProjectImportService.MidiImportFile? source = null)
    {
        if (Kind == FileOpenKind.Midi)
        {
            if (source is null) return await session.ImportMidiAsNewProjectAsync(FullPath, portMap, token, progress);
            if (source.SourcePath != FullPath) throw new ArgumentException("Wrong import source.", nameof(source));
            return await session.ContinueMidiImportAsync(source, portMap, token, progress);
        }
        await session.OpenProjectAsync(FullPath, cancellationToken: token);
        return null;
    }
}

// Dispatcher-owned: one request spans picker, preflight, optional save, port review and handoff.
// A foreground task covers only one of those steps. Never defer another request across a modal loop.
internal sealed class FileOpenWorkflow
{
    internal bool InProgress { get; private set; }

    internal async Task<FileOpenOutcome> RunAsync(
        Func<FileOpenRequest?> select,
        Func<FileOpenRequest, Task<FileOpenOutcome?>> check,
        Func<string, Task<bool>> confirmSwitch,
        Func<FileOpenRequest, Task<FileOpenOutcome>> open)
    {
        if (InProgress) return FileOpenOutcome.Busy;
        InProgress = true;
        try
        {
            if (select() is not { } file) return FileOpenOutcome.Cancelled;
            if (await check(file) is { } terminal) return terminal;
            if (!await confirmSwitch(file.Title)) return FileOpenOutcome.Cancelled;
            return await open(file);
        }
        finally { InProgress = false; }
    }
}
