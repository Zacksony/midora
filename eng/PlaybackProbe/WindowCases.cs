using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using Midora.Application;
using Midora.Desktop;
using static Sample;

static class WindowCases
{
    private sealed record Scenario(int Seconds, int Tracks, int Rate, string[] Modes, bool Quiet = false);

    private static IEnumerable<Scenario> MatrixCases(int order)
    {
        string[] modes = order switch
        {
            0 => ["arr", "hot", "piano", "min", "scroll", "narrow", "arrfollow", "listen"],
            1 => ["arr", "min", "piano", "hot", "arrfollow", "narrow", "scroll", "listen"],
            _ => ["arr", "piano", "scroll", "arrfollow", "hot", "min", "narrow", "listen"]
        };
        Scenario[] cases = [new(10, 16, 1600, modes), new(10, 400, 1600, modes), new(10, 400, 16000, modes), new(10, 16, 16000, modes)];
        return order switch
        {
            0 => cases,
            1 => [cases[1], cases[0], cases[3], cases[2]],
            _ => cases.Reverse()
        };
    }
    private static IEnumerable<Scenario> Scenarios(string suite, int round) => suite switch
    {
        "screen" => [new(12, 16, 160, ["tipquick", "endstay", "endhot", "endmanual"])],
        "tooltip" => [new(45, 16, 160, ["tip" + (round % 2 == 0 ? "screen0" : "screen1")])],
        "window" => MatrixCases(round % 3),
        "windowend" => [new(600, 16, 160, ["arrfollow", "endstay", "endhot", "endmanual"])],
        "windowcontrol" => [new(60,16,160,["arr","manual","early"]),new(60,16,160,["arr"],true),
            new(600,16,160,["end"],true),new(1800,16,160,["end"],true)],
        "windowloop" => [new(10, 16, 160, ["loop1", "loop317", "loop893", "loop2000"])],
        "monitor" => [new(10, 400, 1600, ["arr", "vbatch"]), new(10, 1056, 1600, ["arr", "vfail"])],
        "restore" => [new(10, 400, 16000, ["arr", .. Enumerable.Repeat("listen", 6)])],
        _ => throw new ArgumentException("Invalid WPF series")
    };
    public static async Task Run(string suite, int round, MainWindow w, DesktopSessionController s)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        Log(new { test = "viewports", screens = SystemParameters.VirtualScreenWidth, y = SystemParameters.VirtualScreenHeight, monitors = SystemParameters.IsRemoteSession });
        Screens.Compare(w);
        var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var follow = typeof(MainWindow).GetMethod("SetFollowPlaybackEnabled", flags)!;

