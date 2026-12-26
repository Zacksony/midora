using System.Windows;
using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop;
using static Sample;

// Compiled only into the dedicated VI-a2 WPF suite. The ordinary timing
// executable stays identical across commits. All files belong to this host.
static class WindowCases
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object? Invoke(MainWindow w, string name, params object?[] args) =>
        (typeof(MainWindow).GetMethod(name, Flags) ?? throw new MissingMethodException(name)).Invoke(w, args);

    static void Click(MainWindow w, string name) => Invoke(w, name, w, new RoutedEventArgs());
    static (PlaybackController pb, ProjectCompilationSession compile, BassWasapiChildPlaybackBackend backend) Read(DesktopSessionController s)
    {
        var context = Field<object>(s, "_context");
        var pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
        var compile = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
        return (pb, compile, Field<BassWasapiChildPlaybackBackend>(pb, "_backend"));
    }

    static async Task Until(Func<bool> done, string operation)
    {
        double deadline = Now + 40000;
        while (!done())
        {
            if (Now >= deadline) throw new TimeoutException(operation);
            await Task.Delay(5);
        }
    }

    private static async Task ExerciseBarriers(MainWindow w, DesktopSessionController s)
    {
        var (pb, compile, backend) = Read(s);
        var original = Worker(backend);
        var raw = Field<SharedAudioWorkerControl>(Field<object>(backend, "_host"), "_control");
        using var control = SharedAudioWorkerControl.Open(raw.Name);
        long previous = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
        int number = 0;
        foreach (string stage in new[] { "accepted", "device", "reply", "flush", "receive" })
        {
            long startTick = 60_000 - (++number * 2000);
            bool cancelStart = stage == "accepted";
            bool natural = stage is "flush" or "receive";
            string path = Path.Combine(Root, "barrier-" + stage);
            int stopCount = 0;
            void Observe(object? sender, EventArgs e)
            {
                if (pb.State == PlaybackState.Stopping) stopCount++;
            }
            pb.StateChanged += Observe;
            Task? preparing = null;
            long generation;
            double wait;
            int inputs = 0, renders = 0;
            // No injected delays in an audio callback or product executable.
            try
            {
                if (cancelStart) File.WriteAllText(path, "");
                preparing = s.StartPlaybackAsync(startTick);
                if (!cancelStart)
                {
                    await preparing;
                    Require(s.PlaybackState == PlaybackState.Playing, "Expected Playing: " + stage);
                    File.WriteAllText(path, "");
                    if (!natural)
                    {
                        await Task.Delay(150);
                        Click(w, "OnStopClick");
                    }
                }
                await Until(() => File.Exists(path + ".entered") || !s.IsPlaybackActive, stage);
                Require(File.Exists(path + ".entered"), $"Did not reach {stage}: {s.PlaybackFailure}");
                generation = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
                Require(generation > previous, "Did not admit a fresh generation");
                if (cancelStart)
                {
                    Require(!preparing.IsCompleted && pb.State == PlaybackState.Preparing, "Cold start escaped the barrier");
                    Click(w, "OnStopClick");
                    await Until(control.HasPendingStopCommand, "cancel at acceptance");
                }
                await Until(() => pb.State == PlaybackState.Stopping, "dispatch " + stage);
                bool responded = control.ReadStatus().PersistentResponseGeneration == generation;
                Require(responded == (stage == "receive"), "Wrong side of response at " + stage);
                double began = Now;
                do
                {
                    await w.Dispatcher.InvokeAsync(() =>
                    {
                        Require(compile.EditsLocked && !s.CanEditProject && !s.CanStartProjectCommand &&
                            !s.CanTogglePlayback && pb.State == PlaybackState.Stopping && compile.IsCompilationCurrent,
                            "Prematurely released " + stage);
                        renders++;
                    }, DispatcherPriority.Render);
                    await w.Dispatcher.InvokeAsync(() =>
                    {
                        Click(w, "OnPlayClick");
                        Click(w, "OnStopClick");
                        Click(w, "OnResetPlaybackClick");
                        Click(w, "OnCloseProjectClick");
                        inputs++;
                    }, DispatcherPriority.Input);
                    await Task.Delay(20);
                } while (Now - began < 320 || inputs < 3);
                wait = Now - began;
                Require(stopCount == 1 && pb.State == PlaybackState.Stopping &&
                    control.ReadStatus().PersistentPlaybackAcceptedGeneration == generation,
                    "Concurrent command or duplicate stop at " + stage);
            }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".entered");
                pb.StateChanged -= Observe;
            }
            if (cancelStart)
            {
                try { await preparing; throw new Exception("Accepted cancellation ignored"); }
                catch (OperationCanceledException) { }
            }
            await Until(() => !s.IsPlaybackActive, "release " + stage);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var terminal = control.ReadStatus();
            Require(original.Id == Worker(backend).Id && terminal.PersistentResponseGeneration == generation &&
                s.CanEditProject && !compile.EditsLocked && pb.State == PlaybackState.Stopped && s.CurrentTick == startTick &&
                s.PlaybackFailure is null && !control.HasPendingStopCommand(), "Bad terminal state " + stage);
            Require(!cancelStart || terminal.PositionFrame == 0, "Accepted cancellation started output");
            Require(!natural || terminal.PositionFrame == number * 48000, "Incomplete natural range");
            Log(new { test = "barrier", stage, inputs, renders, wait, generation, terminal.PositionFrame,
                terminal.UnderrunCount, terminal.CallbackAllocatedBytes, terminal.RenderingAllocatedBytes });
            previous = generation;
        }
    }

    // Exercise the narrow gap in which the host owns an accepted
    // generation but the constructor has not returned a session yet.
    static async Task CancelAndLoseEndpoint(DesktopSessionController s)
    {
        var (pb, compile, backend) = Read(s);
        var raw = Field<SharedAudioWorkerControl>(Field<object>(backend, "_host"), "_control");
        using var control = SharedAudioWorkerControl.Open(raw.Name);
        string gate = Path.Combine(Root, "barrier-before-start-poll");
        File.WriteAllText(gate, "");
        const long cursor = 311;
        var starting = s.StartPlaybackAsync(cursor);
        Task stopping;
        long generation;
        try
        {
            // Delay the accepting thread. The instrumented Worker takes
            // its real device-loss branch on first poll, without touching
            // system settings or disconnecting any physical endpoint.
            await Until(() => File.Exists(gate + ".entered") || starting.IsCompleted, "accepted");
            generation = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
            await Until(() => control.ReadStatus().PersistentResponseGeneration == generation ||
                starting.IsCompleted, "endpoint loss: reply");
            var idle = control.ReadStatus();
            Require(!starting.IsCompleted && idle.State == AudioWorkerState.OutputDeviceUnavailable &&
                s.PlaybackState == PlaybackState.Preparing && compile.EditsLocked, "No loss before first poll");
            stopping = s.StopPlaybackAsync();
            Require(!stopping.IsCompleted && s.PlaybackState == PlaybackState.Stopping && compile.EditsLocked,
                "Cancelled preparation lost its owner");
        }
        finally
        {
            File.Delete(gate);
            File.Delete(gate + ".entered");
        }
        await stopping;
        try { await starting; throw new Exception("Start did not cancel"); }
        catch (OperationCanceledException) { }
        var last = control.ReadStatus();
        Require(last.PersistentResponseGeneration == generation && last.State == AudioWorkerState.OutputDeviceUnavailable
            && pb.OutputDeviceSelectionRequired && s.PlaybackFailure is OutputDeviceSelectionRequiredException &&
            s.CanEditProject && s.CurrentTick == cursor && !compile.EditsLocked && !control.HasPendingStopCommand(),
            $"Cancelled start lost endpoint: Worker={last.State}, selection={pb.OutputDeviceSelectionRequired}, tick={s.CurrentTick}");
        try { await s.StartPlaybackAsync(); throw new Exception("Lost endpoint was reused"); }
        catch (OutputDeviceSelectionRequiredException) { }
        pb.SelectOutputDevice(null);
        Require(!pb.OutputDeviceSelectionRequired && s.PlaybackFailure is null, "Explicit selection failed");
        Log(new { test = "cancelLoss", generation, cursor, rejected = true, reselected = true });
    }

    static async Task ExerciseUntrustedExit(DesktopSessionController s)
    {
        var (pb, compile, backend) = Read(s);
        foreach (string stage in new[] { "exit", "missing", "future" })
        {
            string path = Path.Combine(Root, "barrier-" + stage);
            int workerId = Worker(backend).Id;
            await s.StartPlaybackAsync(120);
            await Until(() => pb.CurrentTick > 160, "position before " + stage);
            File.WriteAllText(path, "");
            long position;
            Exception? failure = null;
            try
            {
                Task stop = s.StopPlaybackAsync();
                position = pb.CurrentTick;
                try { await stop; }
                catch (Exception ex) { failure = ex; }
            }
            finally { File.Delete(path); }
            string expected = stage switch
            {
                "exit" => "exited unexpectedly with code 71",
                "missing" => "without its immutable payload",
                _ => "future response generation"
            };
            Require(failure is not null && failure.ToString().Contains(expected, StringComparison.Ordinal) &&
                pb.State == PlaybackState.Error && ReferenceEquals(failure, pb.LastError) &&
                !compile.EditsLocked && s.CanEditProject && compile.PreparationStorage.ActiveLeases == 0 &&
                s.CurrentTick == position && position > 120 &&
                backend.GetType().GetField("_host", Flags)!.GetValue(backend) is null,
                $"Untrusted response {stage} did not fail closed: {failure?.Message}");
            await s.ResetPlaybackEngineAsync();
            if (await s.TryInitializeAudioWorkerAsync() is { } failed) throw failed;
            Require(Worker(backend).Id != workerId && !Worker(backend).HasExited &&
                s.PlaybackFailure is null && s.CanPlayback, "Did not recover from " + stage);
            Log(new { test = "untrusted", stage, position, stopped = true, replacementReady = true });
        }
    }

    // The second WPF process runs in the first process's memory-guard Job,
    // from the identical isolated root. It must not reuse the first window's
    // Project file or rewrite the fixture as a new run.
    private const string PeerFlag = "MIDORA_VI_PEER";
    private static string Sync(string step) => Path.Combine(Root, "peer-" + step);
    public static bool IsPeer => Environment.GetEnvironmentVariable(PeerFlag) == "1";

    public static int RunPeer(string[] args)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        Require(args is ["screen", "0", "100", "50", "both"] &&
            Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) == "host" &&
            Environment.GetEnvironmentVariable("MIDORA_VI_BARRIERS") == "1" &&
            File.Exists(Path.Combine(Root, "probe-subject.json")) && File.Exists(Sync("start")),
            "Expected paired isolated Stop owner.");
        File.Delete(Sync("start"));
        Libraries.Load(true);
        string before = Libraries.ObserveDefault();
        WindowLab.Run("screen", 0);
        Require(before == Libraries.ObserveDefault() && Failures == 0, "Peer endpoint changed");
        return 0;
    }

    static async Task ExercisePeer(DesktopSessionController s)
    {
        string file = Path.Combine(Root, "generated", "second.midora");
        await s.OpenProjectAsync(file);
        var (pb, compile, backend) = Read(s);
        await compile.EnsureCurrentCompilationAsync();
        if (await s.TryInitializeAudioWorkerAsync() is { } failed) throw failed;
        await s.StartPlaybackAsync(1_200);
        await Until(() => pb.CurrentTick > 1400, "peer starting");
        int id = Worker(backend).Id;
        File.WriteAllText(Sync("playing"), "");
        await Until(() => File.Exists(Sync("stop")), "owner stopped");
        await s.StopPlaybackAsync();
        Require(s.CurrentTick == 1200 && s.CanEditProject && !compile.EditsLocked, "Peer first stop failed");
        await s.StartPlaybackAsync(2400);
        await Until(() => pb.CurrentTick > 2640, "peer restart");
        Require(s.Persistence!.OwnsFile(file) && Worker(backend).Id == id, "Peer Worker or Project was replaced");
        File.WriteAllText(Sync("restarted"), "");
        await Until(() => File.Exists(Sync("continue")), "owner did not release");
        long tick = pb.CurrentTick;
        await Until(() => pb.CurrentTick > tick, "peer stopped unexpectedly");
        await s.StopPlaybackAsync();
        Require(s.CurrentTick == 2400 && !compile.EditsLocked && s.PlaybackFailure is null, "Peer final stop");
        File.WriteAllText(Sync("done"), "");
    }

    static async Task ExerciseTwoWindows(DesktopSessionController s, string file)
    {
        var (pb, compile, backend) = Read(s);
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = Root, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { typeof(Program).Assembly.Location, "screen", "0", "100", "50", "both" }
        };
        info.Environment[PeerFlag] = "1";
        File.WriteAllText(Sync("start"), "");
        using var peer = Process.Start(info)!;
        Task<string> stdout = peer.StandardOutput.ReadToEndAsync(), stderr = peer.StandardError.ReadToEndAsync();
        string path = Path.Combine(Root, "barrier-reply");
        async Task Reach(string step)
        {
            await Until(() => File.Exists(Sync(step)) || peer.HasExited, step);
            if (!File.Exists(Sync(step))) throw new Exception($"Peer exited at {step}: {await stdout} {await stderr}");
        }
        try
        {
            await Reach("playing");
            await s.StartPlaybackAsync(500);
            await Until(() => pb.CurrentTick > 680, "first window starting");
            // Markers can only block the first Worker, never its peer.
            File.WriteAllText(path, Worker(backend).Id.ToString());
            var stopping = s.StopPlaybackAsync();
            await Until(() => File.Exists(path + ".entered") || stopping.IsCompleted, "waiting for reply");
            Require(!stopping.IsCompleted && compile.EditsLocked, "Owner escaped barrier");
            File.WriteAllText(Sync("stop"), "");
            await Reach("restarted");
            Require(!stopping.IsCompleted && compile.EditsLocked && !s.CanEditProject &&
                pb.State == PlaybackState.Stopping && s.Persistence!.OwnsFile(file), "Peer affected first window");
            File.Delete(path);
            await stopping;
            Require(s.CurrentTick == 500 && s.CanEditProject && !compile.EditsLocked, "Owner cursor or lock");
            File.WriteAllText(Sync("continue"), "");
            await Reach("done");
            await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Require(peer.ExitCode == 0, $"Peer failure: {await stdout} {await stderr}");
            Log(new { test = "isolation", separate = true, restarts = 1, stops = 3, clean = true });
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".entered");
            if (!peer.HasExited)
            {
                File.WriteAllText(Sync("stop"), "");
                File.WriteAllText(Sync("continue"), "");
                await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }
        }
    }

    static async Task ExerciseAuditions(MainWindow w, DesktopSessionController s, int round)
    {
        var (pb, compile, backend) = Read(s);
        int process = Worker(backend).Id;
        var arrangement = s.OpenArrangement();
        long cursor = 175;
        await s.SetPlaybackCursorAsync(cursor);
        var instrument = s.Project!.EventInstruments.Single();
        var workspace = s.OpenInstrument(instrument.Id);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        static System.Windows.Controls.Button? FindAdd(DependencyObject parent)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.Button { ToolTip: "Add SubVoice" } add) return add;
                if (FindAdd(child) is { } nested) return nested;
            }
            return null;
        }
        var add = FindAdd(w) ?? throw new Exception("Expected instrument commands in the visual tree.");
        var key = new FrameworkElement { DataContext = workspace };
        var args = new Midora.Desktop.Presentation.Controls.PianoKeyEventArgs(60, 100);
        async Task Press()
        {
            Invoke(w, "OnPreviewNotePressed", key, args);
            await Until(() => pb.IsHeldPreviewGateOpen && s.IsInstrumentKeyboardPreview, "audition key down");
            Require(!s.CanEditProject && compile.EditsLocked && s.CurrentTick == cursor, "Keyboard gate lock");
        }
        await Press();
        // VI-d0 publishes the audio state before the input continuation
        // retires. A release here must stick to that key until it closes.
        bool measured = args.GetType().GetProperty("Gesture") != null;
        var release = args;
        if (measured && round % 2 != 0)
        {
            release = new(60, 100);
            var time = args.GetType().GetProperty("InputTimeTicks")!;
            time.SetValue(release, (long)time.GetValue(args)! + 500_000L);
        }
        Invoke(w, "OnPreviewNoteReleased", key, release);
        bool deferred = pb.IsHeldPreviewGateOpen;
        if (measured)
        {
            await Until(() =>
            {
                Require(s.IsInstrumentKeyboardPreview && compile.EditsLocked && !s.CanEditProject
                    && s.CurrentTick == cursor, "Release dropped keyboard ownership before gate end");
                return !pb.IsHeldPreviewGateOpen;
            }, "gesture did not close");
            Require(pb.LastHeldPreviewGateEndReport?.FinalGateLengthTicks == (round % 2 == 0 ? 1 : 100),
                "Wrong gate duration at keyboard handoff");
        }
        Require(!pb.IsHeldPreviewGateOpen && s.IsInstrumentKeyboardPreview, "Key-up lost tail owner");
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        long? releaseTicks = pb.LastHeldPreviewGateEndReport?.FinalGateLengthTicks;
        async Task InterruptWithEdit()
        {
            Require(add.IsEnabled && add.IsVisible && s.CanRequestInstrumentEdit && !s.CanEditProject,
                "The real audition preflight button is not reachable");
            add.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, add));
            Require(pb.State == PlaybackState.Stopping && compile.EditsLocked && instrument.SubVoices.Count == 1,
                "The command edited before Stop completed");
            await Until(() => !s.IsPlaybackActive && instrument.SubVoices.Count == 2, "edit after released tail");
            Require(s.CanEditProject && !compile.EditsLocked && s.CurrentTick == cursor, "Keyboard tail retained the lock");
            s.Undo();
            await compile.EnsureCurrentCompilationAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(instrument.SubVoices.Count == 1 && !s.Document!.IsModified, "Audition edit was not reversible exactly once");
        }
        await InterruptWithEdit();
        bool interruptedOpen = false;
        if (measured)
        {
            add = FindAdd(w) ?? throw new Exception("Missing edit button after Undo.");
            await Press();
            // A backend Playing flag can precede the WPF binding pass.
            // Dispatch the pair at real input priority, never synthesize
            // clicks on an as-yet disabled button. Assert before releasing.
            await Dispatcher.Yield(DispatcherPriority.Input);
            Require(pb.IsHeldPreviewGateOpen && s.IsInstrumentKeyboardPreview &&
                add.IsEnabled && s.CanRequestInstrumentEdit, "Keyboard edit unavailable at input");
            Invoke(w, "OnPreviewNoteReleased", key, release);
            interruptedOpen = pb.IsHeldPreviewGateOpen;
            // No yield after key-up. Editing must cancel either the
            // pending handoff or the tail, before the command runs.
            await InterruptWithEdit();
        }
        await Press();
        Click(w, "OnOpenArrangementClick");
        await Until(() => ReferenceEquals(s.ActiveWorkspace, arrangement) && !s.IsPlaybackActive, "navigation");
        Require(s.CanEditProject && !compile.EditsLocked && s.CurrentTick == cursor, "Tab leaked held gate");
        Invoke(w, "OnPreviewNoteReleased", key, args);
        s.ActiveWorkspace = workspace;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Press();
        Click(w, "OnPrimaryTransportClick");
        await Until(() => !s.IsPlaybackActive, "transport interrupted the keyboard");
        Require(s.CurrentTick == cursor, "Keyboard Stop started main playback");
        Invoke(w, "OnPreviewNoteReleased", key, args);

        string? error = null;
        var preset = new InstrumentPresetAuditionSession(s, w.Dispatcher, text => error ??= text);
        try
        {
            preset.Play(new(0, 0, 0), held: true);
            await Until(() => pb.IsHeldPreviewGateOpen || error is not null, "preset held");
            Require(error is null && pb.ActiveTaskKind == PlaybackTaskKind.InstrumentPresetPreview,
                error ?? "Wrong preset owner");
            Require(!s.IsInstrumentKeyboardPreview, "Wrong keyboard ownership");
            preset.Release();
            await preset.StopAsync();
            preset.Play(new(0, 0, 0, DurationMilliseconds: 1000), held: false);
            await Until(() => pb.State == PlaybackState.Playing || error is not null, "preset bounded");
        }
        finally { await preset.CloseAsync(); }
        Require(error is null && s.CanEditProject && !compile.EditsLocked &&
            pb.State == PlaybackState.Stopped && s.CurrentTick == cursor, error ?? "Preset didn't drain");
        await s.StartPlaybackAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!FindAdd(w)!.IsEnabled && !s.CanEditProject, "Enabled editing during main playback");
        Click(w, "OnOpenArrangementClick");
        await Until(() => s.CurrentTick > cursor + 160, "main playback after tab switch");
        Require(ReferenceEquals(s.ActiveWorkspace, arrangement) && pb.ActiveTaskKind == PlaybackTaskKind.MainTimeline &&
            await (Task<bool>)Invoke(w, "PrepareForModalSurfaceAsync")! && s.IsPlaybackActive &&
            Worker(backend).Id == process, "Navigation preempted main playback or replaced Worker");
        await s.StopPlaybackAsync();
        Require(s.CurrentTick == cursor && s.CanEditProject && !compile.EditsLocked, "Wrong cursor after auditions");
        Log(new { test = "auditions", keyboard = measured ? 4 : 3, preset = 2, main = true, cursor,
            deferred, releaseTicks, interruptedOpen, gateMeasured = measured, clean = true });
    }

    public static async Task Run(string suite, int round, MainWindow w, DesktopSessionController s)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        Require(suite == "screen" && Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) == "host",
            "Stop commands require a fresh, isolated screen host.");
        if (IsPeer) { await ExercisePeer(s); return; }
        Log(new { test = "viewports", screens = SystemParameters.VirtualScreenWidth, y = SystemParameters.VirtualScreenHeight, monitors = SystemParameters.IsRemoteSession });
        Screens.Compare(w);
        string source = await Task.Run(() => Source.WriteMidi(30, 16, 300, 16));
        var import = await Task.Run(() => MidiProjectImportService.ImportFile(source, "VI-stop"));
        foreach (var r in import.Project.MidiChannelRoots) r.ChannelMode = MidiChannelMode.Melodic;
        var instrument = new EventInstrument(import.Project) { Name = "Audition", TemplateLengthTicks = 480 };
        var voice = new SubVoice(import.Project);
        voice.Events.Add(TemplateEvent.Note(import.Project, 0, 480, 60, 100));
        instrument.SubVoices.Add(voice);
        import.Project.EventInstruments.Add(instrument);
        await s.AdoptMidiImportAsNewProjectAsync(import);
        string first = Path.Combine(Root, "generated", "first.midora");
        string copy = Path.Combine(Root, "generated", "second.midora");
        await s.SaveProjectAsync(first);
        await s.SaveCopyAsync(copy, false);
        Require(!s.Document!.IsModified && s.Persistence!.OwnsFile(first), "Isolated Project is not saved");
        var (pb, compile, backend) = Read(s);
        await compile.EnsureCurrentCompilationAsync();
        if (await s.TryInitializeAudioWorkerAsync() is { } failed) throw failed;
        if (Environment.GetEnvironmentVariable("MIDORA_VI_BARRIERS") == "1")
        {
            await ExerciseBarriers(w, s);
            await CancelAndLoseEndpoint(s);
            await ExerciseTwoWindows(s, first);
            await ExerciseUntrustedExit(s);
        }
        await ExerciseAuditions(w, s, round);
        var worker = Worker(backend);
        int original = worker.Id;
        bool oneThread = true, lockHeld = true;
        int owner = Environment.CurrentManagedThreadId;
        var transitions = new List<PlaybackState>();
        pb.StateChanged += (_, _) =>
        {
            transitions.Add(pb.State);
            oneThread &= Environment.CurrentManagedThreadId == owner;
            if (pb.State == PlaybackState.Stopping)
                lockHeld &= !s.CanEditProject && !s.CanSaveProject && !s.CanStopPlayback &&
                    !s.CanPlayback && !s.CanStartProjectCommand && compile.EditsLocked;
        };

        void Check(string action)
        {
            int stops = transitions.Count(x => x == PlaybackState.Stopping);
            Require(stops == 1 && transitions.Last() == PlaybackState.Stopped &&
                s.CanEditProject && !compile.EditsLocked && oneThread && lockHeld && s.PlaybackFailure is null,
                $"Bad {action}: {string.Join(',', transitions)}, UI={oneThread} lock={lockHeld}");
            Log(new { test = "command", action, stops, lockHeld, oneThread, editable = s.CanEditProject });
            transitions.Clear();
        }

        Task cancelled = s.StartPlaybackAsync(0);
        Require(pb.State == PlaybackState.Preparing, "Expected Preparing inside start");
        Click(w, "OnStopClick");
        try { await cancelled; throw new Exception("Cancelled start succeeded"); }
        catch (OperationCanceledException) { }
        Check("prepare");

        await s.StartPlaybackAsync(120);
        await Task.Delay(230);
        var save = (Task<bool>)Invoke(w, "SaveProjectAsync")!;
        Require(!save.IsCompleted && pb.State == PlaybackState.Stopping, "Save didn't wait for Stop");
        Click(w, "OnStopClick");
        Click(w, "OnPlayClick");
        Click(w, "OnResetPlaybackClick");
        Click(w, "OnCloseProjectClick");
        w.Close();
        Require(w.IsVisible && !await (Task<bool>)Invoke(w, "SaveProjectAsync")!, "Queued command");
        Require(await save, "Admitted Save didn't complete");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(w.IsVisible && s.Persistence!.OwnsFile(first) && original == Worker(backend).Id &&
            s.CurrentTick == 120, "Unexpected replay, worker replacement, cursor or close");
        Check("save");

        await s.StartPlaybackAsync(240);
        bool rebuilding = false;
        s.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(s.IsForegroundTaskRunning) && s.IsForegroundTaskRunning)
                rebuilding = true;
        };
        Click(w, "OnResetPlaybackClick");
        await Until(() => rebuilding && !s.IsPlaybackActive && !s.IsForegroundTaskRunning
            && !Field<bool>(w, "_operationInProgress"), "Reset");
        Require(!worker.Equals(Worker(backend)) && Worker(backend).Id != original && !Worker(backend).HasExited,
            "Reset didn't prewarm a replacement Worker");
        Check("reset");

        // A selection cancelled before preflight must leave playback running.
        await s.StartPlaybackAsync(350);
        var select = new Func<FileOpenRequest?>(() => null);
        var outcome = await (Task<FileOpenOutcome>)Invoke(w, "RequestFileOpenAsync", select)!;
        Require(outcome == FileOpenOutcome.Cancelled && s.IsPlaybackActive && !transitions.Contains(PlaybackState.Stopping),
            "Cancelling the file picker interrupted playback");
        var originalDocument = s.Document;
        await w.HandleInitialFileAsync(FileOpenRequest.FromWindow(FileOpenSource.ProjectPicker, copy));
        Require(s.Persistence!.OwnsFile(copy) && !ReferenceEquals(s.Document, originalDocument), "Open didn't replace the document");
        Check("open");

        var next = Read(s);
        await next.compile.EnsureCurrentCompilationAsync();
        await s.StartPlaybackAsync(460);
        Click(w, "OnCloseProjectClick");
        await Until(() => s.Document is null && !s.IsPlaybackActive, "Close");
        Require(w.IsVisible && !s.HasProject && next.pb.State == PlaybackState.Stopped, "Close leaked the previous task");
        Log(new { test = "retired", action = "close", clean = true });
        await w.HandleInitialFileAsync(FileOpenRequest.FromWindow(FileOpenSource.ProjectPicker, first));
        Require(s.Persistence!.OwnsFile(first), "Didn't reopen first document");
        var last = Read(s);
        await last.compile.EnsureCurrentCompilationAsync();
        await s.StartPlaybackAsync(500);
        await Task.Delay(145);
        w.Close();
        await Until(() => !w.IsVisible, "Exit");
        await w.ShutdownCleanup;
        Require(!s.HasProject && last.pb.State == PlaybackState.Stopped, "Exit leaked the previous task");
        Log(new { test = "retired", action = "exit", clean = true });
    }
}
