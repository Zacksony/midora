using System.Collections.ObjectModel;
using System.Diagnostics;
using Midora.Audio;
using Midora.AudioDevice;
using Midora.AudioDevice.Wave;
using Midora.Compiler;
using Midora.Domain;
using Midora.Playback;

namespace Midora.AudioRender;

public enum AudioRenderTaskStatus
{
    Preparing,
    Rendering,
    Cancelling,
    Finalizing,
    Completed,
    Failed,
    Cancelled
}

public enum AudioRenderOutputStatus
{
    NotStarted,
    Succeeded,
    Failed,
    Cancelled
}

public readonly record struct AudioRenderTaskProgress(
    AudioRenderTaskStatus Status,
    long ProcessedFrameCount,
    long TotalFrameCount,
    TimeSpan Elapsed);

public sealed class AudioRenderTaskRequest
{
    public required AudioRenderCompilationResult Compilation { get; init; }
    public required AudioRenderFrozenOutputPlan OutputPlan { get; init; }
    public required AudioRenderSoundFontSnapshot SoundFont { get; init; }
    public required int SampleRate { get; init; }
    public required int MaximumSampleVoicesPerUnitStream { get; init; }
    public required double MasterVolumeDecibels { get; init; }
    public bool OverwriteAuthorized { get; init; }
}

public sealed class AudioRenderOutputResult
{
    internal AudioRenderOutputResult(
        AudioRenderPlannedTarget target,
        AudioRenderOutputStatus status,
        long frameCount,
        long? fileByteCount,
        IEnumerable<CompilerDiagnostic> compilerDiagnostics,
        AudioRenderDiagnostic[] diagnostics)
    {
        Target = target;
        Status = status;
        FrameCount = frameCount;
        FileByteCount = fileByteCount;
        CompilerDiagnostics = CompilerDiagnosticSequence.Wrap(compilerDiagnostics);
        Diagnostics = Array.AsReadOnly(diagnostics);
    }

    public AudioRenderPlannedTarget Target { get; }
    public AudioRenderOutputStatus Status { get; }
    public long FrameCount { get; }
    public long? FileByteCount { get; }
    public ICompilerDiagnosticSequence CompilerDiagnostics { get; }
    public ReadOnlyCollection<AudioRenderDiagnostic> Diagnostics { get; }
}

public sealed class AudioRenderTaskResult
{
    internal AudioRenderTaskResult(
        AudioRenderTaskStatus status,
        TimeSpan elapsed,
        AudioRenderOutputResult? output,
        AudioRenderDiagnostic[] diagnostics)
    {
        Status = status;
        Elapsed = elapsed;
        Output = output;
        Diagnostics = Array.AsReadOnly(diagnostics);
    }

    public AudioRenderTaskStatus Status { get; }
    public TimeSpan Elapsed { get; }
    public AudioRenderOutputResult? Output { get; }
    public ReadOnlyCollection<AudioRenderDiagnostic> Diagnostics { get; }
}

public sealed class AudioRenderTaskRunner
{
    private readonly IAudioFileRenderWorker _worker;
    private readonly IAudioRenderFileOperations _files;

    public AudioRenderTaskRunner(IAudioFileRenderWorker worker)
        : this(worker, new AudioRenderFileOperations())
    {
    }

    internal AudioRenderTaskRunner(
        IAudioFileRenderWorker worker,
        IAudioRenderFileOperations files)
    {
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
        _files = files ?? throw new ArgumentNullException(nameof(files));
    }

