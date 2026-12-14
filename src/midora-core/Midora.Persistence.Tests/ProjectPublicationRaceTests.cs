using Midora.Domain;
using Xunit;

namespace Midora.Persistence.Tests;

public sealed class ProjectPublicationRaceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("midora-txn-");
    private string Target => Path.Combine(_dir.FullName, "project.midora");
    private string Other => Path.Combine(_dir.FullName, "other.midora");
    private readonly MidoraProjectPackageV1 _reader = new("1.0.0");

    private sealed class Hook(MidoraPackageFaultPointV1 step, Action action) : IMidoraPackageFaultInjectorV1
    {
        public void ThrowIfRequested(MidoraPackageFaultPointV1 point, string path)
        {
            if (point == step) action();
        }
    }

    private async Task<MidoraProjectOpenResultV1> OpenAsync()
    {
        using var project = new MidoraProject(192);
        await _reader.SaveCopyAsync(project, Target);
        return await _reader.OpenForEditingAsync(Target, default);
    }

    private Task<MidoraProjectSaveResultV1> SaveAsync(MidoraProjectOpenResultV1 opened,
        MidoraPackageFaultPointV1 step, Action action, CancellationToken token = default, bool copy = false) =>
        new MidoraProjectPackageV1("1.0.0", TimeProvider.System, new Hook(step, action))
            .SaveCoreAsync(opened.Project, ProjectPresentationStateV3.Empty, copy ? Other : Target,
                opened.FileInformation, null, true, !copy, null, token, ProjectFileSession.For(opened.Project));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenameOrDeleteBeforeLastCheckNeverRecreatesOrOverwrites(bool remove)
    {
        await using var opened = await OpenAsync();
        File.WriteAllText(Other, "surprise");
        var error = await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
            SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () =>
            {
                if (remove) File.Delete(Target);
                else SwapTarget();
            }));
        if (remove) Assert.False(File.Exists(Target));
        else Assert.Equal("surprise", File.ReadAllText(Target));
        Assert.Equal(MidoraPackageStageV1.Publish, error.Stage);
        Assert.True(File.Exists(error.TemporaryPath));
        Assert.True(File.Exists(error.BackupPath));
    }

    [Fact]
    public async Task UncooperativeSwapInsideReplaceWindowRetainsActualPreimageAndFreezesInPlaceSave()
    {
        await using var opened = await OpenAsync();
        File.WriteAllText(Other, "unconfirmed version");
        var error = await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
            SaveAsync(opened, MidoraPackageFaultPointV1.BeforeAtomicReplace,
                SwapTarget));
        Assert.Equal("unconfirmed version", File.ReadAllText(error.BackupPath!));
        Assert.Equal(MidoraPackageStageV1.Publish, error.Stage);
        await using var published = await _reader.OpenAsync(Target);
        await Assert.ThrowsAsync<ProjectClaimException>(() => _reader.OpenForEditingAsync(Target, default));
        await Assert.ThrowsAsync<IOException>(() => SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { }));
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { }, copy: true);
        await using var copy = await _reader.OpenForEditingAsync(Other, default);
    }

    [Fact]
    public async Task UnverifiedCopyDoesNotFreezeSourceOrReleaseUncertainDestination()
    {
        await using var opened = await OpenAsync();
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
            SaveAsync(opened, MidoraPackageFaultPointV1.AfterPublish, () => File.WriteAllText(Other, "outside"), copy: true));
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { });
        Assert.Equal("outside", File.ReadAllText(Other));
        await Assert.ThrowsAsync<ProjectClaimException>(() => _reader.OpenForEditingAsync(Other, default));
    }

    [Fact]
    public async Task CancellationBeforeReplaceLeavesNoTransactionArtifacts()
    {
        await using var opened = await OpenAsync();
        var original = File.ReadAllBytes(Target);
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, cancellation.Cancel, cancellation.Token));
        Assert.Equal(original, File.ReadAllBytes(Target));
        Assert.Single(_dir.GetFileSystemInfos());
    }

    [Fact]
    public async Task SharingViolationKeepsValidatedPackageAndOriginalForRetry()
    {
        await using var opened = await OpenAsync();
        var original = File.ReadAllBytes(Target);
        using (var blocker = File.Open(Target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() =>
                SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { }));
            Assert.Equal(MidoraPackageStageV1.Publish, failure.Stage);
            Assert.Equal(original, File.ReadAllBytes(Target));
            Assert.Equal(original, File.ReadAllBytes(failure.BackupPath!));
            await using var verified = await _reader.OpenAsync(failure.TemporaryPath!);
        }
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { });
    }

    [Fact]
    public async Task LostAcknowledgementAndLateCancellationReconcileDiskBeforeRetry()
    {
        await using var opened = await OpenAsync();
        using var cancellation = new CancellationTokenSource();
        await SaveAsync(opened, MidoraPackageFaultPointV1.AfterPublish, () =>
        {
            cancellation.Cancel();
            throw new IOException("commit reply lost");
        }, cancellation.Token);
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { });
        Assert.Single(_dir.GetFileSystemInfos());
    }

    [Fact]
    public async Task SessionCloseDuringSaveWaitsForWriterToFinishBeforeHandingOff()
    {
        await using var opened = await OpenAsync();
        var session = ProjectFileSession.For(opened.Project);
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () =>
        {
            session.Dispose();
            using var attempt = new ProjectClaims();
            Assert.Throws<ProjectClaimException>(() => attempt.Acquire(Target, ProjectFileVersion.Observe(Target).Keys));
        });
        await using var takeover = await _reader.OpenForEditingAsync(Target, default);
    }

    [Fact]
    public async Task SimulatedDiskFullLeavesTheOriginalOwnedAndTheSaveRetriable()
    {
        await using var opened = await OpenAsync();
        var original = File.ReadAllBytes(Target);
        var failure = await Assert.ThrowsAsync<MidoraPackageExceptionV1>(() =>
            SaveAsync(opened, MidoraPackageFaultPointV1.BeforeZipWrite,
                () => throw new IOException("Disk full", unchecked((int)0x80070070))));
        Assert.Equal(MidoraPackageStageV1.Staging, failure.Stage);
        Assert.Equal(original, File.ReadAllBytes(Target));
        Assert.Single(_dir.GetFileSystemInfos());
        await Assert.ThrowsAsync<ProjectClaimException>(() => _reader.OpenForEditingAsync(Target, default));
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { });
    }

    [Fact]
    public async Task FirstSaveCannotReplaceAFileCreatedInsideTheFinalSystemCallWindow()
    {
        await using var opened = await OpenAsync();
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() => SaveAsync(opened,
            MidoraPackageFaultPointV1.BeforeAtomicReplace, () => File.WriteAllText(Other, "won the race"), copy: true));
        Assert.Equal("won the race", File.ReadAllText(Other));
        await SaveAsync(opened, MidoraPackageFaultPointV1.BeforePublish, () => { });
    }

    private sealed class Hijack(MidoraPackageFaultPointV1 point) : IMidoraPackageFaultInjectorV1
    {
        public string? ForeignFile { get; private set; }
        public void ThrowIfRequested(MidoraPackageFaultPointV1 current, string path)
        {
            if (current != point) return;
            if (current == MidoraPackageFaultPointV1.BeforeBackupCleanup)
                File.Move(path, path + ".original");
            if (current == MidoraPackageFaultPointV1.BeforeContentWrite)
            {
                Directory.CreateDirectory(path);
                path = Path.Combine(path, "owned-by-another-process");
            }
            ForeignFile = path;
            File.WriteAllText(path, "other");
        }
    }

    [Theory]
    [InlineData((int)MidoraPackageFaultPointV1.BeforeBackup)]
    [InlineData((int)MidoraPackageFaultPointV1.BeforeContentWrite)]
    [InlineData((int)MidoraPackageFaultPointV1.BeforeZipWrite)]
    [InlineData((int)MidoraPackageFaultPointV1.BeforeBackupCleanup)]
    public async Task CleanupNeverDeletesAnotherWritersFile(int point)
    {
        await using var opened = await OpenAsync();
        var hook = new Hijack((MidoraPackageFaultPointV1)point);
        var writer = new MidoraProjectPackageV1("1.0.0", TimeProvider.System, hook);
        var saving = writer.SaveCoreAsync(opened.Project, ProjectPresentationStateV3.Empty, Target,
            opened.FileInformation, null, true, true, null, default, ProjectFileSession.For(opened.Project));
        if ((MidoraPackageFaultPointV1)point == MidoraPackageFaultPointV1.BeforeBackupCleanup)
            Assert.Contains((await saving).Diagnostics, d => d.Code == "MIDORA-PERSIST-CLEANUP-FAILED");
        else
            await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() => saving);
        Assert.Equal("other", File.ReadAllText(hook.ForeignFile!));
    }

    private void SwapTarget()
    {
        // MoveFileEx with overwrite can fail if the old target is open. Two
        // renames can still replace it while the deny-write handle is live.
        File.Move(Target, Path.Combine(_dir.FullName, "renamed.midora"));
        File.Move(Other, Target);
    }

    public void Dispose() => _dir.Delete(recursive: true);
}
