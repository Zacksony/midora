using Midora.Playback;

namespace Midora.Application.Tests;

public sealed partial class ApplicationTaskCoordinatorTests
{
    [Theory]
    [InlineData(ApplicationTaskKind.NewProject)]
    [InlineData(ApplicationTaskKind.OpenProject)]
    [InlineData(ApplicationTaskKind.SaveProject)]
    [InlineData(ApplicationTaskKind.SaveCopy)]
    [InlineData(ApplicationTaskKind.MidiExport)]
    [InlineData(ApplicationTaskKind.AudioRender)]
    [InlineData(ApplicationTaskKind.Exit)]
    [InlineData(ApplicationTaskKind.CloseProject)]
    public async Task OnlyAdmittedCommandRunsAfterWorkerAck(ApplicationTaskKind kind)
    {
        using var fixture = TestContext.Create();
        using var barrier = new StopBarrier();
        var tasks = fixture.Coordinator;
        await tasks.StartMainPlaybackAsync(120);
        fixture.Backend.DuringStop = barrier.Block;
        int executions = 0;
        Task<ApplicationTaskExecution<int>> admitted = tasks.ExecuteAsync(kind, (_, _) =>
        {
            Assert.True(fixture.Session.EditsLocked);
            Assert.Equal(PlaybackState.Stopped, fixture.Playback.State);
            return Task.FromResult(++executions);
        });
        try
        {
            await barrier.Entered;
            Assert.True(tasks.IsBusy);
            Assert.Equal(ApplicationTaskPhase.Stopping, tasks.Phase);
            Assert.Equal(ApplicationLockLevel.ProjectEdit, tasks.LockLevel);
            Assert.Equal(0, executions);
            foreach (var other in new[] { ApplicationTaskKind.OpenProject, ApplicationTaskKind.SaveCopy,
                         ApplicationTaskKind.Exit, ApplicationTaskKind.ExplicitCompile, kind })
            {
                var nested = await tasks.ExecuteAsync(other, (_, _) => Task.FromResult(++executions));
                Assert.Equal(ApplicationTaskOutcome.RejectedBusy, nested.Outcome);
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => tasks.StartMainPlaybackAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => tasks.ResetPlaybackEngineAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => tasks.StopPlaybackAsync());
            Assert.False(tasks.RequestCancellation());
        }
        finally { barrier.Release(); }
        var completed = await admitted;
        Assert.True(completed.Succeeded, completed.Error?.ToString());
        Assert.Equal(1, executions);
        Assert.Equal(1, fixture.Backend.StopCount);
        Assert.False(fixture.Session.EditsLocked);
        Assert.False(tasks.IsBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingPreflightDuringStartNeverRestartsOrRunsASecondCommand(bool fail)
    {
        using var fixture = TestContext.Create();
        var tasks = fixture.Coordinator;
        using var barrier = new StopBarrier();
        using var cancellation = new CancellationTokenSource();
        fixture.Backend.DuringStart = barrier.Block;
        fixture.Backend.ThrowOnStop = fail;
        Task start = tasks.StartMainPlaybackAsync();
        await barrier.Entered;
        int calls = 0;
        var open = tasks.ExecuteAsync(ApplicationTaskKind.OpenProject, (_, _) =>
            Task.FromResult(++calls), cancellationToken: cancellation.Token);
        cancellation.Cancel();
        barrier.Release();
        var result = await open;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(fail ? ApplicationTaskOutcome.RequiresPlaybackCleanupConfirmation
            : ApplicationTaskOutcome.Cancelled, result.Outcome);
        Assert.Equal(0, calls);
        Assert.Equal(1, fixture.Backend.StopCount);
        Assert.False(tasks.IsBusy);
        Assert.False(fixture.Session.EditsLocked);
        fixture.Backend.ThrowOnStop = false;
        await tasks.StartMainPlaybackAsync();
        Assert.Equal(ApplicationTaskKind.MainPlayback, tasks.ActiveTaskKind);
        await tasks.StopPlaybackAsync();
    }

    [Fact]
    public async Task CleanupPermissionIsNeitherTransferableNorReusableAfterAnotherPlayback()
    {
        using var fixture = TestContext.Create();
        using var other = TestContext.Create();
        var tasks = fixture.Coordinator;
        await tasks.StartMainPlaybackAsync();
        fixture.Backend.ThrowOnStop = true;
        var result = await tasks.ExecuteAsync(ApplicationTaskKind.MidiExport, (_, _) => Task.FromResult(1));
        var permission = Assert.IsType<PlaybackCleanupContinuation>(result.PlaybackCleanupContinuation);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            other.Coordinator.ExecuteAsync(ApplicationTaskKind.MidiExport, (_, _) => Task.FromResult(2), permission));
        fixture.Backend.ThrowOnStop = false;
        await tasks.StartMainPlaybackAsync();
        await tasks.StopPlaybackAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tasks.ExecuteAsync(ApplicationTaskKind.MidiExport, (_, _) => Task.FromResult(3), permission));
        Assert.False(tasks.IsBusy);
        Assert.False(other.Coordinator.IsBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppingKeyboardDoesNotStealAnotherSessionsTask(bool release)
    {
        using var fixture = TestContext.Create();
        using var other = TestContext.Create();
        using var barrier = new StopBarrier();
        var tasks = fixture.Coordinator;
        var voice = fixture.Session.Project.EventInstruments.Single();
        tasks.StartHeldEventInstrumentPreview(new(voice.Id, Tempo: 120m));
        if (release) tasks.EndHeldPreviewGate();
        fixture.Backend.DuringStop = barrier.Block;
        Task<bool> stop = tasks.StopHeldEventInstrumentKeyboardPreviewAsync();
        try
        {
            await barrier.Entered;
            await other.Coordinator.StartMainPlaybackAsync();
            Assert.False(await other.Coordinator.StopHeldEventInstrumentKeyboardPreviewAsync());
            Assert.Equal(0, other.Backend.StopCount);
            Assert.False(tasks.CanReplaceReleasedHeldEventInstrumentKeyboardPreview);
            Assert.True(tasks.IsEventInstrumentKeyboardPreview);
            Assert.True(fixture.Session.EditsLocked);
        }
        finally { barrier.Release(); }
        Assert.True(await stop);
        Assert.False(tasks.IsEventInstrumentKeyboardPreview);
        Assert.False(fixture.Session.EditsLocked);
        Assert.True(other.Session.EditsLocked);
        await other.Coordinator.StopPlaybackAsync();
    }

    [Fact]
    public async Task RejectingSynchronousStopDoesNotStrandAnAsyncStart()
    {
        using var fixture = TestContext.Create();
        using var barrier = new StopBarrier();
        var tasks = fixture.Coordinator;
        fixture.Backend.DuringStart = barrier.Block;
        Task start = tasks.StartMainPlaybackAsync();
        Task stop;
        try
        {
            await barrier.Entered;
            Assert.Throws<InvalidOperationException>(tasks.StopPlayback);
            Assert.Throws<InvalidOperationException>(tasks.ResetPlaybackEngine);
            Assert.Equal(ApplicationTaskPhase.Preparing, tasks.Phase);
            stop = tasks.StopPlaybackAsync();
        }
        finally { barrier.Release(); }
        await stop;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(1, fixture.Backend.StopCount);
        Assert.False(fixture.Session.EditsLocked);
        Assert.False(tasks.IsBusy);
    }

    [Fact]
    public async Task ResetWhileIdleReservesTransportAndSettingsUntilWorkerIsReleased()
    {
        using var fixture = TestContext.Create();
        using var barrier = new StopBarrier();
        fixture.Backend.DuringReset = barrier.Block;
        var tasks = fixture.Coordinator;
        Task reset = tasks.ResetPlaybackEngineAsync();
        try
        {
            await barrier.Entered;
            Assert.True(tasks.IsBusy);
            Assert.True(fixture.Session.EditsLocked);
            Assert.Equal(ApplicationTaskPhase.Stopping, tasks.Phase);
            Assert.Equal(ApplicationLockLevel.ProjectEdit, tasks.LockLevel);
            Assert.Null(tasks.TryAcquirePreferenceUpdateLock(false, out var reason));
            Assert.Equal(ApplicationPreferenceAdmissionFailure.ApplicationBusy, reason);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tasks.StartMainPlaybackAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => tasks.StopPlaybackAsync());
        }
        finally { barrier.Release(); }
        await reset;
        Assert.False(tasks.IsBusy);
        Assert.False(fixture.Session.EditsLocked);
        Assert.Equal(ApplicationTaskPhase.Idle, tasks.Phase);
        Assert.Equal(ApplicationLockLevel.Normal, tasks.LockLevel);
        await tasks.StartMainPlaybackAsync();
        await tasks.StopPlaybackAsync();
    }

    [Fact]
    public async Task DisposingOwnerDuringSeekDoesNotReopenTheDevice()
    {
        using var fixture = TestContext.Create();
        using var gate = new StopBarrier();
        await fixture.Coordinator.StartMainPlaybackAsync();
        int unexpectedStarts = 0;
        fixture.Backend.DuringStart = () => unexpectedStarts++;
        fixture.Backend.DuringStop = gate.Block;
        Task seek = fixture.Playback.SeekAsync(120);
        await gate.Entered;
        Assert.Throws<InvalidOperationException>(fixture.Coordinator.Dispose);
        Task retire = fixture.Coordinator.DisposeAsync().AsTask();
        try
        {
            Assert.False(retire.IsCompleted);
            Assert.True(fixture.Session.EditsLocked);
        }
        finally { gate.Release(); }
        await Task.WhenAll(seek, retire).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, unexpectedStarts);
        Assert.Equal(1, fixture.Backend.StopCount);
        Assert.Equal(PlaybackState.Stopped, fixture.Playback.State);
        Assert.False(fixture.Session.EditsLocked);
    }

    private sealed class StopBarrier : IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new();
        public Task Entered => _entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        public void Block()
        {
            _entered.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Stop barrier timed out.");
        }
        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
