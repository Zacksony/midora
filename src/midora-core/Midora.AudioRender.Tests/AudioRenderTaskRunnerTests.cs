using Midora.Audio;
using Midora.AudioDevice;
using Midora.AudioDevice.Wave;
using Midora.Compiler;
using Midora.Domain;
using Midora.Persistence;
using System.Runtime.InteropServices;

namespace Midora.AudioRender.Tests;

public sealed class AudioRenderTaskRunnerTests
{
    [Theory]
    [InlineData(8_000)]
    [InlineData(44_100)]
    [InlineData(48_000)]
    [InlineData(50_123)]
    [InlineData(192_000)]
    public async Task WholeMixPublishesValidatedFloatWaveAtEveryRequiredSampleRate(int sampleRate)
    {
        await using TestContext context = await TestContext.CreateAsync(
            sampleRate,
            ("Track", 192, 60));
        FakeAudioFileRenderWorker worker = new();

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest());

        AudioRenderOutputResult output = Assert.IsType<AudioRenderOutputResult>(result.Output);
        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        Assert.Equal(AudioRenderOutputStatus.Succeeded, output.Status);
        Assert.True(File.Exists(output.Target.FullPath));
        WaveFileSize validated = WaveFileValidation.ValidateInitialReleaseFile(
            output.Target.FullPath,
            sampleRate,
            output.FrameCount);
        Assert.Equal(validated.FileByteCount, output.FileByteCount);
        Assert.Equal(1, worker.PrepareCount);
        Assert.Equal(1, worker.RenderCount);
        Assert.Equal(sampleRate, worker.LastPreparation!.SampleRate);
        Assert.Equal(500, worker.LastPreparation.MaximumSampleVoicesPerUnitStream);
        Assert.Equal(-0.1f, worker.LastPreparation.MasterVolumeDecibels);
    }

    [Fact]
    public async Task SeveralTracksUseOneWorkerRenderAndPublishOnlyTheRequestedMix()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000, ("One", 192, 60), ("Two", 192, 62), ("Three", 192, 64));
        FakeAudioFileRenderWorker worker = new();

        var result = await new AudioRenderTaskRunner(worker).ExecuteAsync(context.CreateRequest());

        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        var output = Assert.IsType<AudioRenderOutputResult>(result.Output);
        Assert.Equal(AudioRenderOutputStatus.Succeeded, output.Status);
        Assert.Equal(1, worker.PrepareCount);
        Assert.Equal(1, worker.RenderCount);
        Assert.Equal(Path.Combine(context.OutputDirectory, "mix.wav"),
            Assert.Single(Directory.EnumerateFileSystemEntries(context.OutputDirectory)));
        WaveFileValidation.ValidateInitialReleaseFile(output.Target.FullPath, 48_000, output.FrameCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZeroFramesRefuseTheWholeTaskBeforeOutputAndPreserveAuthorizedTargets(bool manual)
    {
        using var project = AudioRenderTestProject.CreateAt(32767, ("Left", 1, 60), ("Right", 1, 62));
        project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
        await using TestContext context = await TestContext.CreateAsync(project, 48000, manual ? 1 : null);
        string existing = context.OutputPlan.Target!.FullPath;
        byte[] original = [1, 4, 7, 8];
        await File.WriteAllBytesAsync(existing, original);
        context.Replan();
        FakeAudioFileRenderWorker worker = new();
        AudioRenderTaskRunner runner = new(worker);
        var result = await runner.ExecuteAsync(context.CreateRequest(overwriteAuthorized: true));
        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(AudioRenderOutputStatus.NotStarted, result.Output!.Status);
        Assert.Equal("MIDORA-AUDIO-RENDER-NO-FRAMES", Assert.Single(result.Diagnostics,
            d => d.Severity == AudioRenderDiagnosticSeverity.Error).Code);
        Assert.Equal(0, worker.PrepareCount);
        Assert.Equal(0, worker.RenderCount);
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(context.OutputDirectory)));
        Assert.Equal(original, await File.ReadAllBytesAsync(existing));
        context.SampleRate = 96000;
        result = await runner.ExecuteAsync(context.CreateRequest(overwriteAuthorized: true));
        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        Assert.Equal(WaveFileSize.Calculate(1).FileByteCount, new FileInfo(result.Output!.Target.FullPath).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidSelectionCannotBeHiddenByASubFrameRange(bool allBad)
    {
        using var p = AudioRenderTestProject.CreateAt(32767, ("Bad", 1, 60), ("Next", 1, 62));
        p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
        p.Tracks[0].Segments[0].Notes[0].Velocity = 200;
        if (allBad) p.Tracks[1].Segments[0].Notes[0].Velocity = 200;
        await using TestContext context = await TestContext.CreateAsync(p, 48000, 1);
        Assert.False(context.Compilation.HasRenderableOutput);
        FakeAudioFileRenderWorker worker = new();
        AudioRenderTaskRunner runner = new(worker);
        var result = await runner.ExecuteAsync(context.CreateRequest());
        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Contains(result.Output!.CompilerDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(AudioRenderOutputStatus.NotStarted, result.Output!.Status);
        Assert.Contains(result.Diagnostics, d => d.Severity == AudioRenderDiagnosticSeverity.Error);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "MIDORA-AUDIO-RENDER-NO-FRAMES");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "MIDORA-AUDIO-RENDER-RIFF-LIMIT");
        Assert.Empty(Directory.GetFileSystemEntries(context.OutputDirectory));
        Assert.Equal(0, worker.PrepareCount);
        Assert.Equal(0, worker.RenderCount);
    }

    [Fact]
    public async Task CancellationAndMissingAuthorizationTakePrecedenceOverSubFrameDuration()
    {
        using var p = AudioRenderTestProject.CreateAt(32767, ("Silent", 1, 60));
        p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
        await using TestContext context = await TestContext.CreateAsync(p, 48000, 1);
        string target = context.OutputPlan.Target!.FullPath;
        byte[] original = [3, 1, 4, 1, 5];
        await File.WriteAllBytesAsync(target, original);
        context.Replan();
        FakeAudioFileRenderWorker worker = new();
        AudioRenderTaskRunner runner = new(worker);
        var rejected = await runner.ExecuteAsync(context.CreateRequest());
        Assert.Equal(AudioRenderTaskStatus.Failed, rejected.Status);
        Assert.Contains(rejected.Diagnostics, d => d.Code == "MIDORA-AUDIO-RENDER-OVERWRITE-REQUIRED");
        Assert.DoesNotContain(rejected.Diagnostics, d => d.Code == "MIDORA-AUDIO-RENDER-NO-FRAMES");
        var cancelled = await runner.ExecuteAsync(context.CreateRequest(overwriteAuthorized: true),
            cancellationToken: new CancellationToken(canceled: true));
        Assert.Equal(AudioRenderTaskStatus.Cancelled, cancelled.Status);
        Assert.DoesNotContain(cancelled.Diagnostics, d => d.Code == "MIDORA-AUDIO-RENDER-NO-FRAMES");
        Assert.Equal(0, worker.PrepareCount);
        Assert.Equal(0, worker.RenderCount);
        Assert.Equal(original, await File.ReadAllBytesAsync(target));
    }

    [Fact]
    public async Task FormalRunnerForwardsProjectSessionUnitCacheToOfflineWorker()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        FakeAudioFileRenderWorker worker = new();
        StubCache cache = new();

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest(),
            cache);

        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        Assert.Same(cache, worker.LastRequest!.AudioCache);
    }

    [Fact]
    public async Task ProgressReportsPreparingRenderingAndFinalizingWithMonotonicElapsedTime()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        List<AudioRenderTaskProgress> updates = [];
        InlineProgress<AudioRenderTaskProgress> progress = new(updates.Add);

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(
            new FakeAudioFileRenderWorker()).ExecuteAsync(
                context.CreateRequest(),
                progress);

        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        Assert.Contains(updates, value => value.Status == AudioRenderTaskStatus.Preparing);
        Assert.Contains(updates, value => value.Status == AudioRenderTaskStatus.Rendering);
        Assert.Contains(updates, value => value.Status == AudioRenderTaskStatus.Finalizing);
        Assert.True(updates.Zip(updates.Skip(1), (left, right) => left.Elapsed <= right.Elapsed).All(value => value));
        Assert.All(updates, value => Assert.True(value.Elapsed <= result.Elapsed));
    }

    [Fact]
    public async Task MultipleTracksHaveOnlyOneRenderAttemptAndCannotPartiallySucceed()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("One", 192, 60),
            ("Two", 192, 62),
            ("Three", 192, 64));
        FakeAudioFileRenderWorker worker = new() { FailRenderCalls = { 1 } };

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest());

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(1, worker.RenderCount);
        Assert.Equal(AudioRenderOutputStatus.Failed, result.Output!.Status);
        Assert.Contains(result.Output.Diagnostics, d => d.Message.Contains("Injected render failure"));
        Assert.Empty(Directory.EnumerateFiles(context.OutputDirectory));
    }

    [Fact]
    public async Task OneInvalidSelectedTrackBlocksTheEntireMixBeforeAnyOutput()
    {
        MidoraProject project = AudioRenderTestProject.Create(
            ("Good", 192, 60),
            ("Bad", 192, 62));
        project.Tracks[1].Segments[0].Notes[0].Velocity = 200;
        await using TestContext context = await TestContext.CreateAsync(
            project,
            48_000,
            endTick: 192);
        FakeAudioFileRenderWorker worker = new();

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest());

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(0, worker.PrepareCount);
        Assert.Equal(0, worker.RenderCount);
        Assert.Equal(AudioRenderOutputStatus.NotStarted, result.Output!.Status);
        Assert.Contains(result.Output.CompilerDiagnostics, value => value.Severity == DiagnosticSeverity.Error
            && value.Source.TrackId == project.Tracks[1].Id);
        Assert.Empty(Directory.EnumerateFiles(context.OutputDirectory));
    }

    [Fact]
    public async Task ExistingTargetBlocksBeforeWorkerWithoutOverwriteAuthorization()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        File.WriteAllText(context.OutputPlan.Target!.FullPath, "old");
        context.Replan();
        FakeAudioFileRenderWorker worker = new();

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest(overwriteAuthorized: false));

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(0, worker.PrepareCount);
        Assert.Equal("old", File.ReadAllText(context.OutputPlan.Target!.FullPath));
    }

    [Fact]
    public async Task AuthorizedOverwriteAtomicallyReplacesExistingTarget()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        string target = context.OutputPlan.Target!.FullPath;
        File.WriteAllText(target, "old");
        context.Replan();
        FakeAudioFileRenderWorker worker = new();

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest(overwriteAuthorized: true));

        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        Assert.NotEqual("old", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(context.OutputDirectory, "*.tmp"));
    }

    [Fact]
    public async Task TargetAppearingAfterFreezeIsNeverSilentlyOverwritten()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        string target = context.OutputPlan.Target!.FullPath;
        File.WriteAllText(target, "appeared");
        FakeAudioFileRenderWorker worker = new();

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest(overwriteAuthorized: true));

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(1, worker.PrepareCount);
        Assert.Equal(0, worker.RenderCount);
        Assert.Equal("appeared", File.ReadAllText(target));
    }

    [Fact]
    public async Task CancellationCleansTemporaryMixAndLeavesExistingWavUntouched()
    {
        using CancellationTokenSource cancellation = new();
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("One", 192, 60),
            ("Two", 192, 62),
            ("Three", 192, 64));
        FakeAudioFileRenderWorker worker = new()
        {
            CancelOnRenderCall = 1,
            CancellationSource = cancellation
        };
        string existing = context.OutputPlan.Target!.FullPath;
        await File.WriteAllTextAsync(existing, "original");
        context.Replan();
        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest(overwriteAuthorized: true),
            cancellationToken: cancellation.Token);

        Assert.Equal(AudioRenderTaskStatus.Cancelled, result.Status);
        Assert.Equal(1, worker.RenderCount);
        Assert.Equal(AudioRenderOutputStatus.Cancelled, result.Output!.Status);
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(context.OutputDirectory)));
        Assert.Equal("original", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task CorruptWorkerWaveFailsValidationAndIsNotPublished()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        FakeAudioFileRenderWorker worker = new() { WriteCorruptWave = true };

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(
            context.CreateRequest());

        AudioRenderOutputResult output = Assert.IsType<AudioRenderOutputResult>(result.Output);
        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(AudioRenderOutputStatus.Failed, output.Status);
        Assert.False(File.Exists(output.Target.FullPath));
        Assert.Empty(Directory.EnumerateFiles(context.OutputDirectory));
    }

    [Fact]
    public async Task FailedMixPublicationRemovesTemporaryOutputForAllSelectedTracks()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("One", 192, 60),
            ("Two", 192, 62),
            ("Three", 192, 64));
        FakeAudioFileRenderWorker worker = new();
        FaultingFileOperations files = new() { FailMoveCall = 1 };

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker, files).ExecuteAsync(
            context.CreateRequest());

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal(1, worker.RenderCount);
        Assert.Equal(AudioRenderOutputStatus.Failed, result.Output!.Status);
        Assert.Empty(Directory.EnumerateFiles(context.OutputDirectory));
    }

    [Fact]
    public async Task FailedReplacementPreservesOriginalTargetAndCleansNewTemporaryFile()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        string target = context.OutputPlan.Target!.FullPath;
        File.WriteAllText(target, "original");
        context.Replan();
        FaultingFileOperations files = new() { FailReplace = true };

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(
            new FakeAudioFileRenderWorker(),
            files).ExecuteAsync(context.CreateRequest(overwriteAuthorized: true));

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        Assert.Equal("original", File.ReadAllText(target));
        Assert.Single(Directory.EnumerateFiles(context.OutputDirectory));
    }

    [Fact]
    public async Task FailedReplacementReportsTheRecoveryCopyIfTheFileSystemLeftOne()
    {
        await using TestContext context = await TestContext.CreateAsync(48_000, ("Track", 192, 60));
        string target = context.OutputPlan.Target!.FullPath;
        File.WriteAllText(target, "original");
        context.Replan();
        FaultingFileOperations files = new() { FailReplace = true, LeaveBackup = true };

        var result = await new AudioRenderTaskRunner(new FakeAudioFileRenderWorker(), files)
            .ExecuteAsync(context.CreateRequest(overwriteAuthorized: true));

        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        var retained = Assert.Single(result.Output!.Diagnostics,
            d => d.Code == "MIDORA-AUDIO-RENDER-BACKUP-RETAINED");
        Assert.Equal("original", File.ReadAllText(retained.TemporaryPath!));
        Assert.Equal("original", File.ReadAllText(target));
        Assert.Equal(2, Directory.EnumerateFiles(context.OutputDirectory).Count());
    }

    [Fact]
    public async Task CleanupFailureReportsResidualAsInvalidWhileOutputRemainsFailed()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        FaultingFileOperations files = new()
        {
            FailDelete = path => path.Contains("midora-render", StringComparison.Ordinal)
        };

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(
            new FakeAudioFileRenderWorker { WriteCorruptWave = true },
            files).ExecuteAsync(context.CreateRequest());

        AudioRenderOutputResult output = Assert.IsType<AudioRenderOutputResult>(result.Output);
        Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
        AudioRenderDiagnostic cleanup = Assert.Single(
            output.Diagnostics,
            value => value.Code == "MIDORA-AUDIO-RENDER-TEMP-CLEANUP");
        Assert.NotNull(cleanup.TemporaryPath);
        Assert.True(File.Exists(cleanup.TemporaryPath));
        Assert.False(File.Exists(output.Target.FullPath));
    }

    [Fact]
    public async Task BackupCleanupFailureIsWarningAfterSuccessfulAtomicReplacement()
    {
        await using TestContext context = await TestContext.CreateAsync(
            48_000,
            ("Track", 192, 60));
        string target = context.OutputPlan.Target!.FullPath;
        File.WriteAllText(target, "original");
        context.Replan();
        FaultingFileOperations files = new()
        {
            FailDelete = path => path.Contains("midora-backup", StringComparison.Ordinal)
        };

        AudioRenderTaskResult result = await new AudioRenderTaskRunner(
            new FakeAudioFileRenderWorker(),
            files).ExecuteAsync(context.CreateRequest(overwriteAuthorized: true));

        AudioRenderOutputResult output = Assert.IsType<AudioRenderOutputResult>(result.Output);
        Assert.Equal(AudioRenderTaskStatus.Completed, result.Status);
        AudioRenderDiagnostic warning = Assert.Single(
            output.Diagnostics,
            value => value.Code == "MIDORA-AUDIO-RENDER-BACKUP-CLEANUP");
        Assert.True(File.Exists(warning.TemporaryPath));
        WaveFileValidation.ValidateInitialReleaseFile(target, 48_000, output.FrameCount);
    }

    [Fact]
    public async Task RiffLimitBlocksEntireTaskBeforeDirectoryOrWorkerPreparation()
    {
        MidoraProject project = AudioRenderTestProject.Create(("Long", 192, 60));
        string root = AudioRenderTestProject.CreateOwnedDirectory();
        string missingOutput = Path.Combine(root, "output");
        await using AudioRenderSoundFontSnapshot soundFont = await CreateSoundFontAsync(project, root);
        using MidoraCompiler compiler = new();
        AudioRenderCompilationResult compilation = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            EndTick = 10_000_000
        });
        AudioRenderFrozenOutputPlan outputPlan = AudioRenderOutputPlanner.PlanWholeMix(
            Path.Combine(missingOutput, "too-long.wav"));
        FakeAudioFileRenderWorker worker = new();
        try
        {
            AudioRenderTaskResult result = await new AudioRenderTaskRunner(worker).ExecuteAsync(new()
            {
                Compilation = compilation,
                OutputPlan = outputPlan,
                SoundFont = soundFont,
                SampleRate = 192_000,
                MaximumSampleVoicesPerUnitStream = 500,
                MasterVolumeDecibels = -0.1
            });

            Assert.Equal(AudioRenderTaskStatus.Failed, result.Status);
            Assert.Contains(result.Diagnostics, value => value.Code == "MIDORA-AUDIO-RENDER-RIFF-LIMIT");
            Assert.Equal(0, worker.PrepareCount);
            Assert.False(Directory.Exists(missingOutput));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<AudioRenderSoundFontSnapshot> CreateSoundFontAsync(
        MidoraProject project,
        string directory)
    {
        string sf2 = Path.Combine(directory, "Project.sf2");
        await File.WriteAllBytesAsync(sf2, Enumerable.Range(0, 1024).Select(value => (byte)value).ToArray());
        return await AudioRenderSoundFontSnapshot.CreateFromPathsAsync([sf2]);
    }

    private sealed class TestContext : IAsyncDisposable
    {
        private readonly string _projectPath;

        private TestContext(
            string rootDirectory,
            string projectPath,
            MidoraProject project,
            int sampleRate,
            AudioRenderCompilationResult compilation,
            AudioRenderFrozenOutputPlan outputPlan,
            AudioRenderSoundFontSnapshot soundFont)
        {
            RootDirectory = rootDirectory;
            _projectPath = projectPath;
            Project = project;
            SampleRate = sampleRate;
            Compilation = compilation;
            OutputPlan = outputPlan;
            SoundFont = soundFont;
        }

        public string RootDirectory { get; }
        public string OutputDirectory => Path.Combine(RootDirectory, "output");
        public MidoraProject Project { get; }
        public int SampleRate { get; set; }
        public AudioRenderCompilationResult Compilation { get; }
        public AudioRenderFrozenOutputPlan OutputPlan { get; private set; }
        public AudioRenderSoundFontSnapshot SoundFont { get; }

        public static Task<TestContext> CreateAsync(
            int sampleRate,
            params (string Name, long LengthTicks, byte Note)[] tracks) =>
            CreateAsync(
                AudioRenderTestProject.Create(tracks),
                sampleRate,
                endTick: tracks.Max(value => value.LengthTicks));

        public static async Task<TestContext> CreateAsync(
            MidoraProject project,
            int sampleRate,
            long? endTick)
        {
            string root = AudioRenderTestProject.CreateOwnedDirectory();
            string projectPath = Path.Combine(root, "Project.midora");
            AudioRenderSoundFontSnapshot soundFont = await CreateSoundFontAsync(project, root);
            using MidoraCompiler compiler = new();
            AudioRenderCompilationResult compilation = new AudioRenderCompilationCoordinator(compiler).Compile(new()
            {
                Project = project,
                EndTick = endTick
            });
            string outputDirectory = Path.Combine(root, "output");
            Directory.CreateDirectory(outputDirectory);
            AudioRenderFrozenOutputPlan outputPlan =
                AudioRenderOutputPlanner.PlanWholeMix(Path.Combine(outputDirectory, "mix.wav"));
            return new(
                root,
                projectPath,
                project,
                sampleRate,
                compilation,
                outputPlan,
                soundFont);
        }

        public void Replan()
        {
            OutputPlan = AudioRenderOutputPlanner.PlanWholeMix(OutputPlan.Target!.FullPath);
        }

        public AudioRenderTaskRequest CreateRequest(bool overwriteAuthorized = false) => new()
        {
            Compilation = Compilation,
            OutputPlan = OutputPlan,
            SoundFont = SoundFont,
            SampleRate = SampleRate,
            MaximumSampleVoicesPerUnitStream = 500,
            MasterVolumeDecibels = -0.1,
            OverwriteAuthorized = overwriteAuthorized
        };

        public ValueTask DisposeAsync()
        {
            SoundFont.Dispose();
            Directory.Delete(RootDirectory, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed unsafe class FakeAudioFileRenderWorker : IAudioFileRenderWorker
    {
        public int PrepareCount { get; private set; }
        public int RenderCount { get; private set; }
        public AudioFileRenderWorkerPreparation? LastPreparation { get; private set; }
        public AudioFileRenderWorkerRequest? LastRequest { get; private set; }
        public HashSet<int> FailRenderCalls { get; } = [];
        public int CancelOnRenderCall { get; init; }
        public CancellationTokenSource? CancellationSource { get; init; }
        public bool WriteCorruptWave { get; init; }

        public Task PrepareAsync(
            AudioFileRenderWorkerPreparation preparation,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PrepareCount++;
            LastPreparation = preparation;
            return Task.CompletedTask;
        }

        public Task<AudioFileRenderWorkerResult> RenderAsync(
            AudioFileRenderWorkerRequest request,
            IProgress<AudioFileRenderWorkerProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            RenderCount++;
            LastRequest = request;
            if (RenderCount == CancelOnRenderCall)
            {
                File.WriteAllBytes(request.TemporaryOutputPath, "incomplete"u8.ToArray());
                CancellationSource!.Cancel();
                throw new AudioFileRenderCancelledException(CancellationSource.Token);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (FailRenderCalls.Contains(RenderCount))
            {
                throw new MidoraAudioException("Injected render failure.");
            }
            if (WriteCorruptWave)
            {
                File.WriteAllBytes(request.TemporaryOutputPath, "not-wave"u8.ToArray());
                return Task.FromResult(new AudioFileRenderWorkerResult(
                    request.Plan.TotalFrameCount,
                    8,
                    0));
            }

            progress?.Report(new(
                AudioWorkerState.Rendering,
                0,
                request.Plan.TotalFrameCount));
            SilentSource source = new(request.Plan.SampleRate, request.Plan.TotalFrameCount);
            WaveFileRenderResult rendered = WaveFileOutput.Render(
                source,
                request.Plan.TotalFrameCount,
                request.TemporaryOutputPath,
                workFrameCount: 37,
                overwrite: false,
                cancellationToken);
            progress?.Report(new(
                AudioWorkerState.Finalizing,
                rendered.FrameCount,
                request.Plan.TotalFrameCount));
            progress?.Report(new(
                AudioWorkerState.Completed,
                rendered.FrameCount,
                request.Plan.TotalFrameCount));
            return Task.FromResult(new AudioFileRenderWorkerResult(
                rendered.FrameCount,
                rendered.FileByteCount,
                rendered.RenderingThreadAllocatedBytes));
        }

        private sealed unsafe class SilentSource(int sampleRate, long totalFrames) : IAudioRenderSource
        {
            private long _position;

            public AudioFormat Format { get; } = new(sampleRate, 2, AudioSampleFormat.Float32);

            public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
            {
                int count = (int)Math.Min(requestedFrameCount, totalFrames - _position);
                NativeMemory.Clear(destination, checked((nuint)count * 2 * sizeof(float)));
                _position += count;
                return _position == totalFrames
                    ? AudioPullResult.EndOfStream(count)
                    : AudioPullResult.Continue(count);
            }
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class FaultingFileOperations : IAudioRenderFileOperations
    {
        private readonly AudioRenderFileOperations _inner = new();
        private int _moveCount;

        public int FailMoveCall { get; init; }
        public bool FailReplace { get; init; }
        public bool LeaveBackup { get; init; }
        public Func<string, bool>? FailDelete { get; init; }

        public bool FileExists(string path) => _inner.FileExists(path);
        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);
        public void CreateDirectory(string path) => _inner.CreateDirectory(path);
        public string CreateTemporaryPath(string finalPath) => _inner.CreateTemporaryPath(finalPath);
        public string CreateBackupPath(string finalPath) => _inner.CreateBackupPath(finalPath);

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
        {
            _moveCount++;
            if (_moveCount == FailMoveCall)
            {
                throw new IOException("Injected publication move failure.");
            }
            _inner.MoveFile(sourcePath, destinationPath, overwrite);
        }

        public void ReplaceFile(string sourcePath, string destinationPath, string backupPath)
        {
            if (FailReplace)
            {
                if (LeaveBackup) File.Copy(destinationPath, backupPath);
                throw new IOException("Injected atomic replacement failure.");
            }
            _inner.ReplaceFile(sourcePath, destinationPath, backupPath);
        }

        public void DeleteFile(string path)
        {
            if (FailDelete?.Invoke(path) == true)
            {
                throw new IOException("Injected cleanup failure.");
            }
            _inner.DeleteFile(path);
        }
    }

    private sealed class StubCache : IAudioPcmCacheSessionAccess
    {
        public AudioCacheSessionSnapshot? AudioCacheSnapshot => null;

        public bool TryCopyReusableAudio(
            string key,
            Stream destination,
            out long payloadLength)
        {
            payloadLength = 0;
            return false;
        }

        public AudioCachePublishResult PublishReusableAudio(
            string key,
            Stream source,
            long payloadLength) => default;

        public void InvalidateReusableAudio(string key)
        {
        }

        public AudioCacheSessionStore.AudioRecoverySpool CreateTransientAudioSpool(
            long lengthBytes) => throw new NotSupportedException();

        public void DisableReusableAudioRetention(string reason)
        {
        }
    }
}
