using System.Runtime.Versioning;
using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;

namespace Midora.Playback.Tests;

public sealed partial class PlaybackTests
{
    private static MidoraProject MonitoringScore(bool logical = false)
    {
        MidoraProject project = logical ? CreateProject() : new(480);
        MidiChannelRoot root = new(project)
        {
            Name = "Shared", RoutingMode = MidiChannelRootRoutingMode.Fixed,
            FixedZeroBasedPort = 3, FixedZeroBasedChannel = 5
        };
        foreach (string name in new[] { "A", "B" })
        {
            PureMidiTrack track = new(project) { Name = name };
            ProjectGraphConstruction.AddPureMidiTrack(project, root, track, addRoot: name == "A");
            track.Segments.Add(new(project) { LengthTicks = 960 });
        }
        AddControl(project, 0, 10, 11, 43);
        project.PureMidiTracks[1].Segments.Single().Notes.Add(new(project)
        {
            StartTick = 0, LengthTicks = 720, Key = 60, NoteOnVelocity = 70, NoteOffOrder = 1
        });
        return project;
    }

    private static void AddControl(MidoraProject project, int track, long tick, int cc, int value)
    {
        var events = project.PureMidiTracks[track].Segments.Single().ChannelEvents;
        events.Add(new(project)
        {
            Kind = DirectMidiChannelEventKind.ControlChange, Tick = tick,
            Data1 = cc, Data2 = value, Order = 10 + events.Count
        });
    }

    private static bool IsSendLevel(MidiMessage message) =>
        message.MessageType == MidiMessageType.ControlChange && message.Byte1 is 91 or 93;

    [SupportedOSPlatform("windows")]
    private sealed class MonitoringPipe : IDisposable
    {
        public readonly SharedAudioWorkerControl Sender = SharedAudioWorkerControl.Create($"Midora-GP1-{Guid.NewGuid():N}");
        public readonly SharedAudioWorkerControl Worker;
        public MidiRenderEventStreamProducer? Producer { get; set; }
        public int LastSubmittedCount { get; private set; }
        public MonitoringPipe() => Worker = SharedAudioWorkerControl.Open(Sender.Name);

        public void Submit(ReadOnlySpan<MidiMonitoringCommand> batch)
        {
            Assert.False(batch.IsEmpty);
            LastSubmittedCount = batch.Length;
            if (!Sender.TryEnqueueMonitoringCommands(batch, Producer, rewindFrame: 4_800))
                throw new InvalidOperationException("Full command ring");
        }

        public MidiMonitoringCommand[] Receive()
        {
            var commands = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
            Assert.True(Worker.TryDequeuePlaybackCommand(commands, out var next, out int count));
            Assert.Equal(AudioWorkerControlCommandKind.Monitoring, next.Kind);
            Assert.False(Worker.HasQueuedCommands());
            return commands[..count];
        }

        public void Dispose() { Worker.Dispose(); Sender.Dispose(); }
    }

