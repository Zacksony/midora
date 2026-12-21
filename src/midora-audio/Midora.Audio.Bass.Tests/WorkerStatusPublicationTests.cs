using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace Midora.Audio.Bass.Tests;

[SupportedOSPlatform("windows")]
public sealed class WorkerStatusPublicationTests
{
    // Deliberately fixed v9 wire offsets, independent of production helpers.
    private const int Active = 16;
    private const int Slots = 128 + 1_024 * 24;
    private const int Stride = 128;
    private const int Count = 66;
    private const long Reader = 256;
    private static string Name() => $"Midora.Audio.Status.Test.{Guid.NewGuid():N}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrossProcessPausedPublicationHasExactlyOneCommitPoint(bool interrupt)
    {
        using var owner = SharedAudioWorkerControl.Create(Name());
        using var observer = SharedAudioWorkerControl.Open(owner.Name);
        using var peer = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList =
            {
                Path.Combine(AppContext.BaseDirectory, "Midora.Audio.Bass.Tests.Console.dll"),
                "status-publication-peer",
                owner.Name
            },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<string> error = peer.StandardError.ReadToEndAsync();
        try
        {
            Assert.Equal("staged", await peer.StandardOutput.ReadLineAsync(deadline.Token));
            AudioWorkerStatus before = new(AudioWorkerState.Playing, 48_000, 2_400,
                500, 1_000, 1, 2, 3, 0, 0, 0, -1);
            for (int i = 0; i < 2_048; ++i)
            {
                Assert.Equal(before, observer.ReadStatus());
            }
            Assert.Throws<InvalidOperationException>(() => owner.PublishState(AudioWorkerState.Stopped));
            Assert.False(peer.HasExited);
            if (interrupt)
            {
                peer.StandardInput.Close();
                await peer.WaitForExitAsync(deadline.Token);
                Assert.Equal(10, peer.ExitCode);
                Assert.Throws<InvalidDataException>(() => owner.ReadFinalStatus());
                Assert.Throws<InvalidOperationException>(() => owner.PublishFault(1));
                return;
            }

            peer.StandardInput.WriteLine("commit");
            Assert.Equal("committed", await peer.StandardOutput.ReadLineAsync(deadline.Token));
            AudioWorkerStatus after = before with { PositionFrame = 501, RenderPositionFrame = 1_002 };
            using var late = SharedAudioWorkerControl.Open(owner.Name);
            Assert.Equal(after, late.ReadStatus());
            Assert.Equal(after, observer.ReadStatus());
            Assert.Throws<InvalidOperationException>(() => owner.PublishFault(1));
            peer.StandardInput.WriteLine("finish");

            long last = 501;
            while (!peer.HasExited)
            {
                deadline.Token.ThrowIfCancellationRequested();
                AudioWorkerStatus current = owner.ReadStatus();
                Assert.InRange(current.PositionFrame, last, 100_000);
                Assert.Equal(current.PositionFrame * 2, current.RenderPositionFrame);
                last = current.PositionFrame;
            }
            await peer.WaitForExitAsync(deadline.Token);
            Assert.True(peer.ExitCode == 0, await error);
            Assert.Equal(before with
            {
                State = AudioWorkerState.Completed,
                PositionFrame = 100_000,
                RenderPositionFrame = 200_000
            }, observer.ReadFinalStatus());
        }
        finally
        {
            peer.StandardInput.Close();
            if (!peer.HasExited)
            {
                peer.Kill();
            }
            await peer.WaitForExitAsync();
        }
    }

