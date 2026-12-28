using System.Reflection;
using System.Windows.Threading;
using Midora.Application;
using Midora.Audio;
using Midora.Domain;
using Midora.Midi;
using Midora.Persistence;
using Midora.Playback;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class MemoryStage6ContextCleanupTests
{
    [Theory]
    [InlineData("stop")]
    [InlineData("timer")]
    [InlineData("close")]
    [InlineData("dispose")]
    [InlineData("seek")]
    [InlineData("reset")]
    [InlineData("worker-fault")]
    [InlineData("device-loss")]
    [InlineData("lost-while-seeking")]
    [InlineData("gate")]
    [InlineData("gate-preparing")]
    [InlineData("sub-preparing")]
    [InlineData("release")]
    [InlineData("release-interrupt")]
    [InlineData("renew-interrupt")]
    [InlineData("zero-loop")]
    [InlineData("zero-preview")]
    public Task DrainDoesNotBlockInputOrReleaseProjectEarly(string entry) => RunOnDispatcher(entry);

    private readonly record struct KeyCase(bool SubVoice, int Rate, int HeldMs, int FrontierMs, bool Buffering);

    [Theory]
    [InlineData(false, 44100, 50, 10, true)]
    [InlineData(true, 44100, 50, 250, false)]
    [InlineData(false, 48000, 50, 250, true)]
    [InlineData(true, 48000, 50, 10, false)]
    [InlineData(false, 96000, 500, 250, false)]
    [InlineData(true, 96000, 500, 250, true)]
    public Task KeyboardInputSurvivesPreparingBufferingAndRenderAhead(
        bool subVoice, int rate, int heldMs, int frontierMs, bool buffering) =>
        RunOnDispatcher("physical-key", new KeyCase(subVoice, rate, heldMs, frontierMs, buffering));

    private static async Task RunOnDispatcher(string entry, KeyCase? keyCase = null)
    {
        // Real WPF synchronization context, no window, input injection or device.
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await RunStoppingScenario(entry, dispatcher, keyCase);
                    complete.TrySetResult();
                }
                catch (Exception ex) { complete.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task RunStoppingScenario(string entry, Dispatcher dispatcher, KeyCase? keyCase)
    {
        bool zero = entry.StartsWith("zero-", StringComparison.Ordinal);
        using MidoraProject project = new(zero ? 32_767 : 480);
        if (zero)
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 300m };
        EventInstrument instrument = new(project) { Name = "Test", TemplateLengthTicks = 480 };
        SubVoice voice = new(project);
        voice.Events.Add(TemplateEvent.Note(project, 0, 480, 60, 100));
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) { Name = "Track" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { LengthTicks = zero ? 1 : 960 };
        segment.Notes.Add(new LogicalNote(project) { LengthTicks = zero ? 1 : 480, Note = 60, Velocity = 100 });
        track.Segments.Add(segment);
        string font = Path.Combine(Path.GetTempPath(), $"Midora.Stopping.{Guid.NewGuid():N}.sf2");
        File.WriteAllBytes(font, []);
        try
        {
            using ProjectCompilationSession compilation = new(project, font);
            using ProjectDocumentSession document = new(compilation);
            ProjectPersistenceCoordinator persistence = new(document, new MidoraProjectPackageV1("1.0.0-dev-test"));
            using var release = new ManualResetEventSlim(zero);
            var backend = new BlockingStopBackend(release);
            await using PlaybackController playback = new(compilation, backend);
            await using ApplicationTaskCoordinator tasks = new(compilation, playback);
            var owner = new RecordingOwner([], () => { }, null);
            IAsyncDisposable context = CreateContext(owner, compilation, document, persistence, playback, tasks);
            await using DesktopSessionController desktop = new();
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(DesktopSessionController).GetField("_context", flags)!.SetValue(desktop, context);
            typeof(DesktopSessionController).GetMethod("Subscribe", flags)!.Invoke(desktop, [context]);
            List<PlaybackState> states = [];
            playback.StateChanged += (_, _) =>
            {
                dispatcher.VerifyAccess();
                states.Add(playback.State);
            };
            if (keyCase is { } key)
            {
                // Complete the physical gesture while the device is still preparing.
                // Neither its duration nor the release dispatch may follow the render clock.
                backend.ActualSampleRate = key.Rate;
                backend.PositionFrames = key.Buffering ? 0 : key.Rate / 200;
                backend.RenderPositionFrames = key.Rate / (key.FrontierMs == 250 ? 4 : 100);
                backend.IsBuffering = key.Buffering;
                backend.BlockPreparation = true;
                await desktop.SetPlaybackCursorAsync(40);
                var gesture = new KeyboardGesture(desktop, new(60, 100)
                {
                    Gesture = 1, InputTimeTicks = TimeSpan.TicksPerSecond
                }, 120m, project.TicksPerQuarterNote);
                var start = desktop.StartKeyboardPreviewAsync(new(instrument.Id,
                    key.SubVoice ? voice.Id : null, 60, Tempo: 120m));
                try
                {
                    await backend.Preparing.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(PlaybackState.Preparing, playback.State);
                    gesture.Release(TimeSpan.TicksPerSecond + key.HeldMs * TimeSpan.TicksPerMillisecond);
                    Assert.False(start.IsCompleted);
                }
                finally { release.Set(); }
                await start;
                Assert.Equal(key.Buffering ? PlaybackState.Buffering : PlaybackState.Playing, playback.State);
                Assert.True(playback.IsHeldPreviewGateOpen);
                await desktop.EndKeyboardPreviewAsync(gesture.Length);
                var report = Assert.IsType<HeldPreviewGateEndReport>(playback.LastHeldPreviewGateEndReport);
                Assert.Equal(key.HeldMs == 50 ? 48 : 480, report.FinalGateLengthTicks);
                Assert.Equal(backend.PositionFrames, report.ConsumedFrameAtGateEnd);
                Assert.Equal(backend.RenderPositionFrames, report.ProducerFrontierFrame);
                Assert.Equal(backend.RenderPositionFrames - backend.PositionFrames, report.QueuedLatencyFrameCount);
                Assert.False(playback.IsHeldPreviewGateOpen);
                Assert.Equal(1, backend.StartCount);
                Assert.Equal(backend.RenderPositionFrames, backend.ReplacedAt);
                Assert.Contains(backend.Replacement!.Ports[0].Events.ToArray(), message =>
                    message.SampleFrame == backend.RenderPositionFrames && message.Message.MessageType == MidiMessageType.NoteOff);
                await desktop.EndKeyboardPreviewAsync(gesture.Length);
                Assert.Equal(1, backend.ReplacementCount);
                await desktop.StopEventInstrumentKeyboardPreviewForEditingAsync();
                Assert.Equal(40, desktop.CurrentTick);
                Assert.True(desktop.CanEditProject);
                return;
            }
            if (entry.EndsWith("-preparing"))
            {
                backend.BlockPreparation = true;
                var start = desktop.StartKeyboardPreviewAsync(new(instrument.Id,
                    entry == "sub-preparing" ? voice.Id : null, 60, Tempo: 120m));
                await backend.Preparing.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(tasks.IsEventInstrumentKeyboardPreview);
                Assert.False(desktop.CanEditProject);
                var abort = desktop.StopEventInstrumentKeyboardPreviewForEditingAsync();
                Assert.False(abort.IsCompleted);
                release.Set();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
                Assert.True(await abort);
                Assert.False(tasks.IsEventInstrumentKeyboardPreview);
                Assert.Equal(0, backend.StartCount);
                Assert.Equal(1, backend.StopCount);
                Assert.True(desktop.CanEditProject);
                return;
            }
            if (zero)
            {
                bool loop = entry == "zero-loop";
                var arrangement = desktop.OpenArrangement();
                arrangement.SetTimeRange(830, loop ? 831 : 900);
                desktop.SetLoopEnabled(true);
                int notices = 0;
                desktop.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(desktop.StatusMessage) && desktop.HasStatusMessage) notices++;
                };
                if (loop) await desktop.StartPlaybackAsync(0);
                else
                {
                    await desktop.SetPlaybackCursorAsync(73);
                    tasks.StartSegmentPreview(track.Id, segment.Id);
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await desktop.UpdatePlaybackAsync();
                await desktop.UpdatePlaybackAsync();
                Assert.Equal(1, notices);
                Assert.Contains("one frame", desktop.StatusMessage);
                Assert.False(desktop.StatusMessageIsError);
                Assert.Equal(!loop, desktop.IsLoopEnabled);
                Assert.Equal(playback.LoopRange, desktop.ProjectLoopRange);
                Assert.Equal(830, arrangement.TimeRangeStartTick);
                Assert.Equal(loop ? 831 : 900, arrangement.TimeRangeEndTick);
                Assert.Equal(loop ? 0 : 73, desktop.CurrentTick);
                Assert.Equal(ApplicationTaskKind.None, tasks.ActiveTaskKind);
                Assert.Equal(PlaybackState.Stopped, desktop.PlaybackState);
                Assert.True(desktop.CanEditProject);
                Assert.False(compilation.EditsLocked);
                Assert.Equal(0, backend.StartCount);
                return;
            }
            bool keyboard = entry is "gate" or "release" or "release-interrupt" or "renew-interrupt";
            if (keyboard)
            {
                await desktop.SetPlaybackCursorAsync(40);
                await desktop.StartKeyboardPreviewAsync(new(instrument.Id, Tempo: 120m));
                if (entry == "release") await desktop.EndKeyboardPreviewAsync();
                Assert.False(desktop.CanEditProject);
            }
            else await desktop.StartPlaybackAsync(40);
            Assert.Equal(keyboard, desktop.CanRequestInstrumentEdit);
            Assert.Equal(PlaybackState.Playing, desktop.PlaybackState);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        List<string?> changes = [];
        desktop.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await desktop.UpdatePlaybackAsync();
        Assert.DoesNotContain(nameof(desktop.PlaybackState), changes);
        Assert.DoesNotContain(nameof(desktop.CanPlayback), changes);
            backend.IsCompleted = entry == "timer";
            backend.IsFaulted = entry == "worker-fault";
            backend.OutputDeviceSelectionRequired = entry == "device-loss";
            Task? interrupted = null;
            Task? transition = null;
            if (entry is "release-interrupt" or "renew-interrupt")
            {
                bool renew = entry == "renew-interrupt";
                Task? held = null;
                if (renew) backend.RenderPositionFrames = 5 * backend.ActualSampleRate;
                backend.AtReplacement = () =>
                {
                    backend.AtReplacement = null;
                    if (renew) held = desktop.EndKeyboardPreviewAsync(4800);
                    Assert.Throws<InvalidOperationException>(tasks.StopPlayback);
                    Assert.Throws<InvalidOperationException>(tasks.Dispose);
                    interrupted = desktop.StopEventInstrumentKeyboardPreviewForEditingAsync();
                    Assert.False(interrupted.IsCompleted);
                    Assert.Equal(PlaybackState.Stopping, desktop.PlaybackState);
                    Assert.False(tasks.CanReplaceReleasedHeldEventInstrumentKeyboardPreview);
                    Assert.True(compilation.EditsLocked);
                };
                transition = renew ? desktop.UpdatePlaybackAsync() : desktop.EndKeyboardPreviewAsync(1000);
                Assert.NotNull(interrupted);
                if (renew) transition = Task.WhenAll(transition, held!);
            }
            Task stop = interrupted ?? entry switch
            {
                "stop" => desktop.StopPlaybackAsync(),
                "gate" or "release" => desktop.StopEventInstrumentKeyboardPreviewForEditingAsync(),
                "close" => desktop.CloseProjectAsync(),
                "dispose" => desktop.DisposeAsync().AsTask(),
                "seek" or "lost-while-seeking" => desktop.SetPlaybackCursorAsync(100),
                "reset" => desktop.ResetPlaybackEngineAsync(),
                _ => desktop.UpdatePlaybackAsync()
            };
            try
            {
                await backend.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await dispatcher.InvokeAsync(() =>
                {
                    Assert.Equal(PlaybackState.Stopping, desktop.PlaybackState);
                    Assert.True(compilation.EditsLocked);
                    Assert.False(desktop.CanEditProject);
                    Assert.False(desktop.CanRequestInstrumentEdit);
                    Assert.False(desktop.CanStopPlayback);
                    Assert.False(desktop.CanTogglePlayback);
                    Assert.False(desktop.CanToggleLoop);
                    Assert.False(desktop.CanStartProjectCommand);
                    Assert.Same(document, desktop.Document);
                    Assert.Equal(0, owner.DisposeCalls);
                }, DispatcherPriority.Render);
                await dispatcher.InvokeAsync(() =>
                {
                    Assert.False(stop.IsCompleted);
                    Assert.NotEqual(backend.DrainThread, Environment.CurrentManagedThreadId);
                    desktop.SetTrackMuted(track.Id, true);
                    Assert.False(desktop.IsTrackMuted(track.Id));
                }, DispatcherPriority.Input);
                await desktop.UpdatePlaybackAsync().WaitAsync(TimeSpan.FromSeconds(2));
                if (keyboard) Assert.False(await desktop.StopEventInstrumentKeyboardPreviewForEditingAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => desktop.CloseProjectAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => desktop.StartPlaybackAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => desktop.StopPlaybackAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => desktop.ResetPlaybackEngineAsync());
                Assert.Single(states, s => s == PlaybackState.Stopping);
                Assert.Equal(1, backend.StopCount);
            }
            finally
            {
                if (entry == "lost-while-seeking") backend.OutputDeviceSelectionRequired = true;
                release.Set();
                await stop;
                if (transition is not null) await transition;
            }
            dispatcher.VerifyAccess();
            Assert.Equal(1, backend.StopCount);
            if (keyboard)
            {
                Assert.True(await Assert.IsAssignableFrom<Task<bool>>(stop));
                Assert.Equal(40, desktop.CurrentTick);
                Assert.False(desktop.IsInstrumentKeyboardPreview);
                if (transition is not null)
                {
                    Assert.Equal(1, backend.ReplacementCount);
                    Assert.Null(desktop.PlaybackFailure);
                    Assert.Null(playback.LastError);
                    Assert.Equal(entry == "release-interrupt" ? 1000L : null,
                        playback.LastHeldPreviewGateEndReport?.FinalGateLengthTicks);
                }
            }
            Assert.Equal(entry == "reset" ? 1 : 0, backend.ResetCount);
            if (entry == "seek")
            {
                Assert.True(compilation.EditsLocked);
                Assert.Equal(PlaybackState.Playing, desktop.PlaybackState);
                Assert.Equal(2, backend.StartCount);
                Assert.DoesNotContain(PlaybackState.Stopped, states);
                await desktop.StopPlaybackAsync();
            }
            Assert.False(compilation.EditsLocked);
            if (entry is "dispose" or "close")
            {
                Assert.Null(desktop.Document);
                Assert.Equal(1, owner.DisposeCalls);
                Assert.Equal(1, backend.DisposeCount);
            }
            else
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Contains(nameof(desktop.PlaybackState), changes);
                Assert.Contains(nameof(desktop.CanStopPlayback), changes);
                Assert.DoesNotContain(nameof(desktop.Document), changes);
                Assert.DoesNotContain(nameof(desktop.Project), changes);
                Assert.True(desktop.CanEditProject);
                Assert.True(desktop.CanRequestInstrumentEdit);
                Assert.Equal(entry == "worker-fault" ? PlaybackState.Error : PlaybackState.Stopped, desktop.PlaybackState);
                bool lost = entry is "device-loss" or "lost-while-seeking";
                Assert.Equal(lost, playback.OutputDeviceSelectionRequired);
                Assert.Equal(lost || entry == "worker-fault", desktop.PlaybackFailure is not null);
                if (lost)
                {
                    Assert.Equal(1, backend.StartCount);
                    Assert.True(desktop.StatusMessageIsError);
                    Assert.Contains("Select an output device", desktop.StatusMessage);
                }
            }
        }
        finally { File.Delete(font); }
    }

    private sealed class BlockingStopBackend(ManualResetEventSlim release) : IRealtimePlaybackBackend, IHeldPreviewRealtimePlaybackBackend
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DrainThread { get; private set; }
        public int StopCount { get; private set; }
        public int StartCount { get; private set; }
        public int ResetCount { get; private set; }
        public int DisposeCount { get; private set; }
        public int ActualSampleRate { get; set; } = 48_000;
        public long PositionFrames { get; set; } = 2400;
        public long RenderPositionFrames { get; set; } = 2400;
        public bool IsBuffering { get; set; }
        public bool IsCompleted { get; set; }
        public bool IsFaulted { get; set; }
        public string? FaultDescription => "Injected failure";
        public bool OutputDeviceSelectionRequired { get; set; }
        public string? OutputDeviceSelectionReason => null;
        public bool BlockPreparation;
        public TaskCompletionSource Preparing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Prepare()
        {
            if (BlockPreparation)
            {
                Preparing.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            }
            return ActualSampleRate;
        }
        public void Start(MidiRenderPlan plan, string soundFontPath, PlaybackMasterConfiguration master) => StartCount++;
        public void ApplyMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands) { }
        public long PauseHeldPreviewAtProducerFrontier(TimeSpan timeout) => RenderPositionFrames;
        public long ReplacedAt { get; private set; }
        public int ReplacementCount { get; private set; }
        public Action? AtReplacement { get; set; }
        public MidiRenderPlan? Replacement { get; private set; }
        public void ReplaceHeldPreviewFutureAndResume(MidiRenderPlan plan, long producerFrontierFrame, TimeSpan timeout)
        {
            ReplacedAt = producerFrontierFrame;
            Replacement = plan;
            ReplacementCount++;
            AtReplacement?.Invoke();
        }
        public void ResumeHeldPreviewFromProducerFrontier() { }
        public void Stop(bool flush)
        {
            DrainThread = Environment.CurrentManagedThreadId;
            StopCount++;
            Entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Dispatcher was blocked.");
        }
        public void Reset() => ResetCount++;
        public void SelectOutputDevice(string? deviceId) { }
        public void Dispose() => DisposeCount++;
    }
}
