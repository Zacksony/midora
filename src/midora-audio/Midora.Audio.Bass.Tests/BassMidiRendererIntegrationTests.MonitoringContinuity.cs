using Midora.Audio.Bass.Tests.Console;
using Midora.AudioDevice;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Playback;
using System.Runtime.Versioning;
using static Midora.NativeInterops.BassMidi.BASSMIDI;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    [Theory, SupportedOSPlatform("windows")]
    [InlineData("controller", false, true)]
    [InlineData("controller", true, true)]
    [InlineData("controller", true, false)]
    [InlineData("separate", false, true)]
    [InlineData("separate", true, true)]
    [InlineData("shared", false, false)]
    [InlineData("shared", true, false)]
    [InlineData("shared", false, true)]
    [InlineData("same-key", true, true)]
    [InlineData("pedal", false, true)]
    [InlineData("pedal", true, true)]
    [InlineData("logical", false, true)]
    [InlineData("isolated", false, true)]
    [InlineData("mixed", true, true)]
    [InlineData("all-sound-off", false, true)]
    [InlineData("all-sound-off", true, false)]
    [InlineData("all-notes-off", true, true)]
    [InlineData("all-notes-off", false, false)]
    public void MonitoringSiblingAtEndpointMatchesTheUninterruptedReference(
        string scene, bool paged, bool prepare)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        bool logical = scene is "logical" or "isolated";
        const int end = 10_001;
        const int cut = 48_017;
        const int prefetched = 58_311;
        const int count = 34_313;
        MidoraId change;
        HashSet<MidoraId> active = [];
        if (logical)
        {
            var (a, b) = AddSharedVoices(project, 69);
            project.EventInstruments[0].RequiresChannelIsolation = scene == "isolated";
            active.Add(a.Id);
            change = b.Id;
        }
        else
        {
            Fragment(project, 0, end, 69);
            bool separate = scene == "separate";
            var b = Fragment(project, 0, end, -1, separateRoot: separate);
            if (scene != "controller")
                b.Notes.Add(new(project)
                {
                    StartTick = 20, LengthTicks = scene == "pedal" ? 640 : 3_500,
                    Key = scene == "same-key" ? 69 : 62, NoteOnVelocity = 110,
                    NoteOnOrder = 10, NoteOffOrder = 11
                });
            void Cc(int tick, int cc, int value) => b.ChannelEvents.Add(new(project)
                { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = cc, Data2 = value, Order = tick });
            Cc(40, 11, 90);
            Cc(1_200, 11, 58);
            Cc(1_400, 11, 100);
            if (scene is "pedal" or "all-notes-off") Cc(200, 64, 127);
            if (scene == "all-sound-off") Cc(1_040, 120, 0);
            if (scene == "all-notes-off") Cc(1_040, 123, 0);
            active.Add(project.PureMidiTracks[0].Id);
            change = project.PureMidiTracks[1].Id;
            if (scene == "mixed")
            {
                var (a, sibling) = AddSharedVoices(project, 71);
                active.Add(a.Id);
                active.Add(sibling.Id);
            }
        }
        var dir = Directory.CreateTempSubdirectory("midora-gp6-");
        try
        {
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "source")) : null;
            using var compiler = new MidoraCompiler();
            var compiled = compiler.CompileFull(project, new()
                { Purpose = CompilationPurpose.Playback, StartTick = 0, EndTick = end });
            Assert.True(compiled.IsConsumable, string.Join("; ", compiled.Diagnostics.Take(4)));
            float[] Run(bool switchAtEndpoint, bool directFade = false)
            {
                var plan = switchAtEndpoint ? MidiRenderPlanAdapter.CreateRealtime(compiled, SampleRate)
                    : MidiRenderPlanAdapter.CreateRealtime(compiled, SampleRate, active);
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                using var r = CreateRenderer(CrossWire(plan, dir.FullName, producer), 256);
                if (prepare) r.PrepareMonitoringContinuation(true, 250);
                AdvanceDecoder(r, switchAtEndpoint ? prefetched : cut);
                if (switchAtEndpoint)
                {
                    var mute = MidiMonitoringCommand.DisableSource(plan.FindSourceIndex(change.Value));
                    Assert.Equal(scene != "controller", r.RequiresMonitoringReplacement([mute]));
                    ((IMonitoringResettableRenderSource)r).ResetForMonitoringColdStart(cut, [mute]);
                    Assert.Equal(cut, r.PositionFrames);
                    if (directFade) r.BeginDirectMonitoringTransition();
                }
                float[] samples = new float[count * 2];
                AdvanceDecoder(r, count, samples);
                if (prepare && switchAtEndpoint && scene is "separate" or "controller" or "mixed")
                    Assert.InRange(r.BridgedFrames, prefetched - cut, long.MaxValue);
                if (switchAtEndpoint && (!prepare || scene == "shared"))
                    Assert.True(r.PrivateFrames > 0);
                Assert.Equal(cut + count, r.PositionFrames);
                Assert.InRange(r.ContinuationBytes, 0, 64 * 1024 * 1024);
                return samples;
            }
            var reference = Run(false);
            Assert.Contains(reference, s => s != 0);
            var actual = Run(true);
            SamePcm(reference, actual);
            if (scene == "all-sound-off") Assert.True(actual.AsSpan(12_000).IndexOfAnyExcept(0f) < 0);
            if (scene == "all-notes-off") Assert.Contains(actual.Skip(12_000), s => s != 0);
            if (scene == "shared" && !prepare)
            {
                // Non-rolling Worker path: fade the output, NOT the private history.
                float[] faded = Run(true, directFade: true);
                const int fade = SampleRate * 4 / 1_000;
                for (int i = 0; i < fade * 2; i++) reference[i] *= (i / 2) / (float)(fade - 1);
                SamePcm(reference, faded);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(5_000, 36, false)]
    [InlineData(6_000, 73, false)]
    [InlineData(7_000, 51, false)]
    [InlineData(5_000, 36, true)]
    [InlineData(6_000, 73, true)]
    [InlineData(7_000, 51, true)]
    public void MonitoringRestoresAtEndpointNotUiOrProducer(int cut, uint level, bool paged)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int end = 500;
        using var project = new MidoraProject(480);
        Fragment(project, 0, end, 60);
        var b = Fragment(project, 0, end, 67);
        foreach (var (tick, cc) in new[] { (40,36), (110,73), (130,51) })
            b.ChannelEvents.Add(new(project)
                { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = cc, Order = tick });
        var dir = Directory.CreateTempSubdirectory("midora-clock-");
        try
        {
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "pack")) : null;
            using var session = new ProjectCompilationSession(project, SoundFontPath);
            using var backend = new MonitoringWire();
            using var player = new PlaybackController(session, backend);
            player.Start(0);
            var plan = backend.Plan;
            using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
            backend.Producer = producer;
            using var r = new BassMidiRenderer(CrossWire(plan, dir.FullName, producer),
                SoundFontPath, new(256, 256), new(0, 1, 100, limiterEnabled: false));
            r.PrepareMonitoringContinuation(true, 250);
            AdvanceDecoder(r, 17_000);
            backend.PositionFrames = 6000;
            player.SetTrackMuted(project.PureMidiTracks[1].Id, true);
            Assert.True(backend.Sender.TryDequeue(out var off));
            ((IMonitoringResettableRenderSource)r).ResetForMonitoringColdStart(cut, [off.MonitoringCommand]);
            AdvanceDecoder(r, 1);
            Assert.Equal(level, r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_EXPRESSION));
            Assert.Equal(1u, r.GetPressedKeyCountForDiagnostics(0, 0));
            player.Stop();
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, -1)]
    [InlineData(true, -1)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public void MonitoringPreservesModesAndResetOrderAtTheCut(bool xg, int delta)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int cut = 6_000;
        foreach (bool resetLast in new[] { false, true })
        {
            var mode = xg ? MidiChannelModeSystemExclusiveKind.YamahaXgPartMode
                : MidiChannelModeSystemExclusiveKind.RolandGsPartMode;
            var reset = new ScheduledMidiMessage(cut, MidiMessage.ControlChange(0, 121, 0), 1);
            var level = new ScheduledMidiMessage(cut, MidiMessage.ControlChange(0, 11, 37), 0);
            ScheduledMidiMessage[] events = [
                new(0, MidiMessage.ControlChange(0, 11, 80), 0),
                ScheduledMidiMessage.CreateChannelModeSystemExclusive(cut + delta, 0, new(mode, 0, 0x10, 1), 1),
                resetLast ? level : reset, resetLast ? reset : level
            ];
            MidiRenderPlan plan = new(SampleRate, 12_000,
                [new(0, events.OrderBy(e => e.SampleFrame).ToArray())], [10, 20]);
            using var r = new BassMidiRenderer(plan, SoundFontPath, new(256, 256), new(0, 1, 100, limiterEnabled: false));
            AdvanceDecoder(r, 9_000);
            ((IMonitoringResettableRenderSource)r).ResetForMonitoringColdStart(cut,
                [MidiMonitoringCommand.DisableSource(1)]);
            AdvanceDecoder(r, 1);
            Assert.Equal(resetLast ? 127u : 37u, r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_EXPRESSION));
            Assert.Equal(delta > 0 ? 0u : 1u, r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_DRUMS));
            AdvanceDecoder(r, 1);
            Assert.Equal(1u, r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_DRUMS));
        }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData("cold")]
    [InlineData("hot")]
    [InlineData("partial")]
    public void MonitoringCacheHitReconstructionSkipsUnchangedPcmAndRetainsActiveKeys(string scenario)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-switch-").FullName;
        const int end = 4000, cut = 62_501;
        try
        {
            using var store = new AudioCacheSessionStore(dir, 32 * 1024 * 1024);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(480);
            Fragment(p, 0, end, 67);
            Fragment(p, 0, end, 64, 52);
            var other = Fragment(p, 0, end, 60, separateRoot: true);
            using var pack = PackFragments(p, Path.Combine(dir, "content"));
            AudioSegmentCacheStaging Stage(MidiRenderPlan source, string suffix) =>
                Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(source, access,
                    SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, Directory.CreateDirectory(Path.Combine(dir, suffix)).FullName));
            if (scenario != "cold")
            {
                using var warm = new MidoraCompiler();
                var clean = BoundaryPlan(p, warm, end);
                using var staging = Stage(clean, "complete");
                using var stream = MidiRenderEventStreamProducer.Create(staging.Plan, dir);
                RenderCachePlan(CrossWire(staging.Plan, dir, stream), staging.FilePath, 500, out _, staging.ReadManifestPath);
                staging.PublishCompleted(access, clean.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            }
            if (scenario == "partial") other.ChannelEvents.Add(new(p)
                { Tick = 100, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 30 });
            using var compiler = new MidoraCompiler();
            var original = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, EndTick = end });
            var filtered = MidiRenderPlanAdapter.CreateRealtime(original, SampleRate,
                new HashSet<MidoraId> { p.PureMidiTracks[0].Id, p.PureMidiTracks[2].Id });
            float[] expected;
            using (var producer = MidiRenderEventStreamProducer.Create(filtered, dir))
                expected = PullToBoundary(CrossWire(filtered, dir, producer), 257);

            using var stage = Stage(MidiRenderPlanAdapter.CreateRealtime(original, SampleRate), "play");
            var plan = stage.Plan;
            int hits = scenario == "hot" ? 2 : scenario == "partial" ? 1 : 0;
            Assert.Equal(hits, plan.Segments.ToArray().Count(s => s.PcmCacheHit));
            using var events = MidiRenderEventStreamProducer.Create(plan, dir)!;
            using var r = new BassMidiRenderer(CrossWire(plan, dir, events),
                SoundFontPath, new(500, 256), AudioMasterSettings.LimiterV2,
                stage.FilePath, cacheReadManifestPath: stage.ReadManifestPath);
            r.PrepareMonitoringContinuation(true, 100);
            AdvanceDecoder(r, cut + 30_000);
            if (hits == 2)
            {
                Assert.Equal(0, r.NativeSynthesisFrameCountForDiagnostics);
                Assert.Equal(0, events.Snapshot.EmittedRecordCount);
            }
            long before = r.NativeSynthesisFrameCountForDiagnostics;
            int muted = plan.FindSourceIndex(p.PureMidiTracks[1].Id.Value);
            ((IMonitoringResettableRenderSource)r).ResetForMonitoringColdStart(cut,
                [MidiMonitoringCommand.DisableSource(muted)]);
            float[] actual = new float[expected.Length - cut * 2];
            AdvanceDecoder(r, plan.TotalFrameCount - cut, actual);
            r.FinalizeCacheCapture();
            Assert.True(r.CacheCaptureInvalidated);
            SamePcm(expected[(cut * 2)..], actual);
            if (hits == 2) Assert.Equal(plan.TotalFrameCount, r.NativeSynthesisFrameCountForDiagnostics - before);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
    [Theory, SupportedOSPlatform("windows")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void MonitoringReenablePreservesUnchangedSiblingWithoutRetriggeringTheOldKey(
        bool paged, bool superseded)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int cut = 15_701, end = 1_601;
        var dir = Directory.CreateTempSubdirectory("midora-reverse-");
        try
        {
            float[] Run(bool change)
            {
                using var p = new MidoraProject(480);
                Fragment(p, 0, end, 67);
                var b = Fragment(p, 0, end, change || superseded ? 61 : -1, 60);
                b.Notes.Add(new(p)
                {
                    StartTick = 1_000, LengthTicks = 520, Key = 54, NoteOnVelocity = 100,
                    NoteOnOrder = 4, NoteOffOrder = 5
                });
                b.ChannelEvents.Add(new(p)
                    { Tick = 650, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 74, Order = 3 });
                using var pack = paged ? PackFragments(p, Path.Combine(dir.FullName, $"pack-{change}")) : null;
                using var compiler = new MidoraCompiler();
                var plan = BoundaryPlan(p, compiler, end);
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                using var r = CreateRenderer(CrossWire(plan, dir.FullName, producer), 256);
                r.PrepareMonitoringContinuation(false, 100);
                if (change)
                {
                    var target = (IMonitoringResettableRenderSource)r;
                    int i = plan.FindSourceIndex(p.PureMidiTracks[1].Id.Value);
                    AdvanceDecoder(r, cut + 5_000);
                    target.ResetForMonitoringColdStart(cut, [MidiMonitoringCommand.DisableSource(i)]);
                    int second = superseded ? cut : cut + 5_001;
                    if (!superseded) AdvanceDecoder(r, 10_000);
                    target.ResetForMonitoringColdStart(second, [MidiMonitoringCommand.EnableSource(i)]);
                    AdvanceDecoder(r, cut + 24_000 - second);
                }
                else AdvanceDecoder(r, cut + 24_000);
                var result = new float[68_000];
                AdvanceDecoder(r, result.Length / 2, result);
                return result;
            }

            var reference = Run(false);
            Assert.Contains(reference, s => s != 0);
            SamePcm(reference, Run(true));
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(true)]
    [InlineData(false)]
    public void MonitoringStopUsingExactSpanRestoresOnlyFutureOutput(bool cacheHit)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int cut = 12_531, end = 1_000;
        using var p = new MidoraProject(480);
        Fragment(p, 0, end, 67);
        Fragment(p, 0, end, 60, 45);
        using var compiler = new MidoraCompiler();
        var result = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, EndTick = end });
        var plan = MidiRenderPlanAdapter.CreateRealtime(result, SampleRate);
        Assert.Null(plan.EventPageProvider);
        var original = PullToBoundary(plan, 128);
        var filtered = MidiRenderPlanAdapter.CreateRealtime(result, SampleRate,
            new HashSet<MidoraId> { p.PureMidiTracks[0].Id });
        var expected = PullToBoundary(filtered, 256);
        var dir = Directory.CreateTempSubdirectory("midora-span-");
        try
        {
            string path = Path.Combine(dir.FullName, "span");
            using var r = CreateRenderer(plan, 256);
            File.WriteAllBytes(path, AudioPcmCachePayload.Encode(r.Format,
                cacheHit ? original : new float[original.Length]));
            using var span = new PlaybackSpanRenderSource(r, path, cacheHit);
            var prefix = new float[50_000];
            AdvanceDecoder(span, prefix.Length / 2, prefix);
            SamePcm(original[..prefix.Length], prefix);
            if (cacheHit) Assert.Equal(0, r.NativeSynthesisFrameCountForDiagnostics);
            span.ResetForMonitoringColdStart(cut,
                [MidiMonitoringCommand.DisableSource(plan.FindSourceIndex(p.PureMidiTracks[1].Id.Value))]);
            var actual = new float[expected.Length - 2 * cut];
            AdvanceDecoder(span, actual.Length / 2, actual);
            SamePcm(expected[(cut * 2)..], actual);
            Assert.Equal(!cacheHit, span.CacheCaptureInvalidated);
            Assert.Equal(plan.TotalFrameCount, span.PositionFrames);
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, DirectMidiChannelEventKind.NoteOff, 10)]
    [InlineData(true, DirectMidiChannelEventKind.NoteOff, 10)]
    [InlineData(false, DirectMidiChannelEventKind.NoteOn, 0)]
    [InlineData(true, DirectMidiChannelEventKind.NoteOn, 0)]
    [InlineData(true, DirectMidiChannelEventKind.NoteOn, 40)]
    [InlineData(true, DirectMidiChannelEventKind.ControlChange, 37)]
    [InlineData(false, DirectMidiChannelEventKind.ControlChange, 37)]
    public void MonitoringProofDoesNotConfuseRawEndpointsWithControls(
        bool paged, DirectMidiChannelEventKind kind, int value)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        var dir = Directory.CreateTempSubdirectory("midora-proof-");
        try
        {
            using var p = new MidoraProject(480);
            Fragment(p, 0, 800, 60);
            var b = Fragment(p, 0, 800, -1);
            b.ChannelEvents.Add(new(p) { Tick = 300, Kind = kind, Data1 = 60, Data2 = value });
            using var pack = paged ? PackFragments(p, Path.Combine(dir.FullName, "pack")) : null;
            using var compiler = new MidoraCompiler();
            var plan = BoundaryPlan(p, compiler, 800);
            using var stream = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
            using var r = CreateRenderer(CrossWire(plan, dir.FullName, stream), 256);
            var mute = MidiMonitoringCommand.DisableSource(plan.FindSourceIndex(p.PureMidiTracks[1].Id.Value));
            var other = MidiMonitoringCommand.DisableSource(plan.FindSourceIndex(p.PureMidiTracks[0].Id.Value));
            Assert.Equal(kind != DirectMidiChannelEventKind.ControlChange, r.RequiresMonitoringReplacement([mute]));
            Assert.True(r.RequiresMonitoringReplacement([mute, other]));
            Assert.Throws<ArgumentException>(() =>
                r.RequiresMonitoringReplacement([other, MidiMonitoringCommand.EnableSource(plan.SourceIds.Length)]));
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MonitoringBridgeDoesNotApplyFutureChannelStateEarly(bool paged, bool forceFallback)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int cut = 14_951, ahead = 33_777, end = 1_601;
        var dir = Directory.CreateTempSubdirectory("midora-future-");
        try
        {
            using var p = new MidoraProject(480);
            var a = Fragment(p, 0, end, 66);
            a.ChannelEvents.Add(new(p) { Tick = 300, Kind = DirectMidiChannelEventKind.ControlChange,
                Data1 = 11, Data2 = 33, Order = 3 });
            a.ChannelEvents.Add(new(p) { Tick = 302, Kind = DirectMidiChannelEventKind.PitchBend,
                Data1 = 0, Data2 = 96, Order = 4 });
            a.ChannelEvents.Add(new(p) { Tick = 900, Kind = DirectMidiChannelEventKind.ControlChange,
                Data1 = 11, Data2 = 81, Order = 5 });
            Fragment(p, 0, end, 62, separateRoot: true);
            using var pack = paged ? PackFragments(p, Path.Combine(dir.FullName, "pack")) : null;
            using var compiler = new MidoraCompiler();
            var full = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, EndTick = end });
            float[] Render(bool switchAtCut)
            {
                var plan = switchAtCut ? MidiRenderPlanAdapter.CreateRealtime(full, SampleRate)
                    : MidiRenderPlanAdapter.CreateRealtime(full, SampleRate, new HashSet<MidoraId> { p.PureMidiTracks[0].Id });
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                using var r = new BassMidiRenderer(CrossWire(plan, dir.FullName, producer),
                    SoundFontPath, new(256, 256), new(0, 1, 100, limiterEnabled: false));
                if (!forceFallback) r.PrepareMonitoringContinuation(true, 100);
                AdvanceDecoder(r, switchAtCut ? ahead : cut);
                if (switchAtCut)
                {
                    Assert.Equal(33u, r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_EXPRESSION));
                    ((IMonitoringResettableRenderSource)r).ResetForMonitoringColdStart(cut,
                        [MidiMonitoringCommand.DisableSource(plan.FindSourceIndex(p.PureMidiTracks[1].Id.Value))]);
                }
                var pcm = new float[80_000];
                AdvanceDecoder(r, 1, pcm);
                // The native state can already be future state. The audio at C
                // must still have the old expression and pitch in both cases.
                Assert.Equal(switchAtCut && !forceFallback ? 33u : 127u,
                    r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_EXPRESSION));
                var tail = new float[pcm.Length - 2];
                AdvanceDecoder(r, tail.Length / 2, tail);
                tail.CopyTo(pcm, 2);
                Assert.Equal(81u, r.GetChannelStateForDiagnostics(0, 0, MIDI_EVENT_EXPRESSION));
                if (switchAtCut) Assert.Equal(!forceFallback, r.BridgedFrames >= ahead - cut);
                return pcm;
            }
            var expected = Render(false);
            Assert.Contains(expected, x => x != 0);
            SamePcm(expected, Render(true));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void MonitoringAcrossTouchingFragmentsPreservesTheHardBoundary(bool paged, int delta)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        using var p = new MidoraProject(480);
        const int end = 1_601;
        const int edge = 500;
        int cut = edge * SampleRate / 960 + delta;
        var dir = Directory.CreateTempSubdirectory("midora-touching-");
        try
        {
            Fragment(p, 0, edge, 66);
            Fragment(p, edge, end, 68);
            Fragment(p, 0, end, 62, separateRoot: true);
            using var pack = paged ? PackFragments(p, Path.Combine(dir.FullName, "source")) : null;
            using var compiler = new MidoraCompiler();
            var full = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, EndTick = end });
            Assert.True(full.IsConsumable);
            float[] Render(bool change)
            {
                var plan = change ? MidiRenderPlanAdapter.CreateRealtime(full, SampleRate)
                    : MidiRenderPlanAdapter.CreateRealtime(full, SampleRate,
                        new HashSet<MidoraId> { p.PureMidiTracks[0].Id, p.PureMidiTracks[1].Id });
                using var stream = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                using var r = new BassMidiRenderer(CrossWire(plan, dir.FullName, stream),
                    SoundFontPath, new(256, 256), new(0, 1, 100, limiterEnabled: false));
                r.PrepareMonitoringContinuation(true, 100);
                AdvanceDecoder(r, change ? cut + 7_001 : cut);
                if (change)
                    ((IMonitoringResettableRenderSource)r).ResetForMonitoringColdStart(cut,
                        [MidiMonitoringCommand.DisableSource(plan.FindSourceIndex(p.PureMidiTracks[2].Id.Value))]);
                var output = new float[42_000];
                AdvanceDecoder(r, output.Length / 2, output);
                return output;
            }
            var reference = Render(false);
            Assert.Contains(reference, sample => sample != 0);
            SamePcm(reference, Render(true));
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MonitoringRepeatedChangesBeyondHistoryCapacityKeepOnlyCurrentlyAudibleNotes(
        bool paged, bool activateBridge)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int end = 2_240, firstCut = 6_057, step = 941, count = 70;
        var dir = Directory.CreateTempSubdirectory("midora-repeated-changes-");
        try
        {
            float[] Run(bool change)
            {
                using var p = new MidoraProject(480);
                Fragment(p, 0, end, 69);
                var b = Fragment(p, 0, end, change ? 60 : -1, 94);
                // Both B and C have a held note before the first mute. Neither
                // may return, but later starts and all intervening CCs must.
                var c = Fragment(p, 0, end, change ? 52 : -1, separateRoot: true);
                foreach (var s in new[] { b, c })
                {
                    s.ChannelEvents.Add(new(p) { Tick = 399, Kind = DirectMidiChannelEventKind.ControlChange,
                        Data1 = 11, Data2 = 34, Order = 3 });
                    s.ChannelEvents.Add(new(p) { Tick = 1_175, Kind = DirectMidiChannelEventKind.ControlChange,
                        Data1 = 11, Data2 = 83, Order = 4 });
                    s.Notes.Add(new(p) { StartTick = 1_600, LengthTicks = 570, Key = 63,
                        NoteOnVelocity = 87, NoteOnOrder = 5, NoteOffOrder = 6 });
                }
                using var pack = paged ? PackFragments(p, Path.Combine(dir.FullName, $"pack-{change}")) : null;
                using var compiler = new MidoraCompiler();
                var plan = BoundaryPlan(p, compiler, end);
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                using var r = new BassMidiRenderer(CrossWire(plan, dir.FullName, producer),
                    SoundFontPath, new(256, 256), new(0, 1, 100, limiterEnabled: false));
                if (activateBridge) r.PrepareMonitoringContinuation(false, 100);
                const int final = firstCut + (count - 1) * step;
                if (change)
                {
                    var target = (IMonitoringResettableRenderSource)r;
                    int bIndex = plan.FindSourceIndex(p.PureMidiTracks[1].Id.Value);
                    int cIndex = plan.FindSourceIndex(p.PureMidiTracks[2].Id.Value);
                    AdvanceDecoder(r, firstCut + 4_000);
                    for (int i = 0; i < count; i++)
                    {
                        int cut = firstCut + i * step;
                        MidiMonitoringCommand bCommand = i % 2 == 0
                            ? MidiMonitoringCommand.DisableSource(bIndex) : MidiMonitoringCommand.EnableSource(bIndex);
                        if (i == 0) target.ResetForMonitoringColdStart(cut,
                            [bCommand, MidiMonitoringCommand.DisableSource(cIndex)]);
                        else if (i == count - 1) target.ResetForMonitoringColdStart(cut,
                            [bCommand, MidiMonitoringCommand.EnableSource(cIndex)]);
                        else target.ResetForMonitoringColdStart(cut, [bCommand]);
                        if (cut != final) AdvanceDecoder(r, step + 5_000);
                    }
                }
                else AdvanceDecoder(r, final);
                float[] result = new float[2 * (plan.TotalFrameCount - final)];
                AdvanceDecoder(r, result.Length / 2, result);
                return result;
            }

            var expected = Run(false);
            Assert.Contains(expected, x => x != 0);
            SamePcm(expected, Run(true));
        }
        finally { dir.Delete(true); }
    }

    [Theory, SupportedOSPlatform("windows")]
    [InlineData(false)]
    [InlineData(true)]
    public void MonitoringChangesPlaybackButNotCanonicalSmfOrOfflinePcm(bool paged)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        using var project = new MidoraProject(480);
        const int end = 960;
        project.Conductor.EndMarker = new(project, end);
        Fragment(project, 0, end, 69, cc: 49);
        Fragment(project, 0, end, 55);
        var dir = Directory.CreateTempSubdirectory("midora-filter-consumers-");
        try
        {
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "content")) : null;
            using var session = new ProjectCompilationSession(project, SoundFontPath);
            using var backend = new MonitoringWire();
            using var player = new PlaybackController(session, backend);
            float[] Decode(MidiRenderPlan plan)
            {
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                return PullToBoundary(CrossWire(plan, dir.FullName, producer), 257);
            }
            (byte[] File, float[] Audio) Files()
            {
                using var compiler = new MidoraCompiler();
                var file = compiler.CompileFull(project, new() { Purpose = CompilationPurpose.MidiExport, EndTick = end });
                var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
                {
                    CompiledResult = file, ConductorTrackName = "Monitoring", LogicalTracks = []
                });
                Assert.True(encoded.Succeeded, string.Join("; ", encoded.Diagnostics));
                var audio = compiler.CompileFull(project, new() { Purpose = CompilationPurpose.AudioRender, EndTick = end });
                return (encoded.FileBytes, Decode(MidiRenderPlanAdapter.Create(audio, SampleRate)));
            }

            var before = Files();
            var fingerprint = session.CompileForPlayback(0, end).Fingerprint;
            player.Start();
            var normal = Decode(backend.Plan);
            player.SetTrackMuted(project.PureMidiTracks[0].Id, true);
            player.SetTrackSolo(project.PureMidiTracks[1].Id, true);
            player.Stop();
            player.Start();
            var filtered = Decode(backend.Plan);
            player.Stop();
            Assert.Contains(filtered, s => s != 0);
            Assert.False(normal.AsSpan().SequenceEqual(filtered));
            Assert.Equal(fingerprint, session.CompileForPlayback(0, end).Fingerprint);
            var after = Files();
            Assert.NotEmpty(before.File);
            Assert.Equal(before.File, after.File);
            Assert.Contains(before.Audio, s => s != 0);
            SamePcm(before.Audio, after.Audio);
        }
        finally { dir.Delete(true); }
    }
}