    [Fact]
    public void RetiredSlotsCannotBeOverwrittenUntilEveryReaderReleases()
    {
        using var control = SharedAudioWorkerControl.Create(Name());
        using var observer = SharedAudioWorkerControl.Open(control.Name);
        using var mapping = MemoryMappedFile.OpenExisting(control.Name);
        using var view = mapping.CreateViewAccessor();
        // Suspend two readers per generation immediately after admission. The
        // view is only touched synchronously here, never concurrently.
        for (int i = 0; i < Count - 2; ++i)
        {
            Assert.Equal(i, view.ReadInt64(Active));
            view.Write(Active, i + 2 * Reader);
            control.PublishRuntimeStatus(AudioWorkerState.Playing, i + 1, 0, 0, 0, 0);
            Assert.Equal(2 * Reader, view.ReadInt64(Slots + i * Stride + 8));
            view.Write(Slots + i * Stride, Reader);
        }

        for (int i = Count - 1; i < 50_000; ++i)
        {
            control.PublishRuntimeStatus(AudioWorkerState.Playing, i, 0, 0, 0, 0);
            Assert.Equal(i, observer.ReadStatus().PositionFrame);
        }

        for (int i = 0; i < Count - 2; ++i)
        {
            Assert.Equal(i, view.ReadInt64(Slots + i * Stride + 16 + 16));
        }
        // Pin even the last spare beyond the supported concurrent readers.
        long active = view.ReadInt64(Active);
        view.Write(Active, active + Reader);
        control.PublishState(AudioWorkerState.Buffering);
        Assert.Throws<InvalidOperationException>(() => control.PublishFault(5));
        Assert.Equal(AudioWorkerState.Buffering, observer.ReadStatus().State);

        // Only this specific retired slot may be reused now.
        const int released = 17;
        view.Write(Slots + released * Stride, 2 * Reader);
        control.PublishFault(5);
        Assert.Equal(released, view.ReadInt64(Active));
        Assert.Equal(5, observer.ReadStatus().FaultCode);
        Assert.Equal(AudioWorkerState.Faulted, observer.ReadFinalStatus().State);
    }

    [Fact]
    public void AdmissionCounterWrapPreservesSlotAndDoesNotLoseAnOutstandingReader()
    {
        using var control = SharedAudioWorkerControl.Create(Name());
        using var mapping = MemoryMappedFile.OpenExisting(control.Name);
        using var view = mapping.CreateViewAccessor();
        control.PublishPrepared(48_000, 512);
        view.Write(Active, -Reader + 1);
        view.Write(Slots + Stride, -2 * Reader);
        Assert.Equal(48_000, control.ReadStatus().ActualSampleRate);
        Assert.Equal(1, view.ReadInt64(Active));
        Assert.Equal(-Reader, view.ReadInt64(Slots + Stride));
        for (int i = 0; i < Count * 2; i++)
        {
            control.PublishState(AudioWorkerState.Playing);
            Assert.NotEqual(1, view.ReadInt64(Active));
        }
        Assert.Equal((int)AudioWorkerState.Prepared, view.ReadInt32(Slots + Stride + 16));
        view.Write(Slots + Stride, 0L);
        for (int i = 0; i < Count; i++)
        {
            control.PublishState(AudioWorkerState.Buffering);
        }
        Assert.Equal((int)AudioWorkerState.Buffering, view.ReadInt32(Slots + Stride + 16));
    }

    [Fact]
    public void IncompatibleShortMappingIsRejectedBeforeStatusAccess()
    {
        string name = Name();
        using var mapping = MemoryMappedFile.CreateNew(name, Slots);
        using var view = mapping.CreateViewAccessor();
        view.Write(0, 0x4357414d);
        view.Write(4, 7);
        view.Write(8, 1_024);
        Assert.Throws<InvalidDataException>(() => SharedAudioWorkerControl.Open(name));
    }

    [Theory]
    [InlineData(Count)]
    [InlineData(255)]
    public void InvalidPublishedIndexCannotEscapeMapping(int index)
    {
        using var control = SharedAudioWorkerControl.Create(Name());
        using var mapping = MemoryMappedFile.OpenExisting(control.Name);
        using var view = mapping.CreateViewAccessor();
        view.Write(Active, (long)index);
        Assert.Throws<InvalidDataException>(() => control.ReadStatus());
        Assert.Throws<InvalidDataException>(() => control.PublishFault(42));
        Assert.Equal(0, view.ReadInt32(68) & 1);
    }

