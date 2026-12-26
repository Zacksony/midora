// Offline-only comparison. Do not link this fixture into realtime timing probes.
using Midora.AudioDevice;
using Midora.Compiler;
using static Sample;

static partial class StartupCases
{
    public static void CheckWarmPcm(int round)
    {
        Require(TestBank == null, "synthetic preview only");
        Libraries.Load(false);
        var f = new WarmFixture();
        using var p = f.Source;
        var instrument = new EventInstrument(p)
        {
            Name = "Held", TemplateLengthTicks = 1000, RequiresChannelIsolation = true,
            LoopStartTick = 80, LoopEndTick = 280
        };
        var main = new SubVoice(p);
        // The first PW2 entry (key zero) transposes these to 60 / 67.
        main.Events.Add(TemplateEvent.Note(p, 0, 1000, 120, 96));
        var control = TemplateEvent.ControlChange(p, 24, 11, 127);
        control.ValueMappings.Add(new ValueMappingStep(p)
        {
            Source = MappingSource.GateLength, Operation = MappingOperation.Override
        });
        control.ValueTargetSettings.Overflow = MappingOverflow.Clamp;
        main.Events.Add(control);
        instrument.SubVoices.Add(main);
        var second = new SubVoice(p);
        second.Events.Add(TemplateEvent.Note(p, 8, 180, 127, 38));
        instrument.SubVoices.Add(second);
        p.EventInstruments.Add(instrument);
        using var session = new ProjectCompilationSession(p);
        long next = p.NextStableId;
        var compiler = new PreviewCompiler();
        foreach (bool one in new[] { false, true })
        {
            var key = new EventInstrumentPreviewRequest(instrument.Id, one ? main.Id : null, 0, 80, Tempo:120m);
            var raw = compiler.CompileHeldEventInstrumentGateOpen(p, key, 16000);
            foreach (string mode in new[] { "PW1", "PW2" })
            {
                using var pw = new Anticipation(session, f, mode, false);
                var j = pw.Offer(0, key:key)!;
                Require(SpinWait.SpinUntil(() => Volatile.Read(ref j.Finish) != 0, 2000), "open timeout");
                pw.Foreground();
                var prepared = pw.TakeKey(session, key, 16000);
                Require(prepared != null && j.Used && j.Exact == (mode == "PW2"), "missed " + mode);
                Match(raw, prepared!);
                foreach (int hz in new[] {44100,48000})
                foreach (int prefix in new[] {512, 3840})
                {
                    var baseline = ClosedWave(raw, p, key, hz, prefix);
                    var actual = ClosedWave(prepared!, j.Source, key, hz, prefix);
                    var a = MemoryMarshal.AsBytes(baseline.Wave.AsSpan());
                    var b = MemoryMarshal.AsBytes(actual.Wave.AsSpan());
                    Require(actual.Frontier == baseline.Frontier && baseline.Tick == actual.Tick &&
                        a.SequenceEqual(b), "warm held playback bytes differ");
                    Log(new { test = "held-pcm", mode, one, hz, prefix, held = 100,
                        actual.Frontier, actual.Tick, frames = b.Length / 8, digest = Digest(b.ToArray()) });
                }
            }
        }
        Require(p.NextStableId == next, "PCM trial changed source identity");
        CheckPitchPreparationCost(round);
    }

