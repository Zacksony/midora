using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Midora.Application;
using Midora.Domain;
using Midora.Persistence;
using Xunit;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class FormatMigrationDesktopTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task MigrationCopyAndConfirmedUpgradeKeepSourceProtectedAndReuseOnlyExactBackup(int format)
    {
        using TemporaryDirectory temporary = new();
        string legacyPath = Path.Combine(temporary.Path, "legacy.midora");
        using MidoraProject project = new(192);
        MidoraProjectPackageV1 packages = new("1.0.0-dev-test");
        await packages.SaveCopyAsync(project, legacyPath);
        DowngradeStructureOnlyPackage(legacyPath, format);

        await using DesktopSessionController session = new();
        await session.OpenProjectAsync(legacyPath);

        ProjectPersistenceCoordinator persistence = Assert.IsType<ProjectPersistenceCoordinator>(
            session.Persistence);
        Assert.Null(persistence.CurrentProjectPath);
        Assert.Equal(Path.GetFullPath(legacyPath), persistence.ProtectedSourceProjectPath);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            persistence.SaveProjectAsync(legacyPath, overwriteAuthorized: true));

        Assert.Equal(format, persistence.LegacySourceFileFormatVersion);
        byte[] original = await File.ReadAllBytesAsync(legacyPath);
        var plan = await session.PrepareLegacyProjectUpgradeAsync();
        Assert.False(File.Exists(plan.PermanentBackupPath));
        string copy = Path.Combine(temporary.Path, "copy.midora");
        await session.SaveCopyAsync(copy, overwriteAuthorized: false);
        var opener = new ProjectOpenCoordinator(packages);
        await using (var detached = await packages.OpenAsync(copy))
            Assert.Equal(4, detached.SourceFileFormatVersion);
        await Assert.ThrowsAsync<ProjectInUseException>(() => opener.OpenAsync(legacyPath));
        Assert.True(session.Document!.NeedsSaveBeforeClose);
        Assert.True(persistence.RequiresFormatUpgrade);
        Assert.Null(persistence.CurrentProjectPath);
        Assert.Equal(original, await File.ReadAllBytesAsync(legacyPath));

        // The confirmation binds a specific destination. Replanning after a
        // collision may choose another name, but cannot overwrite the intruder.
        await File.WriteAllTextAsync(plan.PermanentBackupPath, "occupied");
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() => session.UpgradeLegacyProjectInPlaceAsync(plan));
        Assert.Equal("occupied", await File.ReadAllTextAsync(plan.PermanentBackupPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(legacyPath));
        Assert.True(persistence.RequiresFormatUpgrade);
        var retry = await session.PrepareLegacyProjectUpgradeAsync();
        Assert.NotEqual(plan.PermanentBackupPath, retry.PermanentBackupPath);
        File.Copy(legacyPath, retry.PermanentBackupPath);
        var confirmed = await session.PrepareLegacyProjectUpgradeAsync();
        Assert.Equal(retry.PermanentBackupPath, confirmed.PermanentBackupPath);
        string backupPath;
        using (File.OpenRead(confirmed.PermanentBackupPath))
            backupPath = await session.UpgradeLegacyProjectInPlaceAsync(confirmed);

        Assert.Equal(confirmed.PermanentBackupPath, backupPath);
        Assert.False(session.Document.NeedsSaveBeforeClose);
        await Assert.ThrowsAsync<ProjectInUseException>(() => opener.OpenAsync(legacyPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(backupPath));
        Assert.Equal(Path.GetFullPath(legacyPath), persistence.CurrentProjectPath);
        Assert.False(persistence.RequiresFormatUpgrade);
        await using MidoraProjectOpenResultV1 reopened = await packages.OpenAsync(legacyPath);
        Assert.Equal(4, reopened.SourceFileFormatVersion);
    }

    private static void DowngradeStructureOnlyPackage(string path, int format)
    {
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Update);
        ZipArchiveEntry manifest = archive.GetEntry("manifest.json")
            ?? throw new InvalidDataException("The test package has no manifest.");
        JsonObject json;
        using (Stream input = manifest.Open())
        {
            json = JsonNode.Parse(input)?.AsObject()
                ?? throw new InvalidDataException("The test manifest is not an object.");
        }
        json["fileFormatVersion"] = format;
        json["minimumReadableVersion"] = format;
        json["manifestSchemaVersion"] = format;
        JsonArray files = json["files"]!.AsArray();
        const string wrappers = "settings/instrument-changes.pb";
        files.Remove(files.Single(item => (string?)item!["path"] == wrappers));
        archive.GetEntry(wrappers)!.Delete();
        const string state = "settings/project-presentation.json";
        JsonNode presentation = files.Single(item => (string?)item!["path"] == state)!;
        var entry = archive.GetEntry(state)!;
        if (format < 3)
        {
            files.Remove(presentation);
            entry.Delete();
        }
        else
        {
            JsonObject view;
            using (Stream input = entry.Open()) view = JsonNode.Parse(input)!.AsObject();
            view["schemaVersion"] = 3;
            view.Remove("workspaceNavigation");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(view);
            presentation["schemaVersion"] = 3;
            presentation["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            entry.Delete();
            using Stream updated = archive.CreateEntry(state).Open();
            updated.Write(bytes);
        }
        manifest.Delete();
        using Stream output = archive.CreateEntry("manifest.json").Open();
        JsonSerializer.Serialize(output, json, new JsonSerializerOptions { WriteIndented = false });
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "midora-format-migration-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