    [Fact]
    public async Task ConcurrentCloseCannotInvalidateInFlightStatusOrCommandAccess()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int iteration = 0; iteration < 12; iteration++)
        {
            using var control = SharedAudioWorkerControl.Create(Name());
            using var peer = SharedAudioWorkerControl.Open(control.Name);
            using var ready = new CountdownEvent(4);

            Task Participate(Action<int> operation) => Task.Factory.StartNew(() =>
            {
                for (int i = 1; ; i++)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    try
                    {
                        operation(i);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }

                    if (i == 32)
                    {
                        ready.Signal();
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Task writer = Participate(i => control.PublishRuntimeStatus(
                AudioWorkerState.Playing, i, i * 2L, 0, 0, 0));
            Task reader = Participate(i =>
            {
                AudioWorkerStatus status = control.ReadStatus();
                Assert.Equal(status.PositionFrame * 2, status.RenderPositionFrame);
            });
            Task enqueue = Participate(i => control.TryEnqueueHeldPreviewApplyPlan(i));
            Task dequeue = Participate(i =>
            {
                if (control.TryDequeue(out var command))
                {
                    Assert.Equal(AudioWorkerControlCommandKind.HeldPreviewApplyPlan, command.Kind);
                    Assert.True(command.Payload > 0);
                }
            });
            try
            {
                ready.Wait(timeout.Token);
            }
            finally
            {
                control.Dispose();
                await Task.WhenAll(writer, reader, enqueue, dequeue);
            }

            AudioWorkerStatus final = peer.ReadFinalStatus();
            Assert.Equal(final.PositionFrame * 2, final.RenderPositionFrame);
            Assert.True(final.PositionFrame >= 32);
            Assert.Throws<ObjectDisposedException>(() => control.ReadStatus());
            peer.PublishState(AudioWorkerState.Completed);
            Assert.Equal(AudioWorkerState.Completed, peer.ReadStatus().State);
        }
    }

    [Fact]
    public void PartialUpdatesAlwaysInheritTheLastCommitAcrossManySlotReuses()
    {
        using var writer = SharedAudioWorkerControl.Create(Name());
        using var reader = SharedAudioWorkerControl.Open(writer.Name);
        writer.PublishPersistentResponse(0);
        for (int i = 1; i <= Count * 5; i++)
        {
            AudioWorkerStatus previous = reader.ReadStatus();
            writer.PublishPersistentPlaybackAcceptance(i);
            Assert.Equal(previous with
            {
                State = AudioWorkerState.Preparing,
                PersistentPlaybackAcceptedGeneration = i
            }, reader.ReadStatus());
            writer.PublishPrepared(48_000 + i, 480 + i);
            writer.PublishHeldPreviewStatus(AudioWorkerState.HeldPreviewPaused,
                i, 2 * i, i * 3, i * 4, i * 5, i * 6);
            AudioWorkerStatus held = new(AudioWorkerState.HeldPreviewPaused, 48_000 + i, 480 + i,
                i, i * 2, i * 3, i * 4, i * 5, 0, i * 6, i, i - 1);
            Assert.Equal(held, reader.ReadStatus());
            writer.PublishBufferingRecoveryProgress(i, i + 9);
            writer.PublishState(AudioWorkerState.Stopped);
            writer.PublishPersistentResponse(i);
            Assert.Equal(held with
            {
                State = AudioWorkerState.Stopped,
                RenderPositionFrame = i + 9,
                PersistentResponseGeneration = i
            }, reader.ReadStatus());
        }
        writer.PublishFault(1234);
        writer.PublishPersistentResponse(Count * 5 + 1);
        var faulted = reader.ReadFinalStatus();
        Assert.Equal(AudioWorkerState.Faulted, faulted.State);
        Assert.Equal(1234, faulted.FaultCode);
        Assert.Equal(Count * 5 + 1, faulted.PersistentResponseGeneration);
    }
}
