using System.Windows;
using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using static Sample;

// Compiled against one reference on both sides. Unlike the synchronous
// interruption probe, run a real ruler handler and observe input queueing.
static class WindowCases
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Health = "Unexpected starvation or audio allocation in paged seek";
    public static async Task Run(string suite, int round, MainWindow w, DesktopSessionController s)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        Require(suite == "screen" && Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) == "host"
            && new ApplicationPreferencesStore().Load().Preferences.Playback.MasterVolumeDecibels == -90,
            "Cold Seek requires the isolated low-level window fixture.");
        Log(new { test = "viewports", screens = SystemParameters.VirtualScreenWidth, y = SystemParameters.VirtualScreenHeight, monitors = SystemParameters.IsRemoteSession });
        Screens.Compare(w);
        string file = await Task.Run(() => Source.WriteMidi(4, 64, 400));
        var import = await Task.Run(() => MidiProjectImportService.ImportFile(file, "VI-seek"));
        foreach (var r in import.Project.MidiChannelRoots) r.ChannelMode = MidiChannelMode.Melodic;
        await s.AdoptMidiImportAsNewProjectAsync(import);
        var context = Field<object>(s, "_context");
        var pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
        var compile = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
        var backend = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
        await compile.EnsureCurrentCompilationAsync();
        var id = s.Project!.PureMidiTracks[0].Id;
        var workspace = s.OpenArrangement();
        workspace.SetTimeRange(400, 2400);
        s.SetLoopEnabled(true);
        await Task.Delay(500);
        await s.StartPlaybackAsync(400);
        Require(s.Project.PureMidiTracks.Count == 64 && s.Project.MidiChannelRoots.Count == 16 &&
                backend.ActualSampleRate == 48000 && Field<object>(Field<object>(backend, "_session"), "_eventStreamProducer") != null,
                "Expected a cold imported, streamed request.");
        var raw = Field<SharedAudioWorkerControl>(Field<object>(backend, "_host"), "_control");
        using var control = SharedAudioWorkerControl.Open(raw.Name);
        long first = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
        long faults = 0, alloc = 0;
        void Observe(AudioWorkerStatus status)
        {
            faults = Math.Max(faults, status.UnderrunCount);
            alloc = Math.Max(alloc, Math.Max(status.CallbackAllocatedBytes, status.RenderingAllocatedBytes));
        }
        async Task Pump(long frame)
        {
            double t = Now;
            while (true)
            {
                var status = control.ReadStatus();
                Observe(status);
                Require(status.PersistentPlaybackAcceptedGeneration == first && s.IsPlaybackActive && Now - t < 15000,
                    "Unexpected restart during monitoring.");
                if (status.PositionFrame >= frame) return;
                await Task.Delay(4);
            }
        }

        await Pump(2400);
        s.SetTrackMuted(id, true);
        await Pump(6000);
        s.SetTrackMuted(id, false);
        await Pump(9600);
        s.SetTrackSolo(id, true);
        await Pump(13200);
        s.SetTrackSolo(id, false);
        await Pump(16320);
        int stopCount = 0, prepares = 0, plays = 0, inputCount = 0, during = 0;
        double stopAt = 0, prepareAt = 0, playingAt = 0, maxQueue = 0, firstInput = 0;
        bool locked = true;
        void State(object? _, EventArgs args)
        {
            w.Dispatcher.VerifyAccess();
            locked &= compile.EditsLocked && !s.CanEditProject;
            switch (pb.State)
            {
                case PlaybackState.Stopping: stopCount++; stopAt = Now; break;
                case PlaybackState.Preparing: prepares++; prepareAt = Now; break;
                case PlaybackState.Playing: plays++; playingAt = Now; break;
                case PlaybackState.Stopped or PlaybackState.Error: locked = false; break;
            }
        }
        var seek = typeof(MainWindow).GetMethod("OnTimelineRulerClicked", Flags)!;
        var stop = typeof(MainWindow).GetMethod("OnStopClick", Flags)!;
        pb.StateChanged += State;
        double start = Now;
        async Task SampleInput()
        {
            double queued = Now;
            await w.Dispatcher.InvokeAsync(() =>
            {
                double arrived = Now;
                if (inputCount++ == 0) firstInput = arrived - start;
                if (pb.State == PlaybackState.Stopping) during++;
                maxQueue = Math.Max(maxQueue, arrived - queued);
                locked &= compile.EditsLocked && !s.CanEditProject;
            }, DispatcherPriority.Input);
        }
        // An already outstanding Input tests the entire synchronous handler,
        // even if no other UI work could be enqueued while it was blocked.
        var initial = SampleInput();
        seek.Invoke(w, new object?[] { null, new TimelineRulerEventArgs(1250) });
        double returned = Now - start;
        await initial;
        long generation, frameNow;
        using var sampling = new CancellationTokenSource();
        Task input = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                await SampleInput();
                await Task.Delay(4);
            }
        });
        double delivered;
        try
        {
            do
            {
                var status = control.ReadStatus();
                Observe(status);
                generation = status.PersistentPlaybackAcceptedGeneration;
                frameNow = status.PositionFrame;
                Require(locked && s.IsPlaybackActive && Now - start < 30000, "Seek failed or timed out");
                if (plays == 1 && generation > first && frameNow > 0) break;
                await Task.Delay(3);
            } while (true);
            delivered = Now - start;
        }
        finally
        {
            sampling.Cancel();
            await input;
            pb.StateChanged -= State;
        }
        var result = Field<Midora.Compiler.CanonicalCompiledResult>(pb, "_activeResultValue");
        long startTick = result.StartTick, endTick = result.EndTick;
        long totalFrameCount = Field<MidiRenderPlan>(pb, "_activePlanValue").TotalFrameCount;
        Require(startTick == 1250 && endTick == 2400 && totalFrameCount == 27600
            && locked && generation == first + 2 /* Probe, Play */ && first > 0 && plays == 1 && prepares == 1 && stopCount == 1,
            "Wrong restart ownership, plan or generation.");
        stop.Invoke(w, new object[] { w, new RoutedEventArgs() });
        double until = Now + 30000;
        while (s.IsPlaybackActive)
        {
            Require(Now <= until, "Stop timed out");
            await Task.Delay(4);
        }
        var final = control.ReadStatus();
        Observe(final);
        Require(s.CanEditProject && !compile.EditsLocked && pb.CurrentTick == 400
            && final.PersistentResponseGeneration == generation && pb.LastError is null, "Wrong anchor or incomplete stop.");
        Log(new { test = "pagedseek", name = "ruler", first, generation, locked, plays, prepares,
            stopCount, inputCount, during, start, stopAt, prepareAt, playingAt, returned, firstInput, maxQueue, delivered,
            frameNow, StartTick = startTick, EndTick = endTick, TotalFrameCount = totalFrameCount, anchor = pb.CurrentTick, alloc, faults });
        CheckHealth(faults == 0 && alloc == 0, "ruler", Health);
    }
}
