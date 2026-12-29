using System.IO.MemoryMappedFiles;
using System.Windows;
using System.Windows.Threading;
using Midora.Application;
using Midora.AudioDevice;
using Midora.Desktop;
using static Sample;
using Bass = Midora.NativeInterops.Bass.BASS;
using Midi = Midora.NativeInterops.BassMidi.BASSMIDI;

static partial class StartupCases
{
    sealed class Page : IDisposable
    {
        const int Header = 64, Slots = 16384, Stride = 8;
        readonly MemoryMappedFile map;
        readonly MemoryMappedViewAccessor view;
        public Page()
        {
            string id = Guid.NewGuid().ToString("N");
            map = MemoryMappedFile.CreateNew("Local\\VI-" + id, (Header + Slots * Stride) * 8L);
            view = map.CreateViewAccessor();
            Set(2, Environment.GetEnvironmentVariable("MIDORA_VI_STARTUP_LIGHT") == "1" ? 0 : 1);
            Environment.SetEnvironmentVariable("MIDORA_VI_QPC", id);
        }
        public void Set(int field, long value) => view.Write(field * 8, value);
        public long Count => view.ReadInt64(0);
        public long[][] Rows(long begin)
        {
            long count = Count;
            Require(count <= Slots && begin <= count, "startup trace overflow");
            var rows = new long[count - begin][];
            for (long i = begin; i < count; i++)
            {
                var row = new long[Stride];
                Require(view.ReadArray((Header + i * Stride) * 8, row, 0, Stride) == Stride && row[0] == i + 1, "incomplete mark");
                rows[i - begin] = row;
            }
            return rows;
        }
        public bool Has(long start, int code)
        {
            long n = Count;
            for (long i = start; i < n; i++)
                if (view.ReadInt64((Header + i * Stride + 3) * 8) == code) return true;
            return false;
        }
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("MIDORA_VI_QPC", null);
            view.Dispose();
            map.Dispose();
        }
    }

    // Diagnostic arm only. The normal timing runs keep their unmodified
    // Task.Delay loop. None of these observers run on an audio thread.
    sealed class ClockWatch : IDisposable
    {
        readonly Dispatcher dispatcher;
        readonly ManualResetEvent finished = new(false);
        readonly Thread thread;
        readonly Action arrive;
        long pending, count, inputCount;
        long lastRendering, begin;
        double timerMax, inputMax, renderingMax, poolMax, postMax;
        int samples;
        readonly List<long[]> slow = new();
        readonly object sync = new();
        readonly long pauseOrigin = GC.GetTotalPauseDuration().Ticks;
        readonly long[] longCounts = new long[5];

        public ClockWatch(Dispatcher owner)
        {
            dispatcher = owner;
            arrive = Arrive;
            lastRendering = begin = Stopwatch.GetTimestamp();
            System.Windows.Media.CompositionTarget.Rendering += Frame;
            thread = new Thread(Run) { IsBackground = true, Name = "Startup clock witness" };
            thread.Start();
        }

        void Frame(object? sender, EventArgs e)
        {
            long next = Stopwatch.GetTimestamp();
            Observe(1, ref renderingMax, lastRendering, next);
            lastRendering = next;
        }

        void Arrive()
        {
            long t = Stopwatch.GetTimestamp();
            long from = Interlocked.Exchange(ref pending, 0);
            if (from != 0)
            {
                inputCount++;
                Observe(2, ref inputMax, from, t);
            }
        }

        void Run()
        {
            long previous = Stopwatch.GetTimestamp();
            while (!finished.WaitOne(17))
            {
                long now = Stopwatch.GetTimestamp();
                Observe(3, ref timerMax, previous, now);
                previous = now;
                count++;
                if (Interlocked.CompareExchange(ref pending, now, 0) == 0)
                    _ = dispatcher.InvokeAsync(arrive, DispatcherPriority.Input);
            }
        }

        void Observe(int kind, ref double max, long start, long end)
        {
            double elapsed = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
            max = Math.Max(max, elapsed);
            if (elapsed <= 50) return;
            lock (sync)
            {
                longCounts[kind - 1]++;
                if (slow.Count < 256)
                    slow.Add([kind, start, end, GC.GetTotalPauseDuration().Ticks,
                        ThreadPool.PendingWorkItemCount, ThreadPool.ThreadCount]);
            }
        }

        public async Task CheckAsync()
        {
            long at = Stopwatch.GetTimestamp();
            long tick = await Task.Delay(17).ContinueWith(static _ => Stopwatch.GetTimestamp(),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            long ui = Stopwatch.GetTimestamp();
            Observe(4, ref poolMax, at, tick);
            Observe(5, ref postMax, tick, ui);
            samples++;
        }

        bool stopped;
        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            System.Windows.Media.CompositionTarget.Rendering -= Frame;
            finished.Set();
            thread.Join();
            Interlocked.Exchange(ref pending, 0);
            finished.Dispose();
        }

        public void Report(int serial)
        {
            Dispose();
            Require(samples > 0 && count > 0 && inputCount > 0, "clock witness did not run");
            Log(new { test="clock", serial, begin, end=Stopwatch.GetTimestamp(), samples, count,
                inputCount, timerMax, inputMax, renderingMax, poolMax, postMax,
                longCounts, pauseOrigin, pauseEnd = GC.GetTotalPauseDuration().Ticks, slow });
        }
    }

    readonly record struct Layout(int Seconds, int Tracks, int Density);

    public static async Task Run(int round, MainWindow w, DesktopSessionController s)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        string group = Environment.GetEnvironmentVariable("MIDORA_VI_STARTUP")!;
        using var page = new Page();
        int strategy = int.Parse(Environment.GetEnvironmentVariable("MIDORA_VI_STRATEGY") ?? "1");
        page.Set(4, strategy);
        string preparation = Environment.GetEnvironmentVariable("MIDORA_VI_PREPARE") ?? "A";
        if (group == "landing" && (preparation is "Original" or "Landing")) page.Set(6, 1);
        // Do not touch any instrumented class before creating the page.
        // The lab app has only a window and isolated prefs at this point.
        Layout[] cases = group switch
        {
            "cross" or "clock" => [new(18,16,1600),new(18,400,16000),new(18,400,1600),new(18,16,16000)],
            "logical" or "silent" or "lead" or "invalid" or "quota" or "ui-pitch" or "auto" or "combined" or "interleave" or "fresh" => [new(4,16,400)],
            "landing" or "previews" or "compete" or "primed" => [new(4,16,400)],
            "quick" or "retention" or "lease" or "output-owner" or "bound-stop" or "idle" => [new(4,16,1600)],
            "preview" or "auditions" or "pitch" or "handoff" or "gestures" or "settings" or "delayed" => [new(4,16,1600)],
            "fault" => [new(18,16,1600), new(18,16,1600)],
            "main" or "barrier" or "seek" or "cancel" or "edit" or "change" => [new(18,16,1600)],
            "long-clock" => [new(600,16,160)],
            "long" => [new(600,16,160)],
            _ => throw new ArgumentException(group)
        };
        if ((round & 1) != 0) Array.Reverse(cases);
        var play = typeof(MainWindow).GetMethod("OnPlayClick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using var ui = Process.GetCurrentProcess();
        int serial = 0;
        foreach (var spec in cases)
        {
            int seconds = spec.Seconds;
            string file = await Task.Run(() => Source.WriteMidi(seconds, spec.Tracks, spec.Density * seconds / 16));
            long opened = Stopwatch.GetTimestamp();
            WarmFixture? fixture = group is "landing" or "previews" or "compete" or "primed" ? new WarmFixture() : null;
            bool custom = group is "logical" or "lead" or "silent" or "combined" or "auto";
            var midi = custom ? LayoutResult(group) : fixture?.Import() ?? await Task.Run(() => MidiProjectImportService.ImportFile(file, "VI"));
            foreach (var r in midi.Project.MidiChannelRoots) r.ChannelMode = MidiChannelMode.Melodic;
            if (group is "preview" or "auditions" or "handoff" or "gestures" or "settings" or "delayed" or "previews" or "compete" or "primed" or "ui-pitch" or "interleave")
                AddLogical(midi.Project, bind: fixture == null);
            await s.AdoptMidiImportAsNewProjectAsync(midi);
            long adopted = Stopwatch.GetTimestamp();
            var context = Field<object>(s, "_context");
            var pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
            var compile = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
            if (await s.TryInitializeAudioWorkerAsync() is { } problem) throw problem;
            if (group == "silent") s.SetTrackMuted(s.Project!.PureMidiTracks[0].Id, true);
            await compile.EnsureCurrentCompilationAsync();
            var device = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
            var child = Worker(device);
            long compiled = Stopwatch.GetTimestamp();
            if (group != "fresh") await Task.Delay(650);
            using var warm = fixture == null ? null : new Anticipation(compile, fixture, preparation);
            string input = fixture == null && !custom ? Digest(File.ReadAllBytes(file)) : $"in-memory-v1-{compile.LastAttempt.Fingerprint:X}";
            Log(new { test = "adopted", opened, adopted, compiled, input, spec, pid = ui.Id, worker = child.Id, initialization = page.Rows(0).Where(x => x[3] == 1 && (x[2] == ui.Id || x[2] == child.Id)) });

            async Task Play(string name, long from, int limitMs = 0, int wait = 0)
            {
                SessionId = $"startup-{round}-{++serial}";
                // Observe a single continuous slice. Expiry/Free may run while we
                // are taking process snapshots, logging, or positioning the cursor.
                Action<long[][]>? logIdle = null;
                long start = -1;
                if (wait > 0)
                {
                    start = page.Count;
                    long now = Stopwatch.GetTimestamp();
                    var beforeIdle = Snapshot.Of(child);
                    await Task.Delay(wait);
                    long idleEnd = Stopwatch.GetTimestamp();
                    var usage = Snapshot.Of(child).Minus(beforeIdle);
                    logIdle = idleMarks => Log(new { test = "idle", wait, serial, now, end = idleEnd, usage, marks = idleMarks });
                }
                if (s.CurrentTick != from) await s.SetPlaybackCursorAsync(from);
                Require(s.CanPlayback && s.PlaybackState == PlaybackState.Stopped, "start unavailable");
                if (start < 0) start = page.Count;
                page.Set(1, serial);
                var before = Snapshot.Of(ui);
                var audioBefore = Snapshot.Of(child);
                var revision = s.Document!.PublicationRevision;
                var eventArgs = new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, w);
                long posted = Stopwatch.GetTimestamp(), input = 0, move = 0, returned = 0;
                void Render(object? o, EventArgs e)
                {
                    if (move == 0 && s.IsPlaybackActive && s.CurrentTick > from) move = Stopwatch.GetTimestamp();
                }
                System.Windows.Media.CompositionTarget.Rendering += Render;
                bool held = group is "barrier" or "cancel" or "fault";
                Task? injected = null;
                if (held) page.Set(3, 12000);
                var pending = w.Dispatcher.InvokeAsync(() =>
                {
                    if (group == "fault") injected = s.StartPlaybackAsync();
                    else play.Invoke(w, [w, eventArgs]);
                    returned = Stopwatch.GetTimestamp();
                    _ = w.Dispatcher.InvokeAsync(() => { input = Stopwatch.GetTimestamp(); }, DispatcherPriority.Input);
                }, DispatcherPriority.Input);
                await pending;
                if (name == "bound-cancel")
                {
                    double deadline = Now + 10000;
                    while (!page.Has(start, 153))
                    {
                        Require(Now < deadline, "worker did not reach the bound reservation");
                        await Task.Delay(2);
                    }
                    long trigger = Stopwatch.GetTimestamp();
                    await s.StopPlaybackAsync();
                    System.Windows.Media.CompositionTarget.Rendering -= Render;
                    var cancellation = page.Rows(start);
                    Log(new { test = "interruption", name, serial, trigger, cancellation, editable = s.CanEditProject });
                    Require(!s.IsPlaybackActive && s.CanEditProject && s.PlaybackFailure == null &&
                        page.Has(start, 154) && !page.Has(start, 37) && !page.Has(start, 40), "Stop after binding");
                    return;
                }
                if (held)
                {
                    // Hold after the first 250 ms have actually been published, not
                    // after issuing demand. Do not infer readiness from a delay.
                    Require(device.ActualSampleRate == 48000, "injection requires 48 kHz");
                    double until = Now + 10000;
                    while (!page.Has(start, 34) && !page.Has(start, 55))
                    {
                        Require(Now < until, "did not reach PCM prefill");
                        await Task.Delay(2);
                    }
                    Require(page.Has(start, 25), "expected initial publication");
                    long trigger = Stopwatch.GetTimestamp();
                    if (page.Has(start, 55))
                        Require(!page.Has(start, 34) && !page.Has(start, 37) && !page.Has(start, 40),
                            "output before the required event prefix");
                    if (group == "fault")
                    {
                        page.Set(3, -1);
                        Exception? error = null;
                        try { await injected!.WaitAsync(TimeSpan.FromSeconds(12)); }
                        catch (Exception problem) when (problem is not TimeoutException) { error = problem; }
                        finally { page.Set(3, 0); }
                        System.Windows.Media.CompositionTarget.Rendering -= Render;
                        Log(new { test = "interruption", name, serial, trigger, cancellation = page.Rows(start),
                            failure = error?.GetType().Name, editable = s.CanEditProject });
                        Require((error != null || s.PlaybackFailure != null) && !s.IsPlaybackActive && s.CanEditProject
                            && !page.Has(start, 37) && !page.Has(start, 40), "failed producer reached output or leaked");
                        return;
                    }
                    if (group == "cancel")
                    {
                        try { await s.StopPlaybackAsync(); }
                        finally { page.Set(3, 0); }
                        var cancellation = page.Rows(start);
                        Log(new { test = "interruption", name, serial, trigger, cancellation, editable = s.CanEditProject });
                        Require(!s.IsPlaybackActive && s.CanEditProject && !page.Has(start, 40), "early Stop");
                        System.Windows.Media.CompositionTarget.Rendering -= Render;
                        return;
                    }
                    // The old reference passes PCM-only with no mark 55. Wait for
                    // its Start call before lifting the source barrier.
                    if (!page.Has(start, 55))
                        while (!page.Has(start, 37))
                        {
                            Require(Now < until, "reference output start");
                            await Task.Delay(1);
                        }
                    page.Set(3, 96000);
                    while (!page.Has(start, 40))
                    {
                        Require(Now < until, "cannot start with only 2 s");
                        await Task.Delay(2);
                    }
                    if (page.Has(start, 55))
                    {
                        long[][] blocked = page.Rows(start);
                        var committed = blocked.First(x => x[3] == 25 && x[4] >= 96000);
                        Require(committed[4] == 96000 && blocked.First(x => x[3] == 37)[1] >= committed[1] &&
                            !blocked.Any(x => x[3] == 25 && x[4] > 96000), "wrong first event prefix");
                    }
                    page.Set(3, 0);
                }
                double timeout = Now + 35000;
                while (s.PlaybackState is not (PlaybackState.Playing or PlaybackState.Buffering))
                {
                    if (s.PlaybackFailure != null || Now > timeout)
                        throw s.PlaybackFailure ?? new Exception("missing accepted Play");
                    await Task.Delay(4);
                }
                long observed = Stopwatch.GetTimestamp();
                var cache = CacheEvidence.Read(device);
                int hz = device.ActualSampleRate, buffer = device.ActualDeviceBufferFrameCount;
                long total = Field<MidiRenderPlan>(pb, "_activePlanValue").TotalFrameCount;
                var up = Snapshot.Of(ui);
                var wp = Snapshot.Of(child);
                long stop = 0, position = 0;
                double gap = 0, last = Now;
                using var observer = group is "clock" or "long-clock" ? new ClockWatch(w.Dispatcher) : null;
                var q = cache.Producer?.Snapshot;
                while (s.IsPlaybackActive)
                {
                    if (s.PlaybackState is PlaybackState.Playing or PlaybackState.Buffering)
                        q = cache.Producer?.Snapshot;
                    if (limitMs > 0 && device.PositionFrames >= limitMs * hz / 1000L)
                    {
                        stop = Stopwatch.GetTimestamp();
                        position = device.PositionFrames;
                        await s.StopPlaybackAsync();
                        break;
                    }
                    Require(Now < timeout + (seconds + 40) * 1000, "Playback deadline");
                    if (observer == null) await Task.Delay(17);
                    else await observer.CheckAsync();
                    double now = Now; gap = Math.Max(gap, now - last); last = now;
                }
                long end = Stopwatch.GetTimestamp();
                observer?.Report(serial);
                System.Windows.Media.CompositionTarget.Rendering -= Render;
                if (s.PlaybackFailure != null) throw s.PlaybackFailure;
                var marks = page.Rows(start);
                if (logIdle is not null)
                {
                    int split = 0;
                    while (split < marks.Length && marks[split][7] == serial - 1) split++;
                    logIdle(marks[..split]);
                    marks = marks[split..];
                }
                var status = marks.LastOrDefault(x => x[3] == 52);
                Log(new
                {
                    test = "startup", name, serial, spec, from, revision, total, hz, buffer, limitMs, wait, posted, returned, input, observed, move,
                    gap, position, stop, end, cache.Hits, cache.Bound, cache.Span, producer = q,
                    preUi = up.Minus(before), preWorker = wp.Minus(audioBefore),
                    ui = Snapshot.Of(ui).Minus(before), worker = Snapshot.Of(child).Minus(audioBefore),
                    uiPid = ui.Id, workerPid = child.Id, marks
                });
                Require(s.CanEditProject && s.Document.PublicationRevision == revision && total > 0, "task release or mutation");
                Require(status != null && status[4] == 0 && status[5] == 0, "active audio allocation");
                CheckHealth(status![6] == 0, name, $"underruns: {status[6]}");
            }

            async Task Pitch(bool quick = false, int pitch = 60)
            {
                Require(typeof(BassMidiRenderer).Assembly.GetType("Midora.Audio.Bass.PitchAuditionSource") != null &&
                    Field<PlaybackMasterConfiguration>(pb, "_masterConfiguration") == new PlaybackMasterConfiguration(-90, true)
                    && TestBank is null, "P1 requires a protected synthetic low-level pair.");
                SessionId = $"startup-{round}-{++serial}";
                page.Set(1, serial);
                long at = page.Count, down = Stopwatch.GetTimestamp();
                s.BeginPitchAudition(pitch, 80);
                long returned = Stopwatch.GetTimestamp();
                double until = Now + 15000;
                if (!quick)
                    while (!page.Has(at, 62)) { Require(Now < until, "no pitch frames"); await Task.Delay(2); }
                long release = Stopwatch.GetTimestamp();
                s.EndPitchAudition();
                while (!page.Has(at, 63)) { Require(Now < until, "no pitch stop"); await Task.Delay(2); }
                await Task.Delay(30);
                var marks = page.Rows(at);
                var ready = marks.Single(x => x[3] == 61);
                Require(marks.All(x => x[3]!=60 || x[5]==-90) && ready[4]==pitch && ready[5]==80 && ready[6]>0
                    && marks.Count(x=>x[3]==62) <= 1 && s.CanPlayback, "P1 handoff");
                Log(new { test="pitch", serial, pitch, down, returned, release, quick, marks, uiPid=ui.Id, workerPid=child.Id });
            }
            async Task Auditions()
            {
                var def = midi.Project.EventInstruments.Single();
                var voice = def.SubVoices.Single();
                var instrumentWorkspace = s.OpenInstrument(def.Id);
                var keys = new FrameworkElement { DataContext = instrumentWorkspace };
                bool corrected = typeof(Midora.Desktop.Presentation.Controls.PianoKeyEventArgs).GetProperty("Gesture") != null;
                int note = 60, velocity = 80;
                object Input(long ticks)
                {
                    var a = new Midora.Desktop.Presentation.Controls.PianoKeyEventArgs(note, velocity);
                    a.GetType().GetProperty("Gesture")?.SetValue(a, (long)serial);
                    a.GetType().GetProperty("InputTimeTicks")?.SetValue(a, ticks);
                    return a;
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var tasks = (ApplicationTaskCoordinator)context.GetType().GetProperty("Tasks")!.GetValue(context)!;
                string? failure = null;
                var selector = new InstrumentPresetAuditionSession(s, w.Dispatcher, message => failure = message);
                var down = typeof(MainWindow).GetMethod("OnPreviewNotePressed", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var up = typeof(MainWindow).GetMethod("OnPreviewNoteReleased", BindingFlags.NonPublic | BindingFlags.Instance)!;
                if (group == "settings")
                {
                    // WindowLab starts with a synthetic bank in a private ProgramRoot.
                    // Publish a new preference revision without pumping: the key must
                    // be admitted before the worker replacement can yield to input.
                    Require(corrected && TestBank == null && s.CanPreview, "isolated settings exercise");
                    var store = new ApplicationPreferencesStore();
                    foreach (bool cancelEarly in new[] { true, false })
                    {
                        var from = store.Load();
                        var a = from.Preferences;
                        Require(a.Playback.MasterVolumeDecibels == -90 && a.SoundFonts.Count == 1
                            && a.SoundFonts[0].Path == Font(), "settings fixture");
                        var b = a with { AudioCache = a.AudioCache with
                        {
                            MaximumReusableBytes = a.AudioCache.MaximumReusableBytes - 1048576
                        }};
                        Require(s.RequiresAudioWorkerRebuild(b), "settings rebuild not needed");
                        long change = Stopwatch.GetTimestamp();
                        Require(store.Save(b, from).Succeeded, "publish isolated settings");
                        long saved = Stopwatch.GetTimestamp();
                        using var outgoing = Process.GetProcessById(child.Id);
                        SessionId = $"startup-{round}-{++serial}";
                        page.Set(1, serial);
                        long at = page.Count;
                        long pressed = Stopwatch.GetTimestamp();
                        down.Invoke(w, [keys, Input(15000000L)]);
                        long accepted = Stopwatch.GetTimestamp();
                        Require(s.IsForegroundTaskRunning && !page.Has(at,40), "did not suspend for shared settings");
                        var releasedKey = Input(15500000L);
                        releasedKey.GetType().GetProperty("Cancelled")!.SetValue(releasedKey, cancelEarly);
                        long released = Stopwatch.GetTimestamp();
                        up.Invoke(w,[keys,releasedKey]);
                        up.Invoke(w,[keys,releasedKey]);
                        double deadline = Now + 25000;
                        while (s.IsForegroundTaskRunning || s.IsPlaybackActive || !s.CanEditProject
                            || !outgoing.HasExited || (!cancelEarly && !page.Has(at,47)))
                        {
                            Require(Now < deadline && s.PlaybackFailure == null, "settings preview handoff");
                            await Task.Delay(5);
                        }
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
                        device = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
                        child = Worker(device);
                        Require(outgoing.HasExited && child.Id != outgoing.Id && !s.RequiresAudioWorkerRebuild(b)
                            && s.CanPreview && !s.IsPlaybackActive, "settings orphan");
                        var marks = page.Rows(at);
                        int expected = cancelEarly ? 0 : 1;
                        Log(new { test="gesture", action=cancelEarly ? "prefs-cancel" : "prefs-key", serial,
                            success = !cancelEarly, pressed, accepted, released, change, saved,
                            replaced=outgoing.Id, closed=outgoing.HasExited,
                            gate=pb.LastHeldPreviewGateEndReport, end=Stopwatch.GetTimestamp(),
                            marks, uiPid=ui.Id, workerPid=child.Id });
                        Require(marks.Count(x=>x[3]==40)==expected && marks.Count(x=>x[3]==47)==expected
                            && marks.Count(x=>x[3]==29)==expected && (cancelEarly ||
                                pb.LastHeldPreviewGateEndReport?.FinalGateLengthTicks == 100),
                            "lost or repeated handoff");
                    }
                    await selector.CloseAsync();
                    return;
                }
                if (group == "gestures")
                {
                    Require(corrected, "Requires the corrected gesture contract.");
                    var cancel = typeof(MainWindow).GetMethod("PrepareForModalSurfaceAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var lost = typeof(MainWindow).GetMethod("OnWindowDeactivated", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    foreach (string action in new[] { "key-capture", "key-focus", "key-modal", "key-tab",
                        "key-stop", "key-swap", "key-tail", "after-cancel", "auto-replace", "selector-stop", "selector-close" })
                    {
                        SessionId = $"startup-{round}-{++serial}";
                        page.Set(1, serial);
                        long at = page.Count;
                        long pressed = Stopwatch.GetTimestamp(), released = 0, accepted = 0;
                        async Task Until(Func<bool> ok)
                        {
                            double until = Now + 12000;
                            while (!ok())
                            {
                                Require(Now < until && failure == null && s.PlaybackFailure == null,
                                    action + " wait:" + s.PlaybackState + " " + (s.PlaybackFailure?.Message ?? failure));
                                await Task.Delay(4);
                            }
                        }
                        void Key(bool press, int number, bool cancelled = false)
                        {
                            var e = Input(12000000L + number * 1000000L + (press ? 0 : 250000));
                            e.GetType().GetProperty("Gesture")!.SetValue(e, (long)number);
                            e.GetType().GetProperty("Cancelled")!.SetValue(e, cancelled);
                            (press ? down : up).Invoke(w, [keys, e]);
                        }
                        bool swapped = action is "key-swap" or "key-tail";
                        bool success = swapped || action is "after-cancel" or "auto-replace";
                        if (action.StartsWith("key-") || action == "after-cancel")
                        {
                            Key(true, 1);
                            Require(s.IsInstrumentKeyboardPreview, action + " admission");
                            accepted = Stopwatch.GetTimestamp();
                            if (swapped)
                            {
                                await Until(() => page.Has(at,40) && s.PlaybackState == PlaybackState.Playing);
                                if (action == "key-tail")
                                {
                                    Key(false, 1);
                                    await Until(() => page.Has(at,47));
                                }
                                Key(true, 2);
                                Require(s.PlaybackState == PlaybackState.Stopping, "outgoing owner");
                                Key(true, 3); Key(false, 3); Key(false, 1);
                                released = Stopwatch.GetTimestamp();
                                Key(false, 2); Key(false, 2);
                            }
                            else
                            {
                                released = Stopwatch.GetTimestamp();
                                switch (action)
                                {
                                    case "key-focus": lost.Invoke(w,[w, EventArgs.Empty]); break;
                                    case "key-modal": Require(await (Task<bool>)cancel.Invoke(w,null)!, action); break;
                                    case "key-capture": Key(false, 1, true); break;
                                    case "key-stop": await s.StopPlaybackAsync(); break;
                                    case "key-tab": s.OpenArrangement(); break;
                                }
                                Key(false, 1);
                            }
                        }
                        else
                        {
                            selector.Play(new(0,0,0,60,80,200), action == "selector-stop");
                            if (action == "auto-replace")
                            {
                                selector.Play(new(0,0,0,60,80,200), true);
                                selector.Release();
                            }
                            else if (action == "selector-stop") await selector.StopAsync();
                            else await selector.CloseAsync();
                        }
                        if (success) await Until(() => page.Has(at,47)
                            && page.Rows(at).Count(m=>m[3]==40) == (swapped ? 2 : 1));
                        await Until(() => !s.IsPlaybackActive && s.CanEditProject);
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        await Task.Delay(100);
                        var marks = page.Rows(at);
                        Log(new { test="gesture", action, serial, success, pressed, accepted, released,
                            gate = success ? pb.LastHeldPreviewGateEndReport : null,
                            end = Stopwatch.GetTimestamp(), marks, uiPid=ui.Id, workerPid=child.Id });
                        Require(!s.IsPlaybackActive && !s.IsInstrumentKeyboardPreview && s.CanEditProject && failure is null,
                            action + " leaked owner");
                        Require(marks.Count(x=>x[3]==40)==(swapped ? 2 : success ? 1 : 0), action + " wrong number of starts");
                        Require(marks.Count(x=>x[3]==47)==(action == "key-tail" ? 2 : success ? 1 : 0), action + " lost gate end");
                        if (swapped || action == "after-cancel") Require(pb.LastHeldPreviewGateEndReport?.FinalGateLengthTicks == 50, action);
                        if (action == "key-tab")
                        {
                            s.OpenInstrument(def.Id);
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        }
                    }
                    return;
                }
                string[] order = group == "interleave" ? ["P2-short", "P3", "P4-short"] :
                    // Matched normal keys only. A lost short press is a separate
                    // correctness observation, never zero ms in a pair.
                    group == "auditions" ? ["P2", "P2-again", "P2-sub", "P3", "P3-sub", "P3-segment", "P4-auto", "P4-key"] :
                    group == "compete" ? ["P2-stable", "P2-racing", "P2-replaced"] :
                    group == "primed" ? ["P2-short", "P2-stable", "P2-racing", "P2-replaced"] :
                    group == "previews" ? ["P2-short", "P2-brief", "P2-closed", "P2-again", "P2-high", "P2-miss", "P2-sub", "P2-renew"] :
                group == "delayed" ? ["P2-short", "P3", "P4-short"] : ["P2-short", "P2", "P2-again", "P2-sub", "P3", "P3-sub", "P3-segment", "P4-auto", "P4-key", "P4-short"];
                foreach (string name in order)
                {
                    if (group == "delayed")
                    {
                        int interval = name == "P3" ? 120000 : name == "P2-short" ? 30000 : 2000;
                        var sample = Snapshot.Of(child);
                        long idle = page.Count;
                        await Task.Delay(interval);
                        Log(new { test = "handoffIdle", name, interval, usage = Snapshot.Of(child).Minus(sample), marks = page.Rows(idle) });
                    }
                    SessionId = $"startup-{round}-{++serial}";
                    long start = page.Count;
                    page.Set(1, serial);
                    if (name.StartsWith("P2"))
                        instrumentWorkspace.PreviewModeIndex = name == "P2-sub" ? (int)InstrumentPreviewMode.SelectedSubVoice : 0;
                    bool selectedVoice = instrumentWorkspace.PreviewMode == InstrumentPreviewMode.SelectedSubVoice;
                    if (name.StartsWith("P2"))
                        Require(selectedVoice == (name == "P2-sub") && (!selectedVoice || instrumentWorkspace.ActiveSubVoiceId == voice.Id),
                            "keyboard full/selected target mismatch");
                    Anticipation.Job? job = null;
                    Anticipation.Job? landing = null;
                    if ((group is "compete" or "primed") && name != "P2-short")
                    {
                        long mark = Stopwatch.GetTimestamp();
                        int ms = name switch { "P2-stable" => 350, "P2-racing" => 83, _ => 20 };
                        if (preparation is "Both" or "Landing")
                            landing = warm!.Offer(s.CurrentTick);
                        await Task.Delay(Math.Max(0, ms - (int)Stopwatch.GetElapsedTime(mark).TotalMilliseconds));
                        if (preparation is "Both" or "PW2")
                            job = warm!.Offer(0, key: new(def.Id, null, 60, 80, Tempo: 120m, CursorTick: s.CurrentTick));
                        if (name != "P2-racing")
                            await Task.Delay(Math.Max(0, ms + 350 - (int)Stopwatch.GetElapsedTime(mark).TotalMilliseconds));
                        warm!.Foreground();
                    }
                    if (group == "previews")
                    {
                        note = name == "P2-high" ? 127 : 60;
                        velocity = name == "P2-miss" ? 79 : 80;
                        int delay = name switch { "P2-short" => 0, "P2-brief" => 90, _ => 350 };
                        long intent = Stopwatch.GetTimestamp();
                        job = warm!.Offer(0, key: new(def.Id, name == "P2-sub" ? voice.Id : null, 60, 80,
                            Tempo: 120m, CursorTick: s.CurrentTick));
                        if (name == "P2-closed") warm.Clear();
                        if (delay > 0) await Task.Delay(Math.Max(0, delay - (int)Stopwatch.GetElapsedTime(intent).TotalMilliseconds));
                        warm.Foreground();
                    }
                    const long beginInput = 100_000_000;
                    var args = Input(beginInput);
                    long pressed = Stopwatch.GetTimestamp();
                    long input = 0;
                    _ = w.Dispatcher.InvokeAsync(() => { input = Stopwatch.GetTimestamp(); }, DispatcherPriority.Input);
                    bool shortKey = name.EndsWith("short");
                    if (name.StartsWith("P2")) down.Invoke(w, [keys, args]);
                    if (name is "P3" or "P3-sub") tasks.StartEventInstrumentPreview(new(def.Id, name == "P3" ? null : voice.Id, 60, 80, 400));
                    if (name == "P3-segment") tasks.StartSegmentPreview(midi.Project.Tracks.Single().Id, midi.Project.Tracks.Single().Segments.Single().Id);
                    if (name.StartsWith("P4")) selector.Play(new(0,0,0,60,80,200), name != "P4-auto");
                    long returned = Stopwatch.GetTimestamp();
                    double timeout = Now + 20000;
                    if (!shortKey)
                        while (!page.Has(start, 40)) { Require(Now < timeout && failure == null, failure ?? "no preview: " + name); await Task.Delay(4); }
                    long released = 0;
                    if (name.StartsWith("P2") || name is "P4-key" or "P4-short")
                    {
                        if (!shortKey) await Task.Delay(name == "P2-renew" ? 5400 : 180);
                        else if (corrected) await Task.Delay(50);
                        released = Stopwatch.GetTimestamp();
                        if (name.StartsWith("P4")) selector.Release();
                        else up.Invoke(w, [keys, Input(beginInput + (name == "P2-renew" ? 54_000_000L : shortKey ? 500_000L : 5_000_000L))]);
                    }
                    if (shortKey && !corrected) await Task.Delay(1000);
                    if (corrected && shortKey)
                        while (!page.Has(start, 40)) { Require(Now < timeout && failure == null, failure ?? "missing short gesture: " + name); await Task.Delay(4); }
                    while (s.IsPlaybackActive)
                    {
                        if (Now > timeout) throw new InvalidOperationException("did not stop " + name);
                        await Task.Delay(10);
                    }
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    var marks = page.Rows(start);
                    var status = marks.LastOrDefault(x => x[3] == 52);
                    Log(new { test = "audition", name, serial, keyboardSub = name.StartsWith("P2") && selectedVoice, pressed, returned, input, released, end = Stopwatch.GetTimestamp(),
                        gate = released == 0 ? null : pb.LastHeldPreviewGateEndReport, marks, failure,
                        uiPid = ui.Id, workerPid = child.Id });
                    Require(failure == null && !s.IsPlaybackActive, "preview failed " + name);
                    if (group == "previews")
                    {
                        warm!.Report(name, job);
                        if (name is "P2-short" or "P2-miss" or "P2-closed") Require(job?.Used != true, "late hit");
                        warm.Clear();
                    }
                    if (group == "delayed")
                        Require(marks.Any(x=>x[3]==57) == (strategy == 13 || (strategy == 12 && name == "P4-short")),
                            "unexpected delayed handoff " + name);
                    if (corrected)
                    {
                        Require(status != null && marks.Count(x=>x[3]==40)==1 && marks.Count(x=>x[3]==29)==1,
                            "missing or duplicate audition " + name);
                        if (released != 0)
                        {
                            int changes = name == "P2-renew" ? 2 : 1;
                            Require(marks.Count(x=>x[3]==47)==changes && marks.Count(x=>x[3]==48)<=changes, "gate not released: " + name);
                            if (name.StartsWith("P2"))
                                Require(pb.LastHeldPreviewGateEndReport?.FinalGateLengthTicks == (name == "P2-renew" ? 10800L : shortKey ? 100L : 1000L), "wrong input length " + name);
                        }
                    }
                    if (status != null)
                        CheckHealth(status[4] == 0 && status[5] == 0 && status[6] == 0, name, "active audio allocation or underrun");
                    if ((group is "compete" or "primed") && name != "P2-short")
                    {
                        warm!.Report(name, job);
                        long position = name switch { "P2-stable" => 1000, "P2-racing" => 2500, _ => 3500 };
                        warm.Foreground();
                        await Play("resume-" + name, position, 300);
                        warm.Report("resume-" + name, landing);
                        Require(job == null || landing?.Used != true, "superseded landing retained");
                        warm.Clear();
                        if (name != "P2-replaced")
                            await s.SetPlaybackCursorAsync(name == "P2-stable" ? 2500 : 3500);
                    }
                    if (group == "interleave")
                        await ReturnAfter(name, pressed);
                }
                await selector.CloseAsync();
            }
            // The held preset path includes 4,000 ticks / 2,000 ms of release.
            // This is a stimulus interval, not a startup deadline. Use the
            // same schedule for every return and both no-preview controls.
            const int pairingInterval = 3500;
            async Task ReturnAfter(string name, long first)
            {
                double spent = Stopwatch.GetElapsedTime(first).TotalMilliseconds;
                Require(spent < pairingInterval, name + " exceeds the pairing interval");
                await Task.Delay(pairingInterval - (int)spent);
                await Play("return-" + name, 0, 250);
            }
            if (group is "compete" or "primed")
            {
                await s.SetPlaybackCursorAsync(1000);
                await Auditions();
            }
            else if (group == "interleave")
            {
                await Play("initial", 0);
                await Play("control", 0, 250, pairingInterval);
                long t = Stopwatch.GetTimestamp();
                await Pitch();
                await ReturnAfter("P1", t);
                await Auditions();
                await Play("end", 0, 250, pairingInterval);
            }
            else if (group is "handoff" or "delayed")
            {
                await Play("initial", 0);
                await Play("main", 0, 300);
                await Auditions();
                await Play("back", 0, 300, group == "delayed" ? 5300 : 0);
                await Pitch();
                await Play("from-pitch", 0, 300);
            }
            else if (group is "preview" or "auditions" or "gestures" or "settings" or "previews")
            {
                await Auditions();
                await Play("return", 0, 500);
            }
            else if (group == "pitch")
            {
                await Play("prior", 0, 300);
                long at = page.Count;
                await Pitch();
                await Pitch();
                await Pitch(true, 64);
                await Pitch(false, 66);
                await Task.Delay(1000);
                await Play("return", 0, 350);
                await Pitch(false, 68);
                await Play("return-again", 0, 350);
                var exits = page.Rows(at).Where(x => x[3] == 64).ToArray();
                Require(exits.Length == 2 && exits.All(x => x[4] == 0 && x[5] == 0 && x[6] > 0), "pitch ownership or callback");
            }
            else if (group == "output-owner")
            {
                Require(strategy == 12 && TestBank == null, "isolated DX2 fixture");
                foreach (var transition in new[] { "reset", "settings", "close" })
                {
                    await Play("before-" + transition, 0, 300);
                    using var outgoing = Process.GetProcessById(child.Id);
                    long at = page.Count;
                    if (transition == "close")
                        await s.CloseProjectAsync();
                    else
                    {
                        if (transition == "reset")
                        {
                            await s.ResetPlaybackEngineAsync();
                            if (await s.TryInitializeAudioWorkerAsync() is { } error) throw error;
                        }
                        else
                        {
                            var store = new ApplicationPreferencesStore();
                            var current = store.Load();
                            var a = current.Preferences;
                            Require(a.Playback.MasterVolumeDecibels == -90 && a.SoundFonts.Count == 1
                                && a.SoundFonts[0].Path == Font(), "private program root");
                            var b = a with { AudioCache = a.AudioCache with
                            {
                                MaximumReusableBytes = a.AudioCache.MaximumReusableBytes - 1048576
                            }};
                            Require(s.RequiresAudioWorkerRebuild(b) && store.Save(b, current).Succeeded, "isolated change");
                            await s.ApplyApplicationPreferencesAsync(b);
                        }
                        pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
                        device = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
                        child = Worker(device);
                        Require(s.CanEditProject && !s.IsPlaybackActive && child.Id != outgoing.Id, "no replacement");
                    }
                    var marks = page.Rows(at);
                    Log(new { test = "retired", transition, serial, closed = outgoing.HasExited,
                        prior = outgoing.Id, next = transition == "close" ? 0 : child.Id, marks });
                    Require(outgoing.HasExited && marks.Count(x => x[3] == 150 && x[2] == outgoing.Id && x[5] == 0) == 1,
                        "worker retained an output or could not confirm its release");
                }
                continue; // closed as part of the last transition
            }
            else if (group == "bound-stop")
            {
                await Play("before-cancel", 0, 300);
                page.Set(5, 4);
                try { await Play("bound-cancel", 0); }
                finally { page.Set(5, 0); }
                await Play("after-cancel", 0, 300);
            }
            else if (group == "lease")
            {
                page.Set(5, 3);
                try { await Play("slow-cleanup", 0, 250); }
                finally { page.Set(5, 0); }
                await Play("after-cleanup", 0, 300);
                // The old deadline falls inside the next active task.
                await Play("cross-deadline", 0, 1600, 3900);
                await Play("replay", 0, 300);
                await Play("race", 0, 300, 4960);
                await Play("after-race", 0, 300);
            }
            else if (group is "retention" or "idle")
            {
                await Play("first", 0);
                await Play("after-tail", 0, 300);
                await Play("after-stop", 0, 300);
                foreach (int ms in group == "idle" ? new[] { 30000,120000 } : new[] { 200,2000,4600,5000,5300 })
                {
                    long startIdle = page.Count;
                    await Play("wait-" + ms, 0, 300, ms);
                    var ev = page.Rows(startIdle);
                    Log(new { test="reuse", ms, strategy,
                        interval=ev.Where(x=>x[3] is 56 or 57 or 58 or 46 or 43 or 35 or 36).ToArray() });
                    if (strategy is 2 or 12 && ms >= 5300)
                        Require(ev.Any(x=>x[3]==58 && x[4]==1) && !ev.Any(x=>x[3]==57), "short lease did not expire");
                    if (strategy is 3 or 13 || strategy is 2 or 12 && ms <= 2000)
                        Require(ev.Any(x=>x[3]==57), "expected parked output");
                }
                page.Set(5,1);
                await Play("invalidated", 0, 300);
                page.Set(5,0);
                await Play("restored", 0, 300);
            }
            else if (group is "barrier" or "cancel" or "fault")
            {
                await Play(group, 0, 500);
                if (group == "cancel") { group = "quick"; await Play("after-stop", 0, 500); }
                if (group == "fault") group = "quick";
            }
            else if (group == "change")
            {
                var seg = s.Project!.PureMidiTracks[0].Segments[0];
                var ids = seg.Notes.Take(1000).Select(n => n.Id).ToArray();
                Require(ids.Length == 1000, "expected a dense direct track");
                await Play("fill", 0);
                foreach (string op in new[] { "cc", "batch" })
                {
                    for (int i = 0; i < 2; i++)
                    {
                        var command = op == "cc"
                            ? ProjectDomainEditCommands.CreateDirectMidiChannelEvent(seg.Id, 1, DirectMidiChannelEventKind.ControlChange, 11, 85)
                            : ProjectDomainEditCommands.MoveDirectMidiNotes(seg.Id, ids, 1, 0);
                        long t = Stopwatch.GetTimestamp();
                        s.Execute(command);
                        long accepted = Stopwatch.GetTimestamp();
                        if (i == 1) await compile.EnsureCurrentCompilationAsync();
                        Log(new { test = "edit", op, t, accepted, ready = Stopwatch.GetTimestamp(), i });
                        await Play(op + (i == 0 ? "-immediate" : "-ready"), 0, 400);
                        s.Undo();
                        await Play(op + "-undo" + i, 0, 400);
                    }
                }
                // Keep start and actual device constant. The project end is exclusive.
                s.Execute(s.Project.Conductor.EndMarker is null
                    ? ProjectDomainEditCommands.CreateProjectEndMarker(20000)
                    : ProjectDomainEditCommands.UpdateProjectEndMarker(20000));
                await Play("short", 18000);
                s.Execute(ProjectDomainEditCommands.UpdateProjectEndMarker(22000));
                await Play("longer", 18000);
                s.Undo();
                await Play("restored", 18000);
            }
            else if (group == "edit")
            {
                var seg = s.Project!.PureMidiTracks[0].Segments[0];
                for (int i = 0; i < 2; i++)
                {
                    var command = ProjectDomainEditCommands.CreateDirectMidiNote(seg.Id, 1, 80, 56, 50);
                    long t = Stopwatch.GetTimestamp();
                    s.Execute(command);
                    long accepted = Stopwatch.GetTimestamp();
                    if (i == 1) await compile.EnsureCurrentCompilationAsync();
                    Log(new { test = "edit", t, accepted, ready = Stopwatch.GetTimestamp(), i });
                    await Play(i == 0 ? "immediate" : "ready", 0, 400);
                    s.Undo();
                    await Play("undo" + i, 0, 400);
                }
            }
            else if (group == "seek")
            {
                await Play("middle", 18000, 500);
                await Play("again", 18000, 500);
                await Play("other", 28000, 500);
                await Play("tail", 35200);
            }
            else if (group == "landing")
            {
                foreach (var (name, tick, delay) in new (string, long, int)[] {
                    ("immediate", 180, 0), ("brief", 780, 90), ("stable", 1500, 350),
                    ("moved", 3000, 350), ("rapid", 3500, 350), ("later", 5000, 350) })
                {
                    await s.SetPlaybackCursorAsync(tick);
                    long intent = Stopwatch.GetTimestamp();
                    if (name == "rapid")
                    {
                        for (int i = 0; i < 8; ++i) warm!.Offer(tick - 9 + i);
                    }
                    var job = warm!.Offer(name == "moved" ? tick - 1 : tick);
                    if (delay > 0) await Task.Delay(Math.Max(0, delay - (int)Stopwatch.GetElapsedTime(intent).TotalMilliseconds));
                    warm.Foreground();
                    await Play(name, tick, 275);
                    warm.Report(name, job);
                    Require((name != "moved" && name != "immediate") || job?.Used != true, "stale preparation");
                    warm.Clear();
                }
            }
            else if (group == "ui-pitch")
            {
                await KeyboardInputs(page, w, s, ui.Id, child.Id, () => ++serial);
                await Play("after-ui", 0, 350);
            }
            else if (group is "lead" or "silent" or "logical" or "combined" or "auto")
            {
                await Play("initial", 0);
                await Play("again", 0, 400);
                if (group == "combined")
                {
                    await Play("before", 2249, 300);
                    await Play("at", 2250, 300);
                    await Play("after", 2251, 300);
                    s.SetTrackMuted(s.Project!.PureMidiTracks[0].Id, true);
                    await Play("monitor", 2250, 300);
                    s.ResetAllTrackMonitoringStates();
                }
            }
            else if (group == "fresh")
            {
                await Play("opened", 0, 300);
                await Play("replay", 0, 300);
            }
            else if (group == "quota")
            {
                compile.ConfigureAudioCache(Cache, 0, () => 0);
                await Play("disabled", 0);
                await Play("disabled2", 0);
                Require(compile.AudioCacheSnapshot?.MaximumReusableBytes == 0, "unexpected quota");
                compile.ConfigureAudioCache(Cache, 1L << 30, () => 1L << 30);
                await Play("fill", 0);
                var seg = s.Project!.PureMidiTracks[0].Segments[0];
                s.Execute(ProjectDomainEditCommands.CreateDirectMidiNote(seg.Id, 1, 80, 56, 50));
                await Play("partial", 0);
                await Play("full", 0, 350);
                s.Undo();
                await Play("undo", 0, 350);
            }
            else if (group == "invalid")
            {
                await Play("before", 0, 300);
                page.Set(1, ++serial);
                long at = page.Count;
                page.Set(5,2);
                long trigger = Stopwatch.GetTimestamp();
                Exception? mismatch = null;
                try { await s.StartPlaybackAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
                catch (Exception e) when (e is not TimeoutException) { mismatch = e; }
                finally { page.Set(5,0); }
                var marks = page.Rows(at);
                Log(new { test="interruption", name="invalid", serial, trigger, editable=s.CanEditProject, cancellation=marks,
                    failure=mismatch?.GetType().Name });
                Require((mismatch != null || s.PlaybackFailure != null) && s.CanEditProject &&
                    marks.Any(x=>x[3]==34) && !marks.Any(x=>x[3] is 37 or 40), "adopted format mismatch");
            }
            else if (group is "long-clock" or "quick" or "main" or "cross" or "clock" or "long")
            {
                await Play("cold", 0);
                await Play("hot", 0, group is "long" or "long-clock" ? 2000 : 0);
                if (group is "main")
                {
                    await Play("manual", 0, 500);
                    await Play("replay", 0, 500);
                }
            }
            else throw new ArgumentException(group);
            await s.CloseProjectAsync();
        }
    }

    public static unsafe void Offline()
    {
        Libraries.Load(false);
        string? legacy = Environment.GetEnvironmentVariable("MIDORA_VI_LEGACY");
        if (!string.IsNullOrEmpty(legacy))
        {
            Require(TestBank == null, "Use only the synthetic bank for P1.");
            // Managed output of the matched AOT build, invoking the original
            // source directly. Never open WASAPI or call Begin/EnsureOutput.
            var type = Assembly.LoadFrom(legacy).GetType("Midora.Audio.Bass.Worker.Program+PersistentPitchAudition", true)!;
            var lib = typeof(BassMidiRenderer).Assembly.GetType("Midora.Audio.Bass.PersistentBassMidiSoundFont", true)!;
            using var bank = (IDisposable)Activator.CreateInstance(lib, new object[] { Fonts() })!;
            foreach (int hz in new[] { 44100, 48000 })
            {
                using var pitch = (IDisposable)Activator.CreateInstance(type, bank)!;
                type.GetMethod("CreateStream", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pitch, [hz]);
                uint stream = Field<uint>(pitch, "_streamHandle");
                float voices;
                Require(Bass.ChannelGetAttribute(stream, Midi.BASS_ATTRIB_MIDI_VOICES, &voices) != 0, "voices");
                var source = Field<IAudioRenderSource>(pitch, "_source");
                var send = type.GetMethod("Submit", BindingFlags.Instance | BindingFlags.NonPublic)!;
                send.Invoke(pitch, [Midi.MIDI_EVENT_NOTE, (uint)(60 | (100 << 8)), "offline"]);
                float[] raw = new float[9600];
                fixed (float* dst = raw) Require(source.PullFrames(dst, 4800).FrameCount == 4800, "pitch pull");
                float peak = raw.Max(Math.Abs);
                Require(peak > 0 && float.IsFinite(peak), "P1 offline content");
                Log(new { test = "legacy-pitch", hz, peak, voices, expectedMinus90 = peak * Math.Pow(10, -4.5),
                    output = Digest(MemoryMarshal.AsBytes(raw.AsSpan()).ToArray()),
                    inputs = type.GetMethod("Begin")!.GetParameters().Select(p => p.Name) });
            }
        }
        else if (TestBank is null)
        {
            var lib = typeof(BassMidiRenderer).Assembly;
            if (lib.GetType("Midora.Audio.Bass.PitchAuditionSource") is { } type)
            {
                var fonts = lib.GetType("Midora.Audio.Bass.PersistentBassMidiSoundFont", true)!;
                using var bank = (IDisposable)Activator.CreateInstance(fonts, new object[] { Fonts() })!;
                foreach (int hz in new[] { 44100, 48000 })
                {
                    using var pitch = (IDisposable)Activator.CreateInstance(type,
                        BindingFlags.NonPublic | BindingFlags.Instance, null,
                        [bank, hz, 2400, 100, 37, new AudioMasterSettings(-90, AudioMasterSettings.LimiterCeilingV2,
                            AudioMasterSettings.LimiterReleaseMillisecondsV2)], null)!;
                    var src = (IAudioRenderSource)pitch;
                    uint stream = Field<uint>(pitch, "_stream");
                    float voices;
                    Require(Bass.ChannelGetAttribute(stream, Midi.BASS_ATTRIB_MIDI_VOICES, &voices) != 0 && voices == 37, "voices");
                    float[] samples = new float[hz / 10];
                    foreach (int key in new[]{ 60, 64, 66, 68 })
                    {
                        type.GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pitch, [key,100]);
                        fixed (float* dst = samples) Require(src.PullFrames(dst, samples.Length/2).FrameCount == samples.Length/2, "pull");
                        float peak = samples.Max(Math.Abs);
                        Require(peak > 0 && peak < .0001f, "P1 startup level: " + peak);
                        Log(new { test = "protected-pitch", hz, key, peak, voices });
                    }
                }
            }
        }
        foreach (int density in new[] { 1600, 16000 })
        {
            using var project = Source.Midi(4, 16, density / 4);
            using var session = Session(project, false);
            var plan = MidiRenderPlanAdapter.Create(session.CompileForPlayback(0, null), 48000);
            using var producer = MidiRenderEventStreamProducer.Create(plan, Path.Combine(Root, "generated"));
            if (producer != null) plan = plan.WithEventStreamDescriptor(producer.Descriptor);
            double deadline = Now + 30000;
            using var renderer = new BassMidiRenderer(plan, Fonts(), new(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount),
                new(-90, AudioMasterSettings.LimiterCeilingV2, AudioMasterSettings.LimiterReleaseMillisecondsV2));
            long frames = 0;
            float maximum = 0;
            float[] block = new float[512];
            fixed (float* dst = block)
                while (frames < plan.TotalFrameCount)
                {
                    var result = renderer.PullFrames(dst, 256);
                    if (result.FrameCount == 0 && result.Status == AudioPullStatus.Buffering && Now < deadline)
                    {
                        Thread.Sleep(1);
                        continue;
                    }
                    Require(result.FrameCount > 0, "offline render failed: " + renderer.Fault);
                    for (int n = 0; n < result.FrameCount * 2; n++)
                        maximum = Math.Max(maximum, Math.Abs(block[n]));
                    frames += result.FrameCount;
                }
            Require(frames == plan.TotalFrameCount && maximum > 0 && maximum < .002f, "check test signal: " + maximum);
            Log(new { test = "level", density, frames, maximum });
        }
    }
}