    // Same producer, settings and bank. Isolate the protection work from
    // WASAPI, BASS stream creation and the first invocation of managed code.
    static unsafe void CheckPitchPreparationCost(int round)
    {
        var library = typeof(BassMidiRenderer).Assembly;
        var type = library.GetType("Midora.Audio.Bass.PitchAuditionSource", true)!;
        var fonts = library.GetType("Midora.Audio.Bass.PersistentBassMidiSoundFont", true)!;
        using var bank = (IDisposable)Activator.CreateInstance(fonts, new object[] { Fonts() })!;
        const int hz = 48000, deviceFrames = 2400, repeats = 128;
        const BindingFlags internalInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        IDisposable Make(bool enabled) => (IDisposable)Activator.CreateInstance(type,
            internalInstance, null, [bank, hz, deviceFrames, 100, 500,
                new AudioMasterSettings(-90, AudioMasterSettings.LimiterCeilingV2,
                    AudioMasterSettings.LimiterReleaseMillisecondsV2, enabled)], null)!;
        using var off = Make(false);
        using var on = Make(true);
        IDisposable[] states = [off, on];
        var prepare = states.Select(s => type.GetMethod("Update", internalInstance)!
            .CreateDelegate<Action<int,int>>(s)).ToArray();
        double[][] elapsed = [new double[repeats], new double[repeats]];
        double[][] pull = [new double[repeats], new double[repeats]];
        var output = new float[deviceFrames * 2];
        var errors = new long[2];
        float[] peaks = [0f, 0f];
        long allocation = 0;
        fixed (float* dst = output)
        {
            for (int i = -16; i < repeats; i++)
            {
                for (int turn = 0; turn < 2; turn++)
                {
                    int side = (i ^ turn ^ round) & 1;
                    int key = 60 + (i & 3);
                    var src = (IAudioRenderSource)states[side];
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long t0 = Stopwatch.GetTimestamp();
                    prepare[side](key, 100);
                    long t1 = Stopwatch.GetTimestamp();
                    int frames = src.PullFrames(dst, deviceFrames).FrameCount;
                    long t2 = Stopwatch.GetTimestamp();
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    if (frames != deviceFrames) errors[side]++;
                    foreach (float sample in output)
                        peaks[side] = Math.Max(peaks[side], Math.Abs(sample));
                    if (i < 0) continue;
                    allocation += allocated;
                    elapsed[side][i] = (t1 - t0) * 1_000_000d / Stopwatch.Frequency;
                    pull[side][i] = (t2 - t1) * 1_000_000d / Stopwatch.Frequency;
                }
            }
        }
        Require(allocation == 0, "pitch measurements allocated");
        for (int side = 0; side < 2; side++)
        {
            long shortReads = Field<long>(states[side], "_shortReads");
            Require(errors[side] == 0 && shortReads == 0 && peaks[side] is > 0 and < .0001f, "pitch level/reads");
            Log(new { test = "pitch-cost", hz, deviceFrames, limiter = side != 0, peak = peaks[side], repeats,
                allocation, shortReads, prepareUs = elapsed[side], pullUs = pull[side] });
        }
    }

    // Drive the live replacement boundary, including the limiter's lookahead;
    // never confuse frames returned by PullFrames with the producer cursor.
    static unsafe (long Frontier, long Tick, float[] Wave) ClosedWave(
        CanonicalCompiledResult open, MidoraProject p, EventInstrumentPreviewRequest key, int hz, int prefix)
    {
        var initial = MidiRenderPlanAdapter.CreateRealtime(open, hz);
        using var player = AudioRef.Renderer(initial, -90f);
        var start = new float[prefix * 2];
        fixed (float* ptr = start)
            Require(player.PullFrames(ptr, prefix).FrameCount == prefix, "no held prefix");
        long edge = player.RenderPositionFrames;
        var map = new TempoSampleMap(open.TicksPerQuarterNote, open.Tempos);
        long tick = map.SampleFrameToTick(edge, open.StartTick, hz, open.EndTick);
        if (map.TickToSampleFrame(tick, open.StartTick, hz) < edge) tick++;
        Require((prefix == 512 ? tick < 100 : tick > 100) && edge >= prefix, "wrong causal boundary");
        var end = new PreviewCompiler().CompileHeldEventInstrumentGateEnd(p, key, 100, tick);
        Require(end.IsConsumable && end.Events.ToArray().Any(e => e.Role == CanonicalEventRole.ControlChange &&
            e.Message.Byte1 == 11 && e.Message.Byte2 == 100), "mapping lost held duration");
        var closed = MidiRenderPlanSplicer.SpliceHeldGateEndAtProducerFrontier(initial,
            MidiRenderPlanAdapter.CreateRealtime(end, hz), edge);
        player.ReplaceFuturePlan(closed, edge);
        Require(closed.TotalFrameCount >= edge && closed.TotalFrameCount <= 5L * hz, "invalid release range");
        var wave = new float[checked((int)closed.TotalFrameCount * 2)];
        start.CopyTo(wave, 0);
        fixed (float* dest = wave)
        {
            for (int i = prefix; i < wave.Length / 2;)
            {
                int request = Math.Min(251, wave.Length / 2 - i);
                Require(player.PullFrames(dest + 2 * i, request).FrameCount == request, "held release");
                i += request;
            }
        }
        Require(wave.All(float.IsFinite) && wave.Any(x => x != 0f) && player.PositionFrames == closed.TotalFrameCount,
            "invalid or silent output");
        return (edge, tick, wave);
    }
}
