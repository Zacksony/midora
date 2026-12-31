using System.IO;
using Midora.Audio.Bass;
using Midora.Audio;
using Midora.AudioRender;
using Midora.Compiler;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.Desktop;

public sealed record DesktopAudioRenderOptions(
    string OutputPath,
    long StartTick,
    long? EndTick,
    int SampleRate,
    int MaximumSampleVoicesPerUnitStream,
    bool TreatWarningsAsErrors,
    IReadOnlySet<MidoraId>? SelectedTrackIds = null);

public sealed class PreparedDesktopAudioRender : IAsyncDisposable
{
    public required AudioRenderCompilationResult Compilation { get; init; }
    public required AudioRenderFrozenOutputPlan OutputPlan { get; init; }
    public required AudioRenderSoundFontSnapshot SoundFont { get; init; }
    public required BassMidiAudioFileRenderWorker Worker { get; init; }
    public required int SampleRate { get; init; }
    public required int MaximumSampleVoicesPerUnitStream { get; init; }
    public required double MasterVolumeDecibels { get; init; }
    public bool Succeeded => Compilation.HasRenderableOutput && OutputPlan.Succeeded;
    public ValueTask DisposeAsync() => SoundFont.DisposeAsync();
}

public static class DesktopAudioRenderService
{
    public static async Task<PreparedDesktopAudioRender> PrepareAsync(
        MidoraProject project,
        string? currentProjectPath,
        IReadOnlyList<SoundFontConfiguration> soundFonts,
        double masterVolumeDecibels,
        DesktopAudioRenderOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(options);
        if (!FormalAudioWorkerLocator.TryCreateFileRenderWorker(
                out BassMidiAudioFileRenderWorker? worker,
                out string? workerFailure))
        {
            throw new InvalidOperationException(workerFailure);
        }

        AudioRenderSoundFontSnapshot? soundFont = null;
        try
        {
            soundFont = await AudioRenderSoundFontSnapshot.CreateAsync(
                soundFonts,
                cancellationToken).ConfigureAwait(false);
            using MidoraCompiler compiler = new();
            AudioRenderCompilationResult compilation = new AudioRenderCompilationCoordinator(compiler).Compile(new()
            {
                Project = project,
                StartTick = options.StartTick,
                EndTick = options.EndTick,
                SelectedTrackIds = options.SelectedTrackIds,
                TreatWarningsAsErrors = options.TreatWarningsAsErrors
            });
            string[] forbidden = new[] { currentProjectPath }
                .Concat(soundFont.SoundFontPaths)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(path!))
                .ToArray();
            AudioRenderFrozenOutputPlan plan = AudioRenderOutputPlanner.PlanWholeMix(options.OutputPath, forbidden);
            PreparedDesktopAudioRender prepared = new()
            {
                Compilation = compilation,
                OutputPlan = plan,
                SoundFont = soundFont,
                Worker = worker!,
                SampleRate = options.SampleRate,
                MaximumSampleVoicesPerUnitStream = options.MaximumSampleVoicesPerUnitStream,
                MasterVolumeDecibels = masterVolumeDecibels
            };
            soundFont = null;
            return prepared;
        }
        finally
        {
            if (soundFont is not null) await soundFont.DisposeAsync().ConfigureAwait(false);
        }
    }
}
