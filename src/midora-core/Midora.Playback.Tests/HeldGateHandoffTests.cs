using Midora.Compiler;
using Midora.Domain;

namespace Midora.Playback.Tests;

public sealed partial class PlaybackTests
{
    [Theory]
    [InlineData("stop")]
    [InlineData("dispose")]
    [InlineData("cancel")]
    [InlineData("reset")]
    [InlineData("pause")]
    [InlineData("placement")]
    public async Task HeldGateHandoffOwnsTheBackendUntilReplacementAck(string action)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        c.Seek(177);
        if (action == "placement")
        {
            var track = s.Project.Tracks[0];
            c.StartHeldSegmentNotePreview(new(track.Id, track.Segments[0].Id, 240, 67, 105));
        }
        else await c.StartHeldEventInstrumentPreviewAsync(new EventInstrumentPreviewRequest(
            s.Project.EventInstruments[0].Id, Pitch: 60, Tempo: 120m));
        Task? stop = null;
        Task? duplicate = null;
        bool earlyDrain = false;
        using var gate = new BackendBarrier();
        b.OnStop = () =>
        {
            earlyDrain = b.HeldProducerPaused || c.HasHeldCommand;
            gate.Block();
        };
        void Interrupt()
        {
            Assert.Throws<InvalidOperationException>(c.Stop);
            Assert.Throws<InvalidOperationException>(c.Dispose);
            Assert.Throws<InvalidOperationException>(c.ResetPlaybackEngine);
            Assert.Throws<InvalidOperationException>(() => c.EndHeldPreviewGate(999));
            c.Update();
            Assert.Equal(PlaybackState.Playing, c.State);
            stop = action switch
            {
                "dispose" => c.DisposeAsync().AsTask(),
                "cancel" => c.CancelHeldPreviewAsync(),
                "reset" => c.ResetPlaybackEngineAsync(),
                _ => c.StopAsync()
            };
            duplicate = action == "dispose" ? c.DisposeAsync().AsTask() : c.StopAsync();
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.True(s.EditsLocked);
            Assert.Equal(0, b.ResetCount);
            Assert.False(stop.IsCompleted);
            Assert.False(duplicate.IsCompleted);
        }
        if (action == "pause") b.OnPause = Interrupt;
        else b.BeforeReplacementAck = Interrupt;
        try
        {
            var report = action == "placement"
                ? c.EndHeldPreviewGate(1000)
                : await c.EndHeldPreviewGateAsync(1000);
            Assert.Equal(1000, report.FinalGateLengthTicks);
            await gate.Entered;
            Assert.False(earlyDrain);
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.True(s.EditsLocked);
            Assert.Equal(0, b.DisposeCount);
            Assert.False(c.HasHeldCommand);
            Assert.Equal(1, b.HeldReplaceCount);
            Assert.Equal(1, b.HeldPauseCount);
        }
        finally { gate.Release(); }
        await Task.WhenAll(stop!, duplicate!);
        Assert.Equal(1, b.StopCount);
        Assert.Equal(action == "reset" ? 1 : 0, b.ResetCount);
        Assert.Equal(action == "dispose" ? 1 : 0, b.DisposeCount);
        Assert.Equal(PlaybackState.Stopped, c.State);
        Assert.Null(c.LastError);
        Assert.Equal(177, c.CurrentTick);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeldGateRenewalSerializesKeyUpAndHonorsStop(bool stopDuringRenewal)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        var request = new EventInstrumentPreviewRequest(
            s.Project.EventInstruments[0].Id, Pitch: 60, Tempo: 120m);
        await c.StartHeldEventInstrumentPreviewAsync(request);
        b.ExplicitRenderPositionFrames = b.LastStartedPlan!.TotalFrameCount - 3 * b.ActualSampleRate;
        Task<HeldPreviewGateEndReport>? keyUp = null;
        Task? stop = null;
        b.BeforeReplacementAck = () =>
        {
            b.BeforeReplacementAck = null;
            c.Update();
            keyUp = c.EndHeldPreviewGateAsync(4777);
            Assert.False(keyUp.IsCompleted);
            if (stopDuringRenewal) stop = c.StopAsync();
        };
        await c.UpdateAsync();
        if (stopDuringRenewal)
        {
            await stop!;
            Assert.Equal(PlaybackState.Stopped, c.State);
            await c.StartHeldEventInstrumentPreviewAsync(request with { Pitch = 61 });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => keyUp!);
            Assert.True(c.IsHeldPreviewGateOpen);
            Assert.Null(c.LastHeldPreviewGateEndReport);
            Assert.Equal(1, b.HeldReplaceCount);
        }
        else
        {
            var report = await keyUp!;
            Assert.Equal(4777, report.FinalGateLengthTicks);
            Assert.Equal(report, c.LastHeldPreviewGateEndReport);
            Assert.False(c.IsHeldPreviewGateOpen);
            Assert.Equal(2, b.HeldReplaceCount);
        }
        Assert.Equal(b.HeldReplaceCount, b.HeldPauseCount);
        Assert.Equal(PlaybackState.Playing, c.State);
        Assert.Null(c.LastError);
        await c.StopAsync();
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRenewalDoesNotLetAPendingKeyUpReplaceTheDrainingPlan(bool alreadyStopping)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        await c.StartHeldEventInstrumentPreviewAsync(new EventInstrumentPreviewRequest(
            s.Project.EventInstruments[0].Id, Pitch: 60, Tempo: 120m));
        b.ExplicitRenderPositionFrames = b.LastStartedPlan!.TotalFrameCount - b.ActualSampleRate;
        var fault = new InvalidOperationException("Renewal acknowledgement failed.");
        Task? keyUp = null;
        Task? stop = null;
        using var drain = new BackendBarrier();
        b.OnStop = drain.Block;
        b.BeforeReplacementAck = () =>
        {
            keyUp = c.EndHeldPreviewGateAsync(4800);
            Assert.False(keyUp.IsCompleted);
            if (alreadyStopping) stop = c.StopAsync();
            throw fault;
        };
        Task renewal = c.UpdateAsync();
        try
        {
            await drain.Entered;
            Assert.True(s.EditsLocked);
            Assert.False(c.HasHeldCommand);
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.False(renewal.IsCompleted);
            Assert.Same(fault, await Record.ExceptionAsync(() => keyUp!.WaitAsync(TimeSpan.FromSeconds(5))));
            Assert.Equal(1, b.HeldPauseCount);
            Assert.Equal(1, b.HeldReplaceCount);
        }
        finally { drain.Release(); }
        Assert.Same(fault, await Record.ExceptionAsync(() => renewal));
        if (alreadyStopping) Assert.Same(fault, await Record.ExceptionAsync(() => stop!));
        Assert.Same(fault, c.LastError);
        Assert.Equal(PlaybackState.Error, c.State);
        Assert.Null(c.LastHeldPreviewGateEndReport);
        Assert.Equal(1, b.StopCount);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
        Assert.False(s.EditsLocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeldGateFailureAndReentrantStopKeepTheOriginalFault(bool failDrain)
    {
        using var fixture = new StopFixture();
        var (c, b, s) = fixture;
        c.Seek(177);
        await c.StartHeldEventInstrumentPreviewAsync(new EventInstrumentPreviewRequest(
            s.Project.EventInstruments[0].Id, Pitch: 60, Tempo: 120m));
        var fault = new InvalidOperationException("Lost replacement acknowledgement.");
        using var gate = new BackendBarrier();
        Task? stop = null;
        b.ThrowStop = failDrain;
        b.OnStop = gate.Block;
        b.BeforeReplacementAck = () =>
        {
            stop = c.StopAsync();
            throw fault;
        };
        Task release = c.EndHeldPreviewGateAsync(1000);
        try
        {
            await gate.Entered;
            Assert.Equal(PlaybackState.Stopping, c.State);
            Assert.True(s.EditsLocked);
        }
        finally { gate.Release(); }
        Exception? failure = await Record.ExceptionAsync(() => release);
        Exception? observer = await Record.ExceptionAsync(() => stop!);
        Assert.Same(c.LastError, failure);
        Assert.Same(failure, observer);
        if (failDrain)
        {
            var errors = Assert.IsType<AggregateException>(failure).Flatten().InnerExceptions;
            Assert.Contains(fault, errors);
            Assert.Contains(errors, ex => ex.Message == "Injected stop failure.");
        }
        else Assert.Same(fault, failure);
        Assert.Equal(PlaybackState.Error, c.State);
        Assert.Equal(1, b.StopCount);
        Assert.Null(c.LastHeldPreviewGateEndReport);
        Assert.False(c.IsHeldPreviewGateOpen);
        Assert.Equal(177, c.CurrentTick);
        Assert.False(s.EditsLocked);
        Assert.Equal(0, s.PreparationStorage.ActiveLeases);
    }
}
