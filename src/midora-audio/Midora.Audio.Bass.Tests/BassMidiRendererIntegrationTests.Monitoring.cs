using System.Runtime.Versioning;
using Midora.AudioDevice;
using Midora.Domain;
using Midora.Midi;
using Midora.Playback;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    [SupportedOSPlatform("windows")]
    private sealed class MonitoringWire : IRealtimePlaybackBackend
    {
        public SharedAudioWorkerControl Sender { get; } = SharedAudioWorkerControl.Create(
            $"Midora.Monitoring.Wire.{Guid.NewGuid():N}");
        public MidiRenderPlan Plan { get; private set; } = null!;
        public MidiRenderEventStreamProducer? Producer { get; set; }
        public int ActualSampleRate => SampleRate;
        public long PositionFrames { get; set; }
        public long RenderPositionFrames => Plan.TotalFrameCount;
        public bool IsBuffering => false;
        public bool IsCompleted => false;
        public bool IsFaulted => false;
        public string? FaultDescription => null;
        public bool OutputDeviceSelectionRequired => false;
        public string? OutputDeviceSelectionReason => null;
        public int Prepare() => SampleRate;
        public void Start(MidiRenderPlan plan, string soundFontPath, PlaybackMasterConfiguration master) => Plan = plan;
        public void ApplyMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands) =>
            Assert.True(Sender.TryEnqueueMonitoringCommands(commands, Producer, PositionFrames - 1_200));
        public void Stop(bool flush) { }
        public void Reset() { }
        public void SelectOutputDevice(string? deviceId) => throw new NotSupportedException();
        public void Dispose() => Sender.Dispose();
    }

    [SupportedOSPlatform("windows")]
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void MonitoringRestoreThroughRollingPreparationMatchesExplicitExpression(bool paged)
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureEnvironment();
        const int end = 480, frontier = 6_000;
        var dir = Directory.CreateTempSubdirectory("midora-monitoring-wire-");
        try
        {
            float[] RenderSuffix(bool restore, int expression)
            {
                using var project = new MidoraProject(480);
                var segment = Fragment(project, 0, end, -1);
                var track = project.PureMidiTracks[0].Id;
                void Add(int tick, int cc, int value) => segment.ChannelEvents.Add(new(project)
                {
                    Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange,
                    Data1 = cc, Data2 = value, Order = tick
                });
                if (restore)
                {
                    Add(10, 11, expression);
                    Add(40, 91, 40);
                    Add(41, 93, 36);
                }
                else Add(120, 11, expression);
                segment.Notes.Add(new(project)
                {
                    StartTick = 240, LengthTicks = 120, Key = 60, NoteOnVelocity = 100,
                    NoteOnOrder = 240, NoteOffOrder = 360
                });
                using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, $"{Guid.NewGuid():N}.pack")) : null;
                using var session = new ProjectCompilationSession(project, SoundFontPath);
                using var backend = new MonitoringWire();
                using var worker = SharedAudioWorkerControl.Open(backend.Sender.Name);
                using var player = new PlaybackController(session, backend);
                if (restore) player.SetTrackMuted(track, true);
                player.Start();
                var plan = backend.Plan;
                Assert.Equal(24_000, plan.TotalFrameCount);
                Assert.Equal(paged, plan.EventPageProvider is not null);
                using var producer = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                backend.Producer = producer;
                using var renderer = CreateRenderer(CrossWire(plan, dir.FullName, producer), 256);
                var timeout = TimeSpan.FromSeconds(5);
                using var rolling = new RollingPreparationRenderSource(renderer, plan.TotalFrameCount, timeout);
                Assert.Equal(plan.TotalFrameCount, rolling.PreparedFrameCount);
                var audio = new float[(plan.TotalFrameCount - frontier) * 2];
                fixed (float* output = audio)
                {
                    Assert.Equal(frontier, rolling.PullFrames(output, frontier).FrameCount);
                    Assert.True(audio.AsSpan(0, frontier * 2).IndexOfAnyExcept(0f) < 0);
                    backend.PositionFrames = rolling.PositionFrames;
                    var commands = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
                    int count = 0;
                    if (restore)
                    {
                        player.SetTrackMuted(track, false);
                        Assert.True(worker.TryDequeuePlaybackCommand(commands, out var first, out count));
                        Assert.Equal(AudioWorkerControlCommandKind.Monitoring, first.Kind);
                        Assert.Equal(MidiMonitoringCommand.EnableSource(plan.FindSourceIndex(track.Value)), commands[0]);
                        Assert.Contains(MidiMonitoringCommand.Send(0, MidiMessage.ControlChange(0, 11, (byte)expression)), commands[..count]);
                        Assert.False(worker.HasQueuedCommands());
                    }
                    Assert.True(rolling.TryResetForMonitoringColdStart(frontier, timeout, commands.AsSpan(0, count), static () => false));
                    long deadline = Environment.TickCount64 + 5_000;
                    for (int at = 0; at < audio.Length / 2;)
                    {
                        int wanted = Math.Min(257, audio.Length / 2 - at);
                        var result = rolling.PullFrames(output + at * 2, wanted);
                        Assert.True(result.Status != AudioPullStatus.Fault && result.IsValidForRequest(wanted));
                        Assert.True(Environment.TickCount64 < deadline);
                        at += result.FrameCount;
                        if (result.Status == AudioPullStatus.Buffering) Thread.Yield();
                    }
                }
                Assert.Equal(plan.TotalFrameCount, rolling.PositionFrames);
                Assert.False(renderer.HasPendingMonitoringCommands);
                player.Stop();
                return audio;
            }

            float[] expected = RenderSuffix(false, 43);
            Assert.Contains(expected, value => value != 0f);
            Assert.False(expected.AsSpan().SequenceEqual(RenderSuffix(false, 127)));
            SamePcm(expected, RenderSuffix(true, 43));
        }
        finally { dir.Delete(recursive: true); }
    }
}
