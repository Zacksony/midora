using Midora.Midi;

namespace Midora.Audio.Bass.Tests;

public sealed class MidiRenderEventStreamProtocolTests
{
    [Fact]
    public void FailedMonitoringSourceAnalysisLeavesNoEventFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            var plan = CreateCachedPlan(new FailingProofProvider(), cacheHit: false);
            var failure = Assert.Throws<InvalidDataException>(
                () => MidiRenderEventStreamProducer.Create(plan, directory));
            Assert.Equal("invalid source summary", failure.Message);
            Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class FailingProofProvider : IMidiRenderEventPageProvider, IMidiNoteFreeRenderSources
    {
        public void MarkNoteFreeTracks(Span<bool> result) =>
            throw new InvalidDataException("invalid source summary");

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame, long endFrame, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("must not start producing");
    }

    [Fact]
    public void FailedMonitoringReaderReleasesItsMappingAndFileImmediately()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            string name = $"midora-invalid-initial-state-{Guid.NewGuid():N}";
            string path = Path.Combine(directory, "invalid.mres");
            File.WriteAllBytes(path, []);
            using (var writer = MidiRenderEventStreamControl.Create(name, 16))
            using (var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name))
            using (var view = mapping.CreateViewAccessor())
            {
                view.Write(24, -1L); // CommittedCount
                Assert.Throws<InvalidDataException>(() => new MidiRenderEventStreamReader(new(name, path)));
            }
            using var reopened = MidiRenderEventStreamControl.Create(name, 16);
            using var exclusively = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    public void RejectsEventExchangeFromIncompatiblePeer(int version)
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = $"midora-events-{Guid.NewGuid():N}";
        using var control = MidiRenderEventStreamControl.Create(name, 600);
        using var peer = MidiRenderEventStreamControl.Open(name);
        Assert.Equal(600, peer.MonitoringSourceCount);
        using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name);
        using var view = map.CreateViewAccessor();
        Assert.Equal(6, view.ReadInt32(8));
        view.Write(8, version);
        Assert.Throws<InvalidDataException>(() => MidiRenderEventStreamControl.Open(name));
    }

    [Fact]
    public void WorkerPublishesCoherentRecoveryTicketsWithoutAllocatingInEitherPeer()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int count = 1_056;
        string name = $"midora-recovery-{Guid.NewGuid():N}";
        using var producer = MidiRenderEventStreamControl.Create(name, count);
        using var worker = MidiRenderEventStreamControl.Open(name);
        var snapshot = new MonitoringEventRequest(count);
        long[] starts = new long[MidiRenderEventStreamControl.UnitCount];
        long[] since = new long[count];
        bool[] bypass = new bool[count];
        Array.Fill(starts, 99L);
        starts[^1] = 37;
        since[^1] = -1;
        bypass[^1] = true;
        worker.RequestMonitoringGeneration(1, 99, starts, since, bypass);
        Assert.True(producer.TryReadMonitoringRequest(2, snapshot));
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        bool ok = true;
        for (int i = 2; i < 258; ++i)
        {
            since[0] = i;
            worker.RequestMonitoringGeneration(i, i + 100L, starts, since, bypass);
            ok &= !producer.TryReadMonitoringRequest(i * 2 - 1, snapshot)
                && producer.TryReadMonitoringRequest(i * 2, snapshot)
                && snapshot.FirstFrame == 37 && snapshot.Frontier == i + 100L
                && snapshot.Generation == i && snapshot.AudibleSince[0] == i
                && snapshot.AudibleSince[^1] == -1 && snapshot.Bypassed[^1] == 1;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(ok);
        Assert.Equal(0, allocated);
        Assert.False(producer.TryReadMonitoringRequest(2, snapshot));
        starts[^1] = 1_001;
        worker.RequestMonitoringGeneration(258, 1_000, starts, since, bypass);
        Assert.Throws<InvalidDataException>(() => producer.TryReadMonitoringRequest(516, snapshot));
    }

    [Fact]
    public void MonitoringPastExcludesSpeculativeAndMissedKeysEvenWhenHistoryRollsOver()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            var plan = CreateCachedPlan(new PeriodicEventProvider(), cacheHit: false);
            using var producer = MidiRenderEventStreamProducer.Create(plan, directory)!;
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            using var exchange = MidiRenderEventStreamControl.Open(producer.Descriptor.ControlMapName);
            reader.RequestThrough(10_000);
            void Check(long enabledSince, long generation, long producerStart)
            {
                Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted || reader.IsFaulted, 5000));
                Assert.False(reader.IsFaulted);
                var pub = exchange.ReadPublishedState();
                Assert.Equal(generation, pub.Generation);
                long[] expected = Enumerable.Range(0, 10).Select(i => i * 1_000L)
                    .Where(i => enabledSince >= 0 && i >= enabledSince).ToArray();
                Assert.Equal(expected.Count(i => i >= producerStart), pub.RecordCount);
                List<long> actual = [];
                while (reader.TryDequeue(out var item)) actual.Add(item.Scheduled.SampleFrame);
                Assert.Equal(expected, actual);
            }
            Check(0, 0, 0);
            long[] starts = new long[256];
            for (int i = 1; i <= 70; i++)
            {
                long cut = i * 100L;
                long since = i < 20 ? 0 : i < 30 ? -1 : 3_000;
                Array.Fill(starts, cut);
                starts[0] = 0;
                reader.SeekForMonitoring(cut, starts, [since], [true], reusePast: true);
                Check(since, i, i <= 64 ? cut : 0);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void PrivateReplayDrainsMultipleRingsWithoutPublishingTheFuturePrematurely()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int count = 530_003;
        string directory = CreateDirectory();
        try
        {
            var plan = CreateCachedPlan(new FutureRepeatedEventProvider(count, 500), cacheHit: false);
            using var producer = MidiRenderEventStreamProducer.Create(plan, directory)!;
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            reader.RequestThrough(10_000);
            for (int i = 0; i < 2; i++)
            {
                if (i == 1)
                {
                    long[] starts = new long[256];
                    Array.Fill(starts, 1_000L);
                    starts[0] = 100;
                    reader.SeekForMonitoring(1_000, starts, [0L], [true], reusePast: true);
                }
                Assert.True(SpinWait.SpinUntil(() => reader.SafeThroughFrame == 500, 5000));
                Assert.False(reader.IsCompleted);
                long deadline = Environment.TickCount64 + 15_000;
                int received = 0;
                while (!reader.IsCompleted || reader.TryPeek(out _))
                {
                    Assert.False(reader.IsFaulted);
                    Assert.True(Environment.TickCount64 < deadline);
                    while (reader.TryDequeue(out var item))
                    {
                        Assert.Equal(500, item.Scheduled.SampleFrame);
                        Assert.Equal(1 + received % 127, item.Scheduled.Message.Byte2);
                        received++;
                    }
                    Thread.Yield();
                }
                Assert.Equal(count, received);
            }
            Assert.Equal(count, producer.Snapshot.EmittedRecordCount);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(96_000)]
    [InlineData(96_001)]
    [InlineData(9_600_000)]
    public void DemandDoesNotSatisfyStartupAndShortRangesRequireTheTerminalCommit(long frames)
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = $"midora-prefix-{Guid.NewGuid():N}";
        using var control = MidiRenderEventStreamControl.Create(name);
        string path = Path.GetTempFileName();
        try
        {
            using var reader = new MidiRenderEventStreamReader(new(name, path));
            reader.RequestThrough(frames);
            Assert.False(reader.HasStartupPrefix(48_000, frames));
            long prefix = Math.Min(96_000, frames);
            control.Publish(0, prefix - 1, false, 0, 0);
            Assert.False(reader.HasStartupPrefix(48_000, frames));
            control.Publish(0, prefix, false, 0, 0);
            Assert.Equal(frames > 96_000, reader.HasStartupPrefix(48_000, frames));
            control.Publish(0, frames, true, 0, 0);
            Assert.True(reader.HasStartupPrefix(48_000, frames));
            control.PublishFault();
            Assert.Throws<InvalidDataException>(() => reader.HasStartupPrefix(48_000, frames));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(95999, true, 0)]
    [InlineData(96001, false, 0)]
    [InlineData(96000, true, 1)]
    public void StartupRejectsTruncatedWrongLengthAndReplacementPrefixes(long through, bool terminal, long generation)
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = $"midora-invalid-{Guid.NewGuid():N}";
        using var control = MidiRenderEventStreamControl.Create(name);
        string path = Path.GetTempFileName();
        try
        {
            control.Publish(0, through, terminal, generation, 0);
            using var reader = new MidiRenderEventStreamReader(new(name, path));
            Assert.Throws<InvalidDataException>(() => reader.HasStartupPrefix(48_000, 96_000));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void IncompletePublicationCanBeCancelledWithoutWaitingForTheWriter()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = $"midora-partial-{Guid.NewGuid():N}";
        using var control = MidiRenderEventStreamControl.Create(name);
        using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name);
        using var view = map.CreateViewAccessor();
        view.Write(48, 1L); // v6: unpaired sequence write
        Assert.False(control.TryReadPublishedState(out _));
        Assert.Throws<OperationCanceledException>(() => control.ReadPublishedState(new CancellationToken(true)));
        view.Write(48, 2L);
        Assert.True(control.TryReadPublishedState(out _));
    }

    [Fact]
    public async Task PendingPublicationCannotBlockMonitoringOrStop()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = $"midora-pending-{Guid.NewGuid():N}";
        using var control = MidiRenderEventStreamControl.Create(name, 1);
        using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name);
        using var view = map.CreateViewAccessor();
        string path = Path.GetTempFileName();
        try
        {
            using var reader = new MidiRenderEventStreamReader(new(name, path));
            control.Publish(0, 300, false, 0, 0);
            Assert.True(SpinWait.SpinUntil(() => reader.SafeThroughFrame == 300, 5000));
            view.Write(48, 3L); // Producer preempted in the middle of a publication.
            var seek = Task.Run(() => reader.SeekForMonitoring(
                200, new long[256], [0], [false], reusePast: true));
            try
            {
                await seek.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Equal(0, reader.SafeThroughFrame);
                Assert.False(reader.TryDequeue(out _));
                var request = new MonitoringEventRequest(1);
                Assert.True(control.TryReadMonitoringRequest(2, request));
                Assert.Equal(0, request.FirstFrame); // No proof -> request fresh data.
                Assert.Equal(1, request.Generation);
                Assert.Equal(200, request.Frontier);
                await Task.Run(reader.Dispose).WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally
            {
                view.Write(48, 4L);
                await seek;
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidLastSourceDoesNotChangeDemandOrPermanentlyBypassCachedOwners(bool cacheHit)
    {
        MidiRenderEventDemandState demand = new(CreateCachedPlan(new DemandAwarePeriodicProvider(), cacheHit));
        Assert.Throws<ArgumentException>(() => demand.ApplyMonitoringCommands(
            [MidiMonitoringCommand.DisableSource(0), MidiMonitoringCommand.DisableSource(1)]));
        Assert.False(demand.ApplyMonitoringCommands([MidiMonitoringCommand.EnableSource(0)]));
        Assert.Equal(!cacheHit, demand.Capture().MayDemandSource(0, 0, 10_000));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [Theory]
    [InlineData(0, SharedAudioWorkerControl.CommandCapacity + 1)]
    [InlineData(0, 1_053)]
    [InlineData(SharedAudioWorkerControl.CommandCapacity - 1, 2)]
    [InlineData(SharedAudioWorkerControl.CommandCapacity, 1)]
    public void FullControlRingRejectsWholeBatchBeforeChangingTheRollingEventGeneration(
        int queuedCount,
        int rejectedCount)
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            using SharedAudioWorkerControl control = SharedAudioWorkerControl.Create($"Midora-{Guid.NewGuid():N}");
            using SharedAudioWorkerControl worker = SharedAudioWorkerControl.Open(control.Name);
            DemandAwarePeriodicProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: true);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            MidiMonitoringCommand enable = MidiMonitoringCommand.EnableSource(0);
            MidiMonitoringCommand disable = MidiMonitoringCommand.DisableSource(0);
            Assert.True(control.TryEnqueueMonitoringCommands(Enumerable.Repeat(enable, queuedCount).ToArray()));
            Assert.False(control.TryEnqueueMonitoringCommands(
                Enumerable.Repeat(disable, rejectedCount).ToArray(), producer, rewindFrame: 2_000));
            for (int i = 0; i < queuedCount; i++)
            {
                Assert.True(worker.TryDequeue(out AudioWorkerControlCommand queued));
                Assert.Equal(enable, queued.MonitoringCommand);
            }
            Assert.False(worker.TryDequeue(out _));
            Assert.Throws<ArgumentException>(() => control.TryEnqueueMonitoringCommands(
                [disable, MidiMonitoringCommand.EnableSource(1)], producer, rewindFrame: 2_000));
            Assert.False(worker.TryDequeue(out _));
            foreach (byte controller in new byte[] { 91, 93 })
            {
                var forbidden = MidiMonitoringCommand.Send(0, MidiMessage.ControlChange(0, controller, 0));
                Assert.Equal("command", Assert.Throws<ArgumentException>(() =>
                    control.TryEnqueueMonitoringCommands([disable, forbidden], producer, rewindFrame: 2_000)).ParamName);
                Assert.False(worker.TryDequeue(out _));
            }

            // Reaffirming the original state must still be a no-op. A leaked
            // disable would force permanent synthesis on the following enable.
            Assert.True(control.TryEnqueueMonitoringCommands([enable], producer, rewindFrame: 2_000));
            Assert.True(worker.TryDequeue(out AudioWorkerControlCommand unchanged));
            Assert.Equal(enable, unchanged.MonitoringCommand);
            Assert.True(reader.IsCompleted);
            Assert.False(reader.TryPeek(out _));
            Assert.Equal(0, provider.DemandedQueryCount);

            Assert.True(control.TryEnqueueMonitoringCommands([disable, enable], producer, rewindFrame: 3_000));
            Assert.True(worker.TryDequeue(out AudioWorkerControlCommand first));
            Assert.True(worker.TryDequeue(out AudioWorkerControlCommand second));
            Assert.False(worker.TryDequeue(out _));
            Assert.Equal(disable, first.MonitoringCommand);
            Assert.Equal(enable, second.MonitoringCommand);
            reader.Seek(3_000);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));
            Assert.True(reader.TryDequeue(out ScheduledPortMidiMessage value));
            Assert.Equal(3_000L, value.Scheduled.SampleFrame);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RoundTripsChannelModeSystemExclusivePayload()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            MidiRenderPlan plan = CreateCachedPlan(
                new ChannelModeSystemExclusiveProvider(),
                cacheHit: false);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            ScheduledPortMidiMessage value = Assert.Single(ReadAll(reader));
            MidiChannelModeSystemExclusive systemExclusive = Assert.IsType<
                MidiChannelModeSystemExclusive>(value.Scheduled.ChannelModeSystemExclusive);
            Assert.Equal(MidiChannelModeSystemExclusiveKind.RolandGsPartMode, systemExclusive.Kind);
            Assert.Equal((byte)0x10, systemExclusive.DeviceId);
            Assert.Equal((byte)1, systemExclusive.ModeValue);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        static List<ScheduledPortMidiMessage> ReadAll(MidiRenderEventStreamReader reader)
        {
            List<ScheduledPortMidiMessage> result = [];
            while (reader.TryDequeue(out ScheduledPortMidiMessage value)) result.Add(value);
            return result;
        }
    }

    [Fact]
    public void ExactPcmHitSuppressesDemandAwareSourceBeforeIpc()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            DemandAwarePeriodicProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: true);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            Assert.True(reader.HasStartupPrefix(plan.SampleRate, plan.TotalFrameCount));
            Assert.False(reader.TryPeek(out _));
            Assert.Equal(0, producer.Snapshot.EmittedRecordCount);
            Assert.True(producer.Snapshot.FullySuppressedWindowCount > 0);
            Assert.True(producer.Snapshot.SuppressedSourceWindowCount > 0);
            Assert.True(provider.SuppressedQueryCount > 0);
            Assert.Equal(0, provider.DemandedQueryCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PcmMissProducesDemandAwareSourceEvents()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            DemandAwarePeriodicProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: false);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            int count = 0;
            while (reader.TryDequeue(out _)) count++;
            Assert.Equal(10, count);
            Assert.Equal(10, producer.Snapshot.EmittedRecordCount);
            Assert.Equal(0, producer.Snapshot.FullySuppressedWindowCount);
            Assert.True(provider.DemandedQueryCount > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MixedPcmHitAndMissProducesOnlyTheMissSource()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            DemandAwareMultiSourceProvider provider = new();
            MidiRenderPlan plan = CreateMixedCachedPlan(provider);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(1_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            List<int> sources = [];
            while (reader.TryDequeue(out ScheduledPortMidiMessage value))
            {
                sources.Add(value.Scheduled.SourceIndex);
            }
            Assert.NotEmpty(sources);
            Assert.All(sources, sourceIndex => Assert.Equal(1, sourceIndex));
            Assert.True(provider.SuppressedSourceCount > 0);
            Assert.True(provider.DemandedSourceCount > 0);
            Assert.Equal(0, producer.Snapshot.FullySuppressedWindowCount);
            Assert.True(producer.Snapshot.SuppressedSourceWindowCount > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MonitoringChangePermanentlyBypassesAnExactPcmOwnerForFutureWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            using BlockingDemandAwareProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: true);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            Assert.True(provider.FirstSuppressedQuery.Wait(TimeSpan.FromSeconds(5)));

            Task apply = Task.Run(() => producer.ApplyMonitoringCommands(
                [
                    MidiMonitoringCommand.DisableSource(0),
                    MidiMonitoringCommand.EnableSource(0)
                ],
                rewindFrame: 0));
            provider.Release();
            await apply.WaitAsync(TimeSpan.FromSeconds(5));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            int count = 0;
            while (reader.TryDequeue(out ScheduledPortMidiMessage value))
            {
                Assert.Equal(0, value.Scheduled.SourceIndex);
                count++;
            }
            Assert.True(count > 0);
            Assert.True(provider.DemandedQueryCount > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentMonitoringBatchesEachPublishOneDistinctGeneration()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            // The initial read cannot complete until all callers are ready.
            // Both batches change demand but end in the same state and at the
            // same frame, so the order of admission cannot affect the oracle.
            using BlockingDemandAwareProvider provider = new();
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(CreateCachedPlan(provider, cacheHit: true), directory));
            using var control = MidiRenderEventStreamControl.Open(producer.Descriptor.ControlMapName);
            using var started = new CountdownEvent(2);
            var timeout = TimeSpan.FromSeconds(5);
            Assert.True(provider.FirstSuppressedQuery.Wait(timeout));
            Assert.Equal(0, control.ReadPublishedState().Generation);
            control.RequestThrough(10_000);

            void Submit()
            {
                started.Signal();
                producer.ApplyMonitoringCommands(
                    [MidiMonitoringCommand.DisableSource(0), MidiMonitoringCommand.EnableSource(0)], 3_000);
            }

            Task first = Task.Factory.StartNew(Submit, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Task second = Task.Factory.StartNew(Submit, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            bool ready = started.Wait(timeout);
            provider.Release();
            await Task.WhenAll(first, second).WaitAsync(timeout);
            Assert.True(ready);
            Assert.True(SpinWait.SpinUntil(() => control.ReadPublishedState().IsCompleted, timeout));
            var published = control.ReadPublishedState();
            Assert.Equal(2, published.Generation);
            Assert.Equal(10_000, published.ThroughFrame);
            Assert.Equal(28, published.RecordCount);

            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted || reader.IsFaulted, timeout));
            Assert.False(reader.IsFaulted);
            for (long frame = 3_000; frame < 10_000; frame += 250)
            {
                Assert.True(reader.TryDequeue(out var item));
                Assert.Equal(frame, item.Scheduled.SampleFrame);
                Assert.Equal(0, item.Scheduled.SourceIndex);
            }
            Assert.False(reader.TryDequeue(out _));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WorkerSeekSupersedesPendingRequestsAndCommitsOnlyTheNewReaderPrefix()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            MidiRenderPlan plan = CreateCachedPlan(new PeriodicEventProvider(), cacheHit: false);
            using var producer = MidiRenderEventStreamProducer.Create(plan, directory)!;
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            using var exchange = MidiRenderEventStreamControl.Open(producer.Descriptor.ControlMapName);
            reader.RequestThrough(10_000);
            void Wait()
            {
                Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted || reader.IsFaulted, 5000));
                Assert.False(reader.IsFaulted);
                Assert.Equal(10_000, reader.SafeThroughFrame);
            }
            Wait();
            Assert.True(reader.TryPeek(out var first));
            Assert.Equal(0, first.Scheduled.SampleFrame);
            long[] starts = new long[256];
            for (int i = 0; i < 128; i++)
            {
                Array.Fill(starts, 6_000L);
                starts[0] = 1_000;
                reader.SeekForMonitoring(6_000, starts, [(i & 1) == 0 ? -1L : 3_000], [true]);
                if (i % 13 != 0 && i != 127) continue;
                Wait();
                Assert.Equal(i + 1, exchange.ReadPublishedState().Generation);
                List<long> frames = [];
                while (reader.TryDequeue(out var item)) frames.Add(item.Scheduled.SampleFrame);
                if ((i & 1) == 0) Assert.Empty(frames);
                else Assert.Equal([3_000L, 4_000, 5_000, 6_000, 7_000, 8_000, 9_000], frames);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void MonitoringAfterSuppressedPrefixRebuildsAReadableGenerationFromTheAudibleFrame()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            DemandAwarePeriodicProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: true);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));
            Assert.False(reader.TryPeek(out _));

            producer.ApplyMonitoringCommands(
            [
                MidiMonitoringCommand.DisableSource(0),
                MidiMonitoringCommand.EnableSource(0)
            ],
            rewindFrame: 3_000);
            reader.Seek(3_000);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            List<long> frames = [];
            while (reader.TryDequeue(out ScheduledPortMidiMessage value))
                frames.Add(value.Scheduled.SampleFrame);
            Assert.Equal(
                [3_000L, 4_000L, 5_000L, 6_000L, 7_000L, 8_000L, 9_000L],
                frames);
            Assert.True(provider.DemandedQueryCount > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MonitoringInterruptsADenseUnpublishedWindowBeforeEnumeratingItsEntireSuffix()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            using SlowlyEnumeratingDemandAwareProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: false);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            Assert.True(provider.EnumerationStarted.Wait(TimeSpan.FromSeconds(5)));

            long startedAt = Environment.TickCount64;
            producer.ApplyMonitoringCommands(
                [MidiMonitoringCommand.DisableSource(0)],
                rewindFrame: 0);

            Assert.True(Environment.TickCount64 - startedAt < 2_000);
            Assert.True(provider.EnumeratedRecordCount < 1_000);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ReaderSeekCannotMixOldPublishedCountsWithTheNewMonitoringGeneration()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            DemandAwarePeriodicProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: false);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);

            for (int iteration = 0; iteration < 200; iteration++)
            {
                bool enabled = (iteration & 1) != 0;
                producer.ApplyMonitoringCommands(
                    [enabled
                        ? MidiMonitoringCommand.EnableSource(0)
                        : MidiMonitoringCommand.DisableSource(0)],
                    rewindFrame: 0);
                reader.Seek(0);
                reader.RequestThrough(10_000);
                Assert.False(reader.IsFaulted);
            }

            Assert.True(SpinWait.SpinUntil(
                () => reader.IsCompleted || reader.IsFaulted,
                TimeSpan.FromSeconds(5)));
            Assert.False(reader.IsFaulted);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MonitoringSeekFiltersOlderRecordsPublishedAfterTheSeekSnapshot()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            using DelayedDemandAwarePeriodicProvider provider = new();
            MidiRenderPlan plan = CreateCachedPlan(provider, cacheHit: true);
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            producer.ApplyMonitoringCommands(
            [
                MidiMonitoringCommand.DisableSource(0),
                MidiMonitoringCommand.EnableSource(0)
            ],
            rewindFrame: 0);
            Assert.True(provider.DemandedQueryStarted.Wait(TimeSpan.FromSeconds(5)));

            reader.Seek(3_000);
            reader.RequestThrough(10_000);
            provider.ReleaseDemandedQuery();
            Assert.True(SpinWait.SpinUntil(
                () => reader.IsCompleted || reader.IsFaulted,
                TimeSpan.FromSeconds(5)));
            Assert.False(reader.IsFaulted);

            List<long> frames = [];
            while (reader.TryDequeue(out ScheduledPortMidiMessage value))
            {
                frames.Add(value.Scheduled.SampleFrame);
            }
            Assert.Equal(
                [3_000L, 4_000L, 5_000L, 6_000L, 7_000L, 8_000L, 9_000L],
                frames);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RollingStreamExposesPartialSafeFrontierWhenCommittedWindowExceedsRing()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int eventCount = 300_000;
        const long eventFrame = 100;
        string directory = Path.Combine(
            Path.GetTempPath(),
            "midora-midi-event-stream-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            MidiRenderPlan plan = new(
                1_000,
                1_000,
                [],
                sourceIds: [1],
                unitDescriptors: [new MidiRenderUnitDescriptor(0, 0)],
                eventPageProvider: new FutureRepeatedEventProvider(eventCount, eventFrame));
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(1_000);

            Assert.True(
                SpinWait.SpinUntil(
                    () => reader.SafeThroughFrame >= eventFrame || reader.IsFaulted,
                    TimeSpan.FromSeconds(5)),
                "The reader filled with future events without exposing a safe render frontier.");
            Assert.False(reader.IsFaulted);
            Assert.True(SpinWait.SpinUntil(() => reader.HasStartupPrefix(1000, 1000), TimeSpan.FromSeconds(5)));

            int received = 0;
            long deadline = Environment.TickCount64 + 15_000;
            while ((!reader.IsCompleted || reader.TryPeek(out _))
                && Environment.TickCount64 < deadline)
            {
                while (reader.TryDequeue(out ScheduledPortMidiMessage value))
                {
                    Assert.Equal(eventFrame, value.Scheduled.SampleFrame);
                    received++;
                }
                if (!reader.IsCompleted) Thread.Yield();
            }

            Assert.True(reader.IsCompleted);
            Assert.Equal(eventCount, received);
            Assert.Equal(1_000, reader.SafeThroughFrame);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(8_191)]
    [InlineData(8_192)]
    [InlineData(8_193)]
    [InlineData(16_383)]
    [InlineData(16_384)]
    [InlineData(16_385)]
    [InlineData(262_143)]
    [InlineData(262_144)]
    [InlineData(262_145)]
    [InlineData(300_000)]
    public void RollingStreamBackpressuresMoreThanOneRingAtTheSameFrameWithoutLoss(int eventCount)
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = Path.Combine(
            Path.GetTempPath(),
            "midora-midi-event-stream-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            MidiRenderPlan plan = new(
                48_000,
                48_000,
                [],
                sourceIds: [1],
                unitDescriptors: [new MidiRenderUnitDescriptor(0, 0)],
                eventPageProvider: new RepeatedEventProvider(eventCount));
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(48_000);

            int received = 0;
            long deadline = Environment.TickCount64 + 15_000;
            while ((!reader.IsCompleted || reader.TryPeek(out _))
                && Environment.TickCount64 < deadline)
            {
                while (reader.TryDequeue(out ScheduledPortMidiMessage value))
                {
                    Assert.Equal(0, value.Scheduled.SampleFrame);
                    Assert.Equal((byte)60, value.Scheduled.Message.Byte1);
                    received++;
                }
                if (!reader.IsCompleted) Thread.Yield();
            }

            Assert.False(reader.IsFaulted);
            Assert.True(reader.IsCompleted);
            Assert.Equal(eventCount, received);
            Assert.Equal(48_000, reader.SafeThroughFrame);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RollingStreamSeekFindsFirstEventAtOrAfterFrame()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = Path.Combine(
            Path.GetTempPath(),
            "midora-midi-event-stream-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            MidiRenderPlan plan = new(
                1_000,
                10_000,
                [],
                sourceIds: [1],
                unitDescriptors: [new MidiRenderUnitDescriptor(0, 0)],
                eventPageProvider: new PeriodicEventProvider());
            using MidiRenderEventStreamProducer producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, directory));
            using MidiRenderEventStreamReader reader = new(producer.Descriptor);
            reader.RequestThrough(10_000);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted, TimeSpan.FromSeconds(5)));

            reader.Seek(4_501);
            Assert.True(SpinWait.SpinUntil(() => reader.TryPeek(out _), TimeSpan.FromSeconds(5)));
            Assert.True(reader.TryDequeue(out ScheduledPortMidiMessage value));
            Assert.Equal(5_000, value.Scheduled.SampleFrame);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TerminalContinuationCanFillTwoRingsAndBeRewoundAtTheExclusiveEnd()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int count = 530_003;
        string directory = CreateDirectory();
        try
        {
            var plan = new MidiRenderPlan(48000, 1, [], sourceIds: [1],
                unitDescriptors: [new(0, 0)], eventPageProvider: new TerminalProvider(count));
            using var producer = MidiRenderEventStreamProducer.Create(plan, directory)!;
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass != 0)
                {
                    producer.ApplyMonitoringCommands(
                        [MidiMonitoringCommand.DisableSource(0), MidiMonitoringCommand.EnableSource(0)], 1);
                    reader.Seek(1);
                }
                reader.RequestThrough(1);
                if (pass == 0)
                    Assert.True(SpinWait.SpinUntil(() => reader.HasStartupPrefix(48000, 1), TimeSpan.FromSeconds(5)));
                long deadline = Environment.TickCount64 + 15_000;
                int received = 0;
                while (!reader.IsCompleted || reader.TryPeek(out _))
                {
                    Assert.False(reader.IsFaulted);
                    Assert.True(Environment.TickCount64 < deadline);
                    while (reader.TryDequeue(out var value))
                    {
                        Assert.True(value.IsTerminal);
                        Assert.Equal(1, value.Scheduled.SampleFrame);
                        Assert.Equal(1 + received % 4, value.Scheduled.EndingFragmentOrdinal);
                        Assert.Equal(received % 128, value.Scheduled.Message.Byte1);
                        received++;
                    }
                    Thread.Yield();
                }
                Assert.Equal(count, received);
                Assert.Equal(1, reader.SafeThroughFrame);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 0, 1)]
    [InlineData(true, 2, 1)]
    [InlineData(true, 1, -1)]
    public void ACorruptTerminalSuffixCannotPublishCompletion(bool terminal, int frame, int ordinal)
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = CreateDirectory();
        try
        {
            var plan = new MidiRenderPlan(48000, 1, [], sourceIds: [1],
                unitDescriptors: [new(0, 0)], eventPageProvider: new TerminalProvider(1, terminal, frame, ordinal));
            using var producer = MidiRenderEventStreamProducer.Create(plan, directory)!;
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            reader.RequestThrough(1);
            Assert.True(SpinWait.SpinUntil(() => reader.IsFaulted || reader.IsCompleted, 5000));
            Assert.True(reader.IsFaulted);
            Assert.False(reader.IsCompleted);
            Assert.False(reader.TryPeek(out _));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class TerminalProvider(int count, bool terminal = true, int frame = 1, int ordinal = 1)
        : IMidiRenderEventPageProvider, IMidiRenderTerminalEventProvider
    {
        public IEnumerable<ScheduledPortMidiMessage> Query(long startFrame, long endFrame,
            CancellationToken cancellationToken = default) => [];

        public IEnumerable<ScheduledPortMidiMessage> QueryTerminal(
            MidiRenderEventDemandSnapshot? demand = null, CancellationToken cancellationToken = default)
        {
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new(0, new(frame, MidiMessage.NoteOff(0, (byte)(i % 128), 0), 0)
                    { EndingFragmentOrdinal = ordinal + i % 4 }) { IsTerminal = terminal };
            }
        }
    }

    private sealed class RepeatedEventProvider(int eventCount) : IMidiRenderEventPageProvider
    {
        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default)
        {
            if (startFrame != 0 || endFrame <= 0) yield break;
            for (int index = 0; index < eventCount; index++)
            {
                if ((index & 0xfff) == 0) cancellationToken.ThrowIfCancellationRequested();
                yield return new(0, new(
                    0,
                    MidiMessage.NoteOn(0, 60, checked((byte)(1 + index % 127))),
                    0));
            }
        }
    }

    private sealed class FutureRepeatedEventProvider(
        int eventCount,
        long eventFrame) : IMidiRenderEventPageProvider
    {
        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default)
        {
            if (eventFrame < startFrame || eventFrame >= endFrame) yield break;
            for (int index = 0; index < eventCount; index++)
            {
                if ((index & 0xfff) == 0) cancellationToken.ThrowIfCancellationRequested();
                yield return new(0, new(
                    eventFrame,
                    MidiMessage.NoteOn(0, 60, checked((byte)(1 + index % 127))),
                    0));
            }
        }
    }

    private sealed class PeriodicEventProvider : IMidiRenderEventPageProvider
    {
        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default)
        {
            long first = checked(((startFrame + 999) / 1_000) * 1_000);
            for (long frame = first; frame < endFrame; frame += 1_000)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new(0, new(frame, MidiMessage.NoteOn(0, 60, 100), 0));
            }
        }
    }

    private static string CreateDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "midora-midi-event-stream-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static MidiRenderPlan CreateCachedPlan(
        IMidiRenderEventPageProvider provider,
        bool cacheHit)
    {
        string fingerprint = new('a', 64);
        string cacheKey = new('b', 64);
        return new(
            1_000,
            10_000,
            [],
            sourceIds: [1],
            segments:
            [
                new MidiSegmentRenderPlan(
                    1,
                    2,
                    0,
                    0,
                    10_000,
                    fingerprint,
                    cacheKey,
                    cacheHit ? -2 : 0,
                    cacheHit)
            ],
            unitDescriptors: [new MidiRenderUnitDescriptor(0, 0)],
            eventPageProvider: provider,
            cacheSourceBindings: [new MidiRenderCacheSourceBinding(0, 0)]);
    }

    private static MidiRenderPlan CreateMixedCachedPlan(
        IMidiRenderEventPageProvider provider)
    {
        string fingerprint = new('a', 64);
        return new(
            1_000,
            1_000,
            [],
            sourceIds: [1, 2],
            segments:
            [
                new MidiSegmentRenderPlan(
                    1,
                    2,
                    0,
                    0,
                    1_000,
                    fingerprint,
                    new string('b', 64),
                    -2,
                    pcmCacheHit: true),
                new MidiSegmentRenderPlan(
                    3,
                    4,
                    1,
                    0,
                    1_000,
                    fingerprint,
                    new string('c', 64),
                    0,
                    pcmCacheHit: false)
            ],
            unitDescriptors:
            [
                new MidiRenderUnitDescriptor(0, 0),
                new MidiRenderUnitDescriptor(0, 1)
            ],
            eventPageProvider: provider,
            cacheSourceBindings:
            [
                new MidiRenderCacheSourceBinding(0, 0),
                new MidiRenderCacheSourceBinding(1, 1)
            ]);
    }

    private sealed class DemandAwarePeriodicProvider : IMidiRenderEventDemandAwarePageProvider
    {
        public int DemandedQueryCount { get; private set; }
        public int SuppressedQueryCount { get; private set; }

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The rolling producer must use the demand-aware overload.");

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            MidiRenderEventDemandSnapshot demand,
            CancellationToken cancellationToken = default)
        {
            if (!demand.MayDemandSource(0, startFrame, endFrame))
            {
                SuppressedQueryCount++;
                yield break;
            }
            DemandedQueryCount++;
            long first = checked(((startFrame + 999) / 1_000) * 1_000);
            for (long frame = first; frame < endFrame; frame += 1_000)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (demand.IsSourceDemanded(0, frame))
                {
                    yield return new(
                        0,
                        new(frame, MidiMessage.NoteOn(0, 60, 100), 0));
                }
            }
        }
    }

    private sealed class ChannelModeSystemExclusiveProvider : IMidiRenderEventPageProvider
    {
        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default)
        {
            const long frame = 100;
            if (startFrame <= frame && endFrame > frame)
            {
                yield return new(
                    0,
                    ScheduledMidiMessage.CreateChannelModeSystemExclusive(
                        frame,
                        0,
                        new(
                            MidiChannelModeSystemExclusiveKind.RolandGsPartMode,
                            0,
                            0x10,
                            1),
                        0));
            }
        }
    }

    private sealed class DemandAwareMultiSourceProvider : IMidiRenderEventDemandAwarePageProvider
    {
        private int _suppressedSourceCount;
        private int _demandedSourceCount;

        public int SuppressedSourceCount => Volatile.Read(ref _suppressedSourceCount);
        public int DemandedSourceCount => Volatile.Read(ref _demandedSourceCount);

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The rolling producer must use the demand-aware overload.");

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            MidiRenderEventDemandSnapshot demand,
            CancellationToken cancellationToken = default)
        {
            for (int sourceIndex = 0; sourceIndex < 2; sourceIndex++)
            {
                if (!demand.MayDemandSource(sourceIndex, startFrame, endFrame))
                {
                    Interlocked.Increment(ref _suppressedSourceCount);
                    continue;
                }
                Interlocked.Increment(ref _demandedSourceCount);
                cancellationToken.ThrowIfCancellationRequested();
                yield return new(
                    0,
                    new(
                        startFrame,
                        MidiMessage.NoteOn(
                            checked((byte)sourceIndex),
                            checked((byte)(60 + sourceIndex)),
                            100),
                        sourceIndex));
            }
        }
    }

    private sealed class BlockingDemandAwareProvider :
        IMidiRenderEventDemandAwarePageProvider,
        IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private int _firstQuery = 1;
        private int _demandedQueryCount;

        public ManualResetEventSlim FirstSuppressedQuery { get; } = new(false);
        public int DemandedQueryCount => Volatile.Read(ref _demandedQueryCount);

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The rolling producer must use the demand-aware overload.");

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            MidiRenderEventDemandSnapshot demand,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _firstQuery, 0) != 0)
            {
                Assert.False(demand.MayDemandSource(0, startFrame, endFrame));
                FirstSuppressedQuery.Set();
                _release.Wait(cancellationToken);
                yield break;
            }
            if (!demand.MayDemandSource(0, startFrame, endFrame))
            {
                yield break;
            }
            Interlocked.Increment(ref _demandedQueryCount);
            yield return new(
                0,
                new(startFrame, MidiMessage.NoteOn(0, 60, 100), 0));
        }

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
            FirstSuppressedQuery.Dispose();
        }
    }

    private sealed class SlowlyEnumeratingDemandAwareProvider :
        IMidiRenderEventDemandAwarePageProvider,
        IDisposable
    {
        private int _enumeratedRecordCount;

        public ManualResetEventSlim EnumerationStarted { get; } = new(false);
        public int EnumeratedRecordCount => Volatile.Read(ref _enumeratedRecordCount);

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The rolling producer must use the demand-aware overload.");

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            MidiRenderEventDemandSnapshot demand,
            CancellationToken cancellationToken = default)
        {
            if (!demand.MayDemandSource(0, startFrame, endFrame)) yield break;
            EnumerationStarted.Set();
            for (int index = 0; index < 1_000_000; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (index != 0) Thread.Sleep(1);
                Interlocked.Increment(ref _enumeratedRecordCount);
                yield return new(
                    0,
                    new(startFrame, MidiMessage.NoteOn(0, 60, 100), 0));
            }
        }

        public void Dispose() => EnumerationStarted.Dispose();
    }

    private sealed class DelayedDemandAwarePeriodicProvider :
        IMidiRenderEventDemandAwarePageProvider,
        IDisposable
    {
        private readonly ManualResetEventSlim _releaseDemandedQuery = new(false);

        public ManualResetEventSlim DemandedQueryStarted { get; } = new(false);

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The rolling producer must use the demand-aware overload.");

        public IEnumerable<ScheduledPortMidiMessage> Query(
            long startFrame,
            long endFrame,
            MidiRenderEventDemandSnapshot demand,
            CancellationToken cancellationToken = default)
        {
            if (!demand.MayDemandSource(0, startFrame, endFrame)) yield break;
            DemandedQueryStarted.Set();
            _releaseDemandedQuery.Wait(cancellationToken);
            long first = checked(((startFrame + 999) / 1_000) * 1_000);
            for (long frame = first; frame < endFrame; frame += 1_000)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (demand.IsSourceDemanded(0, frame))
                {
                    yield return new(
                        0,
                        new(frame, MidiMessage.NoteOn(0, 60, 100), 0));
                }
            }
        }

        public void ReleaseDemandedQuery() => _releaseDemandedQuery.Set();

        public void Dispose()
        {
            _releaseDemandedQuery.Set();
            _releaseDemandedQuery.Dispose();
            DemandedQueryStarted.Dispose();
        }
    }
}
