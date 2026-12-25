using static Sample;

internal static class Matrix
{
    internal static readonly (int Tracks, string Kind)[] Layouts =
    [
        (16,"active"),(32,"active"),(50,"active"),(100,"active"),
        (200,"active"),(400,"active"),(400,"empty"),(400,"segments")
    ];

    public static void Run(string suite, int round)
    {
        bool live = suite != "projection";
        bool calibration = suite is "calibrate" or "overhead";
        int seconds = suite is "smoke" or "calibrate" or "buffers" ? 4 : 18;
        int[] order = (round % 3) switch
        {
            0 => [0, 1, 2, 3, 4, 5, 6, 7],
            1 => [7, 6, 5, 4, 3, 2, 1, 0],
            _ => [3, 7, 1, 5, 2, 6, 0, 4]
        };
        if (calibration || suite == "buffers") order = [0];
        if (suite == "smoke") order = [0, 5];
        if (suite == "solo") order = [0, 5, 6, 7];
        if (suite == "block") order = [0, 5];
        if (suite == "overhead") order = [5];
        foreach (int rate in (suite == "overhead" ? new[] { 16000 } : seconds == 18 ? new[] { 1600, 16000 } : new[] { 1600 }))
            foreach (int i in order)
            {
                var (tracks, kind) = Layouts[i];
                foreach (bool observe in calibration ? (round % 2 == 0 ? new[] { false, true } : new[] { true, false }) : new[] { true })
                {
                    SessionId = $"{round}-{rate}-{tracks}-{kind}-{(observe ? "full" : "minimal")}";
                    int count = seconds * rate / 16;
                    double t0 = Now;
                    using var project = Source.Midi(seconds, tracks, count, 16, kind);
                    double create = Ms(t0);
                    var gc0 = GC.GetTotalPauseDuration();
                    var jit0 = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
                    long bytes0 = GC.GetAllocatedBytesForCurrentThread();
                    double t1 = Now;
                    using var session = Session(project, live);
                    double compile = Ms(t1);
                    long sessionBytes = GC.GetAllocatedBytesForCurrentThread() - bytes0;
                    double sessionJit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jit0).TotalMilliseconds;
                    double sessionGc = (GC.GetTotalPauseDuration() - gc0).TotalMilliseconds;
                    double t2 = Now;
                    var result = session.CompileForPlayback(0, null);
                    var plan = session.GetOrCreateRealtimeRenderPlan(result, 48000, project.PureMidiTracks.Select(t => t.Id).ToHashSet());
                    double prepare = Ms(t2);
                    var signature = Source.Check(plan, seconds, rate, tracks, kind);
                    var file = Path.Combine(Root, $"case-{seconds}-{tracks}-16-{count}-{kind}-normal.mid");
                    Log(new
                    {
                        test = "input",
                        round,
                        rate,
                        tracks,
                        kind,
                        seconds,
                        observe,
                        create,
                        compile,
                        sessionBytes,
                        sessionJit,
                        sessionGc,
                        prepare,
                        signature.Musical,
                        signature.Exact,
                        input = Digest(File.ReadAllBytes(file)),
                        sources = plan.SourceIds.Length,
                        frames = plan.TotalFrameCount,
                        notes = rate * seconds,
                        unit = plan.UnitDescriptors.Length,
                        segments = plan.Segments.Length
                    });
                    if (!live) continue;
                    using var tap = new Tap(Backend());
                    using var ctrl = new PlaybackController(session, tap, new(-90, true));
                    int hz = ctrl.WarmUpAudioBackend();
                    Require(hz == 48000, $"Historical matrix requires 48000 Hz, got {hz}.");
                    string arms = suite == "block" ? "CHXYK" : "CH";
                    for (int j = 0; j < arms.Length; j++)
                    {
                        char arm = arms[j];
                        Trial.Play(SessionId + "-" + arm, session, ctrl, tap, seconds, 0, j != 0, 16,
                            observe: observe, messages: rate * seconds * 2 + 16);
                        if (suite == "block")
                        {
                            // Read only after finalization of the instrumented Worker.
                            var lines = File.ReadAllLines(Path.Combine(Native, "block-samples.csv"));
                            Require(lines.Length == (rate == 16000 ? 10 : 0) + (tracks == 400 ? 5 : 0) + j + 1, "Missing block counter");
                            var data = lines[^1].Split(',').Select(long.Parse).ToArray();
                            long requests = data[2], blocks = data[3], bytes = data[4];
                            bool hold = arm is 'X' or 'Y';
                            Require(data.Length == 5 && data[0] == j + 1 && data[1] == (hold ? 1 : 0), "Wrong experimental generation");
                            Log(new { test = "block", arm = arm.ToString(), rate, tracks, j, hold, requests, blocks, bytes });
                            Require(j == 0 ? blocks == 0 : hold ? blocks == 864 && bytes == 110592512 : blocks == requests && blocks >= 864,
                                "Wrong block coverage");
                        }
                    }
                }
            }
    }

    public static void LongSong(int round)
    {
        (int seconds, int count, bool stay)[] list = [(60,960,false),(600,9600,false),(1800,28800,false),
            (1800,3600,true),(600,3600,true),(60,3600,true)];
        var (seconds, count, stay) = list[round];
        SessionId = $"end-{seconds}-{count}";
        using var project = Project(seconds, 1, count, 1);
        using var session = Session(project);
        using var tap = new Tap(Backend());
        using var ctrl = new PlaybackController(session, tap, new(-90, true));
        Require(ctrl.WarmUpAudioBackend() == 48000, "Expected 48000 Hz");
        Log(new { test = "long", seconds, count, stay, tracks = 1, seed = 571971, channels = 1 });
        Trial.Play("full-cold", session, ctrl, tap, seconds, 0, false, 1, stay: stay);
        if (round == 0) Trial.Play("full-hot", session, ctrl, tap, seconds, 0, true, 1, stay: true);
        Trial.Play("tail-cold", session, ctrl, tap, seconds, seconds - 10, false, 1, stay: round == 0 ? stay : !stay);
        Trial.Play("tail-hot", session, ctrl, tap, seconds, seconds - 10, true, 1, stay: round == 0 ? !stay : stay);
        Trial.Play("tail-stop", session, ctrl, tap, seconds, seconds - 10, true, 1, 350, stay);
    }
}
