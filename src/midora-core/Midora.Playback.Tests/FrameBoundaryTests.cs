using Midora.Audio;
using Midora.Midi;
using Midora.Domain;

namespace Midora.Playback.Tests;

public sealed partial class PlaybackTests
{
    private static MidoraProject FrameScore(bool covered = true, long start = 0, long length = 10_000)
    {
        MidoraProject project = new(32_767);
        project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 300m };
        if (!covered) return project;
        EventInstrument instrument = new(project) { Name = "Short", TemplateLengthTicks = 480 };
        SubVoice voice = new(project);
        voice.Events.Add(TemplateEvent.Note(project, 0, 480, 60, 100));
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        LogicalTrack track = new(project) { Name = "Track" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        Segment segment = new(project) { ProjectStartTick = start, LengthTicks = length };
        segment.Notes.Add(new(project) { LengthTicks = length, Note = 60, Velocity = 100 });
        track.Segments.Add(segment);
        return project;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task FrameBoundaryZeroRangeReleasesPlaybackAndInvalidatesOnlyZeroLoop(bool covered, bool loop)
    {
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = FrameScore(covered);
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend);
            if (loop) playback.SetLoop(new(830, 831));
            List<PlaybackState> states = [];
            playback.StateChanged += (_, _) => states.Add(playback.State);
            await playback.StartAsync(loop ? 0 : 830, 831);
            await playback.UpdateAsync();
            Assert.Equal([PlaybackState.Preparing, PlaybackState.Stopped], states);
            Assert.Null(playback.LoopRange);
            Assert.Null(playback.LastError);
            Assert.Equal(loop ? SkippedAudioRange.Loop : SkippedAudioRange.Playback, playback.LastSkippedRange);
            Assert.Equal(PlaybackTaskKind.None, playback.ActiveTaskKind);
            Assert.False(session.EditsLocked);
            Assert.Empty(backend.CacheModes);
            Assert.Equal(0, backend.StartCount);
            Assert.Equal(PlaybackTaskKind.None, backend.Reserved);
            Assert.Equal(1, backend.UnusedOutputCount);
            Assert.Equal(loop ? 0 : 830, playback.CurrentTick);
            await playback.StartAsync(830, 832);
            Assert.Equal(1, backend.LastStartedPlan!.TotalFrameCount);
            await playback.StopAsync();
            Assert.Null(playback.LastSkippedRange);
        }
        finally { File.Delete(font); }
    }

    [Theory]
    [InlineData(StopCursorBehavior.ReturnToPlaybackStart, 10)]
    [InlineData(StopCursorBehavior.StayAtStoppedTick, 830)]
    public async Task FrameBoundarySeekDrainsOldRunAndZeroRestartHonorsStopAnchor(StopCursorBehavior behavior, long expected)
    {
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = FrameScore(false);
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend, stopCursorBehavior: behavior);
            await playback.StartAsync(10, 831);
            await playback.SeekAsync(830);
            Assert.Equal(1, backend.StartCount);
            Assert.Equal(1, backend.StopCount);
            Assert.Equal(PlaybackState.Stopped, playback.State);
            Assert.Equal(expected, playback.CurrentTick);
            Assert.Equal(SkippedAudioRange.Playback, playback.LastSkippedRange);
            Assert.False(session.EditsLocked);
            playback.Start(0, 831);
            await playback.SetLoopAsync(new(830, 831));
            Assert.Equal(2, backend.StartCount);
            Assert.Equal(2, backend.StopCount);
            Assert.Equal(SkippedAudioRange.Loop, playback.LastSkippedRange);
            Assert.Null(playback.LoopRange);
            Assert.False(session.EditsLocked);
        }
        finally { File.Delete(font); }
    }

    [Fact]
    public void FrameBoundaryPreviewUsesFinalRangeAndPreservesCursorAndLoop()
    {
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = FrameScore(start: 830, length: 1);
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend);
            playback.Seek(88);
            playback.SetLoop(new(10, 20));
            playback.StartSegmentPreview(project.Tracks[0].Id, project.Tracks[0].Segments[0].Id);
            Assert.Equal(PlaybackState.Stopped, playback.State);
            Assert.Equal(SkippedAudioRange.Preview, playback.LastSkippedRange);
            Assert.Equal(new TickRange(10, 20), playback.LoopRange);
            Assert.Equal(88, playback.CurrentTick);
            Assert.False(session.EditsLocked);
            Assert.Equal(0, backend.StartCount);
            Assert.Equal(PlaybackTaskKind.None, backend.Reserved);
            Assert.Equal(1, backend.UnusedOutputCount);
            playback.StartEventInstrumentPreview(new(project.EventInstruments[0].Id, GateLengthTicks: 1, Tempo: 300));
            Assert.Equal(PlaybackState.Playing, playback.State);
            Assert.True(backend.LastStartedPlan!.TotalFrameCount > 0);
            Assert.Null(playback.LastSkippedRange);
            playback.Stop();
        }
        finally { File.Delete(font); }
    }

    [Fact]
    public void FrameBoundarySilentWarmupDoesNotPublishEmptyPlanOrMaskNewRate()
    {
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = FrameScore(length: 1);
            project.Conductor.EndMarker = new(project, 1);
            using ProjectCompilationSession session = new(project, font);
            Assert.Equal(1, session.CompileForPlayback(0, null).EndTick);
            var count = session.PreparationStorage.CachedEntries;
            session.PrewarmDefaultRealtimeRenderPlan(48_000);
            Assert.Equal(count, session.PreparationStorage.CachedEntries);
            FakeBackend backend = new() { ActualSampleRate = 96_000 };
            using PlaybackController playback = new(session, backend);
            playback.Start();
            Assert.Equal(1, backend.LastStartedPlan!.TotalFrameCount);
            Assert.Null(playback.LastSkippedRange);
            playback.Stop();
        }
        finally { File.Delete(font); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(243)]
    [InlineData(12000)]
    public void FrameBoundarySubFrameHeldReleasePreservesConsumedPrefix(int frontier)
    {
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = FrameScore();
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend);
            playback.StartHeldEventInstrumentPreview(new(project.EventInstruments[0].Id, Pitch: 60, Tempo: 300m));
            var previous = backend.LastStartedPlan!;
            Assert.True(previous.TotalFrameCount > frontier);
            backend.PositionFrames = frontier == 0 ? 0 : frontier - 1;
            backend.ExplicitRenderPositionFrames = frontier;
            var report = playback.EndHeldPreviewGate(1);
            Assert.Equal(frontier, report.ProducerFrontierFrame);
            var current = backend.LastStartedPlan!;
            Assert.True(current.TotalFrameCount >= frontier);
            Assert.Equal(previous.Ports[0].Events.ToArray().Where(e => e.SampleFrame < frontier),
                current.Ports[0].Events.ToArray().Where(e => e.SampleFrame < frontier));
            Assert.Null(playback.LastSkippedRange);
            Assert.False(playback.IsHeldPreviewGateOpen);
            playback.Stop();
            Assert.False(session.EditsLocked);
        }
        finally { File.Delete(font); }
    }

    [Fact]
    public void FrameBoundaryHalfFrameAtLongOriginAndAcrossTemposRoundOnce()
    {
        long origin = long.MaxValue - 1000;
        TempoSampleMap late = new(4000, [new(origin, 240)]);
        Assert.Equal(1, late.TickToSampleFrame(origin + 1, origin, 8000));
        TempoSampleMap different = new(8000, [new(0, 240), new(origin + 1, 240)]);
        Assert.Equal(1, different.TickToSampleFrame(origin + 2, origin, 8000));
        TempoSampleMap tempo = new(16000, [new(origin, 120), new(origin + 1, 240)]);
        Assert.Equal(0, tempo.TickToSampleFrame(origin + 2, origin, 8000));
        Assert.Equal(1, tempo.TickToSampleFrame(origin + 3, origin, 8000));
    }

    [Fact]
    public void FrameBoundaryPositiveLoopSkipsZeroHeadOnStartAndSeekWithoutLosingAnchor()
    {
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = FrameScore(false);
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend);
            playback.SetLoop(new(800, 831));
            playback.Start(830);
            Assert.Equal(9, backend.LastStartedPlan!.TotalFrameCount);
            Assert.Equal(1, backend.StartCount);
            backend.IsCompleted = true;
            playback.Update();
            Assert.Equal(9, backend.LastStartedPlan.TotalFrameCount);
            playback.Stop();
            Assert.Equal(830, playback.CurrentTick);

            playback.Start(750);
            playback.Seek(830);
            Assert.Equal(9, backend.LastStartedPlan.TotalFrameCount);
            Assert.Throws<ArgumentOutOfRangeException>(() => playback.Seek(832));
            playback.Stop();
            Assert.Equal(750, playback.CurrentTick);
            playback.Start(800);
            playback.Seek(831);
            Assert.Equal(PlaybackState.Stopped, playback.State);
            Assert.Equal(new TickRange(800, 831), playback.LoopRange);
        }
        finally { File.Delete(font); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrameBoundaryGroupReenableRestoresSharedRootStateInSourceOrder(bool paged)
    {
        string font = CreateTemporarySoundFont();
        string path = Path.ChangeExtension(font, ".mpk");
        try
        {
            using var project = FrameScore(false);
            var root = new MidiChannelRoot(project) { Name = "Root" };
            for (int i = 0; i < 5; i++)
            {
                var track = new PureMidiTrack(project) { Name = $"T{i}" };
                ProjectGraphConstruction.AddPureMidiTrack(project, root, track, addRoot: i == 0);
                var segment = new MidiSegment(project) { LengthTicks = 10000 };
                track.Segments.Add(segment);
                foreach ((int tick, int value) in new[] { (827, 25 + i), (828, 40 + i), (831, 75 + i) })
                    segment.ChannelEvents.Add(new(project) { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange,
                        Data1 = 20 + i, Data2 = value, Order = tick });
            }
            using var pack = paged ? SampleLifecycleTests.Page(project, path) : null;
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend);
            playback.Start(0, 10000);
            backend.PositionFrames = 243;
            playback.SetSharedGroupMuted(root.Id, true);
            backend.MonitoringCommands.Clear();
            playback.SetSharedGroupMuted(root.Id, false);
            var plan = backend.LastStartedPlan!;
            Assert.Equal(project.PureMidiTracks.Select(t =>
                MidiMonitoringCommand.EnableSource(plan.FindSourceIndex(t.Id.Value))), backend.MonitoringCommands);
            var cc = ExecutionEvents(plan).Select(item => item.Scheduled)
                .Where(e => e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 is >= 20 and < 25)
                .ToArray();
            Assert.Equal([25, 26, 27, 28, 29], cc.Where(e => e.SampleFrame == 242).Select(e => (int)e.Message.Byte2));
            Assert.Equal([40, 41, 42, 43, 44, 75, 76, 77, 78, 79],
                cc.Where(e => e.SampleFrame == 243).Select(e => (int)e.Message.Byte2));
            playback.Stop();
        }
        finally { File.Delete(font); File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MonitoringRestoreDoesNotConsumeEarlierTicksOfTheFirstUnplayedFrame(bool paged)
    {
        string font = CreateTemporarySoundFont();
        string path = Path.ChangeExtension(font, ".mpk");
        try
        {
            using var project = FrameScore(false);
            PureMidiTrack track = new(project) { Name = "Test" };
            ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
            MidiSegment segment = new(project) { LengthTicks = 10000 };
            track.Segments.Add(segment);
            segment.Notes.Add(new(project) { StartTick = 830, LengthTicks = 25, Key = 60, NoteOnVelocity = 100, NoteOffOrder = 1 });
            // 827 rounds to 242; 828..831 all round to 243.
            foreach ((int tick, int value) in new[] { (827, 25), (828, 40), (829, 41), (830, 42), (831, 43) })
                segment.ChannelEvents.Add(new(project) { Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange,
                    Data1 = 11, Data2 = value, Order = tick });
            using var pack = paged ? SampleLifecycleTests.Page(project, path) : null;
            using ProjectCompilationSession session = new(project, font);
            FakeBackend backend = new();
            using PlaybackController playback = new(session, backend);
            playback.Start(0, 10000);
            backend.PositionFrames = 243;
            playback.SetTrackMuted(track.Id, true);
            Assert.DoesNotContain(backend.MonitoringCommands, c => c.Kind == MidiMonitoringCommandKind.SendMessage
                && c.Message.MessageType == MidiMessageType.NoteOff);
            playback.SetTrackMuted(track.Id, false);
            Assert.All(backend.MonitoringCommands, c => Assert.Equal(MidiMonitoringCommandKind.SetSourceEnabled, c.Kind));
            var controllers = ExecutionEvents(backend.LastStartedPlan!).Select(e => e.Scheduled)
                .Where(e => e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 11).ToArray();
            Assert.Equal(25, controllers.Last(e => e.SampleFrame < 243).Message.Byte2);
            Assert.Equal([40, 41, 42, 43], controllers.Where(e => e.SampleFrame == 243).Select(e => (int)e.Message.Byte2));
            playback.Stop();
        }
        finally { File.Delete(font); File.Delete(path); }
    }
}