    public async Task<AudioRenderTaskResult> ExecuteAsync(
        AudioRenderTaskRequest request,
        IProgress<AudioRenderTaskProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => await ExecuteCoreAsync(
            request,
            audioCache: null,
            progress,
            cancellationToken).ConfigureAwait(false);

    public async Task<AudioRenderTaskResult> ExecuteAsync(
        AudioRenderTaskRequest request,
        IAudioPcmCacheSessionAccess audioCache,
        IProgress<AudioRenderTaskProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioCache);
        return await ExecuteCoreAsync(
            request,
            audioCache,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<AudioRenderTaskResult> ExecuteCoreAsync(
        AudioRenderTaskRequest request,
        IAudioPcmCacheSessionAccess? audioCache,
        IProgress<AudioRenderTaskProgress>? progress,
        CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        List<AudioRenderDiagnostic> taskDiagnostics = [];
        List<AudioRenderDiagnostic> outputDiagnostics = [];
        long frameCount = 0;
        try
        {
            MidiRenderPlan? plan = Prepare(request, taskDiagnostics, cancellationToken);
            if (plan is null)
                return Finish(AudioRenderTaskStatus.Failed);

            AudioRenderPlannedTarget target = request.OutputPlan.Target!;
            frameCount = plan.TotalFrameCount;
            progress?.Report(new(AudioRenderTaskStatus.Preparing, 0, frameCount, stopwatch.Elapsed));
            cancellationToken.ThrowIfCancellationRequested();
            _files.CreateDirectory(Path.GetDirectoryName(target.FullPath)!);
            await _worker.PrepareAsync(
                new(
                    request.SoundFont.SoundFonts,
                    request.SampleRate,
                    request.MaximumSampleVoicesPerUnitStream,
                    checked((float)request.MasterVolumeDecibels)),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!target.ExistedAtFreeze && (_files.FileExists(target.FullPath) || _files.DirectoryExists(target.FullPath)))
            {
                outputDiagnostics.Add(new(
                    "MIDORA-AUDIO-RENDER-NEW-TARGET-CONFLICT",
                    AudioRenderDiagnosticSeverity.Error,
                    "The WAV target appeared after the plan was frozen; it was not overwritten.",
                    AudioRenderCompilationCoordinator.WholeMixSourceKey, FinalPath: target.FullPath));
                return Finish(AudioRenderTaskStatus.Failed, AudioRenderOutputStatus.Failed);
            }

            string temporaryPath = _files.CreateTemporaryPath(target.FullPath);
            string? backupPath = null;
            try
            {
                progress?.Report(new(AudioRenderTaskStatus.Rendering, 0, frameCount, stopwatch.Elapsed));
                WorkerProgressBridge? bridge = progress is null ? null : new(progress, frameCount, stopwatch);
                AudioFileRenderWorkerResult rendered = await _worker.RenderAsync(
                    new(
                        plan,
                        request.SoundFont.SoundFonts,
                        request.SoundFont.CacheIdentity,
                        temporaryPath,
                        request.MaximumSampleVoicesPerUnitStream,
                        checked((float)request.MasterVolumeDecibels),
                        audioCache),
                    bridge,
                    cancellationToken).ConfigureAwait(false);
                WaveFileSize validated = WaveFileValidation.ValidateInitialReleaseFile(
                    temporaryPath,
                    request.SampleRate,
                    frameCount);
                if (rendered.FrameCount != frameCount
                    || rendered.FileByteCount != validated.FileByteCount)
                {
                    throw new InvalidDataException(
                        "The audio worker result does not match the validated frozen WAVE output.");
                }

                cancellationToken.ThrowIfCancellationRequested();

                Publish(target, temporaryPath, request.OverwriteAuthorized, out backupPath);
                if (backupPath is not null)
                {
                    try
                    {
                        _files.DeleteFile(backupPath);
                        backupPath = null;
                    }
                    catch (Exception cleanupFailure) when (IsFileSystemFailure(cleanupFailure))
                    {
                        outputDiagnostics.Add(new(
                            "MIDORA-AUDIO-RENDER-BACKUP-CLEANUP",
                            AudioRenderDiagnosticSeverity.Warning,
                            "The WAV was published, but its transaction backup could not be removed: "
                                + cleanupFailure.Message,
                            AudioRenderCompilationCoordinator.WholeMixSourceKey,
                            default,
                            target.FullPath,
                            backupPath));
                    }
                }
                return Finish(AudioRenderTaskStatus.Completed, AudioRenderOutputStatus.Succeeded, validated.FileByteCount);
            }
            catch (OperationCanceledException cancellationFailure) when (cancellationToken.IsCancellationRequested)
            {
                if (cancellationFailure is AudioFileRenderCancelledException workerCancellation)
                {
                    outputDiagnostics.AddRange(workerCancellation.ResidualPaths.Select(path => new AudioRenderDiagnostic(
                        "MIDORA-AUDIO-RENDER-CANCEL-CLEANUP",
                        AudioRenderDiagnosticSeverity.Warning,
                        "The cancelled Worker left an incomplete file that is not a valid output.",
                        AudioRenderCompilationCoordinator.WholeMixSourceKey,
                        default,
                        target.FullPath,
                        path)));
                }
                outputDiagnostics.AddRange(CleanupTemporary(target, temporaryPath));
                progress?.Report(new(AudioRenderTaskStatus.Cancelling, 0, frameCount, stopwatch.Elapsed));
                return Finish(AudioRenderTaskStatus.Cancelled, AudioRenderOutputStatus.Cancelled);
            }
            catch (Exception failure) when (failure is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or MidoraAudioDeviceException
                or MidoraAudioException)
            {
                outputDiagnostics.Add(new(
                    "MIDORA-AUDIO-RENDER-OUTPUT-FAILED",
                    AudioRenderDiagnosticSeverity.Error,
                    failure.Message,
                    AudioRenderCompilationCoordinator.WholeMixSourceKey,
                    default,
                    target.FullPath,
                    temporaryPath));
                if (failure is AudioFileRenderWorkerException workerFailure)
                {
                    outputDiagnostics.AddRange(workerFailure.ResidualPaths.Select(path => new AudioRenderDiagnostic(
                        "MIDORA-AUDIO-RENDER-WORKER-CLEANUP",
                        AudioRenderDiagnosticSeverity.Warning,
                        "The failed Worker left an incomplete file that is not a valid output.",
                        AudioRenderCompilationCoordinator.WholeMixSourceKey,
                        default,
                        target.FullPath,
                        path)));
                }
                outputDiagnostics.AddRange(CleanupTemporary(target, temporaryPath));
                if (backupPath is not null && _files.FileExists(backupPath))
                {
                    outputDiagnostics.Add(new(
                        "MIDORA-AUDIO-RENDER-BACKUP-RETAINED",
                        AudioRenderDiagnosticSeverity.Warning,
                        "A transaction backup was retained for recovery after publication failed.",
                        AudioRenderCompilationCoordinator.WholeMixSourceKey,
                        default,
                        target.FullPath,
                        backupPath));
                }
                return Finish(AudioRenderTaskStatus.Failed, AudioRenderOutputStatus.Failed);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Finish(AudioRenderTaskStatus.Cancelled);
        }
        catch (Exception failure) when (failure is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or MidoraAudioDeviceException
            or MidoraAudioException)
        {
            taskDiagnostics.Add(new(
                "MIDORA-AUDIO-RENDER-PREPARING-FAILED",
                AudioRenderDiagnosticSeverity.Error,
                failure.Message));
            return Finish(AudioRenderTaskStatus.Failed);
        }

        AudioRenderTaskResult Finish(
            AudioRenderTaskStatus status,
            AudioRenderOutputStatus outputStatus = AudioRenderOutputStatus.NotStarted,
            long? byteCount = null)
        {
            stopwatch.Stop();
            AudioRenderOutputResult? output = request.OutputPlan.Target is { } target
                ? new(target, outputStatus, frameCount, byteCount,
                    request.Compilation.CompiledResult?.Diagnostics ?? CompilerDiagnosticList.Empty,
                    StableDiagnostics(outputDiagnostics))
                : null;
            return new(status, stopwatch.Elapsed, output, StableDiagnostics(taskDiagnostics));
        }
    }

    private static MidiRenderPlan? Prepare(
        AudioRenderTaskRequest request,
        List<AudioRenderDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Compilation);
        ArgumentNullException.ThrowIfNull(request.OutputPlan);
        ArgumentNullException.ThrowIfNull(request.SoundFont);
        if (request.SampleRate is < AudioRenderSettingsPolicy.MinimumSampleRate
            or > AudioRenderSettingsPolicy.MaximumSampleRate)
        {
            throw new ArgumentOutOfRangeException(nameof(request.SampleRate));
        }
        if (request.MaximumSampleVoicesPerUnitStream
            is < AudioRenderSettingsPolicy.MinimumSampleVoicesPerUnitStream
            or > AudioRenderSettingsPolicy.MaximumSampleVoicesPerUnitStreamLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaximumSampleVoicesPerUnitStream));
        }
        if (!double.IsFinite(request.MasterVolumeDecibels) || request.MasterVolumeDecibels > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MasterVolumeDecibels));
        }

        diagnostics.AddRange(request.Compilation.Diagnostics);
        diagnostics.AddRange(request.OutputPlan.Diagnostics);
        diagnostics.AddRange(request.SoundFont.Diagnostics);
        if (request.OutputPlan.RequiresOverwriteAuthorization && !request.OverwriteAuthorized)
        {
            diagnostics.Add(new(
                "MIDORA-AUDIO-RENDER-OVERWRITE-REQUIRED",
                AudioRenderDiagnosticSeverity.Error,
                "The WAV target already exists and requires explicit overwrite authorization."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (diagnostics.Any(d => d.Severity == AudioRenderDiagnosticSeverity.Error)
            || !request.OutputPlan.Succeeded || !request.Compilation.HasRenderableOutput)
            return null;

        // Project the range and enforce the RIFF limit before allocating PCM
        // fragments, creating directories, preparing the Worker or writing any file.
        CanonicalCompiledResult compiled = request.Compilation.CompiledResult!;
        long frameCount;
        try
        {
            frameCount = TempoSampleMap.ProjectFrameCount(compiled, request.SampleRate);
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            diagnostics.Add(new("MIDORA-AUDIO-RENDER-PROJECTION",
                AudioRenderDiagnosticSeverity.Error, "Cannot project the audio range: " + ex.Message));
            return null;
        }
        if (frameCount == 0)
        {
            diagnostics.Add(new("MIDORA-AUDIO-RENDER-NO-FRAMES",
                AudioRenderDiagnosticSeverity.Error,
                "The range is shorter than one frame. Extend the range or increase the file sample rate."));
            return null;
        }
        try
        {
            _ = WaveFileSize.Calculate(frameCount);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            diagnostics.Add(new("MIDORA-AUDIO-RENDER-RIFF-LIMIT",
                AudioRenderDiagnosticSeverity.Error,
                "The planned WAV cannot be represented by the initial-release RIFF format: " + ex.Message));
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            MidiRenderPlan plan = MidiRenderPlanAdapter.Create(compiled, request.SampleRate,
                cancellationToken: cancellationToken);
            if (plan.TotalFrameCount == frameCount) return plan;
            diagnostics.Add(new("MIDORA-AUDIO-RENDER-FRAME-LENGTH-MISMATCH",
                AudioRenderDiagnosticSeverity.Error,
                "The audio render plan does not match the frozen frame count.",
                AudioRenderCompilationCoordinator.WholeMixSourceKey, FinalPath: request.OutputPlan.Target!.FullPath));
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException or InvalidOperationException)
        {
            diagnostics.Add(new("MIDORA-AUDIO-RENDER-PROJECTION",
                AudioRenderDiagnosticSeverity.Error, "Cannot build the audio render plan: " + ex.Message,
                AudioRenderCompilationCoordinator.WholeMixSourceKey, FinalPath: request.OutputPlan.Target!.FullPath));
        }
        return null;
    }

    private void Publish(
        AudioRenderPlannedTarget target,
        string temporaryPath,
        bool overwriteAuthorized,
        out string? backupPath)
    {
        backupPath = null;
        if (target.ExistedAtFreeze)
        {
            if (!overwriteAuthorized)
            {
                throw new IOException("The frozen existing WAV target was not authorized for overwrite.");
            }
            if (!_files.FileExists(target.FullPath))
            {
                _files.MoveFile(temporaryPath, target.FullPath, overwrite: false);
                return;
            }
            backupPath = _files.CreateBackupPath(target.FullPath);
            _files.ReplaceFile(temporaryPath, target.FullPath, backupPath);
            return;
        }

        _files.MoveFile(temporaryPath, target.FullPath, overwrite: false);
    }

    private IEnumerable<AudioRenderDiagnostic> CleanupTemporary(
        AudioRenderPlannedTarget target,
        string temporaryPath)
    {
        if (!_files.FileExists(temporaryPath))
        {
            return [];
        }
        try
        {
            _files.DeleteFile(temporaryPath);
            return [];
        }
        catch (Exception cleanupFailure) when (IsFileSystemFailure(cleanupFailure))
        {
            return
            [
                new(
                    "MIDORA-AUDIO-RENDER-TEMP-CLEANUP",
                    AudioRenderDiagnosticSeverity.Warning,
                    "The incomplete temporary output could not be removed and is not a valid finished WAV: "
                        + cleanupFailure.Message,
                    AudioRenderCompilationCoordinator.WholeMixSourceKey,
                    default,
                    target.FullPath,
                    temporaryPath)
            ];
        }
    }

    private static bool IsFileSystemFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    private static AudioRenderDiagnostic[] StableDiagnostics(
        IEnumerable<AudioRenderDiagnostic> diagnostics) =>
        diagnostics
            .OrderBy(value => value.Severity switch
            {
                AudioRenderDiagnosticSeverity.Error => 0,
                AudioRenderDiagnosticSeverity.Warning => 1,
                _ => 2
            })
            .ThenBy(value => value.SourceKey, StringComparer.Ordinal)
            .ThenBy(value => value.FinalPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(value => value.Code, StringComparer.Ordinal)
            .ThenBy(value => value.Message, StringComparer.Ordinal)
            .ToArray();

    private sealed class WorkerProgressBridge(
        IProgress<AudioRenderTaskProgress> progress,
        long frameCount,
        Stopwatch stopwatch) : IProgress<AudioFileRenderWorkerProgress>
    {
        public void Report(AudioFileRenderWorkerProgress value)
        {
            long current = Math.Clamp(value.RenderedFrameCount, 0, frameCount);
            progress.Report(new(
                value.State switch
                {
                    AudioWorkerState.Created or AudioWorkerState.Preparing or AudioWorkerState.Prepared =>
                        AudioRenderTaskStatus.Preparing,
                    AudioWorkerState.Cancelling or AudioWorkerState.Cancelled =>
                        AudioRenderTaskStatus.Cancelling,
                    AudioWorkerState.Finalizing => AudioRenderTaskStatus.Finalizing,
                    _ => AudioRenderTaskStatus.Rendering
                },
                current,
                frameCount,
                stopwatch.Elapsed));
        }
    }
}

internal interface IAudioRenderFileOperations
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    string CreateTemporaryPath(string finalPath);
    string CreateBackupPath(string finalPath);
    void MoveFile(string sourcePath, string destinationPath, bool overwrite);
    void ReplaceFile(string sourcePath, string destinationPath, string backupPath);
    void DeleteFile(string path);
}

internal sealed class AudioRenderFileOperations : IAudioRenderFileOperations
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public string CreateTemporaryPath(string finalPath) => Path.Combine(
        Path.GetDirectoryName(finalPath)!,
        $".{Path.GetFileName(finalPath)}.midora-render-{Guid.NewGuid():N}.tmp");

    public string CreateBackupPath(string finalPath) => Path.Combine(
        Path.GetDirectoryName(finalPath)!,
        $".{Path.GetFileName(finalPath)}.midora-backup-{Guid.NewGuid():N}.tmp");

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite) =>
        File.Move(sourcePath, destinationPath, overwrite);

    public void ReplaceFile(string sourcePath, string destinationPath, string backupPath) =>
        File.Replace(sourcePath, destinationPath, backupPath, ignoreMetadataErrors: true);

    public void DeleteFile(string path) => File.Delete(path);
}
