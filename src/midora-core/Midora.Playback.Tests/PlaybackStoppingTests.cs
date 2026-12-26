using Midora.Compiler;
using Midora.Domain;

namespace Midora.Playback.Tests;

public sealed partial class PlaybackTests
{
    // An explicit barrier at each blocking dependency makes non-blocking
    // admission testable without an elapsed-time assertion or scheduling sleep.
    private sealed class BackendBarrier : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Entered => _entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public void Block()
        {
            _entered.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Drain never released.");
        }

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OneDrainFreezesTickAndOwnsEveryLeaseUntilAck(bool natural, bool stay)
    {
        using var fixture = new StopFixture(stay);
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        await c.StartAsync(100);
        b.PositionFrames = 6_000;
        b.IsCompleted = natural;
        b.OnStop = gate.Block;
        long position = c.CurrentTick;
        Assert.True(position > 100);
        Task first = natural ? c.UpdateAsync() : c.StopAsync();
        Task observer = c.StopAsync();
        try
        {
            await gate.Entered;
            b.PositionFrames += 2_400;
            Assert.Equal(position, c.CurrentTaskTick);
            Assert.Equal(position, c.CurrentTick);
            Assert.False(first.IsCompleted);
            Assert.False(observer.IsCompleted);
            Assert.True(s.EditsLocked);
            Assert.Equal(2, s.PreparationStorage.ActiveLeases);
            Assert.Equal(PlaybackTaskKind.MainTimeline, c.ActiveTaskKind);
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.Throws<InvalidOperationException>(() => c.Seek(5));
            Assert.Throws<InvalidOperationException>(() => c.SetLoop(new(0, 480)));
            Assert.Throws<InvalidOperationException>(() => c.SetTrackMuted(s.Project.Tracks[0].Id, true));
            Assert.Throws<InvalidOperationException>(c.ResetPlaybackEngine);
            Assert.Throws<InvalidOperationException>(() => c.Start(20));
            Assert.Throws<InvalidOperationException>(() => s.ApplyEdit(_ => { }, new ProjectChangeSet()));
            await c.UpdateAsync();
            Assert.Equal(1, b.StopCount);
        }
        finally { gate.Release(); }
        await Task.WhenAll(first, observer);
        Assert.Equal(PlaybackState.Stopped, c.State);
        Assert.Equal(stay ? position : 100, c.CurrentTick);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
        s.ApplyEdit(_ => { }, new ProjectChangeSet());
        await c.StartAsync(180);
        await first;
        Assert.Equal(PlaybackState.Playing, c.State);
        Assert.Equal(180, c.CurrentTick);
        Assert.True(s.EditsLocked);
        await c.StopAsync();
        Assert.Equal(2, b.StopCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PreparingGivesTheBackendBackBeforeStop(bool atStart, bool reset)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        if (atStart) b.OnStart = gate.Block;
        else b.OnPrepare = gate.Block;
        Task start = c.StartAsync(160);
        await gate.Entered;
        Task stop = reset ? c.ResetPlaybackEngineAsync() : c.StopAsync();
        try
        {
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.False(stop.IsCompleted);
            Assert.True(s.EditsLocked);
            Assert.Equal(0, b.StopCount);
        }
        finally { gate.Release(); }
        await stop;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(1, b.StopCount);
        Assert.Equal(atStart ? 1 : 0, b.StartCount);
        Assert.Equal(PlaybackTaskKind.None, b.Reserved);
        Assert.Equal(atStart ? 0 : 1, b.UnusedOutputCount);
        Assert.Equal(reset ? 1 : 0, b.ResetCount);
        Assert.Null(c.LastError);
        Assert.Equal(PlaybackState.Stopped, c.State);
        Assert.Equal(160, c.CurrentTick);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
        Assert.False(s.EditsLocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledPreparationKeepsLossReportedByTheAcceptingOwner(bool reset)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        b.OnStart = () =>
        {
            gate.Block();
            // The accepted generation has already replied; no running
            // session remains for a second Stop to observe.
            b.OutputDeviceSelectionRequired = true;
            b.OutputDeviceSelectionReason = "lost before the first poll";
            throw new OperationCanceledException();
        };
        b.OnReset = () => b.OutputDeviceSelectionRequired = false;
        Task start = c.StartAsync(311);
        await gate.Entered;
        Task stop = reset ? c.ResetPlaybackEngineAsync() : c.StopAsync();
        try
        {
            Assert.False(stop.IsCompleted);
            Assert.True(s.EditsLocked);
            Assert.Equal(0, b.StopCount);
        }
        finally { gate.Release(); }
        await stop;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(1, b.StartCount);
        Assert.Equal(1, b.StopCount);
        Assert.Equal(reset ? 1 : 0, b.ResetCount);
        Assert.Equal(311, c.CurrentTick);
        Assert.Equal(PlaybackState.Stopped, c.State);
        Assert.IsType<OutputDeviceSelectionRequiredException>(c.LastError);
        Assert.Contains("lost before the first poll", c.LastError.Message);
        Assert.True(c.OutputDeviceSelectionRequired);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
        await Assert.ThrowsAsync<OutputDeviceSelectionRequiredException>(() => c.StartAsync());
        b.OnStart = null;
        c.SelectOutputDevice("replacement");
        await c.StartAsync();
        Assert.Equal(PlaybackState.Playing, c.State);
    }

    [Theory]
    [InlineData("seek")]
    [InlineData("enable")]
    [InlineData("disable")]
    [InlineData("wrap")]
    public async Task ColdRestartRetainsLockAndOriginalStart(string action)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        if (action is "wrap" or "disable") await c.SetLoopAsync(new(50, 400));
        await c.StartAsync(100);
        var transitions = new List<(PlaybackState, bool)>();
        c.StateChanged += (_, _) => transitions.Add((c.State, s.EditsLocked));
        b.PositionFrames = 2_400;
        b.IsCompleted = action == "wrap";
        b.OnStop = gate.Block;
        Task transition = action switch
        {
            "seek" => c.SeekAsync(240),
            "enable" => c.SetLoopAsync(new(80, 400)),
            "disable" => c.SetLoopAsync(null),
            _ => c.UpdateAsync()
        };
        try
        {
            await gate.Entered;
            Assert.True(s.EditsLocked);
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.Equal(1, b.StartCount);
        }
        finally { gate.Release(); }
        await transition;
        Assert.Equal(2, b.StartCount);
        Assert.Equal(1, b.StopCount);
        Assert.Equal(new[] { (PlaybackState.Stopping, true), (PlaybackState.Preparing, true),
            (PlaybackState.Playing, true) }, transitions);
        if (action == "seek") Assert.Equal(240, c.CurrentTick);
        if (action == "wrap") Assert.Equal(50, c.CurrentTick);
        await c.StopAsync();
        Assert.Equal(100, c.CurrentTick);
        Assert.False(s.EditsLocked);
    }

    [Fact]
    public async Task BufferingKeepsRecoveryAndMusicLockUntilStopReturns()
    {
        string sf = CreateTemporarySoundFont();
        try
        {
            using var project = CreateProject();
            using var s = new ProjectCompilationSession(project, sf);
            var b = new RecoveryBackend();
            await using var c = new PlaybackController(s, b);
            using var gate = new BackendBarrier();
            await c.StartAsync();
            b.IsBuffering = true;
            await c.UpdateAsync();
            Assert.Equal(PlaybackState.Buffering, c.State);
            b.OnStop = gate.Block;
            Task stop = c.StopAsync();
            try
            {
                await gate.Entered;
                Assert.True(s.EditsLocked);
                Assert.True(b.HasBufferingRecoveryStorage);
                Assert.Null(c.BufferingProgress);
                await c.UpdateAsync();
                Assert.Equal(1, b.BeginRecoveryCount);
            }
            finally { gate.Release(); }
            await stop;
            Assert.False(b.HasBufferingRecoveryStorage);
            Assert.False(s.EditsLocked);
        }
        finally { File.Delete(sf); }
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("stop-inline")]
    [InlineData("seek")]
    [InlineData("wrap")]
    [InlineData("reset")]
    [InlineData("failed-stop")]
    public async Task DeviceLossFirstReportedByTheStopReplyVetoesAnyRestart(string action)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        if (action == "wrap") await c.SetLoopAsync(new(40, 400));
        await c.StartAsync(40);
        var cached = s.GetOrCreateRenderPlan(48_000);
        b.PositionFrames = 6_000;
        long position = c.CurrentTick;
        b.OnReset = () => b.OutputDeviceSelectionRequired = false; // Reset erases the last backend status.
        b.IsCompleted = action == "wrap";
        b.OnStop = () =>
        {
            b.OutputDeviceSelectionRequired = true;
            b.OutputDeviceSelectionReason = "disconnected during stop";
        };

        switch (action)
        {
            case "stop-inline": c.Stop(); break;
            case "seek": await c.SeekAsync(240); break;
            case "wrap": await c.UpdateAsync(); break;
            case "reset": await c.ResetPlaybackEngineAsync(); break;
            case "failed-stop":
                b.ThrowStop = true;
                var failure = await Assert.ThrowsAsync<AggregateException>(c.StopAsync);
                Assert.Contains(failure.InnerExceptions, e => e.Message.Contains("Injected stop failure"));
                b.ThrowStop = false;
                break;
            default: await c.StopAsync(); break;
        }

        Assert.Equal(1, b.StartCount);
        Assert.Equal(position, c.CurrentTick);
        Assert.False(s.EditsLocked);
        Assert.True(c.OutputDeviceSelectionRequired);
        Assert.NotSame(cached, s.GetOrCreateRenderPlan(48_000));
        Assert.Equal(action == "failed-stop" ? PlaybackState.Error : PlaybackState.Stopped, c.State);
        Assert.Contains("disconnected during stop", c.LastError?.Message);
        await Assert.ThrowsAsync<OutputDeviceSelectionRequiredException>(() => c.StartAsync());
        b.OnStop = null;
        if (action == "failed-stop") await c.ResetPlaybackEngineAsync();
        c.SelectOutputDevice("replacement");
        await c.StartAsync();
        Assert.Equal(PlaybackState.Playing, c.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TerminalFailureIsDistinctFromDeviceLoss(bool deviceLoss)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        await c.StartAsync(40);
        b.PositionFrames = 6_000;
        long failureTick = c.CurrentTick;
        b.IsFaulted = !deviceLoss;
        b.OutputDeviceSelectionRequired = deviceLoss;
        await c.UpdateAsync();
        Assert.Equal(failureTick, c.CurrentTick);
        Assert.NotNull(c.LastError);
        Assert.Equal(deviceLoss, c.OutputDeviceSelectionRequired);
        Assert.Equal(deviceLoss ? PlaybackState.Stopped : PlaybackState.Error, c.State);
        Assert.Equal(!deviceLoss, b.LastStopFlush);
        Assert.False(s.EditsLocked);
        if (deviceLoss)
        {
            await Assert.ThrowsAsync<OutputDeviceSelectionRequiredException>(() => c.StartAsync());
            c.SelectOutputDevice("replacement");
        }
        else b.IsFaulted = false;
        await c.StartAsync();
        Assert.Equal(PlaybackState.Playing, c.State);
        Assert.Null(c.LastError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisposalCancelsPreparationBeforeWaitingForWarmup(bool duringWarmup)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        if (duringWarmup)
        {
            b.OnPrepare = gate.Block;
            c.BeginDefaultPlaybackPreparation();
            await gate.Entered;
        }
        else b.OnStart = gate.Block;
        Task start = c.StartAsync(70);
        if (!duringWarmup) await gate.Entered;
        Task shutdown = c.DisposeAsync().AsTask();
        Task again = c.DisposeAsync().AsTask();
        try
        {
            Assert.Same(shutdown, again);
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.True(s.EditsLocked);
            Assert.False(shutdown.IsCompleted);
            Assert.Equal(0, b.DisposeCount);
            c.BeginDefaultPlaybackPreparation(); // a late compilation notification
        }
        finally { gate.Release(); }

        await Task.WhenAll(shutdown, again).WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(PlaybackState.Stopped, c.State);
        Assert.Equal(1, b.PrepareCount);
        Assert.Equal(duringWarmup ? 0 : 1, b.StartCount);
        Assert.Equal(1, b.StopCount);
        Assert.Equal(1, b.DisposeCount);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
    }

    [Fact]
    public async Task DisposeDuringRestartDoesNotReopenTheBackendOrUnlockEarly()
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        await c.StartAsync();
        b.OnStop = gate.Block;
        Task seek = c.SeekAsync(120);
        await gate.Entered;
        Task dispose = c.DisposeAsync().AsTask();
        try
        {
            Assert.False(dispose.IsCompleted);
            Assert.True(s.EditsLocked);
        }
        finally { gate.Release(); }
        await Task.WhenAll(seek, dispose);
        Assert.Equal(1, b.StartCount);
        Assert.Equal(1, b.StopCount);
        Assert.False(s.EditsLocked);
        Assert.Throws<ObjectDisposedException>(() => c.Start());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedKeyboardGateDrainsWithoutMovingTheMainCursor(bool atEnd)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        c.Seek(250);
        b.OnStop = gate.Block;
        var failure = new InvalidOperationException("Failed during held preview.");
        if (atEnd) b.OnPause = () => throw failure;
        else b.OnStart = () => throw failure;
        Task operation = c.StartHeldEventInstrumentPreviewAsync(new EventInstrumentPreviewRequest(
            s.Project.EventInstruments[0].Id, Pitch: 67, Tempo: 120m));
        if (atEnd)
        {
            await operation;
            operation = c.EndHeldPreviewGateAsync();
        }
        try
        {
            await gate.Entered;
            Assert.False(operation.IsCompleted);
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.True(s.EditsLocked);
            Assert.Equal(250, c.CurrentTick);
        }
        finally { gate.Release(); }
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => operation));
        Assert.Equal(1, b.StopCount);
        Assert.Same(failure, c.LastError);
        Assert.Equal(PlaybackState.Error, c.State);
        Assert.False(c.IsHeldPreviewGateOpen);
        Assert.Equal(250, c.CurrentTick);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledRestartHandsOffToTheNewStop(bool fail)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        await c.StartAsync(123);
        using var gate = new BackendBarrier();
        b.OnStart = gate.Block;
        Task seek = c.SeekAsync(255);
        await gate.Entered;
        b.ThrowStop = fail;
        Task stop = c.StopAsync();
        try
        {
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.True(s.EditsLocked);
            Assert.Equal(1, b.StopCount);
        }
        finally { gate.Release(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => seek);
        if (fail)
        {
            Assert.Same(c.LastError, await Assert.ThrowsAsync<InvalidOperationException>(() => stop));
            Assert.Equal(PlaybackState.Error, c.State);
            Assert.Equal(255, c.CurrentTick);
        }
        else
        {
            await stop;
            Assert.Equal(PlaybackState.Stopped, c.State);
            Assert.Equal(123, c.CurrentTick);
        }
        Assert.Equal(2, b.StopCount);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
    }

