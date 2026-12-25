using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop;
using static Sample;

// Loaded only by -Suite screen -FrameBoundary; never part of the product.
static class WindowCases
{
    public static async Task Run(string suite, int round, MainWindow w, DesktopSessionController s)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        Require(suite == "screen" && Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) == "host"
            && new ApplicationPreferencesStore().Load().Preferences.Playback.MasterVolumeDecibels == -90,
            "Only run the isolated low-level frame probe.");
        Log(new { test = "viewports", screens = System.Windows.SystemParameters.VirtualScreenWidth, y = System.Windows.SystemParameters.VirtualScreenHeight, monitors = System.Windows.SystemParameters.IsRemoteSession });
        Screens.Compare(w);
        var p = new MidoraProject(32767);
        p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300m };
        p.Conductor.EndMarker = new(p, 60000);
        var instrument = new EventInstrument(p) { Name = "Unit", TemplateLengthTicks = 480 };
        var voice = new SubVoice(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 480, 60, 70));
        instrument.SubVoices.Add(voice);
        p.EventInstruments.Add(instrument);
        var logical = new LogicalTrack(p) { Name = "Short" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, logical, instrument.Id);
        var tiny = new Segment(p) { ProjectStartTick = 830, LengthTicks = 1 };
        tiny.Notes.Add(new(p) { LengthTicks = 1, Note = 60, Velocity = 80 });
        logical.Segments.Add(tiny);
        var root = new MidiChannelRoot(p) { Name = "Root" };
        var midi = new PureMidiTrack(p) { Name = "Sustained" };
        ProjectGraphConstruction.AddPureMidiTrack(p, root, midi, addRoot: true);
        var body = new MidiSegment(p) { LengthTicks = 60000 };
        midi.Segments.Add(body);
        foreach (long tick in new long[] { 0, 829, 830, 831, 40958, 40959, 40960, 59998, 59999 })
            body.Notes.Add(new(p) { StartTick = tick, LengthTicks = Math.Min(2000, 60000 - tick),
                Key = 60 + (int)(tick % 8), NoteOnVelocity = 80, NoteOffVelocity = 0,
                NoteOnOrder = (int)tick * 2, NoteOffOrder = (int)tick * 2 + 1 });
        using (var writer = new PureMidiContentPackWriter(Path.Combine(Root, "events.mpk")))
        {
            foreach (var n in body.Notes)
                writer.AddNote(body.Id, new(n.Id, n.StartTick, n.LengthTicks, n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOnOrder, n.NoteOffOrder));
            var content = writer.Complete();
            body.Notes.Clear();
            body.AttachPagedContent(content.GetSegmentSource(body.Id));
        }
        var import = (MidiProjectImportResult)Activator.CreateInstance(typeof(MidiProjectImportResult),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [p, Array.Empty<MidiProjectImportDiagnostic>(), null], null)!;
        await s.AdoptMidiImportAsNewProjectAsync(import);
        var ctx = Field<object>(s, "_context");
        var pb = (PlaybackController)ctx.GetType().GetProperty("Playback")!.GetValue(ctx)!;
        var tasks = (ApplicationTaskCoordinator)ctx.GetType().GetProperty("Tasks")!.GetValue(ctx)!;
        var compile = (ProjectCompilationSession)ctx.GetType().GetProperty("Compilation")!.GetValue(ctx)!;
        var backend = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
        await compile.EnsureCurrentCompilationAsync();
        if (await s.TryInitializeAudioWorkerAsync() is { } preparationError) throw preparationError;
        Require(backend.ActualSampleRate == 48000, "48 kHz device required by the fixture");
        var tv = s.OpenArrangement();
        await Task.Delay(500);
        var host = Field<object>(backend, "_host");
        Require(host is not null, "Persistent host not prepared");
        var raw = Field<SharedAudioWorkerControl>(host!, "_control");
        using var control = SharedAudioWorkerControl.Open(raw.Name);
        long accepted = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
        foreach (string name in new[] { "zero", "zero-loop", "preview", "one", "head", "normal", "warm" })
        {
            SessionId = $"frame-{round}-{name}";
            if (s.IsLoopEnabled) s.SetLoopEnabled(false);
            tv.SetTimeRange(name == "zero-loop" ? 830 : 800, 831);
            if (name is "zero-loop" or "preview" or "head") s.SetLoopEnabled(true);
            await s.SetPlaybackCursorAsync(name == "preview" ? 73 : 830);
            s.SetStatusMessage(null);
            int notices = 0;
            int played = 0;
            long lastPlayed = accepted;
            long actualStart = -1, total = 0, peak = 0, rendered = 0, alloc = 0, under = 0;
            void Observe()
            {
                var current = control.ReadStatus();
                if (current.PersistentPlaybackAcceptedGeneration <= accepted) return;
                peak = Math.Max(peak, current.PositionFrame);
                rendered = Math.Max(rendered, current.RenderPositionFrame);
                alloc = Math.Max(alloc, Math.Max(current.CallbackAllocatedBytes, current.RenderingAllocatedBytes));
                under = Math.Max(under, current.UnderrunCount);
            }
            void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(s.StatusMessage) && s.StatusMessage?.Contains("one frame") == true) notices++;
            }
            void State(object? sender, EventArgs e)
            {
                Observe();
                if (pb.State is PlaybackState.Playing or PlaybackState.Buffering)
                {
                    if (played == 0)
                    {
                        actualStart = Field<Midora.Compiler.CanonicalCompiledResult>(pb, "_activeResultValue").StartTick;
                        total = Field<MidiRenderPlan>(pb, "_activePlanValue").TotalFrameCount;
                    }
                    long generation = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
                    if (generation > lastPlayed)
                    {
                        lastPlayed = generation;
                        played++;
                    }
                }
            }
            s.PropertyChanged += Changed;
            pb.StateChanged += State;
            switch (name)
            {
                case "zero": await tasks.StartMainPlaybackAsync(830, 831); break;
                case "zero-loop": await s.StartPlaybackAsync(0); break;
                case "preview": tasks.StartSegmentPreview(logical.Id, tiny.Id); break;
                case "one": await tasks.StartMainPlaybackAsync(830, 832); break;
                case "head": await s.StartPlaybackAsync(830); break;
                default: await s.StartPlaybackAsync(0); break;
            }
            double deadline = Now + 20000;
            while (s.IsPlaybackActive)
            {
                Observe();
                Require(Now < deadline, "The frame test never stopped: " + name);
                if (name == "head" && played >= 2 && s.CanStopPlayback)
                {
                    await s.StopPlaybackAsync();
                    break;
                }
                await Task.Delay(3);
            }
            await s.UpdatePlaybackAsync();
            await s.UpdatePlaybackAsync();
            await Task.Delay(70);
            Observe();
            if (s.PlaybackFailure != null) throw s.PlaybackFailure;
            pb.StateChanged -= State;
            s.PropertyChanged -= Changed;
            var final = control.ReadStatus();
            long generation = final.PersistentPlaybackAcceptedGeneration;
            bool unlocked = s.CanEditProject && !compile.EditsLocked && tasks.ActiveTaskKind == ApplicationTaskKind.None;
            bool selected = tv.TimeRangeStartTick == (name == "zero-loop" ? 830 : 800) && tv.TimeRangeEndTick == 831;
            bool loop = s.IsLoopEnabled && s.ProjectLoopRange == pb.LoopRange;
            bool stopped = s.PlaybackState == PlaybackState.Stopped && pb.LastError is null && !s.StatusMessageIsError;
            long cursor = s.CurrentTick;
            int hz = backend.ActualSampleRate;
            Log(new { test = "frames", name, accepted, generation, actualStart, total, notices, played, peak,
                rendered, alloc, under, selected, loop, unlocked, stopped, cursor, hz });
            Require(unlocked && stopped && selected && hz == 48000 && s.ProjectLoopRange == pb.LoopRange, "Frame state mismatch: " + name);
            if (name is "zero" or "zero-loop" or "preview")
                Require(accepted == generation && notices == 1 && played == 0, "Zero request opened or was not reported: " + name);
            else
                Require(generation > accepted && played >= 1 && notices == 0, "Positive request rejected: " + name);
            CheckHealth(alloc == 0 && under == 0, name, "Allocation or starvation in frame probe");
            accepted = generation;
        }
    }
}