        int command = 0;
        const int channels = 16;
        foreach (var spec in Scenarios(suite, round))
        {
            int length = spec.Seconds, tracks = spec.Tracks, rate = spec.Rate;
            int count = rate * length / channels;
            string tail = spec.Quiet ? "quiet" : "normal";
            string file = await Task.Run(() => Source.WriteMidi(length, tracks, count, channels, tail: tail));
            var import = await Task.Run(() => MidiProjectImportService.ImportFile(file, "VI"));
            foreach (var r in import.Project.MidiChannelRoots) r.ChannelMode = MidiChannelMode.Melodic;
            await s.AdoptMidiImportAsNewProjectAsync(import);
            var context = Field<object>(s, "_context");
            var pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
            var compile = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
            if (pb == null) throw new Exception(s.PlaybackUnavailableReason ?? "failed");
            await compile.EnsureCurrentCompilationAsync();
            await Task.Delay(700);
            var focus = s.Project!.PureMidiTracks[0];

            int index = 0;
            foreach (string mode in spec.Modes)
            {
                SessionId = $"{suite}-{round}-{++command}";
                string name = $"{length}-{tracks}-{rate}-{tail}-{index++}-{mode}";
                bool fromEnd = mode.StartsWith("end", StringComparison.Ordinal);
                bool hot = index > 1 && mode != "endstay";
                w.WindowState = mode.Contains("min") ? WindowState.Minimized : WindowState.Normal;
                var tv = mode.Contains("piano") ? s.OpenSegment(focus.Segments.Single().Id) : s.OpenArrangement();
                tv.TickSpan = mode.Contains("follow") || mode == "narrow" ? 3000L : 16000L; tv.StartTick = 0;
                follow.Invoke(w, [mode.Contains("follow")]);
                pb.ConfigurePlaybackPreferences(new(-90, true), mode.Contains("stay") ? StopCursorBehavior.StayAtStoppedTick : StopCursorBehavior.ReturnToPlaybackStart);
                await Task.Delay(500);

                if (mode.Contains("screen")) await Screens.MoveTo(w, mode.Contains("screen1") ? 1 : 0);
                if (mode.Contains("loop"))
                {
                    int len = int.Parse(mode[4..]);
                    tv.SetTimeRange(200, 200 + len); s.SetLoopEnabled(true);
                    var then = Now;
                    await s.StartPlaybackAsync(200);
                    double enter = Ms(then);
                    using var clock = new Timing(s, w, 24L * len, true);
                    while (s.IsPlaybackActive && clock.Repeats < 5)
                    {
                        if (Now - then > 40000) throw new Exception("loop timeout");
                        await Task.Delay(7);
                    }
                    if (s.PlaybackFailure != null) throw s.PlaybackFailure;
                    s.StopPlayback();
                    await Task.Delay(250);
                    clock.Loops(name, enter);
                    s.SetLoopEnabled(false);
                    continue;
                }

                double t0 = Now;
                await s.StartPlaybackAsync(fromEnd ? (length - 10) * 2000L : 0);
                double start = Ms(t0);
                if (!s.IsPlaybackActive) throw s.PlaybackFailure ?? new InvalidOperationException("Playback did not open");
                using var timer = new Timing(s, w, 48000L * (fromEnd ? 10 : length));
                var device = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
                var observed = CacheEvidence.Read(device);
                Log(new
                {
                    test = "started",
                    name,
                    t0,
                    start,
                    length,
                    tracks,
                    rate,
                    mode,
                    index,
                    tail,
                    hot,
                    observed.Bound,
                    observed.Hits,
                    observed.Span,
                    Vm = tv.Mode.ToString(),
                    dpi = VisualTreeHelper.GetDpi(w).DpiScaleX,
                    w.ActualWidth,
                    w.ActualHeight,
                    tick = pb.CurrentTick
                });
                observed.Check(hot, channels);
                if (mode.Contains("vfail"))
                {
                    var targets = s.Project!.PureMidiTracks.Select(t => t.Id).ToHashSet();
                    var prior = s.Document!.PublicationRevision;
                    var audible = Field<HashSet<MidoraId>>(pb, "_audibleTracks");
                    var initial = s.CurrentTick;
                    for (int i = 0; i < 3; i++)
                    {
                        await Task.Delay(530);
                        double t = Now;
                        bool rejected = false;
                        try { s.SetTracksMonitoringState(targets, true, false); }
                        catch (InvalidOperationException ex) when (ex.Message.Contains("command ring")) { rejected = true; }
                        if (!rejected || !s.IsPlaybackActive || !audible.SetEquals(targets) || targets.Any(t => s.IsTrackMuted(t)) || s.Document.PublicationRevision != prior) throw new Exception("did not roll back");
                        var wall = Ms(t);
                        await Task.Delay(300);
                        s.SetTracksMonitoringState([focus.Id], true, false);
                        if (audible.Count != tracks - 1 || !s.IsTrackMuted(focus.Id) || audible.Contains(focus.Id)) throw new Exception("smaller mute failed");
                        await Task.Delay(300);
                        s.SetTracksMonitoringState([focus.Id], false, false);
                        if (audible.Count != tracks || s.IsTrackMuted(focus.Id) || !audible.SetEquals(targets) || !s.IsPlaybackActive) throw new Exception("smaller unmute failed");
                        Log(new { test = "rejected", name, i, wall, s.CurrentTick, audible = audible.Count, survived = true });
                    }
                    if (s.CurrentTick <= initial) throw new Exception("stuck");
                }
                if (mode.Contains("vbatch"))
                {
                    var all = s.Project!.PureMidiTracks.ToArray();
                    var audible = Field<HashSet<MidoraId>>(pb, "_audibleTracks");
                    var targets = all.Where((r, i) => i % 3 != 0).Select(r => r.Id).ToHashSet();
                    var group = focus.MidiChannelRootId;
                    var prior = s.Document!.PublicationRevision;
                    void Verify(int j)
                    {
                        bool Expected(PureMidiTrack t) => !s.IsTrackMuted(t.Id) && !s.IsSharedGroupMuted(t.MidiChannelRootId) &&
                            (s.IsSharedGroupSolo(group) ? group == t.MidiChannelRootId : !all.Any(a => s.IsTrackSolo(a.Id)) || s.IsTrackSolo(t.Id));
                        var expect = all.Where(Expected).Select(z => z.Id).ToHashSet();
                        if (!s.IsPlaybackActive || !audible.SetEquals(expect) || s.Document.PublicationRevision != prior)
                            throw new Exception("V batch mismatch " + name + "/" + j + " " + audible.Count + "/" + expect.Count + " " + s.IsPlaybackActive);
                        if (j >= 1 && j <= 6 && (s.IsTrackSolo(focus.Id) != true || s.IsSharedGroupMuted(group) == false)) throw new Exception("unexpected group state");
                        if (j is 2 or 4 && !targets.All(t => s.IsTrackMuted(t) == (j == 2))) throw new Exception("M invariant");
                        if (j is 3 or 5 && !targets.All(t => s.IsTrackSolo(t) == (j == 3))) throw new Exception("S invariant");
                    }
                    var initial = s.CurrentTick;
                    for (int i = 0; i < 9; i++)
                    {
                        await Task.Delay(540);
                        double t = Now;
                        switch (i)
                        {
                            case 0: s.SetTrackSolo(focus.Id, true); break;
                            case 1: s.SetSharedGroupMuted(group, true); break;
                            case 2: s.SetTracksMonitoringState(targets, true, false); break;
                            case 3: s.SetTracksMonitoringState(targets, true, true); break;
                            case 4: s.SetTracksMonitoringState(targets, false, false); break;
                            case 5: s.SetTracksMonitoringState(targets, false, true); break;
                            case 6: s.SetSharedGroupSolo(group, true); break;
                            case 7: s.SetSharedGroupMuted(group, false); break;
                            case 8: s.ResetAllTrackMonitoringStates(); break;
                        }
                        double took = Ms(t); Verify(i);
                        Log(new { test = "batch", name, i, took, trackCount = all.Length, chosen = targets.Count, audible = audible.Count, s.CurrentTick });
                    }
                    if (s.CurrentTick <= initial || audible.Count != tracks) throw new Exception("stuck");
                }
                if (mode.Contains("tip")) await Tips.Test(name, w, s, timer, mode.Contains("quick") ? 5 : 35);
                if (mode.Contains("move") || mode.Contains("scroll") || mode.Contains("listen"))
                {
                    for (int i = 0; i < 8; i++)
                    {
                        await Task.Delay(380);
                        if (!mode.Contains("listen")) tv.StartTick = 200L * i;
                        long gc0 = GC.GetTotalPauseDuration().Ticks;
                        var jit0 = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
                        double then = Now;
                        if (!mode.Contains("scroll") && (i == 1 || i == 2)) s.SetTrackMuted(focus.Id, i == 1);
                        if (!mode.Contains("scroll") && (i == 4 || i == 5)) s.SetTrackSolo(focus.Id, i == 4);
                        Log(new
                        {
                            test = "switch",
                            name,
                            i,
                            at = then,
                            ms = Ms(then),
                            s.CurrentTick,
                            gc = TimeSpan.FromTicks(GC.GetTotalPauseDuration().Ticks - gc0).TotalMilliseconds,
                            jit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jit0).TotalMilliseconds
                        });
                    }
                }
                while (s.IsPlaybackActive)
                {
                    if (mode.Contains("manual") && s.CurrentTick >= (length * 2000L - 800) || mode.Contains("early") && s.CurrentTick >= 6000L) s.StopPlayback();
                    if (Now - t0 > (length + 60) * 1000L) throw new Exception("deadline");
                    await Task.Delay(21);
                }
                if (s.PlaybackFailure != null) throw s.PlaybackFailure;
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                await Task.Delay(300);
                Require(s.CurrentTick == (mode.Contains("stay") ? length * 2000L : fromEnd ? (length - 10) * 2000L : 0), "Unexpected UI cursor: " + name);
                timer.Report(name, mode.Contains("manual") || mode.Contains("early"));
            }
            await s.CloseProjectAsync();
        }
    }
}