    [Fact]
    public async Task PreparingDoesNotReadThroughAnInFlightEditAndCanBeStopped()
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        using var gate = new BackendBarrier();
        Task change = Task.Run(() => s.ApplyEdit(_ => gate.Block(), new ProjectChangeSet()));
        await gate.Entered;
        try
        {
            Task play = c.StartAsync();
            Assert.True(s.EditsLocked);
            await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => play);
            Assert.False(s.EditsLocked);
            Assert.Equal(0, b.StartCount);
        }
        finally { gate.Release(); await change; }
        await c.StartAsync();
        Assert.True(s.IsCompilationCurrent);
        Assert.Equal(1, b.StartCount);
    }

    private sealed class BlockingCacheSource(BackendBarrier gate) : MemoryStream(new byte[8192])
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            gate.Block();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            gate.Block();
            return base.Read(buffer);
        }
    }

    [Fact]
    public async Task CacheIoDuringStopNeverTakesTheUiSessionLockOrAnotherInstance()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("Midora.Stop.Lock.");
        try
        {
            using var fixture = new StopFixture();
            using var other = new StopFixture();
            var (c, b, s) = fixture;
            var (second, _, independent) = other;
            s.ConfigureAudioCache(root.FullName, 16 * 1024 * 1024);
            independent.ConfigureAudioCache(root.FullName, 16 * 1024 * 1024);
            using var gate = new BackendBarrier();
            using var source = new BlockingCacheSource(gate);
            string key = new('a', 64);
            await c.StartAsync(0);
            await second.StartAsync(0);
            b.OnStop = () => s.PublishReusableAudio(key, source, source.Length);
            Task stopping = c.StopAsync();
            try
            {
                await gate.Entered;
                await Task.Run(() =>
                {
                    Assert.True(s.IsCompilationCurrent);
                    Assert.Equal(s.SourceRevision, s.CompiledRevision);
                    Assert.True(s.SnapshotTotalEditingTimeMilliseconds() >= 0);
                    Assert.True(s.EditsLocked);
                    Assert.Equal(PlaybackState.Stopping, c.State);
                }).WaitAsync(TimeSpan.FromSeconds(5));
                await second.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(independent.EditsLocked);
                Assert.False(stopping.IsCompleted);
            }
            finally
            {
                gate.Release();
                await stopping;
            }
            Assert.False(s.EditsLocked);
            Assert.True(s.TryReadReusableAudio(key, out byte[] bytes));
            Assert.Equal(source.Length, bytes.Length);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class StopFixture : IDisposable
    {
        private readonly string _font = CreateTemporarySoundFont();
        private readonly FakeBackend _backend = new();
        private readonly ProjectCompilationSession _session;
        private readonly PlaybackController _playback;
        public StopFixture(bool stay = false)
        {
            _session = new(CreateProject(), _font, executionMode: ProjectCompilationExecutionMode.Background);
            _playback = new(_session, _backend, stopCursorBehavior: stay
                ? StopCursorBehavior.StayAtStoppedTick : StopCursorBehavior.ReturnToPlaybackStart);
        }

        public void Deconstruct(out PlaybackController c, out FakeBackend b, out ProjectCompilationSession s)
            => (c, b, s) = (_playback, _backend, _session);

        public void Dispose()
        {
            _playback.Dispose();
            _session.Dispose();
            _session.Project.Dispose();
            File.Delete(_font);
        }
    }
}
