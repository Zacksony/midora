using Midora.Audio;
using Midora.Midi;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace Midora.Audio.Bass.Tests;

[SupportedOSPlatform("windows")]
public sealed class SharedAudioWorkerControlTests
{
    [Fact]
    public void CurrentRealtimeControlAbiIsVersionEleven()
    {
        Assert.Equal(11, SharedAudioWorkerControl.ProtocolVersion);
        Assert.Equal(88, System.Runtime.InteropServices.Marshal.SizeOf<AudioWorkerStatus>());
    }

    [Fact]
    public void OnlySupersededExchangeRecordsAreStale()
    {
        foreach (var kind in Enum.GetValues<AudioWorkerControlCommandKind>())
        {
            var command = new AudioWorkerControlCommand(kind, default, 17);
            bool exchanged = kind is AudioWorkerControlCommandKind.PersistentProbe
                or AudioWorkerControlCommandKind.PersistentReleaseOutput
                or AudioWorkerControlCommandKind.PersistentStartPlayback
                or AudioWorkerControlCommandKind.PitchAuditionNoteOn
                or AudioWorkerControlCommandKind.PitchAuditionNoteOff
                or AudioWorkerControlCommandKind.PersistentShutdown;
            Assert.False(command.IsRetiredExchange(16));
            Assert.Equal(exchanged, command.IsRetiredExchange(17));
            Assert.Equal(exchanged, command.IsRetiredExchange(long.MaxValue));
            Assert.False((command with { Payload = 0 }).IsRetiredExchange(17));
        }
    }

    [Fact]
    public void OutputDeviceUnavailableIsAValidNonFaultTerminalStatus()
    {
        string name = $"Midora.Audio.Control.Tests.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        producer.PublishRuntimeStatus(
            AudioWorkerState.OutputDeviceUnavailable,
            10,
            20,
            0,
            0,
            0);

