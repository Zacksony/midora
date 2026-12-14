using System.Reflection;
using Midora.Application;
using Midora.Domain;
using Midora.Persistence;
using Xunit;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class ProjectFileSessionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("midora-active-");
    private string P => Path.Combine(_root.FullName, "P.midora");
    private string Q => Path.Combine(_root.FullName, "Q.midora");
    private readonly MidoraProjectPackageV1 _packages = new("1.0.0");
    private ProjectOpenCoordinator Opener => new(_packages);

    private sealed class CancelReady(CancellationTokenSource source) : IProgress<ProjectOpenCandidateProgress>
    {
        public void Report(ProjectOpenCandidateProgress value)
        {
            if (value.Stage == ProjectOpenCandidateStage.CandidateReady) source.Cancel();
        }
    }

    [Fact]
    public async Task DuplicateFailedAndCancelledOpenDoNotRetireCurrentDocument()
    {
        await using var session = new DesktopSessionController();
        await session.CreateProjectAsync(new() { PersistenceMode = NewProjectPersistenceMode.CreateAndSave, TargetPath = P });
        var current = session.Document!;
        current.MarkExternallyModified("edit");
        await session.OpenProjectAsync(Path.Combine(_root.FullName, "p.midora"));
        Assert.Same(current, session.Document);
        File.WriteAllText(Q, "corrupt project");
        await Assert.ThrowsAnyAsync<MidoraPackageExceptionV1>(() => session.OpenProjectAsync(Q));
        using var seed = new MidoraProject(192);
        await _packages.SaveCopyAsync(seed, Q, overwriteAuthorized: true);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.OpenProjectAsync(Q, new CancelReady(cancel), cancel.Token));
        Assert.Same(current, session.Document);
        Assert.True(current.IsModified);
        await using (var other = await Opener.OpenAsync(Q))
        {
            await Assert.ThrowsAsync<ProjectInUseException>(() => session.OpenProjectAsync(Q));
            await Assert.ThrowsAsync<ProjectInUseException>(() => Opener.OpenAsync(P));
            Assert.Same(current, session.Document);
            Assert.True(current.IsModified);
        }
        await session.OpenProjectAsync(Q);
        await using var released = await Opener.OpenAsync(P);
        Assert.True(session.Persistence!.OwnsFile(Q));
        await session.CloseProjectAsync();
        await using var closed = await Opener.OpenAsync(Q);
    }

    [Fact]
    public async Task AudioInitializationFailureDoesNotGiveUpTheNewlyActivatedProject()
    {
        await using var session = new DesktopSessionController();
        // Inject only into this test session, without changing preferences on disk.
        var prefs = ApplicationPreferences.Default with
        {
            SoundFonts = [new(Path.Combine(_root.FullName, "missing.sf2"), true)]
        };
        typeof(DesktopSessionController).GetField("_applicationPreferences",
            BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(session, prefs);
        await session.CreateProjectAsync(new());
        await session.SaveProjectAsync(P);
        Assert.NotNull(await session.TryInitializeAudioWorkerAsync());
        Assert.True(session.Persistence!.OwnsFile(P));
        await Assert.ThrowsAsync<ProjectInUseException>(() => Opener.OpenAsync(P));
        await session.SaveProjectAsync();
        await session.CloseProjectAsync();
        await using var available = await Opener.OpenAsync(P);
    }

    public void Dispose() => _root.Delete(true);
}
