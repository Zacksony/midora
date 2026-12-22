using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Midora.Application;

namespace Midora.Desktop;

internal enum PickerKind { Open, Save, Folder }

/// <summary>Every browse captures a fresh cross-window token and performs at most
/// one write after the shell has closed. No business command can replay the write.</summary>
internal sealed class FilePicker(FilePickerPurpose purpose, PickerKind kind) : CommonDialog
{
    internal required string Title { get; init; }
    internal string? Filter { get; init; }
    internal bool Multiselect { get; init; }
    internal string? DefaultExt { get; init; }
    internal bool OverwritePrompt { get; init; } = true;
    internal string? InitialDirectory { get; init; }
    internal string? FallbackDirectory { get; init; }
    internal string SuggestedName { get; init; } = string.Empty;
    internal string[] FileNames { get; private set; } = [];
    internal string FileName => FileNames[0];
    internal PickerKind Kind => kind;
    internal FilePickerPurpose Purpose => purpose;
    private string? _notice;

    public override void Reset()
    {
        FileNames = [];
        _notice = null;
    }

    internal bool Pick(Window owner)
    {
        bool confirmed;
        try { confirmed = ShowDialog(owner) == true; }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException
            or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageDialog.Show(owner, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        if (_notice is not null)
        {
            for (Window? parent = owner; parent is not null; parent = parent.Owner)
                if (parent is MainWindow main)
                {
                    main.ReportPickerNotice(_notice);
                    break;
                }
        }
        return confirmed;
    }

    protected override bool RunDialog(nint hwndOwner) =>
        Run(new FilePickerDirectories(), (directory, observer) =>
            NativeFilePicker.Show(hwndOwner, this, directory, observer));

    internal bool Run(FilePickerDirectories directories, Func<string, PickerNavigation, string[]?> show)
    {
        Reset();
        var visit = directories.Begin(purpose);
        string initial = FilePickerDirectories.Usable(InitialDirectory) ?? visit.Directory
            ?? FilePickerDirectories.Usable(FallbackDirectory)
            ?? FilePickerDirectories.Usable(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolderOption.DoNotVerify))
            ?? AppContext.BaseDirectory;

        var navigation = new PickerNavigation();
        var results = show(initial, navigation);
        if (results is null)
        {
            _notice = directories.Complete(visit, navigation.LastVisited, confirmed: false);
            return false;
        }
        if (results.Length == 0 || results.Any(p => !Path.IsPathFullyQualified(p)))
            throw new IOException("The picker did not return a file system path.");
        FileNames = results;
        _notice = directories.Complete(visit, Kind == PickerKind.Folder ? FileName : Path.GetDirectoryName(FileName),
            confirmed: true);
        return true;
    }
}

internal sealed class PickerNavigation
{
    private bool _initialized;
    private string? _current;
    // A location may cease to exist while the shell is still open. Keep
    // navigation history only for this invocation; don't touch the disk
    // from the shell callback or treat a highlight as a visit.
    private readonly List<string> _visited = [];

    internal string? LastVisited
    {
        get
        {
            for (int i = _visited.Count - 1; i >= 0; i--)
                if (FilePickerDirectories.Usable(_visited[i]) is { } path) return path;
            return null;
        }
    }

    internal void FolderChanged(string? path)
    {
        if (_initialized && path is not null && !string.Equals(_current, path, StringComparison.OrdinalIgnoreCase))
            _visited.Add(path);
        _current = path;
        _initialized = true;
    }
}
