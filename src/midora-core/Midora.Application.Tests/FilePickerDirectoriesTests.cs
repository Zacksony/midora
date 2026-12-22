namespace Midora.Application.Tests;

public sealed class FilePickerDirectoriesTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
        ".tmp", "picker-memory-" + Guid.NewGuid().ToString("N"))).FullName;
    private ApplicationPreferencesStore Preferences => new(Path.Combine(_root, "prefs.json"));
    private FilePickerDirectories Store => new(Preferences);
    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public void LegacyFallbackStaysIndependentAndFullSettingsCommitCannotOverwriteVisits()
    {
        var prefs = Preferences;
        var legacy = ApplicationPreferences.Default with { RecentDirectories = new(_root, _root, _root, _root, _root) };
        Assert.True(prefs.Save(legacy).Succeeded);
        var draft = prefs.Load();
        var purposes = Enum.GetValues<FilePickerPurpose>();
        Assert.Equal(10, purposes.Length);
        foreach (var p in purposes)
        {
            var visit = Store.Begin(p);
            Assert.Equal(p is FilePickerPurpose.ImportCatalog or FilePickerPurpose.ExportCatalog ? null : _root, visit.Directory);
            Assert.Null(Store.Complete(visit, Folder(p.ToString()), true));
        }
        Assert.True(prefs.Save(draft.Preferences, draft).Succeeded);
        foreach (var p in purposes) Assert.Equal(Folder(p.ToString()), Store.Begin(p).Directory);
    }

    [Fact]
    public void CancellationIsWeakEvenAfterSameValueAndABAWhileOtherKeysMerge()
    {
        const FilePickerPurpose key = FilePickerPurpose.OpenMidi;
        var a = Store;
        var b = Store;
        var other = FilePickerPurpose.OpenProject;
        Assert.Null(a.Complete(a.Begin(key), _root, true));
        var old = a.Begin(key);
        Assert.Null(b.Complete(b.Begin(key), Folder("intermediate"), true));
        Assert.Null(b.Complete(b.Begin(key), _root, true));
        Assert.Null(a.Complete(old, Folder("discard"), false));
        var next = a.Begin(key);
        Assert.Equal(_root, next.Directory);
        Assert.NotEqual(old.Revision, next.Revision);
        Assert.Null(b.Complete(b.Begin(key), _root, true));
        Assert.Null(a.Complete(next, Folder("discard"), false));
        Assert.Equal(_root, a.Begin(key).Directory);
        var fresh = a.Begin(key);
        Assert.Null(b.Complete(b.Begin(other), _root, true));
        Assert.Null(a.Complete(fresh, Folder("new"), false));
        Assert.Equal(Folder("new"), b.Begin(key).Directory);
        Assert.Equal(_root, b.Begin(other).Directory);
        Assert.Null(a.Complete(old, _root, true));
        Assert.Equal(_root, b.Begin(key).Directory);
    }

    [Fact]
    public void MissingLocationsAndCorruptOrFutureDataAreSafe()
    {
        const FilePickerPurpose key = FilePickerPurpose.FirstSave;
        var missing = Path.Combine(_root, "not-there");
        Assert.Null(Store.Complete(Store.Begin(key), missing, true));
        var before = Store.Begin(key);
        Assert.Null(before.Directory);
        Assert.Null(Store.Complete(before, missing, false));
        Assert.Equal(before.Revision, Store.Begin(key).Revision);
        string path = Path.Combine(_root, "file-picker-directories.json");
        foreach (string bad in new[] { "{", "null", "{\"schemaVersion\":9,\"entries\":{}}",
                     "{\"schemaVersion\":1,\"entries\":{},\"entries\":{}}" })
        {
            File.WriteAllText(path, bad);
            Assert.False(Store.Begin(key).CanRemember);
            Assert.NotNull(Store.Complete(before, _root, true));
            Assert.Equal(bad, File.ReadAllText(path));
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
