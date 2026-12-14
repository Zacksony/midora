using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Persistence;
using Xunit;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class WorkspaceNavigationRecoveryTests
{
    [Fact]
    public async Task RecoveryAndCacheWarningsRemainVisibleTogether()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("midora-warning-");
        try
        {
            string path = Path.Combine(directory.FullName, "source.midora");
            await CreatePackage(path, "missing");
            await using var session = new DesktopSessionController();
            var defaults = ApplicationPreferences.Default;
            await session.ApplyApplicationPreferencesAsync(defaults with
            {
                AudioCache = defaults.AudioCache with { MaximumReusableBytes = 0 }
            });
            await session.OpenProjectAsync(path);
            Assert.Contains("Workspace warning", session.StatusMessage);
            Assert.Equal("Workspace Recovery", session.StatusMessageDetailsTitle);
            Assert.Contains("Only Arrangement", session.StatusMessageDetails);
            Assert.Contains("Audio cache warning", session.StatusMessageDetails);
            session.SetStatusMessage("Playback failed", isError: true);
            Assert.True(session.StatusMessageIsError);
            Assert.Contains("Only Arrangement", session.StatusMessageDetails);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("stale", 2, "active tab")]
    [InlineData("missing", 1, "Only Arrangement")]
    [InlineData("bad-view", 3, "page settings")]
    [InlineData("root", 1, "All view settings")]
    public async Task OpenReportsRecoveryOnceAndDoesNotDirtyMusic(string fault, int tabCount, string detail)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "source.midora");
            string copy = Path.Combine(directory.FullName, "copy.midora");
            await CreatePackage(path, fault);
            byte[] original = await File.ReadAllBytesAsync(path);
            await using var session = new DesktopSessionController();
            await session.OpenProjectAsync(path);
            Assert.Equal(tabCount, session.Workspaces.Count);
            Assert.Equal(fault == "bad-view" ? WorkspaceKind.EventInstrumentEditor : WorkspaceKind.Arrangement,
                session.ActiveWorkspace!.Kind);
            Assert.False(session.Document!.IsModified);
            Assert.Empty(session.Document.History);
            Assert.True(session.Persistence!.Presentation.IsModified);
            Assert.True(session.HasStatusMessage);
            Assert.False(session.StatusMessageIsError);
            Assert.Contains("Workspace warning", session.StatusMessage);
            if (fault == "stale") Assert.Contains("Switched to Arrangement", session.StatusMessage);
            if (fault == "missing") Assert.Contains("Only Arrangement", session.StatusMessage);
            Assert.Equal("Workspace Recovery", session.StatusMessageDetailsTitle);
            Assert.Contains(detail, session.StatusMessageDetails);
            Assert.DoesNotContain("987654321", session.StatusMessageDetails);
            Assert.DoesNotContain("MIDORA-PERSIST", session.StatusMessageDetails);

            await session.SaveCopyAsync(copy, false);
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.True(session.Persistence.Presentation.IsModified);
            Assert.False(session.Document.IsModified);
            session.SetStatusMessage("Playback failed", isError: true, details: "Audio details");
            Assert.True(session.StatusMessageIsError);
            Assert.Equal("Playback failed", session.StatusMessage);
            Assert.Contains("Audio details", session.StatusMessageDetails);
            Assert.Contains(detail, session.StatusMessageDetails);

            await session.OpenProjectAsync(copy);
            Assert.Equal(tabCount, session.Workspaces.Count);
            Assert.False(session.HasStatusMessage);
            Assert.Null(session.StatusMessageDetails);
            Assert.False(session.Persistence!.Presentation.IsModified);

            await session.OpenProjectAsync(path);
            Assert.Contains(detail, session.StatusMessageDetails);
            session.SetStatusMessage(null);
            Assert.False(session.HasStatusMessage);
            session.SetStatusMessage("Another error", isError: true);
            Assert.Null(session.StatusMessageDetails);
            await session.CloseProjectAsync();
            Assert.False(session.HasStatusMessage);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task CreatePackage(string path, string fault)
    {
        using var project = new MidoraProject(192);
        var instrument = EventInstrumentLibrary.Create(project, "Test");
        ProjectPresentationNavigationKeyV4 arrangement = new(ProjectPresentationNavigationKindV4.Arrangement);
        ProjectPresentationNavigationKeyV4 editor = new(ProjectPresentationNavigationKindV4.EventInstrumentEditor, instrument.Id);
        var state = ProjectPresentationStateV3.Empty with
        {
            Navigation = new([arrangement, editor, new(ProjectPresentationNavigationKindV4.AllTracks)],
                editor, [new(editor, Page: 1)])
        };
        await new MidoraProjectPackageV1("1.0.0-dev-test").SaveCopyAsync(project, state, path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        const string presentation = "settings/project-presentation.json";
        var payload = Read(presentation);
        var navigation = payload["workspaceNavigation"]!.AsObject();
        switch (fault)
        {
            case "missing": navigation.Remove("tabs"); break;
            case "bad-view": navigation["views"]![0]!["tickSpan"] = "invalid"; break;
            case "stale":
                navigation["tabs"]![1]!["objectId"] = 987654321;
                navigation["activeTab"]!["objectId"] = 987654321;
                break;
            case "root": payload["unsafe-987654321"] = true; break;
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var manifest = Read("manifest.json");
        var entry = manifest["files"]!.AsArray().Single(item => item!["path"]!.GetValue<string>() == presentation)!;
        entry["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Write(presentation, bytes);
        Write("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest));

        JsonObject Read(string name)
        {
            using var input = archive.GetEntry(name)!.Open();
            return JsonNode.Parse(input)!.AsObject();
        }
        void Write(string name, byte[] content)
        {
            archive.GetEntry(name)!.Delete();
            using var output = archive.CreateEntry(name).Open();
            output.Write(content);
        }
    }
}