    [Theory]
    [InlineData(40, -1, 40, false)]
    [InlineData(-1, 36, 40, true)]
    [InlineData(40, 36, 40, false)]
    [InlineData(40, 36, 40, true)]
    [InlineData(0, 0, 40, false)]
    [InlineData(40, 36, 150, true)]
    [InlineData(-1, -1, 40, false)]
    public void MonitoringProjectionRoundTripsMuteAndSolo(int reverb, int chorus, int tick, bool paged)
    {
        if (!OperatingSystem.IsWindows()) return;
        string font = CreateTemporarySoundFont(), path = Path.ChangeExtension(font, ".mpk");
        try
        {
            using var project = MonitoringScore();
            var a = project.PureMidiTracks[0].Id;
            var b = project.PureMidiTracks[1].Id;
            if (reverb >= 0) AddControl(project, 0, tick, 91, reverb);
            if (chorus >= 0) AddControl(project, 0, tick == 40 ? 41 : tick, 93, chorus);
            using var pack = paged ? SampleLifecycleTests.Page(project, path) : null;
            using var session = new ProjectCompilationSession(project, font);
            using var pipe = new MonitoringPipe();
            var backend = new RecoveryBackend { OnMonitoring = pipe.Submit };
            using var player = new PlaybackController(session, backend);
            player.Start();
            backend.PositionFrames = 6_000;
            var plan = backend.LastStartedPlan!;
            var on = MidiMonitoringCommand.EnableSource(plan.FindSourceIndex(a.Value));
            var off = MidiMonitoringCommand.DisableSource(on.SourceIndex);
            var checkpoint = session.CompileForPlayback(120, null);
            var aState = checkpoint.EnumerateRangeRestores().Where(e => e.Source.TrackId == a).ToArray();
            Assert.Equal(paged, checkpoint.HasPagedPureMidiEvents);
            Assert.Equal((reverb >= 0 ? 1 : 0) + (chorus >= 0 ? 1 : 0),
                aState.Count(e => IsSendLevel(e.Message)));
            foreach (var send in aState.Where(e => IsSendLevel(e.Message)))
                Assert.Equal(tick >= 120 ? 0 : send.Message.Byte1 == 91 ? reverb : chorus, send.Message.Byte2);

            var expected = aState.Where(e => !IsSendLevel(e.Message))
                .Select(e => MidiMonitoringCommand.Send(3, e.Message)).Prepend(on).ToArray();
            Assert.Contains(MidiMonitoringCommand.Send(3, MidiMessage.ControlChange(5, 11, 43)), expected);
            player.SetTrackMuted(a, true);
            Assert.Equal(off, Assert.Single(pipe.Receive()));
            player.SetTrackMuted(a, false);
            Assert.Equal(expected, pipe.Receive());
            player.SetTrackSolo(b, true);
            Assert.Equal(off, Assert.Single(pipe.Receive()));
            player.SetTrackSolo(b, false);
            Assert.Equal(expected, pipe.Receive());
            player.Stop();
        }
        finally { File.Delete(font); File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MonitoringProjectionKeepsRepeatedSendsInEachSmfTrackButNotInAudio(bool paged)
    {
        string packPath = Path.Combine(Path.GetTempPath(), $"midora-{Guid.NewGuid():N}.mpk");
        try
        {
            using var project = MonitoringScore();
            AddControl(project, 0, 40, 91, 40);
            AddControl(project, 0, 40, 91, 40);
            AddControl(project, 1, 41, 93, 36);
            AddControl(project, 1, 45, 93, 0);
            using var pack = paged ? SampleLifecycleTests.Page(project, packPath) : null;
            using MidoraCompiler compiler = new();
            var full = compiler.CompileFull(project, new() { Purpose = CompilationPurpose.MidiExport });
            Assert.True(full.IsConsumable, string.Join("; ", full.Diagnostics));
            var canonical = full.QueryEventPages(0, 960).SelectMany(p => p.Items)
                .Where(e => IsSendLevel(e.Message)).ToArray();
            var direct = canonical.Where(e => e.Role == CanonicalEventRole.DirectMidi).ToArray();
            Assert.Equal([40L, 40L, 41L, 45L], direct.Select(e => e.Tick));
            Assert.Equal([40, 40, 36, 0], direct.Select(e => (int)e.Message.Byte2));
            Assert.Equal([91, 93], canonical.Where(e => e.Tick == 960 && e.Role == CanonicalEventRole.RootBoundaryCleanup)
                .Select(e => (int)e.Message.Byte1).Order());
            foreach (var plan in new[] { MidiRenderPlanAdapter.Create(full, 48000), MidiRenderPlanAdapter.CreateRealtime(full, 48000) })
            {
                var messages = plan.Ports.ToArray().SelectMany(p => p.Events.ToArray())
                    .Concat(plan.EventPageProvider?.Query(0, plan.TotalFrameCount).Select(p => p.Scheduled) ?? [])
                    .Select(e => e.Message).ToArray();
                Assert.Contains(MidiMessage.ControlChange(5, 11, 43), messages);
                Assert.DoesNotContain(messages, IsSendLevel);
                Assert.DoesNotContain(plan.UnitFragments.ToArray().SelectMany(f => f.Events.ToArray()),
                    e => IsSendLevel(e.Message));
            }
            var file = CanonicalMidiFileExporter.EncodeWholeProject(new()
            {
                CompiledResult = full, ConductorTrackName = "GP1", LogicalTracks = []
            });
            Assert.True(file.Succeeded, string.Join("; ", file.Diagnostics));
            var tracks = StandardMidiFile.ParseType0Or1(file.FileBytes).Tracks;
            Assert.Equal(3, tracks.Count);
            for (int i = 0; i < 2; i++)
            {
                var controls = tracks[i + 1].Events.Where(e => e.Kind == StandardMidiFileEventKind.ChannelVoice).ToArray();
                Assert.Equal((0L, MidiMessage.ControlChange(5, 91, 0)), (controls[0].Tick, controls[0].Message));
                Assert.Equal((0L, MidiMessage.ControlChange(5, 93, 0)), (controls[1].Tick, controls[1].Message));
                var owner = project.PureMidiTracks[i].Id;
                Assert.Equal(2, direct.Count(e => e.Source.TrackId == owner));
                Assert.Equal(canonical.Where(e => e.ExportTrackId == owner).Select(e => (e.Tick, e.Message)),
                    controls.Skip(2).Where(e => IsSendLevel(e.Message)).Select(e => (e.Tick, e.Message)));
            }
        }
        finally { File.Delete(packPath); }
    }

    [Theory]
    [InlineData("group")]
    [InlineData("batch")]
    [InlineData("reset")]
    [InlineData("logicalSolo")]
    public void MonitoringProjectionPreservesSourceOrderInBuffering(string action)
    {
        if (!OperatingSystem.IsWindows()) return;
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = MonitoringScore(logical: true);
            var root = project.MidiChannelRoots.Single().Id;
            var logical = project.Tracks.Single().Id;
            var ids = project.PureMidiTracks.Select(t => t.Id).ToArray();
            AddControl(project, 0, 40, 91, 40);
            AddControl(project, 1, 41, 93, 36);
            AddControl(project, 1, 42, 74, 91);
            using var session = new ProjectCompilationSession(project, font);
            using var pipe = new MonitoringPipe();
            var backend = new RecoveryBackend { OnMonitoring = pipe.Submit };
            using var player = new PlaybackController(session, backend);
            player.Start();
            backend.PositionFrames = 6_000;
            backend.IsBuffering = true;
            player.Update();
            Assert.Equal(PlaybackState.Buffering, player.State);
            var plan = backend.LastStartedPlan!;
            var sources = ids.Select(id => plan.FindSourceIndex(id.Value)).ToArray();
            void Toggle(bool enabled)
            {
                switch (action)
                {
                    case "group": player.SetSharedGroupMuted(root, enabled); break;
                    case "logicalSolo": player.SetTrackSolo(logical, enabled); break;
                    case "batch": player.ReplaceMonitoringStates(enabled ? ids : [], [], [], []); break;
                    case "reset" when enabled: player.ReplaceMonitoringStates(ids, [logical], [root], []); break;
                    case "reset": player.ResetMonitoringStates(); break;
                    default: throw new ArgumentException(nameof(action));
                }
            }
            Toggle(true);
            Assert.Equal([MidiMonitoringCommand.DisableSource(sources[0]), MidiMonitoringCommand.DisableSource(sources[1]),
                MidiMonitoringCommand.Send(3, MidiMessage.NoteOff(5, 60))], pipe.Receive());
            Toggle(false);
            var batch = pipe.Receive();
            Assert.Equal(sources.Select(MidiMonitoringCommand.EnableSource),
                batch.Where(c => c.Kind == MidiMonitoringCommandKind.SetSourceEnabled));
            Assert.DoesNotContain(batch, c => IsSendLevel(c.Message) || c.Message.MessageType == MidiMessageType.NoteOn);
            int second = Array.IndexOf(batch, MidiMonitoringCommand.EnableSource(sources[1]));
            Assert.Contains(MidiMonitoringCommand.Send(3, MidiMessage.ControlChange(5, 11, 43)), batch[..second]);
            Assert.Contains(MidiMonitoringCommand.Send(3, MidiMessage.ControlChange(5, 74, 91)), batch[second..]);
            Assert.Equal(PlaybackState.Buffering, player.State);
            backend.IsBuffering = false;
            player.Update();
            Assert.Equal(PlaybackState.Playing, player.State);
            player.Stop();
        }
        finally { File.Delete(font); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6_000)]
    [InlineData(47_999)]
    public void MonitoringProjectionKeepsTheSwitchEvenWhenNoRestoreIsSent(long position)
    {
        if (!OperatingSystem.IsWindows()) return;
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = MonitoringScore();
            AddControl(project, 1, 40, 91, 10);
            AddControl(project, 1, 41, 93, 0);
            var track = project.PureMidiTracks[1].Id;
            using var session = new ProjectCompilationSession(project, font);
            using var pipe = new MonitoringPipe();
            var backend = new RecoveryBackend { OnMonitoring = pipe.Submit };
            using var player = new PlaybackController(session, backend);
            player.Start();
            var plan = backend.LastStartedPlan!;
            Assert.Equal(48_000, plan.TotalFrameCount);
            backend.PositionFrames = position;
            int index = plan.FindSourceIndex(track.Value);
            if (position == 6_000)
            {
                var restores = session.CompileForPlayback(120, null).EnumerateRangeRestores()
                    .Where(e => e.Source.TrackId == track).ToArray();
                Assert.Equal(2, restores.Length);
                Assert.All(restores, e => Assert.True(IsSendLevel(e.Message)));
            }
            player.SetTrackMuted(track, true);
            Assert.Equal(MidiMonitoringCommand.DisableSource(index), pipe.Receive()[0]);
            player.SetTrackMuted(track, false);
            Assert.Equal(MidiMonitoringCommand.EnableSource(index), Assert.Single(pipe.Receive()));
            player.Stop();
        }
        finally { File.Delete(font); }
    }

