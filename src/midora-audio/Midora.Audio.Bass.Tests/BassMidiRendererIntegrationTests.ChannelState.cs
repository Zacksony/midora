using System.Runtime.Versioning;
using Midora.Application;
using Midora.Audio.Bass.Tests.Console;
using Midora.AudioDevice;
using Midora.Domain;
using Midora.Playback;
using Xunit.Abstractions;
using static Midora.NativeInterops.BassMidi.BASSMIDI;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    private readonly ITestOutputHelper _stateOutput;

    public BassMidiRendererIntegrationTests(ITestOutputHelper output) => _stateOutput = output;

    private sealed class ImportedStateFactAttribute : FactAttribute
    {
        public ImportedStateFactAttribute(string pair)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"MIDORA_{pair}_MIDI_PATH"))
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"MIDORA_{pair}_SF2_PATH")))
                Skip = $"Needs explicit offline inputs MIDORA_{pair}_MIDI_PATH and MIDORA_{pair}_SF2_PATH.";
        }
    }

    [ImportedStateFact("EEK"), SupportedOSPlatform("windows")]
    public void ImportedEekChannelState() =>
        CheckImportedState("EEK", [1, 768, 5632, 10101, 15555], 9);

    [ImportedStateFact("CYBER_NIGHT"), SupportedOSPlatform("windows")]
    public void ImportedCyberNightChannelState() =>
        CheckImportedState("CYBER_NIGHT", [1, 768, 769, 26112, 40000, 78000], 16);

    [SupportedOSPlatform("windows")]
    private void CheckImportedState(string pair, long[] targets, int units)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        string path = Environment.GetEnvironmentVariable($"MIDORA_{pair}_MIDI_PATH")!;
        string font = Environment.GetEnvironmentVariable($"MIDORA_{pair}_SF2_PATH")!;
        using MidoraProject project = MidiProjectImportService.ImportFile(path, pair).Project;
        long[] ticks = targets.SelectMany(t => new[] { t - 1, t, t + 1 }).Distinct().Order().ToArray();
        CheckChannelState(project, font, ticks, units, paged: true, (tick, channel) =>
        {
            if (pair == "EEK" && tick != 0) Assert.Equal(12u, channel[MIDI_EVENT_PITCHRANGE]);
            if (pair == "CYBER_NIGHT") Assert.Equal(tick < 768 ? 2u : 48u, channel[MIDI_EVENT_PITCHRANGE]);
        }, MaskControls);

        void MaskControls(PlaybackController player)
        {
            var tracks = project.PureMidiTracks.Where(t => t.Segments.Any(s =>
                s.ChannelEvents.Count != 0 || s.OpaqueEvents.Count != 0)).ToArray();
            Assert.NotEmpty(tracks);
            foreach (var track in tracks) player.SetTrackMuted(track.Id, true);
        }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void MonitoringKeepsSharedControlsAcrossStartAndSeek(bool paged, bool solo, bool separate)
    {
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        var b = Fragment(project, 0, 480, -1);
        var a = Fragment(project, 0, 480, 67, separateRoot: separate);
        b.Notes.Add(new(project) { StartTick = 240, LengthTicks = 120, Key = 60, NoteOnVelocity = 100 });
        foreach (var (segment, tick, level, bend) in new[] { (b, 60, 20, 60), (a, 70, 35, 76) })
        {
            segment.ChannelEvents.Add(new(project)
                { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = level });
            segment.ChannelEvents.Add(new(project)
                { Tick = tick, Kind = DirectMidiChannelEventKind.PitchBend, Data1 = 0, Data2 = bend, Order = 1 });
        }
        var dir = Directory.CreateTempSubdirectory("midora-monitoring-state-");
        try
        {
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "pack")) : null;
            CheckChannelState(project, SoundFontPath, [59, 60, 69, 70, 120, 241], separate ? 2 : 1, paged,
                (tick, state) =>
                {
                    if (tick < 60) return;
                    bool lastIsA = !separate && tick >= 70;
                    Assert.Equal(lastIsA ? 35u : 20u, state[MIDI_EVENT_EXPRESSION]);
                    Assert.Equal((lastIsA ? 76u : 60u) * 128, state[MIDI_EVENT_PITCH]);
                }, controller =>
                {
                    if (solo) controller.SetTrackSolo(project.PureMidiTracks[0].Id, true);
                    else controller.SetTrackMuted(project.PureMidiTracks[1].Id, true);
                });
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false)]
    [InlineData(true)]
    public void LogicalMappingFinalStateSurvivesStartAndSeek(bool isolated)
    {
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        EventInstrument instrument = new(project)
        {
            Name = "Expression and bend", TemplateLengthTicks = 240,
            RequiresChannelIsolation = isolated, ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff
        };
        SubVoice voice = new(project);
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) { Name = "Mapped channel" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { LengthTicks = 240 };
        track.Segments.Add(segment);
        segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 200, Note = 60, Velocity = 100 });
        voice.Events.Add(TemplateEvent.Note(project, 160, 24, 60, 80));
        foreach (var (tick, value) in new[] { (0, 80), (20, 20), (25, 30), (31, 40) })
            voice.Events.Add(TemplateEvent.ControlChange(project, tick, 11, value));

        var level = new LogicalParameterDefinition(project)
        {
            Name = "Level", Type = LogicalParameterType.Double, Minimum = 0, Maximum = 254, DefaultValue = 201
        };
        instrument.LogicalParameters.Add(level);
        LogicalParameterLane lane = new(project) { ParameterId = level.Id };
        segment.ParameterLanes.Add(lane);
        lane.Points.Add(new(project, 25, 70, CurveInterpolation.Step));
        // No explicit steps -> assign input. Only the combined value has to fit in a CC.
        Map(MidiValueTarget.ControlChange(11));
        Map(MidiValueTarget.ControlChange(11)).Steps.Add(new(project)
            { Operation = MappingOperation.Multiply, Source = MappingSource.Constant, Constant = 0.5 });

        voice.InitialState.RegisteredParameters[0] = 7 * 128;
        voice.Events.Add(new(project)
            { Kind = TemplateEventKind.RegisteredParameter, Number = 0, Tick = 20, Value = 12 * 128 });
        voice.Events.Add(new(project) { Tick = 20, Kind = TemplateEventKind.PitchBend, Value = 1024 });
        Map(MidiValueTarget.PitchBendRangeSemitones).Steps.Add(new(project)
            { Operation = MappingOperation.Add, Source = MappingSource.Constant, Constant = 1 });
        CheckChannelState(project, SoundFontPath, [1, 19, 20, 21, 24, 25, 26, 31, 32, 159], 1, false,
            (tick, state) =>
            {
                Assert.Equal(tick < 25 ? 101u : 35u, state[MIDI_EVENT_EXPRESSION]);
                Assert.Equal(tick < 20 ? 8u : 13u, state[MIDI_EVENT_PITCHRANGE]);
                Assert.Equal(tick < 20 ? 8192u : 9216u, state[MIDI_EVENT_PITCH]);
            }, controller => controller.SetTrackMuted(track.Id, true));

        LogicalParameterMapping Map(MidiValueTarget target)
        {
            LogicalParameterMapping mapping = new(project)
                { ParameterId = level.Id, SubVoiceId = voice.Id, Target = target };
            mapping.TargetSettings.Overflow = MappingOverflow.Fail;
            mapping.TargetSettings.Rounding = MappingRounding.Round;
            instrument.ParameterMappings.Add(mapping);
            return mapping;
        }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LogicalPreRollChannelStateAcrossSharedOrIsolatedLanes(bool isolated, bool handwritten)
    {
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        EventInstrument instrument = new(project)
        {
            Name = "Range", TemplateLengthTicks = 480, PreRollTicks = 48,
            RequiresChannelIsolation = isolated, ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff
        };
        SubVoice voice = new(project);
        if (handwritten)
        {
            voice.Events.Add(TemplateEvent.ControlChange(project, 4, 101, 0));
            voice.Events.Add(TemplateEvent.ControlChange(project, 5, 100, 0));
            voice.Events.Add(TemplateEvent.ControlChange(project, 6, 6, 12));
            voice.Events.Add(TemplateEvent.ControlChange(project, 7, 38, 0));
        }
        else voice.Events.Add(new(project)
            { Tick = 6, Kind = TemplateEventKind.PitchBendRange, Value = 12, SecondaryValue = 0 });
        voice.Events.Add(TemplateEvent.ControlChange(project, 9, 11, 58));
        voice.Events.Add(new(project) { Tick = 12, Kind = TemplateEventKind.PitchBend, Value = 1024 });
        voice.Events.Add(TemplateEvent.ControlChange(project, 120, 11, 82));
        voice.Events.Add(TemplateEvent.Note(project, 160, 40, 60, 80));
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack a = new(project) { Name = "Source" }, b = new(project) { Name = "Next" };
        var usage = ProjectGraphConstruction.AddIndependentLogicalTrack(project, a, instrument.Id);
        ProjectGraphConstruction.AddLogicalTrack(project, b, usage);
        Segment segment = new(project) { LengthTicks = 240 };
        segment.Notes.Add(new(project) { StartTick = 48, LengthTicks = 180, Note = 60, Velocity = 100 });
        a.Segments.Add(segment);
        List<long> ticks = [5, 6, 7, 8, 12, 15, 48, 119, 120, 121, 159];
        if (!isolated)
        {
            // B begins while A is still active. It inherits A's state during
            // Pre-Roll and must retain its own writes beyond A's segment end.
            Segment next = new(project) { ProjectStartTick = 144, LengthTicks = 336 };
            next.Notes.Add(new(project) { StartTick = 48, LengthTicks = 240, Note = 66, Velocity = 80 });
            b.Segments.Add(next);
            ticks.AddRange([144, 149, 150, 152, 153, 228, 239, 240, 241, 263, 264, 265]);
        }
        CheckChannelState(project, SoundFontPath, ticks.Order().ToArray(), 1, false,
            (tick, state) =>
            {
                Assert.Equal(tick < 6 ? 2u : 12u, state[MIDI_EVENT_PITCHRANGE]);
                if (tick >= 12) Assert.Equal(9216u, state[MIDI_EVENT_PITCH]);
                if (tick >= 9)
                    Assert.Equal(tick < 120 || !isolated && tick is >= 153 and < 264 ? 58u : 82u, state[MIDI_EVENT_EXPRESSION]);
            });
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(180)]
    public void ReuseAtTheCutHonorsSharedGateBoundaries(int next)
    {
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        project.GlobalResetDefaults.Controllers[11] = 77;
        EventInstrument instrument = new(project)
        {
            Name = "Reuse", TemplateLengthTicks = 480, RequiresChannelIsolation = false,
            ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff, OverlapPolicy = OverlapPolicy.Warn
        };
        SubVoice voice = new(project);
        voice.Events.Add(TemplateEvent.ControlChange(project, 60, 11, 40));
        voice.Events.Add(TemplateEvent.Note(project, 0, 16, 60, 80));
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) { Name = "Shared" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { LengthTicks = 480 };
        segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 120, Note = 60, Velocity = 100 });
        segment.Notes.Add(new(project) { StartTick = next, LengthTicks = 120, Note = 67, Velocity = 100 });
        track.Segments.Add(segment);
        CheckChannelState(project, SoundFontPath, [next - 1, next, next + 1, next + 59, next + 60], 1, false,
            (tick, state) => Assert.Equal(next >= 120 && tick >= next && tick < next + 60 ? 77u : 40u,
                state[MIDI_EVENT_EXPRESSION]));
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void FreshSyntheticNoteAfterRangeChangeMatchesContinuousPcm(bool logical, bool paged)
    {
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        if (logical)
        {
            EventInstrument instrument = new(project)
            {
                Name = "Tone", TemplateLengthTicks = 480, RootNote = 60,
                RequiresChannelIsolation = true, ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff
            };
            SubVoice voice = new(project);
            voice.Events.Add(new(project) { Tick = 8, Kind = TemplateEventKind.PitchBendRange, Value = 12, SecondaryValue = 0 });
            voice.Events.Add(new(project) { Tick = 24, Kind = TemplateEventKind.PitchBend, Value = 4096 });
            voice.Events.Add(TemplateEvent.ControlChange(project, 36, 11, 63));
            voice.Events.Add(TemplateEvent.Note(project, 120, 240, 60, 74));
            instrument.SubVoices.Add(voice);
            project.EventInstruments.Add(instrument);
            LogicalTrack track = new(project) { Name = "Test" };
            ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
            Segment segment = new(project) { LengthTicks = 480 };
            segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 470, Note = 60, Velocity = 100 });
            track.Segments.Add(segment);
        }
        else
        {
            var a = Fragment(project, 0, 480, -1);
            var b = Fragment(project, 0, 480, -1);
            void Control(MidiSegment s, long tick, int cc, int value) =>
                s.ChannelEvents.Add(new(project) { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange,
                    Data1 = cc, Data2 = value, Order = s.ChannelEvents.Count });
            Control(a, 8, 101, 0);
            Control(a, 8, 100, 0);
            Control(b, 8, 6, 12);
            Control(b, 8, 38, 0);
            a.ChannelEvents.Add(new(project) { Tick = 24, Kind = DirectMidiChannelEventKind.PitchBend, Data1 = 0, Data2 = 96 });
            Control(b, 36, 11, 63);
            b.Notes.Add(new(project) { StartTick = 120, LengthTicks = 240, Key = 60, NoteOnVelocity = 74, NoteOffOrder = 1 });
        }

        var dir = Directory.CreateTempSubdirectory("midora-tone-");
        try
        {
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "test.mpk")) : null;
            using var session = new ProjectCompilationSession(project, SoundFontPath);
            using var persistent = new PersistentBassMidiSoundFont(SoundFontPath);
            using var backend = new MonitoringWire();
            using var player = new PlaybackController(session, backend);
            var full = session.LastAttempt;
            var tempo = new TempoSampleMap(full.TicksPerQuarterNote, full.Tempos);
            float[] continuous = Decode(0, false);
            Assert.Contains(continuous, sample => Math.Abs(sample) > 1e-5f);
            foreach (long tick in new long[] { 9, 37, 65, 119, 120 })
            foreach (bool seek in new[] { false, true })
            {
                float[] actual = Decode(tick, seek);
                float error = continuous.Zip(actual, (a, b) => Math.Abs(a - b)).Max();
                Assert.True(error == 0, $"tick={tick}; seek={seek}; peak error={error}");
            }

            float[] Decode(long start, bool seek)
            {
                player.Start(seek ? 0 : start);
                if (seek)
                {
                    backend.PositionFrames = 500;
                    player.Update();
                    player.Seek(start);
                    backend.PositionFrames = 0;
                }
                var plan = backend.Plan;
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                using var renderer = new BassMidiRenderer(CrossWire(plan, dir.FullName, producer),
                    SoundFontPath, new(256, 256), new(0, 1, 100, limiterEnabled: false), null, 1, null, persistent);
                AdvanceDecoder(renderer, tempo.TickToSampleFrame(120, start, SampleRate));
                float[] buffer = new float[4096];
                AdvanceDecoder(renderer, buffer.Length / 2, buffer);
                player.Stop();
                return buffer;
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static readonly uint[] ChannelStateFields =
    [
        MIDI_EVENT_PROGRAM, MIDI_EVENT_CHANPRES, MIDI_EVENT_PITCH, MIDI_EVENT_PITCHRANGE,
        MIDI_EVENT_DRUMS, MIDI_EVENT_FINETUNE, MIDI_EVENT_COARSETUNE, MIDI_EVENT_BANK,
        MIDI_EVENT_BANK_LSB, MIDI_EVENT_MODULATION, MIDI_EVENT_VOLUME, MIDI_EVENT_PAN,
        MIDI_EVENT_EXPRESSION, MIDI_EVENT_SUSTAIN, MIDI_EVENT_CUTOFF, MIDI_EVENT_RESONANCE,
        MIDI_EVENT_RELEASE, MIDI_EVENT_ATTACK, MIDI_EVENT_DECAY
    ];

    // Use the actual playback controller and stream transport but no output device.
    // Without the limiter's look-ahead, a pull cannot apply the next distinct event frame.
    [SupportedOSPlatform("windows")]
    private void CheckChannelState(MidoraProject project, string font, long[] ticks, int unitCount,
        bool paged, Action<long, Dictionary<uint, uint>> check,
        Action<PlaybackController>? configureMonitoring = null)
    {
        using var session = new ProjectCompilationSession(project, font);
        using var persistent = new PersistentBassMidiSoundFont(font);
        using var backend = new MonitoringWire();
        using var player = new PlaybackController(session, backend);
        var full = session.LastAttempt;
        var tempo = new TempoSampleMap(full.TicksPerQuarterNote, full.Tempos);
        var dir = Directory.CreateTempSubdirectory("midora-offline-state-");
        Dictionary<(long Tick, int Unit, uint Field), uint> expected = [];
        List<string> deltas = [];
        try
        {
            player.Start(0);
            Decode(backend.Plan, ticks, "full");
            player.Stop();
            if (configureMonitoring is not null)
            {
                var before = backend.Plan;
                configureMonitoring(player);
                player.Start(0);
                Assert.False(backend.Plan.InitiallyDisabledSourceIndices.IsEmpty);
                Decode(backend.Plan, ticks, "monitored");
                int[] sources = backend.Plan.InitiallyDisabledSourceIndices.ToArray();
                Decode(before, ticks, "live", sources);
                player.Stop();
            }
            // Alternate which path gets the first compile and run the other
            // through the same session's warm entry. Do not compare Seek only
            // against a range just prepared by Start.
            for (int i = 0; i < ticks.Length; i++)
            {
                long tick = ticks[i];
                var first = RunCut(tick, seek: (i & 1) != 0);
                Assert.Equal(first, RunCut(tick, seek: (i & 1) == 0));
            }

            ScheduledPortMidiMessage[] RunCut(long tick, bool seek)
            {
                player.Start(seek ? 0 : tick);
                if (seek)
                {
                    backend.PositionFrames = Math.Min(1200, backend.Plan.TotalFrameCount / 2);
                    player.Update();
                    player.Seek(tick);
                    backend.PositionFrames = 0;
                }
                var first = FirstFrame(backend.Plan);
                Decode(backend.Plan, [tick], seek ? "seek" : "start");
                player.Stop();
                return first;
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
        _stateOutput.WriteLine($"cuts={ticks.Length}; units={unitCount}; states={expected.Count}; " +
            $"mismatches={deltas.Count}");
        Assert.Equal(ticks.Length * unitCount * 19, expected.Count);
        Assert.True(deltas.Count == 0, string.Join(Environment.NewLine, deltas.Take(32)));

        static ScheduledPortMidiMessage[] FirstFrame(MidiRenderPlan plan) =>
            plan.Ports.ToArray().SelectMany(p => p.Events.ToArray()
                .TakeWhile(e => e.SampleFrame == 0)
                .Select(e => new ScheduledPortMidiMessage(p.ZeroBasedPortNumber, e)))
                .Concat(plan.EventPageProvider?.Query(0, 1) ?? []).ToArray();

        void Decode(MidiRenderPlan plan, long[] positions, string path, int[]? switches = null)
        {
            Assert.Equal(paged, plan.EventPageProvider is not null);
            using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
            using var renderer = new BassMidiRenderer(CrossWire(plan, dir.FullName, producer),
                font, new(256, 256), new(0, 1, 100, limiterEnabled: false), null, 1, null, persistent);
            // Native state is readable only at its own frontier. A Unit kept
            // ahead while old raw frames bridge to it correctly reports FUTURE
            // controls. Exercise its PCM separately, here force the no-ring
            // fallback on actual changes and leave proven no-ops alone.
            long decoded = 0;
            var units = plan.Units.ToArray();
            Assert.Equal(unitCount, units.Length);
            Assert.Contains(units, unit => unit.CanonicalUnitNumber == 0);
            Assert.Equal(unitCount, renderer.UnitStreamCountForDiagnostics);
            bool muted = false;
            foreach (long tick in positions)
            {
                long through = path is "full" or "monitored" or "live"
                    ? tempo.TickToSampleFrame(tick, 0, SampleRate) + 1 : 1;
                long started = 0, before = renderer.PrivateFrames;
                bool rebuild = false;
                if (switches is not null)
                {
                    // The decision must follow the endpoint, not the ahead cursor.
                    muted = !muted;
                    var mask = switches.Select(index => muted
                        ? MidiMonitoringCommand.DisableSource(index)
                        : MidiMonitoringCommand.EnableSource(index)).ToArray();
                    rebuild = renderer.RequiresMonitoringReplacement(mask);
                    long target = rebuild ? Math.Min(plan.TotalFrameCount, through + 1024) : through - 1;
                    // Account for normal playback up to the test location separately.
                    // Do not charge a multi-minute forward decode to the switch itself.
                    AdvanceDecoder(renderer, target - decoded);
                    decoded = through - 1;
                    started = Environment.TickCount64;
                    if (rebuild)
                        ((IMonitoringResettableRenderSource)renderer).ResetForMonitoringColdStart(decoded, mask);
                }
                try { AdvanceDecoder(renderer, through - decoded); }
                finally
                {
                    if (switches is not null)
                        _stateOutput.WriteLine($"live tick={tick} endpoint={through - 1} muted={muted} render={renderer.RenderPositionFrames} " +
                            $"replayed={renderer.PrivateFrames - before} rebuild={rebuild} ms={Environment.TickCount64 - started}");
                }
                decoded = through;
                foreach (var unit in units)
                {
                    int number = unit.CanonicalUnitNumber;
                    Dictionary<uint, uint> actual = [];
                    foreach (uint field in ChannelStateFields)
                    {
                        uint value = renderer.GetChannelStateForDiagnostics(number / 16, number % 16, field);
                        actual.Add(field, value);
                        var key = (tick, number, field);
                        if (path == "full") expected.Add(key, value);
                        else if (expected[key] != value)
                            deltas.Add($"{path} tick={tick} unit={number} event={field}: {expected[key]} -> {value}");
                    }
                    if (number == 0 && path == "full")
                    {
                        check(tick, actual);
                        _stateOutput.WriteLine($"tick={tick} range={actual[MIDI_EVENT_PITCHRANGE]} " +
                            $"bend={actual[MIDI_EVENT_PITCH]}");
                    }
                }
            }
        }
    }

    private static unsafe void AdvanceDecoder(IAudioRenderSource renderer, long frames, float[]? capture = null)
    {
        long limit = Environment.TickCount64 + 30_000;
        float* scratch = stackalloc float[2 * 1024];
        int offset = 0;
        while (frames > 0)
        {
            var result = renderer.PullFrames(scratch, (int)Math.Min(frames, 1024));
            Assert.NotEqual(AudioPullStatus.Fault, result.Status);
            Assert.True(Environment.TickCount64 < limit, "Decoder stopped making progress.");
            if (result.FrameCount == 0) Thread.Sleep(1);
            if (capture is not null)
            {
                new ReadOnlySpan<float>(scratch, 2 * result.FrameCount).CopyTo(capture.AsSpan(offset));
                offset += 2 * result.FrameCount;
            }
            frames -= result.FrameCount;
        }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeChannelStateAcrossSelectorResetAndDenseCheckpoint(bool paged)
    {
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        var a = Fragment(project, 0, 480, -1);
        var b = Fragment(project, 0, 480, -1);
        long order = 0;
        void Send(MidiSegment s, long tick, int x, int y, DirectMidiChannelEventKind kind = DirectMidiChannelEventKind.ControlChange) =>
            s.ChannelEvents.Add(new(project) { Tick = tick, Kind = kind, Data1 = x, Data2 = y, Order = order++ });
        Send(a, 3, 101, 0);
        Send(a, 3, 100, 0);
        Send(b, 3, 6, 12);
        Send(b, 3, 38, 0);
        Send(a, 11, 0, 80, DirectMidiChannelEventKind.PitchBend);
        Send(b, 13, 121, 0);
        using (a.ChannelEvents.BeginBatchChangeAll())
            for (int i = 0; i < 16_417; i++) Send(a, 15, 1, i & 127);
        Send(b, 18, 11, 41);
        Send(b, 19, 73, 0, DirectMidiChannelEventKind.ChannelPressure);
        var dir = Directory.CreateTempSubdirectory("midora-reset-");
        try
        {
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "events.pack")) : null;
            CheckChannelState(project, SoundFontPath, [2, 3, 4, 11, 12, 13, 14, 15, 16, 19, 22, 120], 1, paged,
                (tick, state) =>
                {
                    if (tick >= 19) Assert.Equal((12u, 8192u, 32u, 41u, 73u),
                        (state[MIDI_EVENT_PITCHRANGE], state[MIDI_EVENT_PITCH], state[MIDI_EVENT_MODULATION],
                            state[MIDI_EVENT_EXPRESSION], state[MIDI_EVENT_CHANPRES]));
                });
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