        AudioWorkerStatus status = consumer.ReadStatus();
        Assert.Equal(AudioWorkerState.OutputDeviceUnavailable, status.State);
        Assert.Equal(0, status.FaultCode);
        Assert.Equal(10, status.PositionFrame);
        Assert.Equal(20, status.RenderPositionFrame);
    }

    [Fact]
    public void BufferingRecoveryProgressKeepsConsumerFrozenAndPublishesPreparedFrontier()
    {
        string name = $"Midora.Audio.Control.Recovery.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        producer.PublishBufferingRecoveryProgress(4_800, 7_200);

        AudioWorkerStatus status = consumer.ReadStatus();
        Assert.Equal(AudioWorkerState.Buffering, status.State);
        Assert.Equal(4_800, status.PositionFrame);
        Assert.Equal(7_200, status.RenderPositionFrame);
    }

    [Fact]
    public void FixedSharedMemoryAbiTransfersStatusAndCommands()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        consumer.PublishPrepared(48_000, 2_400);
        AudioWorkerStatus status = producer.ReadStatus();
        Assert.Equal(AudioWorkerState.Prepared, status.State);
        Assert.Equal(48_000, status.ActualSampleRate);
        Assert.Equal(2_400, status.ActualDeviceBufferFrameCount);

        MidiMonitoringCommand[] expected =
        [
            MidiMonitoringCommand.EnableSource(7),
            MidiMonitoringCommand.Send(3, MidiMessage.NoteOn(2, 64, 100))
        ];
        Assert.True(producer.TryEnqueueMonitoringCommands(expected));
        foreach (MidiMonitoringCommand value in expected)
        {
            Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand command));
            Assert.Equal(AudioWorkerControlCommandKind.Monitoring, command.Kind);
            Assert.Equal(value, command.MonitoringCommand);
        }
        Assert.False(consumer.TryDequeue(out _));
        Assert.True(producer.TryEnqueueStop(flush: false));
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand stop));
        Assert.Equal(AudioWorkerControlCommandKind.Stop, stop.Kind);
        Assert.False(stop.MonitoringCommand.SourceEnabled);

        Assert.True(producer.TryEnqueueHeldPreviewPause());
        Assert.True(producer.TryEnqueueHeldPreviewApplyPlan(7));
        Assert.True(producer.TryEnqueueHeldPreviewResume());
        Assert.True(producer.TryEnqueueBufferingRecovery(12_345, long.MaxValue));
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand pause));
        Assert.Equal(AudioWorkerControlCommandKind.HeldPreviewPause, pause.Kind);
        Assert.Equal(0, pause.Payload);
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand apply));
        Assert.Equal(AudioWorkerControlCommandKind.HeldPreviewApplyPlan, apply.Kind);
        Assert.Equal(7, apply.Payload);
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand resume));
        Assert.Equal(AudioWorkerControlCommandKind.HeldPreviewResume, resume.Kind);
        Assert.Equal(0, resume.Payload);
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand recovery));
        Assert.Equal(AudioWorkerControlCommandKind.BufferingRecoveryPrepare, recovery.Kind);
        Assert.Equal(12_345, recovery.Payload);
        Assert.Equal(long.MaxValue, recovery.RecoveryUnderrunCount);

        Assert.True(producer.TryEnqueuePersistentProbe(101));
        Assert.True(producer.TryEnqueuePersistentStartPlayback(102));
        Assert.True(producer.TryEnqueuePitchAuditionNoteOn(103));
        Assert.True(producer.TryEnqueuePitchAuditionNoteOff(104));
        Assert.True(producer.TryEnqueuePersistentShutdown(105));
        Assert.True(producer.TryEnqueuePitchAuditionUpdate(64, 100));
        Assert.True(producer.TryEnqueuePitchAuditionEnd());
        Assert.True(producer.TryEnqueuePersistentReleaseOutput(106));
        AssertPersistentCommand(
            consumer,
            AudioWorkerControlCommandKind.PersistentProbe,
            101);
        AssertPersistentCommand(
            consumer,
            AudioWorkerControlCommandKind.PersistentStartPlayback,
            102);
        AssertPersistentCommand(
            consumer,
            AudioWorkerControlCommandKind.PitchAuditionNoteOn,
            103);
        AssertPersistentCommand(
            consumer,
            AudioWorkerControlCommandKind.PitchAuditionNoteOff,
            104);
        AssertPersistentCommand(
            consumer,
            AudioWorkerControlCommandKind.PersistentShutdown,
            105);
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand auditionUpdate));
        Assert.Equal(AudioWorkerControlCommandKind.PitchAuditionUpdate, auditionUpdate.Kind);
        Assert.Equal(64, (int)(auditionUpdate.Payload & 0xff));
        Assert.Equal(100, (int)((auditionUpdate.Payload >> 8) & 0xff));
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand auditionEnd));
        Assert.Equal(AudioWorkerControlCommandKind.PitchAuditionEnd, auditionEnd.Kind);
        Assert.Equal(0, auditionEnd.Payload);
        AssertPersistentCommand(consumer, AudioWorkerControlCommandKind.PersistentReleaseOutput, 106);
    }

    private static void AssertPersistentCommand(
        SharedAudioWorkerControl consumer,
        AudioWorkerControlCommandKind expectedKind,
        long expectedGeneration)
    {
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand command));
        Assert.Equal(expectedKind, command.Kind);
        Assert.Equal(expectedGeneration, command.Payload);
    }

    [Fact]
    public void MonitoringBatchDequeueStopsAtTheNextControlCommand()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        MidiMonitoringCommand[] expected =
        [
            MidiMonitoringCommand.DisableSource(1),
            MidiMonitoringCommand.Send(0, MidiMessage.ControlChange(0, 123, 0)),
            MidiMonitoringCommand.EnableSource(1)
        ];
        Assert.True(producer.TryEnqueueMonitoringCommands(expected));
        Assert.True(producer.TryEnqueueBufferingRecovery(9_999, 2));

        Span<MidiMonitoringCommand> actual = stackalloc MidiMonitoringCommand[8];
        Assert.True(consumer.TryDequeueMonitoringCommands(actual, out int commandCount));

        Assert.Equal(expected.Length, commandCount);
        Assert.True(expected.AsSpan().SequenceEqual(actual[..commandCount]));
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand recovery));
        Assert.Equal(AudioWorkerControlCommandKind.BufferingRecoveryPrepare, recovery.Kind);
        Assert.Equal(9_999, recovery.Payload);
    }

    [Fact]
    public void MonitoringCoalescingNeverSplitsTheNextPublishedSnapshot()
    {
        using var sender = SharedAudioWorkerControl.Create($"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        using var worker = SharedAudioWorkerControl.Open(sender.Name);
        var pending = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        Array.Fill(pending, MidiMonitoringCommand.DisableSource(0));
        Assert.True(sender.TryEnqueueMonitoringCommands(pending.AsSpan(0, pending.Length - 1)));
        Assert.True(worker.TryDequeuePlaybackCommand(pending, out var first, out int count));
        Assert.Equal(AudioWorkerControlCommandKind.Monitoring, first.Kind);
        Assert.Equal(pending.Length - 1, count);

        MidiMonitoringCommand[] replacement = [
            MidiMonitoringCommand.EnableSource(0),
            MidiMonitoringCommand.Send(3, MidiMessage.ControlChange(5, 11, 43))
        ];
        Assert.True(sender.TryEnqueueMonitoringCommands(replacement));
        Assert.False(worker.TryDequeueMonitoringCommands(pending.AsSpan(count), out int added));
        Assert.Equal(0, added);
        Assert.Equal(MidiMonitoringCommand.DisableSource(0), pending[^1]);
        Assert.False(WorkerMonitoringBatch.TryCollect(worker, pending, ref count, 0, false, out bool deferred));
        Assert.True(deferred);
        Assert.Equal(pending.Length - 1, count);
        Assert.True(WorkerMonitoringBatch.TryCollect(worker, pending, ref count, 0, true, out deferred));
        Assert.False(deferred);
        Assert.Equal(replacement, pending[..count]);
        Assert.False(worker.TryDequeue(out _));
    }

    [Fact]
    public void FullMonitoringSnapshotsCanHandOffAtTheSameFrontierOrYieldToStop()
    {
        using var sender = SharedAudioWorkerControl.Create($"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        using var worker = SharedAudioWorkerControl.Open(sender.Name);
        var pending = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        var source = new MidiMonitoringCommand[pending.Length];
        for (int i = 0; i < source.Length; i++) source[i] = MidiMonitoringCommand.DisableSource(i);
        Assert.True(sender.TryEnqueueBufferingRecovery(100, 1));
        Assert.True(worker.TryDequeuePlaybackCommand(pending, out var recovery, out int count));
        Assert.Equal(AudioWorkerControlCommandKind.BufferingRecoveryPrepare, recovery.Kind);
        Assert.Equal(0, count);
        Assert.True(sender.TryEnqueueMonitoringCommands(source));
        Assert.True(worker.TryDequeuePlaybackCommand(pending, out var first, out count));
        Assert.Equal(source[0], first.MonitoringCommand);
        Assert.Equal(source.Length, count);
        Assert.Equal(source, pending);
        Array.Reverse(source);
        Assert.True(sender.TryEnqueueMonitoringCommands(source));
        Assert.True(WorkerMonitoringBatch.TryCollect(worker, pending, ref count, 1, true, out _));
        Assert.Equal(source.Length, count);
        Assert.Equal(source, pending);

        Assert.True(sender.TryEnqueueBufferingRecovery(120, 2));
        Assert.True(sender.TryEnqueueMonitoringCommands([MidiMonitoringCommand.EnableSource(0)]));
        Assert.True(sender.TryEnqueueStop(flush: false));
        Assert.False(WorkerMonitoringBatch.TryCollect(worker, pending, ref count, 2, false, out bool deferred));
        Assert.True(deferred);
        Assert.True(worker.TryDequeuePendingStop(out bool flush));
        Assert.False(flush);
        Assert.False(worker.TryDequeuePlaybackCommand(pending, out _, out count));
        Assert.Equal(0, count);
    }

    [Fact]
    public void MonitoringColdStartRetiresOnlyObsoleteRecoveryRepliesWithoutReorderingCommands()
    {
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create($"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(producer.Name);
        MidiMonitoringCommand disable = MidiMonitoringCommand.DisableSource(1);
        MidiMonitoringCommand enable = MidiMonitoringCommand.EnableSource(1);
        Span<MidiMonitoringCommand> actual = stackalloc MidiMonitoringCommand[4];

        Assert.True(producer.TryEnqueueMonitoringCommands([disable]));
        Assert.True(producer.TryEnqueueBufferingRecovery(500, 1));
        Assert.True(producer.TryEnqueueMonitoringCommands([enable]));
        Assert.True(producer.TryEnqueueBufferingRecovery(800, 2));
        Assert.True(producer.TryEnqueueBufferingRecovery(800, 3));
        Assert.True(producer.TryEnqueueStop());
        Assert.True(consumer.TryDequeueMonitoringCommands(actual, out int count, discardRecoveriesThrough: 2));
        Assert.Equal(2, count);
        Assert.Equal(disable, actual[0]);
        Assert.Equal(enable, actual[1]);
        Assert.True(consumer.TryDequeue(out var next));
        Assert.Equal(3, next.RecoveryUnderrunCount);
        Assert.True(consumer.TryDequeue(out next));
        Assert.Equal(AudioWorkerControlCommandKind.Stop, next.Kind);

        Assert.True(producer.TryEnqueueBufferingRecovery(1200, 4));
        Assert.False(consumer.TryDequeueMonitoringCommands(actual, out count, discardRecoveriesThrough: 4));
        Assert.Equal(0, count);
        Assert.False(consumer.TryDequeue(out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MissingOrCorruptRecoverySequenceIsRejected(long invalidCount)
    {
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create($"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(producer.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => producer.TryEnqueueBufferingRecovery(5, invalidCount));
        Assert.False(consumer.TryDequeue(out _));
        Assert.True(producer.TryEnqueueBufferingRecovery(5, 1));
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(producer.Name, MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(128 + 16, invalidCount);
        Assert.Throws<InvalidDataException>(() => consumer.TryDequeue(out _));
    }

    [Fact]
    public void PendingStopTakesPriorityOverOlderMonitoringCommands()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        Assert.True(producer.TryEnqueueMonitoringCommands(
        [
            MidiMonitoringCommand.DisableSource(0),
            MidiMonitoringCommand.Send(0, MidiMessage.ControlChange(0, 123, 0))
        ]));
        Assert.True(producer.TryEnqueueStop(flush: false));

        Assert.True(consumer.HasPendingStopCommand());
        Assert.True(consumer.TryDequeuePendingStop(out bool flush));
        Assert.False(flush);
        Assert.False(consumer.HasPendingStopCommand());
        Assert.False(consumer.TryDequeue(out _));
    }

    [Fact]
    public void PendingMonitoringCanSupersedeRecoveryWithoutBeingConsumed()
    {
        string name = $"Midora.Audio.Control.RecoveryMonitoring.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        MidiMonitoringCommand expected = MidiMonitoringCommand.DisableSource(3);

        Assert.True(producer.TryEnqueueBufferingRecovery(48_000, 1));
        Assert.True(producer.TryEnqueueMonitoringCommands([expected]));
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand recovery));
        Assert.Equal(AudioWorkerControlCommandKind.BufferingRecoveryPrepare, recovery.Kind);

        Assert.True(consumer.HasPendingMonitoringCommand());
        Assert.False(consumer.HasPendingStopCommand());
        Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand actual));
        Assert.Equal(AudioWorkerControlCommandKind.Monitoring, actual.Kind);
        Assert.Equal(expected, actual.MonitoringCommand);
        Assert.False(consumer.HasPendingMonitoringCommand());
    }

    [Fact]
    public void HeldPreviewStatusPublishesFrontierAndAcknowledgedPlanGenerationAtomically()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        producer.PublishHeldPreviewStatus(
            AudioWorkerState.HeldPreviewPaused,
            positionFrame: 10_000,
            producerFrontierFrame: 12_345,
            underrunCount: 1,
            callbackAllocatedBytes: 2,
            renderingAllocatedBytes: 3,
            planGeneration: 9);

        AudioWorkerStatus status = consumer.ReadStatus();
        Assert.Equal(AudioWorkerState.HeldPreviewPaused, status.State);
        Assert.Equal(10_000, status.PositionFrame);
        Assert.Equal(12_345, status.RenderPositionFrame);
        Assert.Equal(1, status.UnderrunCount);
        Assert.Equal(2, status.CallbackAllocatedBytes);
        Assert.Equal(3, status.RenderingAllocatedBytes);
        Assert.Equal(9, status.HeldPreviewPlanGeneration);
    }

    [Fact]
    public void PersistentPlaybackAcceptancePublishesGenerationAndPreparingAtomically()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        producer.PublishPersistentResponse(36);
        producer.PublishFault(3);
        Assert.Equal(3, consumer.ReadStatus().FaultCode);
        producer.PublishPersistentPlaybackAcceptance(37);

        AudioWorkerStatus status = consumer.ReadStatus();
        Assert.Equal(AudioWorkerState.Preparing, status.State);
        Assert.Equal(37, status.PersistentPlaybackAcceptedGeneration);
        Assert.Equal(36, status.PersistentResponseGeneration);
        Assert.Equal(0, status.FaultCode);
        Assert.False(consumer.HasQueuedCommands());
        Assert.True(producer.TryEnqueueHeldPreviewPause());
        Assert.True(consumer.HasQueuedCommands());
        Assert.True(consumer.TryDequeue(out var pause));
        Assert.Equal(AudioWorkerControlCommandKind.HeldPreviewPause, pause.Kind);
        Assert.False(consumer.HasQueuedCommands());
    }

    [Fact]
    public void PersistentResponsePublicationStartsUnpublishedAndAdvancesMonotonically()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        Assert.Equal(-1, consumer.ReadStatus().PersistentResponseGeneration);
        producer.PublishPersistentResponse(0);
        Assert.Equal(0, consumer.ReadStatus().PersistentResponseGeneration);
        producer.PublishPersistentResponse(5);
        Assert.Equal(5, consumer.ReadStatus().PersistentResponseGeneration);
        Assert.Throws<InvalidOperationException>(() => producer.PublishPersistentResponse(5));
        Assert.Throws<InvalidOperationException>(() => producer.PublishPersistentResponse(4));
        Assert.Equal(5, consumer.ReadStatus().PersistentResponseGeneration);
        producer.PublishPersistentResponse(6);
        Assert.Equal(6, consumer.ReadStatus().PersistentResponseGeneration);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, SharedAudioWorkerControl.ProtocolVersion + 1)]
    [InlineData(8, SharedAudioWorkerControl.CommandCapacity - 1)]
    [InlineData(4, 7)]
    [InlineData(4, 8)]
    [InlineData(4, 9)]
    [InlineData(4, 10)]
    [InlineData(12, 1)]
    [InlineData(24, 1)]
    [InlineData(64, 1)]
    [InlineData(88, 1)]
    [InlineData(112, 1)]
    public void OpenRejectsCorruptFixedHeaderAndReservedFields(int offset, int value)
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl owner = SharedAudioWorkerControl.Create(name);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(offset, value);

        Assert.Throws<InvalidDataException>(() => SharedAudioWorkerControl.Open(name));
    }

    [Fact]
    public void CommandRingAppliesBoundedBackpressureWithoutPartialBatch()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        MidiMonitoringCommand[] full = new MidiMonitoringCommand[
            SharedAudioWorkerControl.CommandCapacity];
        Array.Fill(full, MidiMonitoringCommand.EnableSource(0));

        Assert.True(producer.TryEnqueueMonitoringCommands(full));
        Assert.False(producer.TryEnqueueMonitoringCommands(full.AsSpan(0, 1)));
        for (int i = 0; i < full.Length; i++)
        {
            Assert.True(consumer.TryDequeue(out AudioWorkerControlCommand command));
            Assert.Equal(AudioWorkerControlCommandKind.Monitoring, command.Kind);
        }
        Assert.False(consumer.TryDequeue(out _));
    }

    [Theory]
    [InlineData(91)]
    [InlineData(93)]
    public void InvalidLastEffectCommandNeverCommitsItsValidPrefix(byte cc)
    {
        using var sender = SharedAudioWorkerControl.Create($"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        using var worker = SharedAudioWorkerControl.Open(sender.Name);
        using var mapping = MemoryMappedFile.OpenExisting(sender.Name);
        using var view = mapping.CreateViewAccessor();
        var enable = MidiMonitoringCommand.EnableSource(7);
        var forbidden = MidiMessage.ControlChange(5, cc, 0);
        Assert.Equal("command", Assert.Throws<ArgumentException>(() => sender.TryEnqueueMonitoringCommands(
            [enable, MidiMonitoringCommand.Send(3, forbidden)])).ParamName);
        Assert.Equal(0, view.ReadInt64(72));
        Assert.Equal(0, view.ReadInt64(80));

        var valid = MidiMessage.ControlChange(5, 11, cc);
        var restore = MidiMonitoringCommand.Send(3, valid);
        Assert.True(sender.TryEnqueueMonitoringCommands([enable, restore]));
        // Corrupt just the second wire record after publication (control v10).
        const long secondMessage = 128 + 24 + 8;
        view.Write(secondMessage, forbidden.PackedValue);
        var batch = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        Assert.Throws<InvalidDataException>(() => worker.TryDequeuePlaybackCommand(batch, out _, out _));
        Assert.Equal(0, view.ReadInt64(72));
        Assert.Equal(2, view.ReadInt64(80));
        view.Write(secondMessage, valid.PackedValue);
        Assert.True(worker.TryDequeuePlaybackCommand(batch, out _, out int count));
        Assert.Equal([enable, restore], batch[..count]);
        Assert.False(worker.HasQueuedCommands());
    }

    [Fact]
    public async Task ConcurrentMonitoringPublicationsAreNeverTornOrReorderedAcrossWrap()
    {
        using var sender = SharedAudioWorkerControl.Create($"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        using var worker = SharedAudioWorkerControl.Open(sender.Name);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var batch = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        const int changes = 12_000;
        Task producer = Task.Factory.StartNew(() =>
        {
            var pair = new MidiMonitoringCommand[2];
            for (int i = 0; i < changes; i++)
            {
                pair[0] = MidiMonitoringCommand.EnableSource(i);
                pair[1] = MidiMonitoringCommand.Send(3, MidiMessage.ControlChange(5, 11, (byte)(i % 128)));
                while (!sender.TryEnqueueMonitoringCommands(pair))
                {
                    stop.Token.ThrowIfCancellationRequested();
                    Thread.Yield();
                }
            }
        }, stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            for (int received = 0; received < changes;)
            {
                if (!worker.TryDequeuePlaybackCommand(batch, out var first, out int count))
                {
                    if (producer.IsFaulted) await producer;
                    stop.Token.ThrowIfCancellationRequested();
                    Thread.Yield();
                    continue;
                }
                Assert.Equal(AudioWorkerControlCommandKind.Monitoring, first.Kind);
                Assert.Equal(0, count % 2);
                Assert.InRange(count, 2, batch.Length);
                for (int i = 0; i < count; i += 2, received++)
                {
                    Assert.Equal(MidiMonitoringCommand.EnableSource(received), batch[i]);
                    Assert.Equal(MidiMonitoringCommand.Send(3, MidiMessage.ControlChange(5, 11, (byte)(received % 128))),
                        batch[i + 1]);
                }
            }
            await producer;
            Assert.False(worker.HasQueuedCommands());
        }
        finally
        {
            stop.Cancel();
            try { await producer; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Fact]
    public void RuntimeCommandTransferAllocatesNoManagedMemoryAfterWarmup()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        MidiMonitoringCommand command = MidiMonitoringCommand.Send(
            0,
            MidiMessage.ControlChange(0, 7, 100));
        ReadOnlySpan<MidiMonitoringCommand> commands =
            System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref command, 1);

        var pending = new MidiMonitoringCommand[SharedAudioWorkerControl.CommandCapacity];
        Assert.True(producer.TryEnqueueMonitoringCommands(commands));
        Assert.True(consumer.TryDequeue(out _));
        Assert.True(producer.TryEnqueueMonitoringCommands(commands));
        Assert.True(consumer.TryDequeuePlaybackCommand(pending, out _, out int warmupCount));
        Assert.False(WorkerMonitoringBatch.TryCollect(consumer, pending, ref warmupCount, 0, false, out _));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++)
        {
            if (!producer.TryEnqueueMonitoringCommands(commands)
                || !consumer.HasPendingMonitoringCommand()
                || !consumer.TryDequeue(out AudioWorkerControlCommand actual)
                || actual.Kind != AudioWorkerControlCommandKind.Monitoring
                || actual.MonitoringCommand.Kind != command.Kind
                || actual.MonitoringCommand.SourceIndex != command.SourceIndex
                || actual.MonitoringCommand.ZeroBasedPortNumber != command.ZeroBasedPortNumber
                || actual.MonitoringCommand.SourceEnabled != command.SourceEnabled
                || actual.MonitoringCommand.Message.PackedValue != command.Message.PackedValue
                || !producer.TryEnqueueMonitoringCommands(commands)
                || !consumer.TryDequeuePlaybackCommand(pending, out var head, out int count)
                || head.Kind != actual.Kind || count != 1 || pending[0].Message.PackedValue != command.Message.PackedValue
                || WorkerMonitoringBatch.TryCollect(consumer, pending, ref count, 0, false, out _)
                || !producer.TryEnqueueBufferingRecovery(i + 2L, i + 1L)
                || !consumer.TryDequeue(out var recovery)
                || recovery.Kind != AudioWorkerControlCommandKind.BufferingRecoveryPrepare
                || recovery.RecoveryUnderrunCount != i + 1L || recovery.Payload != i + 2L)
            {
                throw new InvalidDataException("Shared command payload changed during transfer.");
            }
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void InvalidMonitoringBatchIsRejectedBeforePublishingAnyCommand()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        MidiMonitoringCommand[] commands =
        [
            MidiMonitoringCommand.EnableSource(0),
            new((MidiMonitoringCommandKind)byte.MaxValue, 0, 0, default, false)
        ];

        Assert.Throws<ArgumentException>(() => producer.TryEnqueueMonitoringCommands(commands));
        Assert.False(consumer.TryDequeue(out _));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, SharedAudioWorkerControl.CommandCapacity + 1)]
    public void CorruptRingPositionsAreRejectedBeforePointerArithmetic(long read, long write)
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(72, read);
        view.Write(80, write);

        Assert.Throws<InvalidDataException>(() => producer.TryEnqueueStop());
        Assert.Throws<InvalidDataException>(() => consumer.TryDequeue(out _));
    }

    [Fact]
    public void MaximumRingPositionIsRejectedBeforeIncrementWrapsNegative()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create(name);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(72, long.MaxValue);
        view.Write(80, long.MaxValue);

        Assert.Throws<InvalidDataException>(() => control.TryEnqueueStop());
    }

    [Theory]
    [InlineData(128, (byte)byte.MaxValue)]
    [InlineData(140, (byte)1)]
    [InlineData(144, (byte)1)]
    public void CorruptCommandKindAndReservedPayloadAreRejected(int offset, byte value)
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        Assert.True(producer.TryEnqueueStop());
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(offset, value);

        Assert.Throws<InvalidDataException>(() => consumer.TryDequeue(out _));
    }

    [Theory]
    [InlineData(0, 255L)]
    [InlineData(4, -1L)]
    [InlineData(8, -1L)]
    [InlineData(16, -1L)]
    [InlineData(24, -1L)]
    [InlineData(32, -1L)]
    [InlineData(40, -1L)]
    [InlineData(48, -1L)]
    [InlineData(56, -1L)]
    [InlineData(64, -1L)]
    [InlineData(72, -1L)]
    [InlineData(80, -2L)]
    public void CorruptStatusStateAndCountersAreRejected(int offset, long value)
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create(name);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        const int payload = 128 + (1_024 * 24) + 16;
        if (offset is 0 or 4 or 8 or 56)
        {
            view.Write(payload + offset, checked((int)value));
        }
        else
        {
            view.Write(payload + offset, value);
        }

        Assert.Throws<InvalidDataException>(() => _ = control.ReadStatus());
        // Even a failing read must release its pin.
        Assert.Equal(view.ReadInt64(16), view.ReadInt64(payload - 16));
    }

    [Fact]
    public void LiveWriterDoesNotHideLastCommitButInterruptedFinalPublicationFailsClosed()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(68, 1);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);

        Assert.Equal(AudioWorkerState.Created, consumer.ReadStatus().State);
        Assert.Throws<InvalidDataException>(() => consumer.ReadFinalStatus());
        Assert.Throws<InvalidOperationException>(() => producer.PublishState(AudioWorkerState.Playing));
    }

    [Fact]
    public void StatusSequenceWrapPreservesEvenPublicationAndReadableSnapshot()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(68, int.MaxValue - 1);

        producer.PublishRuntimeStatus(AudioWorkerState.Playing, 11, 22, 33, 44, 55);

        Assert.Equal(int.MinValue, view.ReadInt32(68));
        AudioWorkerStatus status = consumer.ReadStatus();
        Assert.Equal(AudioWorkerState.Playing, status.State);
        Assert.Equal(11, status.PositionFrame);
        Assert.Equal(22, status.RenderPositionFrame);
        Assert.Equal(33, status.UnderrunCount);
        Assert.Equal(44, status.CallbackAllocatedBytes);
        Assert.Equal(55, status.RenderingAllocatedBytes);
    }

    [Fact]
    public async Task ConcurrentStatusStressNeverReturnsCrossPublicationSnapshot()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        const int publicationCount = 100_000;
        producer.PublishRuntimeStatus(AudioWorkerState.Playing, 0, 0, 0, 0, 0);

        using SharedAudioWorkerControl other = SharedAudioWorkerControl.Open(name);
        using Barrier start = new(5);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));

        Task Start(Action test) => Task.Factory.StartNew(
            () =>
            {
                start.SignalAndWait(timeout.Token);
                test();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Task Read(SharedAudioWorkerControl reader) => Start(() =>
        {
            long previous = 0;
            do
            {
                timeout.Token.ThrowIfCancellationRequested();
                AudioWorkerStatus status = reader.ReadStatus();
                long generation = status.PositionFrame;
                if (generation < previous || generation > publicationCount
                    || status.RenderPositionFrame != generation * 2
                    || status.UnderrunCount != generation * 3
                    || status.CallbackAllocatedBytes != generation * 4
                    || status.RenderingAllocatedBytes != generation * 5
                    || status.State != (generation % 2 == 0
                        ? AudioWorkerState.Playing
                        : AudioWorkerState.Buffering))
                {
                    throw new InvalidDataException($"Inconsistent publication after {previous}: {status}");
                }
                previous = generation;
            }
            while (previous != publicationCount);
        });

        Task writer = Start(() =>
        {
            for (int generation = 1; generation <= publicationCount; generation++)
            {
                producer.PublishRuntimeStatus(
                    generation % 2 == 0 ? AudioWorkerState.Playing : AudioWorkerState.Buffering,
                    generation,
                    generation * 2L,
                    generation * 3L,
                    generation * 4L,
                    generation * 5L);
            }
        });

        await Task.WhenAll(writer, Read(producer), Read(consumer), Read(consumer), Read(other));
        Assert.Equal(publicationCount, other.ReadFinalStatus().PositionFrame);
    }

    [Fact]
    public void StatusReadAndPublicationAllocateNoManagedMemoryAfterWarmup()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        producer.PublishRuntimeStatus(AudioWorkerState.Playing, 1, 2, 3, 4, 5);
        _ = consumer.ReadStatus();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int generation = 1; generation <= 10_000; generation++)
        {
            producer.PublishRuntimeStatus(
                AudioWorkerState.Playing,
                generation,
                generation,
                generation,
                generation,
                generation);
            AudioWorkerStatus status = consumer.ReadStatus();
            if (status.PositionFrame != generation)
            {
                throw new InvalidDataException("Status publication was not visible.");
            }
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void PitchAuditionHotUpdatesAllocateNoManagedMemoryAfterWarmup()
    {
        string name = $"Midora.Audio.Control.Test.{Guid.NewGuid():N}";
        using SharedAudioWorkerControl producer = SharedAudioWorkerControl.Create(name);
        using SharedAudioWorkerControl consumer = SharedAudioWorkerControl.Open(name);
        Assert.True(producer.TryEnqueuePitchAuditionUpdate(64, 100));
        Assert.True(consumer.TryDequeue(out _));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 10_000; index++)
        {
            int pitch = index & 0x7f;
            if (!producer.TryEnqueuePitchAuditionUpdate(pitch, 100)
                || !consumer.TryDequeue(out AudioWorkerControlCommand command)
                || command.Kind != AudioWorkerControlCommandKind.PitchAuditionUpdate
                || (command.Payload & 0xff) != pitch)
            {
                throw new InvalidDataException("Pitch audition command transfer changed its payload.");
            }
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void DisposedControlRejectsAllPointerBackedEntryPoints()
    {
        SharedAudioWorkerControl control = SharedAudioWorkerControl.Create(
            $"Midora.Audio.Control.Test.{Guid.NewGuid():N}");
        control.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = control.ReadStatus());
        Assert.Throws<ObjectDisposedException>(() => _ = control.ReadFinalStatus());
        Assert.Throws<ObjectDisposedException>(() => control.PublishState(AudioWorkerState.Playing));
        Assert.Throws<ObjectDisposedException>(() => control.PublishPrepared(48_000, 2_400));
        Assert.Throws<ObjectDisposedException>(() => control.PublishRuntimeStatus(
            AudioWorkerState.Playing, 0, 0, 0, 0, 0));
        Assert.Throws<ObjectDisposedException>(() => control.PublishFault(1));
        Assert.Throws<ObjectDisposedException>(() => control.TryEnqueueStop());
        Assert.Throws<ObjectDisposedException>(() => control.TryDequeue(out _));
    }
}
