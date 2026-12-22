using System.Text.Json;
using System.Text.Json.Serialization;
using Midora.Common.Coordination;

namespace Midora.Application;

internal enum FilePickerPurpose
{
    OpenProject,
    OpenMidi,
    CreateProject,
    FirstSave,
    SaveCopy,
    AddSoundFont,
    ImportCatalog,
    ExportCatalog,
    MidiExport,
    AudioRender
}

internal readonly record struct FilePickerVisit(FilePickerPurpose Purpose, Guid Revision, string? Directory, bool CanRemember);

/// <summary>Separate from editable preference drafts: browsing while editing settings
/// must neither expire the draft nor let a subsequent OK undo a concurrent visit.</summary>
internal sealed class FilePickerDirectories
{
    private const int MaximumFileBytes = 2 * 1024 * 1024;
    private readonly string _path;
    private readonly ApplicationPreferencesStore _preferences;

    internal FilePickerDirectories(ApplicationPreferencesStore? preferences = null)
    {
        _preferences = preferences ?? new();
        _path = Path.Combine(Path.GetDirectoryName(_preferences.FilePath)!, "file-picker-directories.json");
    }

    internal FilePickerVisit Begin(FilePickerPurpose purpose)
    {
        try
        {
            if (Read().Entries.TryGetValue(purpose.ToString(), out var entry))
                return new(purpose, entry.Revision, Usable(entry.Directory), true);

            // Read only. Selecting a project must not change the legacy fallback for MIDI.
            var old = _preferences.ReadCurrent().Preferences.RecentDirectories;
            string? legacy = purpose switch
            {
                FilePickerPurpose.OpenProject or FilePickerPurpose.OpenMidi => old.OpenProject,
                FilePickerPurpose.CreateProject or FilePickerPurpose.FirstSave or FilePickerPurpose.SaveCopy => old.SaveAndSaveCopy,
                FilePickerPurpose.AddSoundFont => old.SoundFont,
                FilePickerPurpose.MidiExport => old.MidiExport,
                FilePickerPurpose.AudioRender => old.AudioRender,
                _ => null
            };
            return new(purpose, Guid.Empty, Usable(legacy), true);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            return new(purpose, Guid.Empty, null, false);
        }
    }

    // A confirmed result supersedes concurrent visits. A cancellation is a CAS on
    // the purpose's token (including when someone confirmed the very same path).
    internal string? Complete(FilePickerVisit visit, string? directory, bool confirmed)
    {
        if (directory is null || (!confirmed && !visit.CanRemember)) return null;
        try
        {
            string? normalized = confirmed ? ApplicationPreferences.NormalizeDirectory(directory) : Usable(directory);
            if (normalized is null) return null;
            using var gate = ResourceGate.ForFile(_path);
            var data = Read();
            string key = visit.Purpose.ToString();
            if (!confirmed && (data.Entries.GetValueOrDefault(key)?.Revision ?? Guid.Empty) != visit.Revision)
                return null;
            data.Entries[key] = new(normalized, Guid.NewGuid());
            Write(data);
            return null;
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            return $"The file picker directory could not be remembered: {ex.Message}";
        }
    }

    internal static string? Usable(string? path)
    {
        try
        {
            // Never reconnect a stale UNC or mapped drive just to pick an initial folder.
            if (path is not { Length: >= 3 } || path[1] != ':' || !Path.IsPathFullyQualified(path) ||
                new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return null;
            string folder = ApplicationPreferences.NormalizeDirectory(path)!;
            if ((File.GetAttributes(folder) & (FileAttributes.Directory | FileAttributes.Offline)) != FileAttributes.Directory)
                return null;
            // Existence alone doesn't imply list permission. Do not enumerate the tree.
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            _ = entries.MoveNext();
            return folder;
        }
        catch (Exception ex) when (IsStorageFailure(ex)) { return null; }
    }

    private static bool IsStorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or InvalidDataException or InvalidOperationException or JsonException or NotSupportedException;

    private PickerDirectoriesV1 Read()
    {
        byte[] bytes;
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumFileBytes) throw new InvalidDataException("File picker settings exceed their size limit.");
            bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (FileNotFoundException) { return new(1, []); }
        catch (DirectoryNotFoundException) { return new(1, []); }

        StrictApplicationJson.RejectDuplicateProperties(bytes);
        var data = JsonSerializer.Deserialize(bytes, PickerDirectoriesJson.Default.PickerDirectoriesV1);
        if (data is not { SchemaVersion: 1, Entries: not null })
            throw new InvalidDataException("Unsupported file picker settings.");
        foreach (var (key, entry) in data.Entries)
        {
            if (!Enum.IsDefined(typeof(FilePickerPurpose), key) || entry is null ||
                entry.Revision == Guid.Empty || ApplicationPreferences.NormalizeDirectory(entry.Directory) is null)
                throw new InvalidDataException("Invalid file picker entry.");
        }
        return data;
    }

    private void Write(PickerDirectoriesV1 data)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data, PickerDirectoriesJson.Default.PickerDirectoriesV1);
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("File picker settings exceed their size limit.");
        string temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (IsStorageFailure(ex)) { }
        }
    }
}

internal sealed record PickerDirectoriesV1(int SchemaVersion, Dictionary<string, PickerDirectoryEntry> Entries);
internal sealed record PickerDirectoryEntry(string Directory, Guid Revision);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(PickerDirectoriesV1))]
internal sealed partial class PickerDirectoriesJson : JsonSerializerContext;
