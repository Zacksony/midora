using Midora.Application.Coordination;
using Midora.Domain;
using Midora.Persistence;
using Midora.Playback;

namespace Midora.Application.Tests;

public sealed class ProjectFileCoordinationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("midora-ownership-");
    private readonly MidoraProjectPackageV1 _packages = new("1.0.0");
    private string At(string name) => Path.Combine(_root.FullName, name + ".midora");
    private string PathP => At("project");
    private ProjectOpenCoordinator Opener => new(_packages);

    private async Task<ProjectOpenCandidate> OpenAsync()
    {
        using var seed = new MidoraProject(192);
        await _packages.SaveCopyAsync(seed, PathP);
        return await Opener.OpenAsync(PathP);
    }

    [Fact]
    public async Task ForegroundDenialNeverGrantsASecondWriterOrClaimsActivation()
    {
        await using (var candidate = await OpenAsync())
        {
            using var compilation = new ProjectCompilationSession(candidate.Project);
            using var document = candidate.CreateDocumentSession(compilation);
            var persistence = candidate.CreatePersistenceCoordinator(document);
            persistence.EnableWindowLocation(_ => LocateStatus.ForegroundDenied);
            bool offered = false;
            var sameProcess = await Assert.ThrowsAsync<ProjectInUseException>(() =>
                ProjectOpenCoordinator.CheckAvailabilityAsync(PathP, default, _ => offered = true));
            Assert.True(sameProcess.ForegroundDenied);
            Assert.False(offered);
            var denied = await Assert.ThrowsAsync<ProjectInUseException>(() => Opener.OpenAsync(PathP));
            Assert.True(denied.ForegroundDenied);
            Assert.False(denied.Located);
            Assert.Contains("taskbar", denied.Message);
            Assert.True(persistence.OwnsFile(PathP));
        }
        await using var reopened = await Opener.OpenAsync(PathP);
    }

    [Fact]
    public async Task CandidateHandsOffWithoutAReopenGapAndReleasesOnClose()
    {
        await using (var candidate = await OpenAsync())
        {
            using var compilation = new ProjectCompilationSession(candidate.Project);
            using var document = candidate.CreateDocumentSession(compilation);
            var persistence = candidate.CreatePersistenceCoordinator(document);
            bool busy = false;
            int count = 0;
            persistence.EnableLocation(() => { Interlocked.Increment(ref count); return !busy; });
            string alias = Path.Combine(_root.FullName, ".", "PROJECT.midora");
            Assert.True(persistence.OwnsFile(alias));
            Assert.True((await Assert.ThrowsAsync<ProjectInUseException>(() => Opener.OpenAsync(alias))).Located);
            busy = true;
            Assert.False((await Assert.ThrowsAsync<ProjectInUseException>(() =>
                ProjectOpenCoordinator.CheckAvailabilityAsync(PathP))).Located);
            busy = false;
            await persistence.SaveProjectAsync();
            Assert.True((await Assert.ThrowsAsync<ProjectInUseException>(() => Opener.OpenAsync(alias))).Located);
            Assert.Equal(3, count);
        }
        await using var reopened = await Opener.OpenAsync(PathP);
    }

    [Fact]
    public async Task ReadOnlyOriginalRetainsOwnershipAndCanStillSaveCopyAndRetry()
    {
        await using var candidate = await OpenAsync();
        using var compilation = new ProjectCompilationSession(candidate.Project);
        using var document = candidate.CreateDocumentSession(compilation);
        var persistence = candidate.CreatePersistenceCoordinator(document);
        document.MarkExternallyModified("edit");
        byte[] before = File.ReadAllBytes(PathP);
        FileAttributes attributes = File.GetAttributes(PathP);
        try
        {
            File.SetAttributes(PathP, attributes | FileAttributes.ReadOnly);
            await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() => persistence.SaveProjectAsync());
            Assert.Equal(before, File.ReadAllBytes(PathP));
            Assert.True(document.IsModified);
            await Assert.ThrowsAsync<ProjectInUseException>(() => Opener.OpenAsync(PathP));
            await persistence.SaveCopyAsync(At("copy"));
            await using var copy = await Opener.OpenAsync(At("copy"));
            Assert.True(document.IsModified);
            Assert.True(persistence.OwnsFile(PathP));
        }
        finally { File.SetAttributes(PathP, attributes); }
        await persistence.SaveProjectAsync();
        Assert.False(document.IsModified);
    }

    [Fact]
    public async Task ConfirmedReplacementRetainsAReopenableExternalVersionAndPublishesTheEditedProject()
    {
        await using var candidate = await OpenAsync();
        using var compilation = new ProjectCompilationSession(candidate.Project);
        using var document = candidate.CreateDocumentSession(compilation);
        var persistence = candidate.CreatePersistenceCoordinator(document);
        document.Execute(ProjectDomainEditCommands.CreateLogicalTrack("private edit"));
        using (var replacement = new MidoraProject(480))
            await _packages.SaveCopyAsync(replacement, At("external"));
        File.Move(At("external"), PathP, overwrite: true);
        byte[] external = File.ReadAllBytes(PathP);
        var conflict = await Assert.ThrowsAsync<ProjectFileConflictException>(() => persistence.SaveProjectAsync());
        await persistence.SaveCopyAsync(At("copy"));
        Assert.Equal(external, File.ReadAllBytes(PathP));
        Assert.True(document.IsModified);
        Assert.False(File.Exists(conflict.PermanentBackupPath));
        var retry = await Assert.ThrowsAsync<ProjectFileConflictException>(() => persistence.SaveProjectAsync());
        var saved = await persistence.SaveProjectAsync(confirmedConflict: retry);
        Assert.Equal(external, File.ReadAllBytes(saved.ExternalBackupPath!));
        await using var original = await _packages.OpenAsync(saved.ExternalBackupPath!);
        Assert.Empty(original.Project.Tracks);
        foreach (string path in new[] { PathP, At("copy") })
        {
            await using var edited = await _packages.OpenAsync(path);
            Assert.Equal("private edit", Assert.Single(edited.Project.Tracks).Name);
        }
        Assert.False(document.IsModified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContentAndIdentityBothMatterEvenIfLengthAndTimestampMatch(bool replace)
    {
        await using var candidate = await OpenAsync();
        using var compilation = new ProjectCompilationSession(candidate.Project);
        using var document = candidate.CreateDocumentSession(compilation);
        var persistence = candidate.CreatePersistenceCoordinator(document);
        document.MarkExternallyModified("edit");
        var written = File.GetLastWriteTimeUtc(PathP);
        byte[] original = File.ReadAllBytes(PathP);
        if (replace)
        {
            File.WriteAllBytes(At("other"), original);
            File.Move(At("other"), PathP, true);
        }
        else
        {
            original[original.Length / 2] ^= 1;
            File.WriteAllBytes(PathP, original);
        }
        File.SetLastWriteTimeUtc(PathP, written);
        var conflict = await Assert.ThrowsAsync<ProjectFileConflictException>(() => persistence.SaveProjectAsync());
        Assert.NotNull(conflict.PermanentBackupPath);
        Assert.False(File.Exists(conflict.PermanentBackupPath));
        Assert.Equal(original, File.ReadAllBytes(PathP));
        await persistence.SaveCopyAsync(At("copy"));
        Assert.True(document.IsModified);
        Assert.Equal(PathP, persistence.CurrentProjectPath);
        await using var copy = await Opener.OpenAsync(At("copy"));
        var next = await Assert.ThrowsAsync<ProjectFileConflictException>(() => persistence.SaveProjectAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => persistence.SaveProjectAsync(confirmedConflict: conflict));
        var result = await persistence.SaveProjectAsync(confirmedConflict: next);
        Assert.Equal(next.PermanentBackupPath, result.ExternalBackupPath);
        Assert.Equal(original, File.ReadAllBytes(result.ExternalBackupPath!));
        Assert.False(document.IsModified);
        await persistence.SaveProjectAsync();
        await using var valid = await _packages.OpenAsync(PathP);
    }

    [Theory]
    [InlineData("backup")]
    [InlineData("disk")]
    [InlineData("deleted")]
    public async Task ApprovalDoesNotAuthorizeAnotherVersionOrAnotherBackup(string change)
    {
        await using var candidate = await OpenAsync();
        using var compilation = new ProjectCompilationSession(candidate.Project);
        using var doc = candidate.CreateDocumentSession(compilation);
        var saver = candidate.CreatePersistenceCoordinator(doc);
        doc.MarkExternallyModified("edit");
        File.WriteAllText(PathP, "external");
        var conflict = await Assert.ThrowsAsync<ProjectFileConflictException>(() => saver.SaveProjectAsync());
        if (change == "backup") File.WriteAllText(conflict.PermanentBackupPath!, "occupied");
        if (change == "disk") File.WriteAllText(PathP, "modified");
        if (change == "deleted") File.Delete(PathP);
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() => saver.SaveProjectAsync(confirmedConflict: conflict));
        Assert.True(doc.IsModified);
        if (change == "deleted")
        {
            var missing = await Assert.ThrowsAsync<ProjectFileConflictException>(() => saver.SaveProjectAsync());
            Assert.Null(missing.Disk);
            Assert.Null(missing.PermanentBackupPath);
            await saver.SaveCopyAsync(At("alternate"));
            Assert.False(File.Exists(PathP));
        }
        else Assert.Equal(change == "disk" ? "modified" : "external", File.ReadAllText(PathP));
        if (change == "backup") Assert.Equal("occupied", File.ReadAllText(conflict.PermanentBackupPath!));
        else Assert.False(File.Exists(conflict.PermanentBackupPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PickerConfirmationFreezesTheDestinationForCreationFirstSaveAndCopy(bool exists)
    {
        if (exists) File.WriteAllText(PathP, "old");
        var snapshot = await ProjectSaveTarget.InspectAsync(PathP);
        File.WriteAllText(PathP, "new");
        using var project = new MidoraProject(192);
        using var compilation = new ProjectCompilationSession(project);
        using var doc = new ProjectDocumentSession(compilation);
        var saver = new ProjectPersistenceCoordinator(doc, _packages);
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
            saver.SaveProjectAsync(PathP, true, confirmedTarget: snapshot));
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
            saver.SaveCopyAsync(PathP, true, confirmedTarget: snapshot));
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
            new ProjectCreationCoordinator(_packages).CreateAsync(new()
            {
                PersistenceMode = NewProjectPersistenceMode.CreateAndSave, TargetPath = PathP,
                OverwriteAuthorized = true, ConfirmedTarget = snapshot
            }));
        Assert.Null(saver.CurrentProjectPath);
        Assert.False(doc.HasPersistentOrigin);
        Assert.Equal("new", File.ReadAllText(PathP));
        await saver.SaveProjectAsync(PathP, true, confirmedTarget: await ProjectSaveTarget.InspectAsync(PathP));
        Assert.True(saver.OwnsFile(PathP));
        await saver.SaveProjectAsync();
    }

    [Fact]
    public async Task NotificationFaultAfterCommitIsReportedWithoutRepeatingTheWrite()
    {
        await using var candidate = await OpenAsync();
        using var compilation = new ProjectCompilationSession(candidate.Project);
        using var doc = candidate.CreateDocumentSession(compilation);
        var saver = candidate.CreatePersistenceCoordinator(doc);
        doc.MarkExternallyModified("edit");
        doc.HistoryChanged += (_, _) => throw new InvalidOperationException("observer");
        var result = await saver.SaveProjectAsync();
        Assert.Contains(result.Diagnostics, x => x.Code == "MIDORA-PERSIST-REFRESH-FAILED");
        Assert.False(doc.IsModified);
        Assert.True(saver.OwnsFile(PathP));
        await saver.SaveProjectAsync();
    }

    public void Dispose() => _root.Delete(true);
}
