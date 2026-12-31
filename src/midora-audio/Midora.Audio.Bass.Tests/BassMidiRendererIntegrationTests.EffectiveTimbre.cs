using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Midora.Application;
using Midora.Audio.Bass.Tests.Console;
using Midora.AudioDevice.Wave;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Playback;
using static Midora.NativeInterops.BassMidi.BASSMIDI;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DisconnectedRootStartsWithTheProjectTimbreAtEveryCut(bool paged, bool freshPc)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        var dir = Directory.CreateTempSubdirectory("midora-gap-sound-");
        try
        {
            string font = Path.Combine(dir.FullName, "bank.sf2");
            PresetTestFont.Write(font);
            using var project = new MidoraProject(480);
            project.GlobalResetDefaults.BankMsb = 5;
            project.GlobalResetDefaults.Program = 12;
            MidiSegment first = Fragment(project, 0, 120, -1);
            first.ChannelEvents.Add(new(project)
                { Tick = 0, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 0, Data2 = 9, Order = 1 });
            first.ChannelEvents.Add(new(project)
                { Tick = 0, Kind = DirectMidiChannelEventKind.ProgramChange, Data1 = 12, Order = 2 });
            MidiSegment last = Fragment(project, 240, 480, -1);
            if (freshPc)
                last.ChannelEvents.Add(new(project)
                    { Tick = 60, Kind = DirectMidiChannelEventKind.ProgramChange, Data1 = 12, Order = 1 });
            last.Notes.Add(new(project)
            {
                StartTick = 96, LengthTicks = 120, Key = 60, NoteOnVelocity = 100,
                NoteOffVelocity = 50, NoteOnOrder = 2, NoteOffOrder = 3
            });
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "content")) : null;
            using var compiler = new MidoraCompiler();
            foreach (int cut in new[] { 0, 120, 180, 240, 241, 300, 301, 336 })
            {
                var result = compiler.CompileFull(project, new()
                    { Purpose = CompilationPurpose.AudioRender, StartTick = cut, EndTick = 480 });
                Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics.Take(3)));
                var plan = MidiRenderPlanAdapter.Create(result, SampleRate);
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                var decoded = CrossWire(plan, dir.FullName, producer);
                using var renderer = new BassMidiRenderer(decoded, font, new(256, 256),
                    new(0, 1, 100, limiterEnabled: false));
                var samples = new float[(460 - cut) * 100];
                AdvanceDecoder(renderer, samples.Length / 2, samples);
                CheckTone(samples, (336 - cut) * 50, 400);
                Assert.Equal([0, 652], decoded.ReferencedPresetKeys.ToArray());
            }
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LogicalReactivationUsesProjectInitialBankNotThePreviousProgramOrReset(
        bool isolated, bool viaController)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        using var project = new MidoraProject(480);
        project.GlobalResetDefaults.BankMsb = 9;
        project.GlobalResetDefaults.Program = 12;
        if (viaController) project.GlobalInitialState.Controllers[0] = 5;
        else project.GlobalInitialState.BankMsb = 5;
        EventInstrument instrument = new(project)
        {
            Name = "Reuse", TemplateLengthTicks = 240, RootNote = 60,
            RequiresChannelIsolation = isolated, ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff
        };
        SubVoice voice = new(project);
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) { Name = "Reuse" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { LengthTicks = 480 };
        track.Segments.Add(segment);
        foreach (int start in new[] { 0, 240 })
            segment.Notes.Add(new(project) { StartTick = start, LengthTicks = 240, Note = 60, Velocity = 100 });

        voice.InitialState.Program = 12;
        voice.Events.Add(TemplateEvent.Note(project, 24, 88, 60, 100));
        voice.Events.Add(TemplateEvent.ControlChange(project, 120, 0, 9));
        voice.Events.Add(TemplateEvent.Program(project, 120, 12));
        voice.Events.Add(TemplateEvent.Note(project, 128, 88, 60, 100));

        var dir = Directory.CreateTempSubdirectory("midora-reused-bank-");
        try
        {
            string font = Path.Combine(dir.FullName, "bank.sf2");
            PresetTestFont.Write(font);
            using var compiler = new MidoraCompiler();
            using var persistent = new PersistentBassMidiSoundFont(font);
            foreach (int cut in new[] { 0, 24, 119, 120, 121, 239, 240, 241, 264, 360, 368 })
            {
                var result = compiler.CompileFull(project, new()
                    { Purpose = CompilationPurpose.Playback, StartTick = cut, EndTick = 480 });
                Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics.Take(3)));
                var plan = MidiRenderPlanAdapter.Create(result, SampleRate);
                Assert.Equal(cut <= 264 ? [0, 652, 1164] : new[] { 0, 1164 }, plan.ReferencedPresetKeys.ToArray());
                using var renderer = new BassMidiRenderer(plan, font, new(256, 256),
                    new(0, 1, 100, limiterEnabled: false), null, 1, null, persistent);
                var samples = new float[(460 - cut) * 100];
                AdvanceDecoder(renderer, samples.Length / 2, samples);
                foreach (int t in new[] { 24, 128, 264, 368 })
                    if (t >= cut) CheckTone(samples, (t - cut) * 50, t % 240 == 24 ? 400 : 800);
            }
        }
        finally { dir.Delete(true); }
    }

    // A pending bank must survive the controller reset barrier without
    // choosing the next sound early, even across two input tracks.
    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BankAcrossControllerResetFollowsTheNextPc(bool paged, bool bankFirst)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        using var project = new MidoraProject(480);
        var a = Fragment(project, 0, 480, -1);
        var b = Fragment(project, 0, 480, -1);
        void Send(MidiSegment s, long tick, int x, int y = 0,
            DirectMidiChannelEventKind kind = DirectMidiChannelEventKind.ControlChange)
            => s.ChannelEvents.Add(new(project)
            { Tick = tick, Kind = kind, Data1 = x, Data2 = y, Order = s.ChannelEvents.Count });

        Send(a, 0, 0, 5);
        Send(b, 0, 12, kind: DirectMidiChannelEventKind.ProgramChange);
        Send(b, 9, 11, 50);
        Send(bankFirst ? a : b, 12, 0, 9);
        Send(bankFirst ? b : a, 12, 121);
        Send(a, 24, 11, 99);
        Send(b, 216, 12, kind: DirectMidiChannelEventKind.ProgramChange);
        foreach (int tick in new[] { 48, 264 })
            b.Notes.Add(new(project) { StartTick = tick, LengthTicks = 96, Key = 60,
                NoteOnVelocity = 100, NoteOffVelocity = 50, NoteOnOrder = tick, NoteOffOrder = tick + 1 });

        var dir = Directory.CreateTempSubdirectory("midora-pending-bank-");
        try
        {
            string font = Path.Combine(dir.FullName, "test.sf2");
            PresetTestFont.Write(font);
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "content")) : null;
            int[] cuts = [0, 9, 11, 12, 13, 24, 48, 150, 215, 216, 217, 264];
            CheckChannelState(project, font, cuts.Select(t => (long)t).ToArray(), 1, paged, (t, state) =>
            {
                if (t >= 24) Assert.Equal(99u, state[MIDI_EVENT_EXPRESSION]);
            });
            using var compiler = new MidoraCompiler();
            foreach (int cut in cuts)
            {
                var compiled = compiler.CompileFull(project, new()
                    { Purpose = CompilationPurpose.Playback, StartTick = cut, EndTick = 480 });
                Assert.True(compiled.IsConsumable, string.Join("; ", compiled.Diagnostics.Take(3)));
                var plan = MidiRenderPlanAdapter.Create(compiled, SampleRate);
                Assert.Equal(cut <= 48 ? [0, 652, 1164] : new[] { 0, 1164 }, plan.ReferencedPresetKeys.ToArray());
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                var decoded = CrossWire(plan, dir.FullName, producer);
                Assert.Equal(paged, decoded.EventStreamDescriptor is not null);
                Assert.Equal(plan.ReferencedPresetKeys.ToArray(), decoded.ReferencedPresetKeys.ToArray());
                using var renderer = new BassMidiRenderer(decoded, font, new(256, 256),
                    new(0, 1, 100, limiterEnabled: false));
                var samples = new float[(384 - cut) * 100];
                AdvanceDecoder(renderer, samples.Length / 2, samples);
                if (cut <= 48) CheckTone(samples, (48 - cut) * 50, 400);
                CheckTone(samples, (264 - cut) * 50, 800);
            }
        }
        finally { dir.Delete(true); }
    }

    // The selected bank differs from the sounding bank between 12 and 480.
    // A state readback alone cannot distinguish choosing the sound prematurely.
    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EffectiveTimbreAndMappedParametersReachEveryConsumer(bool isolated)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        using var project = new MidoraProject(480);
        EventInstrument instrument = new(project)
        {
            Name = "State", TemplateLengthTicks = 960, RootNote = 60,
            RequiresChannelIsolation = isolated, ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff
        };
        SubVoice voice = new(project);
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) { Name = "Bank" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { LengthTicks = 960 };
        track.Segments.Add(segment);
        segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 900, Note = 60, Velocity = 100 });
        voice.InitialState.BankMsb = 5;
        voice.InitialState.Program = 12;
        voice.InitialState.RegisteredParameters[0] = 7 * 128;
        voice.Events.Add(TemplateEvent.ControlChange(project, 12, 0, 9));
        voice.Events.Add(TemplateEvent.ControlChange(project, 16, 11, 64));
        voice.Events.Add(new(project)
            { Tick = 20, Kind = TemplateEventKind.RegisteredParameter, Number = 0, Value = 12 * 128 });
        voice.Events.Add(new(project) { Tick = 20, Kind = TemplateEventKind.PitchBend, Value = 1024 });
        voice.Events.Add(new(project) { Tick = 49, Kind = TemplateEventKind.PitchBend, Value = 0 });
        voice.Events.Add(TemplateEvent.Note(project, 96, 160, 60, 100));
        voice.Events.Add(TemplateEvent.Program(project, 480, 12));
        voice.Events.Add(TemplateEvent.Note(project, 576, 160, 60, 100));
        var level = new LogicalParameterDefinition(project)
            { Name = "Fixed", Type = LogicalParameterType.Double, Maximum = 127, DefaultValue = 92 };
        instrument.LogicalParameters.Add(level);
        instrument.ParameterMappings.Add(new(project)
            { ParameterId = level.Id, SubVoiceId = voice.Id, Target = MidiValueTarget.ControlChange(11) });
        LogicalParameterMapping range = new(project)
            { ParameterId = level.Id, SubVoiceId = voice.Id, Target = MidiValueTarget.PitchBendRangeSemitones };
        range.Steps.Add(new(project)
            { Operation = MappingOperation.Add, Source = MappingSource.Constant, Constant = 1 });
        instrument.ParameterMappings.Add(range);

        var dir = Directory.CreateTempSubdirectory("midora-effective-sound-");
        try
        {
            string font = Path.Combine(dir.FullName, "bank.sf2");
            PresetTestFont.Write(font);
            long[] cuts = [1, 11, 12, 13, 16, 19, 20, 21, 49, 95, 96, 97, 479, 480, 481, 576];
            CheckChannelState(project, font, cuts, 1, false, (tick, state) =>
            {
                Assert.Equal(tick < 12 ? 5u : 9u, state[MIDI_EVENT_BANK]);
                Assert.Equal(12u, state[MIDI_EVENT_PROGRAM]);
                Assert.Equal(92u, state[MIDI_EVENT_EXPRESSION]);
                Assert.Equal(tick < 20 ? 8u : 13u, state[MIDI_EVENT_PITCHRANGE]);
                Assert.Equal(tick is >= 20 and < 49 ? 9216u : 8192u, state[MIDI_EVENT_PITCH]);
            });

            using var session = new ProjectCompilationSession(project, font);
            using var backend = new MonitoringWire();
            using var player = new PlaybackController(session, backend);
            using var persistent = new PersistentBassMidiSoundFont(font);
            player.Start(0);
            float[] continuous = Decode(backend.Plan, 0);
            player.Stop();
            CheckTone(continuous, 96 * 50, 400);
            CheckTone(continuous, 576 * 50, 800);
            foreach (long cut in cuts)
            foreach (bool seek in new[] { false, true })
            {
                player.Start(seek ? 0 : cut);
                if (seek)
                {
                    backend.PositionFrames = 1200;
                    player.Update();
                    player.Seek(cut);
                    backend.PositionFrames = 0;
                }
                CheckAttacks(Decode(backend.Plan, cut), cut);
                player.Stop();
            }

            var preview = new PreviewCompiler().CompileEventInstrument(project, new(instrument.Id, Pitch: 60,
                Velocity: 100, GateLengthTicks: 900, Tempo: 120));
            CheckAttacks(Decode(MidiRenderPlanAdapter.CreateRealtime(preview, SampleRate), 0), 0);

            using var compiler = new MidoraCompiler();
            foreach (long start in cuts.Prepend(0L))
            {
                var smf = compiler.CompileFull(project, new()
                    { Purpose = CompilationPurpose.MidiExport, StartTick = start, EndTick = 960 });
                var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
                {
                    CompiledResult = smf, ConductorTrackName = "Control",
                    LogicalTracks = [new(track.Id, new Dictionary<MidiExportChannelUnit, string> { [new(0, 0)] = "Bank" })]
                });
                Assert.True(encoded.Succeeded, string.Join("; ", encoded.Diagnostics));
                var parsed = new TimbreReader();
                StandardMidiFile.ScanType0Or1(new MemoryStream(encoded.FileBytes), parsed);
                Assert.Equal(start <= 96 ? [(96L - start, 5, 12), (576L - start, 9, 12)]
                    : new[] { (576L - start, 9, 12) }, parsed.Tones);
                Assert.All(parsed.Attacks, attack => Assert.Equal((92, 13, 0, 8192), attack));
                Assert.Equal(parsed.Tones.Count, parsed.Attacks.Count);
            }

            foreach (long cut in new long[] { 0, 13, 480 })
            {
                var result = compiler.CompileFull(project, new()
                    { Purpose = CompilationPurpose.AudioRender, StartTick = cut, EndTick = 960 });
                var plan = MidiRenderPlanAdapter.Create(result, SampleRate);
                CheckAttacks(Decode(plan, cut), cut);
                await CheckFileAsync(plan, cut, font, dir.FullName);
            }

            float[] Decode(MidiRenderPlan plan, long start)
            {
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                var decoded = CrossWire(plan, dir.FullName, producer);
                Assert.Equal(start <= 96 ? [0, 652, 1164] : new[] { 0, 1164 }, decoded.ReferencedPresetKeys.ToArray());
                using var renderer = new BassMidiRenderer(decoded, font, new(256, 256),
                    new(0, 1, 100, limiterEnabled: false), null, 1, null, persistent);
                var samples = new float[(740 - start) * 50 * 2];
                AdvanceDecoder(renderer, samples.Length / 2, samples);
                return samples;
            }

            void CheckAttacks(float[] samples, long start)
            {
                foreach (int tick in new[] { 96, 576 })
                {
                    if (tick < start) continue;
                    SamePcm(continuous.AsSpan(tick * 100, 12500).ToArray(),
                        samples.AsSpan((tick - (int)start) * 100, 12500).ToArray());
                }
            }
        }
        finally { dir.Delete(true); }
    }

    [SupportedOSPlatform("windows")]
    private static async Task CheckFileAsync(MidiRenderPlan plan, long cut, string font, string dir)
    {
        string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_FILE_WORKER");
        bool managed = string.IsNullOrWhiteSpace(formal);
        var worker = new BassMidiAudioFileRenderWorker(
            managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal!,
            NativeAudioIntegrationEnvironment.RequireNativeDirectory(), TimeSpan.FromSeconds(30),
            allowManagedTestWorker: managed);
        string output = Path.Combine(dir, $"render-{cut}.wav");
        SoundFontConfiguration[] fonts = [new(font, null)];
        int voices = BassMidiPolyphonyConfiguration.DefaultMaximumSampleVoicesPerUnitStream;
        await worker.PrepareAsync(new(fonts, SampleRate, voices, -0.1f));
        var result = await worker.RenderAsync(new(plan, fonts, SoundFontSetCacheIdentity, output, voices, -0.1f));
        var size = WaveFileValidation.ValidateInitialReleaseFile(output, SampleRate, plan.TotalFrameCount);
        Assert.Equal(size.FileByteCount, result.FileByteCount);
        Assert.Equal(plan.TotalFrameCount, result.FrameCount);
        Assert.Equal(0, result.RenderingThreadAllocatedBytes);
        var wave = File.ReadAllBytes(output);
        float[] decoded = MemoryMarshal.Cast<byte, float>(wave.AsSpan(WaveFileSize.HeaderByteCount)).ToArray();
        using (var reference = new BassMidiRenderer(plan, font, new(voices, 1024), AudioMasterSettings.LimiterV2))
        {
            var expected = new float[checked((int)plan.TotalFrameCount * 2)];
            AdvanceDecoder(reference, plan.TotalFrameCount, expected);
            SamePcm(expected, decoded);
        }
        if (cut <= 96) CheckTone(decoded, (96 - (int)cut) * 50, 400);
        CheckTone(decoded, (576 - (int)cut) * 50, 800);
    }

    private sealed class TimbreReader : IStandardMidiFileStreamVisitor
    {
        private int _selected, _active, _program;
        private int _rh = -1, _rl = -1, _expression = -1, _semi = -1, _cent = -1, _wheel = 8192;
        public readonly List<(int Expression, int Semitones, int Cents, int Wheel)> Attacks = [];
        public readonly List<(long Tick, int Bank, int Program)> Tones = [];
        public void OnHeader(StandardMidiFileStreamHeader header) { }
        public void OnTrackStart(int sourceTrackIndex, long chunkByteCount) { }
        public bool ShouldReadPayload(int sourceTrackIndex, StandardMidiFileEventKind kind,
            byte type, int payloadByteCount) => false;
        public void OnTrackEnd(StandardMidiFileStreamTrackResult result) { }
        public void OnEvent(in StreamedStandardMidiFileEvent e)
        {
            if (e.Kind != StandardMidiFileEventKind.ChannelVoice) return;
            switch (e.Message.MessageType)
            {
                case MidiMessageType.ControlChange:
                    int value = e.Message.Byte2;
                    switch (e.Message.Byte1)
                    {
                        case 0: _selected = value; break;
                        case 11: _expression = value; break;
                        case 101: _rh = value; break;
                        case 100: _rl = value; break;
                        case 99 or 98: _rh = _rl = -1; break;
                        case 6 when _rh == 0 && _rl == 0: _semi = value; break;
                        case 38 when _rh == 0 && _rl == 0: _cent = value; break;
                    }
                    break;
                case MidiMessageType.PitchWheelChange:
                    _wheel = e.Message.Byte1 | (e.Message.Byte2 << 7);
                    break;
                case MidiMessageType.ProgramChange:
                    (_active, _program) = (_selected, e.Message.Byte1);
                    break;
                case MidiMessageType.NoteOn when e.Message.Byte2 > 0:
                    Tones.Add((e.Tick, _active, _program));
                    Attacks.Add((_expression, _semi, _cent, _wheel));
                    break;
            }
        }
    }
}