    [Fact]
    public void MonitoringProjectionRejectsOneSlotShortThenCommitsExactlyAtCapacityAcrossWrap()
    {
        if (!OperatingSystem.IsWindows()) return;
        string font = CreateTemporarySoundFont(), path = Path.ChangeExtension(font, ".mpk");
        try
        {
            using var project = MonitoringScore();
            AddControl(project, 0, 40, 91, 40);
            AddControl(project, 0, 41, 93, 36);
            AddControl(project, 0, 180, 11, 75);
            var a = project.PureMidiTracks[0].Id;
            using var pack = SampleLifecycleTests.Page(project, path);
            using var session = new ProjectCompilationSession(project, font);
            using var pipe = new MonitoringPipe();
            var backend = new RecoveryBackend { OnMonitoring = pipe.Submit };
            using var player = new PlaybackController(session, backend);
            player.Start();
            backend.PositionFrames = 6_000;
            var plan = backend.LastStartedPlan!;
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, Path.GetDirectoryName(font)!));
            pipe.Producer = producer;
            using var events = MidiRenderEventStreamControl.Open(producer.Descriptor.ControlMapName);
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);

            void VerifyFuture(long generation, bool audible)
            {
                Assert.Equal(generation, events.ReadPublishedState().Generation);
                reader.Seek(6_000);
                reader.RequestThrough(plan.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted || reader.IsFaulted, TimeSpan.FromSeconds(5)));
                Assert.False(reader.IsFaulted);
                var cc = new List<ScheduledMidiMessage>();
                while (reader.TryDequeue(out var item))
                {
                    Assert.False(IsSendLevel(item.Scheduled.Message));
                    if (item.Scheduled.Message.PackedValue == MidiMessage.ControlChange(5, 11, 75).PackedValue)
                        cc.Add(item.Scheduled);
                }
                if (audible) Assert.Equal(9_000, Assert.Single(cc).SampleFrame);
                else Assert.Empty(cc);
            }

            VerifyFuture(0, true);
            int index = plan.FindSourceIndex(a.Value);
            var on = MidiMonitoringCommand.EnableSource(index);
            var off = MidiMonitoringCommand.DisableSource(index);
            var state = session.CompileForPlayback(120, null).EnumerateRangeRestores()
                .Where(e => e.Source.TrackId == a).ToArray();
            Assert.Equal(2, state.Count(e => IsSendLevel(e.Message)));
            var expected = state.Where(e => !IsSendLevel(e.Message))
                .Select(e => MidiMonitoringCommand.Send(3, e.Message)).Prepend(on).ToArray();
            player.SetTrackMuted(a, true);
            Assert.Equal(off, Assert.Single(pipe.Receive()));
            VerifyFuture(1, false);

            // Put exactly one more record than will allow this restore in
            // the ring. After one dequeue the restore wraps through slot 0.
            const int capacity = SharedAudioWorkerControl.CommandCapacity;
            int queued = capacity - expected.Length + 1;
            Assert.True(pipe.Sender.TryEnqueueMonitoringCommands(Enumerable.Repeat(off, queued).ToArray()));
            using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(pipe.Sender.Name);
            using var view = map.CreateViewAccessor();
            (long Read, long Write) Positions() => (view.ReadInt64(72), view.ReadInt64(80));
            var before = Positions();
            Assert.Equal((1L, 1L + queued), before);
            Assert.Equal("Full command ring", Assert.Throws<InvalidOperationException>(player.ResetMonitoringStates).Message);
            player.SetTrackMuted(a, true); // a failed reset must leave this a no-op
            Assert.Equal(before, Positions());
            VerifyFuture(1, false);
            Assert.True(pipe.Worker.TryDequeue(out var first));
            Assert.Equal(off, first.MonitoringCommand);
            player.ResetMonitoringStates();
            Assert.Equal((2L, 2L + capacity), Positions());
            var batch = pipe.Receive();
            Assert.Equal(capacity, batch.Length);
            Assert.All(batch[..(queued - 1)], item => Assert.Equal(off, item));
            Assert.Equal(expected, batch[(queued - 1)..]);
            VerifyFuture(2, true);
            player.ResetMonitoringStates();
            Assert.False(pipe.Worker.HasQueuedCommands());
            Assert.Equal(2, events.ReadPublishedState().Generation);
            player.Stop();
        }
        finally { File.Delete(font); File.Delete(path); }
    }

    [Fact]
    public void MonitoringProjectionOversizeGroupDoesNotPartiallyChangePreviouslyMutedTracks()
    {
        if (!OperatingSystem.IsWindows()) return;
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = MonitoringScore();
            var root = project.MidiChannelRoots.Single();
            for (int i = project.PureMidiTracks.Count; i < 1_053; i++)
            {
                var track = new PureMidiTrack(project) { Name = $"Member {i}" };
                ProjectGraphConstruction.AddPureMidiTrack(project, root, track);
                var segment = new MidiSegment(project) { LengthTicks = 2_400 };
                track.Segments.Add(segment);
                segment.Notes.Add(new(project)
                {
                    StartTick = i * 2, LengthTicks = 1, Key = 61, NoteOnVelocity = 60, NoteOffOrder = 1
                });
            }
            var a = project.PureMidiTracks[0].Id;
            using var session = new ProjectCompilationSession(project, font);
            using var pipe = new MonitoringPipe();
            var backend = new RecoveryBackend { OnMonitoring = pipe.Submit };
            using var player = new PlaybackController(session, backend);
            player.Start();
            int index = backend.LastStartedPlan!.FindSourceIndex(a.Value);
            void Reject(int count)
            {
                var error = Assert.Throws<InvalidOperationException>(() => player.SetSharedGroupMuted(root.Id, true));
                Assert.Equal("Full command ring", error.Message);
                Assert.Equal(count, pipe.LastSubmittedCount);
                player.SetSharedGroupMuted(root.Id, false);
                Assert.False(pipe.Worker.HasQueuedCommands());
                Assert.Equal(PlaybackState.Playing, player.State);
            }
            Reject(1_053);
            player.SetTrackMuted(a, true);
            Assert.Equal(MidiMonitoringCommand.DisableSource(index), Assert.Single(pipe.Receive()));
            Reject(1_052);
            player.ResetMonitoringStates();
            Assert.Equal(MidiMonitoringCommand.EnableSource(index), Assert.Single(pipe.Receive()));
            player.Stop();
        }
        finally { File.Delete(font); }
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task MonitoringProjectionStopRetiresTheQueuedBatchBeforeReplay()
    {
        if (!OperatingSystem.IsWindows()) return;
        string font = CreateTemporarySoundFont();
        try
        {
            using var project = MonitoringScore();
            AddControl(project, 0, 40, 91, 0);
            AddControl(project, 0, 41, 93, 36);
            var a = project.PureMidiTracks[0].Id;
            using var session = new ProjectCompilationSession(project, font);
            using var pipe = new MonitoringPipe();
            using var gate = new BackendBarrier();
            var backend = new RecoveryBackend { OnMonitoring = pipe.Submit };
            using var player = new PlaybackController(session, backend);
            player.Start();
            backend.PositionFrames = 6_000;
            player.SetTrackMuted(a, true);
            player.ResetMonitoringStates();
            Assert.True(pipe.Worker.HasPendingMonitoringCommand());
            backend.OnStop = () =>
            {
                Assert.True(pipe.Sender.TryEnqueueStop());
                gate.Block();
                Assert.True(pipe.Worker.TryDequeuePendingStop(out _));
            };
            var stop = player.StopAsync();
            try
            {
                await gate.Entered;
                Assert.Equal(PlaybackState.Stopping, player.State);
                Assert.Throws<InvalidOperationException>(() => player.SetTrackSolo(a, true));
                Assert.Throws<InvalidOperationException>(player.ResetMonitoringStates);
                Assert.True(pipe.Worker.HasPendingStopCommand());
            }
            finally
            {
                gate.Release();
                await stop;
                backend.OnStop = null;
            }
            Assert.False(pipe.Worker.HasQueuedCommands());
            player.Start();
            Assert.Empty(backend.LastStartedPlan!.InitiallyDisabledSourceIndices.ToArray());
            Assert.False(pipe.Worker.HasQueuedCommands());
            player.SetTrackMuted(a, true);
            Assert.Equal(MidiMonitoringCommand.DisableSource(backend.LastStartedPlan.FindSourceIndex(a.Value)),
                Assert.Single(pipe.Receive()));
            player.Stop();
        }
        finally { File.Delete(font); }
    }
}
