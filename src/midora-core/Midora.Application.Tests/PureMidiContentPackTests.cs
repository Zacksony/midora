using System.Buffers.Binary;
using System.Collections.Immutable;
using Midora.Domain;

namespace Midora.Application.Tests;

public sealed class PureMidiContentPackTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void EncoderSchedulerRemainsOpenUntilAllPendingResultsAreObserved(
        bool disposeWithoutComplete, bool faultEncoder, bool cancel)
    {
        string directory = System.IO.Path.Combine(
            AppContext.BaseDirectory, ".tmp", "encoder-lifecycle-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "lifecycle.mpk");
        using CancellationTokenSource cancellation = new();
        using ManualResetEventSlim releaseEncoder = new(false);
        using MidoraProject project = new(192);
        MidiSegment segment = new(project);
        int waitCount = 0;
        bool completedBeforeWait = false;
        PureMidiContentPackWriter writer = new(
            path, cancellation.Token, encoderConcurrency: 1,
            encodeBufferBudget: 64L * 1024 * 1024,
            encodePageTestHook: () =>
            {
                if (!releaseEncoder.Wait(TimeSpan.FromSeconds(20)))
                    throw new TimeoutException("The test did not enter the pending-page drain.");
                if (faultEncoder) throw new IOException("Injected encoder fault.");
            },
            beforePageWaitTestHook: schedulingCompleted =>
            {
                waitCount++;
                completedBeforeWait |= schedulingCompleted;
                // Force task completion to race with the ensuing synchronous
                // wait, without depending on machine timing to check ordering.
                releaseEncoder.Set();
            });
        try
        {
            int notes = disposeWithoutComplete
                ? PureMidiContentPackWriter.MaximumEndpointPageRecordCount + 1
                : 1;
            for (int index = 0; index < notes; index++)
            {
                writer.AddNote(segment.Id, new(
                    project.AllocateStableId(), index, 12, index % 128,
                    100, 0, index * 2L, index * 2L + 1));
            }
            if (cancel) cancellation.Cancel();
            if (disposeWithoutComplete)
            {
                if (faultEncoder)
                {
                    InvalidDataException failure = Assert.Throws<InvalidDataException>(writer.Dispose);
                    Assert.IsType<IOException>(failure.InnerException);
                }
                else writer.Dispose();
                Assert.False(File.Exists(path));
            }
            else
            {
                using PureMidiContentPack pack = writer.Complete();
                Assert.Equal(1, pack.GetSegmentSource(segment.Id).NoteCount);
                writer.Dispose();
                Assert.True(File.Exists(path));
            }
            Assert.True(waitCount > 0);
            Assert.False(completedBeforeWait);
        }
        finally
        {
            releaseEncoder.Set();
            writer.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void UnsortedEventClocksKeepSelectorsOrdinalsAndWarmHitsAcrossPages()
    {
        using var project = new MidoraProject(480);
        var segment = new MidiSegment(project);
        string directory = Path.Combine(AppContext.BaseDirectory, ".tmp");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"event-start-{Guid.NewGuid():N}.mpk");
        try
        {
            using var writer = new PureMidiContentPackWriter(path);
            const int page = PureMidiContentPackWriter.MaximumPageRecordCount;
            const DirectMidiChannelEventKind cc = DirectMidiChannelEventKind.ControlChange;
            const DirectMidiChannelEventKind pc = DirectMidiChannelEventKind.ProgramChange;
            List<(int, MidoraId)> expected = [];
            for (int i = 0; i < page + 103; i++)
            {
                var id = project.AllocateStableId();
                int tick = i % 8;
                bool program = i % 11 == 0;
                int key = 71 + i % 3;
                writer.AddChannelEvent(segment.Id, new(id, tick, program ? pc : cc, key, program ? 0 : 80, i));
                if (program ? tick == 5 : tick == 2 && key != 72 || tick == 0 && key == 73)
                    expected.Add((i, id));
            }
            using var pack = writer.Complete();
            var source = pack.GetSegmentSource(segment.Id);
            var keys = new HashSet<DirectMidiEventStartKey>
            {
                new(2, cc, 71), new(2, cc, 77), new(5, pc, 0), new(0, cc, 73),
                new(2, cc, 73), new(long.MaxValue, cc, 71)
            };
            Assert.Equal(expected, source.QueryChannelEventsAtStarts(keys).Select(v => (v.Index, v.Value.Id)));
            Assert.Empty(source.QueryChannelEventsAtStarts(new HashSet<DirectMidiEventStartKey>()));
            _ = source.GetChannelEvent(page);
            long hits = pack.PageCacheHitCount;
            long start = GC.GetAllocatedBytesForCurrentThread();
            int sum = 0;
            for (int i = 0; i < 32768; i++) sum += source.GetChannelEvent(page + i % 32).Data1;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(sum > 0);
            Assert.Equal(hits + 32768, pack.PageCacheHitCount);
            Assert.True(allocated < 32768, $"Warm page access allocated {allocated} bytes.");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void UnsortedStartKeysFindEveryUnisonAcrossEndpointPagesExactlyOnce()
    {
        var path = Path.Combine(AppContext.BaseDirectory, ".tmp", $"start-order-{Guid.NewGuid():N}.mpk");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using var project = new MidoraProject(192);
            MidiSegment segment = new(project);
            using var writer = new PureMidiContentPackWriter(path);
            const int size = PureMidiContentPackWriter.MaximumEndpointPageRecordCount;
            List<MidoraId> wanted = [];
            for (int i = 0; i < size * 2 + 7; i++)
            {
                long tick = i % 3 == 0 ? 0 : i % 3 == 1 ? 71 : 207;
                int key = i % 7;
                var id = project.AllocateStableId();
                if ((tick == 71 && (key == 1 || key == 4)) || (tick == 0 && key == 2)) wanted.Add(id);
                writer.AddNote(segment.Id, new(id, tick, 12, key, 100, 40, i, i));
            }
            using var pack = writer.Complete();
            var source = pack.GetSegmentSource(segment.Id);
            HashSet<DirectMidiNoteStartKey> keys = [new(71, 1), new(207, 127), new(0, 2),
                new(71, 4), new(71, 12), new(0, 10), new(long.MaxValue, 5)];
            Assert.Equal(wanted, source.QueryNotesAtStarts(keys).Select(m => m.Value.Id).Order());
            Assert.Empty(source.QueryNotesAtStarts(new HashSet<DirectMidiNoteStartKey>()));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NoteOrdinalExclusionsRemainExactAcrossEndpointPageRuns()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "ordinal-exclusions.mpk");
        try
        {
            using MidoraProject project = new(192);
            MidiSegment segment = new(project);
            const int sourcePageSize = PureMidiContentPackWriter.MaximumPageRecordCount;
            const int endpointPageSize = PureMidiContentPackWriter.MaximumEndpointPageRecordCount;
            DirectMidiNoteValue[] notes = new DirectMidiNoteValue[sourcePageSize + 1];
            using (PureMidiContentPackWriter writer = new(path))
            {
                for (int ordinal = 0; ordinal < notes.Length; ordinal++)
                {
                    // Keep the excluded source page and the remaining Note in
                    // disjoint overview columns, while reversing tick order inside
                    // each endpoint page. Endpoint serialization sorts each page,
                    // so local endpoint indices no longer equal source ordinals even
                    // though each page still owns one contiguous ordinal run.
                    int withinEndpointPage = ordinal % endpointPageSize;
                    long startTick = ordinal < sourcePageSize
                        ? 150_000L + endpointPageSize - withinEndpointPage
                        : 10_000L;
                    DirectMidiNoteValue note = new(
                        project.AllocateStableId(),
                        startTick,
                        24,
                        ordinal % 128,
                        100,
                        0,
                        ordinal * 2L,
                        ordinal * 2L + 1);
                    notes[ordinal] = note;
                    writer.AddNote(segment.Id, note);
                }

                using PureMidiContentPack pack = writer.Complete();
                IPureMidiSegmentContentSource source = pack.GetSegmentSource(segment.Id);
                IPureMidiContentOverviewSource overview =
                    Assert.IsAssignableFrom<IPureMidiContentOverviewSource>(source);
                IPureMidiNoteExclusionAwareSource exclusionAware =
                    Assert.IsAssignableFrom<IPureMidiNoteExclusionAwareSource>(source);
                ImmutableDictionary<MidoraId, int> excluded = notes[..sourcePageSize]
                    .ToImmutableDictionary(static note => note.Id, static _ => 0);
                Dictionary<MidoraId, int> ordinals = notes[..sourcePageSize]
                    .Select((note, ordinal) => (note.Id, ordinal))
                    .ToDictionary(static value => value.Id, static value => value.ordinal);
                PureMidiSourceExclusionSet<int> exclusions = new(
                    ImmutableHashSet<MidoraId>.Empty,
                    excluded,
                    ordinals);

                byte[] columns = new byte[20];
                Assert.True(overview.TryAccumulateNoteStartColumns(
                    200_000,
                    columns,
                    exclusions));
                Assert.Equal(0, pack.PageCacheMissCount);
                Assert.Contains((byte)1, columns[..3]);
                Assert.DoesNotContain((byte)1, columns[14..]);

                DirectMidiNoteValue[] remaining = exclusionAware.QueryNotesExcluding(
                        0,
                        200_000,
                        0,
                        127,
                        exclusions)
                    .ToArray();
                Assert.Single(remaining);
                Assert.Equal(
                    notes[sourcePageSize..].Select(static note => note.Id).Order(),
                    remaining.Select(static note => note.Id).Order());
                Assert.Equal(1, pack.PageCacheMissCount);

                // An unresolved exclusion ordinal must disable page-level skipping,
                // then fall back to exact stable-ID filtering rather than leaking it.
                Dictionary<MidoraId, int> incompleteOrdinals = new(ordinals);
                incompleteOrdinals.Remove(notes[123].Id);
                PureMidiSourceExclusionSet<int> incomplete = new(
                    ImmutableHashSet<MidoraId>.Empty,
                    excluded,
                    incompleteOrdinals);
                Assert.True(incomplete.HasUnknownOrdinals);
                Assert.False(incomplete.ContainsAllOrdinals(0, sourcePageSize));
                Assert.Equal(
                    notes[sourcePageSize..].Select(static note => note.Id).Order(),
                    exclusionAware.QueryNotesExcluding(
                            0,
                            200_000,
                            0,
                            127,
                            incomplete)
                        .Select(static note => note.Id)
                        .Order());
                Assert.Equal(2, pack.PageCacheMissCount);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BackgroundEncoderFaultIsObservedAndDeletesTheUnpublishedPack()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "faulted.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            PureMidiContentPackWriter writer = new(
                path,
                CancellationToken.None,
                encoderConcurrency: 1,
                encodeBufferBudget: 64L * 1024 * 1024,
                encodePageTestHook: static () =>
                    throw new IOException("Injected background encoder failure."));
            for (int index = 0; index < 16_385; index++)
            {
                writer.AddNote(segment.Id, new(
                    project.AllocateStableId(),
                    index,
                    12,
                    index % 128,
                    100,
                    0,
                    index * 2L,
                    index * 2L + 1));
            }

            InvalidDataException failure = Assert.Throws<InvalidDataException>(writer.Dispose);
            Assert.IsType<IOException>(failure.InnerException);
            writer.Dispose();
        }
        finally
        {
            Assert.False(File.Exists(path));
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BoundedParallelEncodingIsByteDeterministicAcrossConcurrencyLevels()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string serialPath = System.IO.Path.Combine(directory, "serial.mpk");
        string parallelPath = System.IO.Path.Combine(directory, "parallel.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            DirectMidiNoteValue[] notes = Enumerable.Range(0, 100_000)
                .Select(index => new DirectMidiNoteValue(
                    project.AllocateStableId(),
                    index * 3L,
                    48 + index % 97,
                    index % 128,
                    1 + index % 127,
                    index % 128,
                    index * 2L,
                    index * 2L + 1))
                .ToArray();

            Write(serialPath, encoderConcurrency: 1);
            Write(parallelPath, encoderConcurrency: 4);

            Assert.Equal(File.ReadAllBytes(serialPath), File.ReadAllBytes(parallelPath));

            void Write(string path, int encoderConcurrency)
            {
                using PureMidiContentPackWriter writer = new(
                    path,
                    CancellationToken.None,
                    encoderConcurrency,
                    64L * 1024 * 1024);
                foreach (DirectMidiNoteValue note in notes) writer.AddNote(segment.Id, note);
                using PureMidiContentPack completed = writer.Complete();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CancelledParallelEncodingDeletesTheUnpublishedPack()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "cancelled.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            using CancellationTokenSource cancellation = new();
            using PureMidiContentPackWriter writer = new(path, cancellation.Token);
            for (int index = 0; index < 70_000; index++)
            {
                writer.AddNote(segment.Id, new(
                    project.AllocateStableId(),
                    index,
                    12,
                    index % 128,
                    100,
                    0,
                    index * 2L,
                    index * 2L + 1));
            }
            cancellation.Cancel();

            Assert.ThrowsAny<OperationCanceledException>(() => writer.Complete());
        }
        finally
        {
            Assert.False(File.Exists(path));
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PlaybackEndpointPagesAreGloballyOrderedAcrossLocalPageRuns()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "endpoints.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            const int noteCount = 20_000;
            using (PureMidiContentPackWriter writer = new(path))
            {
                for (int index = noteCount - 1; index >= 0; index--)
                {
                    writer.AddNote(segment.Id, new(
                        project.AllocateStableId(),
                        index,
                        100 + index % 7,
                        index % 128,
                        100,
                        0,
                        index * 2L,
                        index * 2L + 1));
                }
                writer.AddChannelEvent(segment.Id, new(
                    project.AllocateStableId(),
                    20,
                    DirectMidiChannelEventKind.ControlChange,
                    11,
                    80,
                    2));
                writer.AddChannelEvent(segment.Id, new(
                    project.AllocateStableId(),
                    10,
                    DirectMidiChannelEventKind.ProgramChange,
                    4,
                    0,
                    1));
                using PureMidiContentPack pack = writer.Complete();
                // One 20,000-record source Note page, two pages per Note endpoint
                // index, and one source/endpoint page for Channel events.
                Assert.Equal(7, pack.PageCount);
                IPureMidiPlaybackEndpointSource endpoints =
                    Assert.IsAssignableFrom<IPureMidiPlaybackEndpointSource>(
                        pack.GetSegmentSource(segment.Id));

                DirectMidiNoteValue[] active = endpoints
                    .QueryActiveNotes(15_050)
                    .ToArray();
                Assert.NotEmpty(active);
                Assert.All(
                    active,
                    value => Assert.True(
                        value.StartTick < 15_050
                        && value.StartTick + value.LengthTicks > 15_050));
                Assert.Equal(1, pack.PageCacheMissCount);

                DirectMidiNoteValue[] starts = endpoints
                    .QueryNoteStarts(15_000, 15_100)
                    .ToArray();
                Assert.Equal(100, starts.Length);
                Assert.Equal(
                    Enumerable.Range(15_000, 100).Select(value => (long)value),
                    starts.Select(value => value.StartTick));

                DirectMidiNoteValue[] ends = endpoints
                    .QueryNoteEnds(15_100, 15_220)
                    .ToArray();
                Assert.NotEmpty(ends);
                Assert.True(ends
                    .Select(value => value.StartTick + value.LengthTicks)
                    .SequenceEqual(ends
                        .Select(value => value.StartTick + value.LengthTicks)
                        .Order()));
                Assert.Equal(
                    [10L, 20L],
                    endpoints.QueryOrderedChannelEvents(0, 30)
                        .Select(value => value.Tick)
                        .ToArray());
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PreviousDevelopmentPackVersionIsRejected()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "old-version.mpk");
        try
        {
            using (PureMidiContentPackWriter writer = new(path))
            {
                using PureMidiContentPack completed = writer.Complete();
            }
            byte[] bytes = File.ReadAllBytes(path);
            bytes[6] = (byte)'2';
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 2);
            File.WriteAllBytes(path, bytes);

            Assert.Throws<InvalidDataException>(() => PureMidiContentPack.Open(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RoundTrip_QueryAndCopyOnWriteRemainBoundedByPages()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "track.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project)
            {
                ProjectStartTick = 0,
                LengthTicks = 2_000,
                ContentOffsetTick = 0
            };
            MidiChannelRoot root = new(project)
            {
                Name = "Root",
                RoutingMode = MidiChannelRootRoutingMode.Auto,
                ChannelMode = MidiChannelMode.Melodic
            };
            PureMidiTrack track = new(project)
            {
                Name = "Track",
                MidiChannelRootId = root.Id
            };
            track.Segments.Add(segment);
            project.MidiChannelRoots.Add(root);
            project.PureMidiTracks.Add(track);
            project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
            MidoraId firstNoteId = project.AllocateStableId();
            MidoraId secondNoteId = project.AllocateStableId();
            MidoraId channelEventId = project.AllocateStableId();
            MidoraId opaqueEventId = project.AllocateStableId();
            using (PureMidiContentPackWriter writer = new(path))
            {
                writer.AddNote(segment.Id, new(
                    firstNoteId, 10, 100, 60, 100, 12, 1, 2));
                writer.AddNote(segment.Id, new(
                    secondNoteId, 1_000, 100, 72, 90, 0, 3, 4));
                writer.AddChannelEvent(segment.Id, new(
                    channelEventId, 20, DirectMidiChannelEventKind.ControlChange, 11, 127, 5));
                writer.AddOpaqueEvent(segment.Id, new(
                    opaqueEventId, 30, OpaqueMidiEventKind.Meta, 6, new byte[] { 1, 2, 3 }, 6));
                using PureMidiContentPack pack = writer.Complete();
                IPureMidiSegmentContentSource contentSource = pack.GetSegmentSource(segment.Id);
                Assert.Equal(
                    1_100,
                    Assert.IsAssignableFrom<IPureMidiContentBoundsSource>(contentSource)
                        .MaximumNoteEndTick);
                IPureMidiContentOverviewSource overviewSource =
                    Assert.IsAssignableFrom<IPureMidiContentOverviewSource>(contentSource);
                long missesBeforeOverview = pack.PageCacheMissCount;
                Assert.Equal(
                    [(10L, 1_000L, 2)],
                    overviewSource.GetNoteRangeSummaries()
                        .Select(value => (value.MinimumTick, value.MaximumTick, value.RecordCount)));
                Assert.Equal(
                    [(20L, 20L, 1)],
                    overviewSource.GetChannelEventRangeSummaries()
                        .Select(value => (value.MinimumTick, value.MaximumTick, value.RecordCount)));
                Assert.Equal(
                    [(30L, 30L, 1)],
                    overviewSource.GetOpaqueEventRangeSummaries()
                        .Select(value => (value.MinimumTick, value.MaximumTick, value.RecordCount)));
                Assert.Equal(missesBeforeOverview, pack.PageCacheMissCount);
                IPureMidiContentRangeFingerprintSource rangeFingerprints =
                    Assert.IsAssignableFrom<IPureMidiContentRangeFingerprintSource>(contentSource);
                long missesBeforeFingerprints = pack.PageCacheMissCount;
                _ = rangeFingerprints.GetNoteRangeFingerprint(0, 200, 0, 127);
                _ = rangeFingerprints.GetChannelEventRangeFingerprint(0, 200);
                _ = rangeFingerprints.GetOpaqueEventRangeFingerprint(0, 200);
                Assert.Equal(missesBeforeFingerprints, pack.PageCacheMissCount);
                segment.AttachPagedContent(contentSource);

                Assert.Equal(2, segment.Notes.Count);
                Assert.Equal(firstNoteId, segment.Notes[0].Id);
                Assert.Equal(secondNoteId, Assert.Single(segment.Notes.Query(900, 1_200)).Id);
                Assert.Equal(channelEventId, Assert.Single(segment.ChannelEvents.Query(0, 100)).Id);
                Assert.Equal([1, 2, 3], Assert.Single(segment.OpaqueEvents.Query(0, 100)).Payload);

                DirectMidiNote changed = segment.Notes[0];
                changed.Key = 65;
                Assert.Equal(65, segment.Notes[0].Key);
                Assert.Equal(65, Assert.Single(segment.Notes.Query(0, 200)).Key);

                Assert.InRange(pack.DecodedCacheByteCount, 1, pack.DecodedCacheByteLimit);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExactOverviewColumnsNeverInferOccupancyAcrossPageRanges()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "overview.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            MidoraId firstNoteId = project.AllocateStableId();
            using PureMidiContentPackWriter writer = new(path);
            writer.AddNote(segment.Id, new(
                firstNoteId, 100, 20, 60, 100, 0, 0, 1));
            writer.AddNote(segment.Id, new(
                project.AllocateStableId(), 800, 20, 64, 100, 0, 2, 3));
            writer.AddChannelEvent(segment.Id, new(
                project.AllocateStableId(), 200,
                DirectMidiChannelEventKind.ControlChange, 1, 64, 4));
            writer.AddChannelEvent(segment.Id, new(
                project.AllocateStableId(), 300,
                DirectMidiChannelEventKind.NoteOn, 67, 100, 5));
            writer.AddChannelEvent(segment.Id, new(
                project.AllocateStableId(), 400,
                DirectMidiChannelEventKind.NoteOff, 67, 0, 6));
            writer.AddChannelEvent(segment.Id, new(
                project.AllocateStableId(), 700,
                DirectMidiChannelEventKind.ProgramChange, 4, 0, 7));
            writer.AddOpaqueEvent(segment.Id, new(
                project.AllocateStableId(), 500,
                OpaqueMidiEventKind.Meta, 6, new byte[] { 1 }, 8));
            writer.AddOpaqueEvent(segment.Id, new(
                project.AllocateStableId(), 900,
                OpaqueMidiEventKind.SystemExclusive, 0, new byte[] { 0x7d }, 9));

            using PureMidiContentPack pack = writer.Complete();
            IPureMidiContentOverviewSource source =
                Assert.IsAssignableFrom<IPureMidiContentOverviewSource>(
                    pack.GetSegmentSource(segment.Id));
            byte[] notes = new byte[10];
            byte[] events = new byte[10];

            Assert.True(source.TryAccumulateNoteStartColumns(
                1_000,
                notes,
                excludedIds: null));
            Assert.True(source.TryAccumulateChannelEventColumns(
                1_000,
                notes,
                events,
                excludedIds: null));
            Assert.True(source.TryAccumulateOpaqueEventColumns(
                1_000,
                events,
                excludedIds: null));

            Assert.Equal([1, 3, 8], Occupied(notes));
            Assert.Equal([2, 5, 7, 9], Occupied(events));

            Array.Clear(notes);
            Assert.True(source.TryAccumulateNoteStartColumns(
                1_000,
                notes,
                new HashSet<MidoraId> { firstNoteId }));
            Assert.Equal([8], Occupied(notes));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        static int[] Occupied(byte[] columns) => columns
            .Select((value, index) => (value, index))
            .Where(static item => item.value != 0)
            .Select(static item => item.index)
            .ToArray();
    }

    [Fact]
    public void PagedNoteRasterColumnsPreserveDistinctBoundaries()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "raster-starts.mpk");
        try
        {
            using MidoraProject project = new(192);
            MidiSegment segment = new(project) { LengthTicks = 128 };
            using PureMidiContentPackWriter writer = new(path);
            writer.AddNote(segment.Id, new(
                project.AllocateStableId(), 8, 32, 60, 100, 0, 0, 1));
            writer.AddNote(segment.Id, new(
                project.AllocateStableId(), 40, 32, 60, 100, 0, 2, 3));
            using PureMidiContentPack pack = writer.Complete();
            IPureMidiContentOverviewSource source =
                Assert.IsAssignableFrom<IPureMidiContentOverviewSource>(
                    pack.GetSegmentSource(segment.Id));
            var projection = new TimelineRasterColumnProjection(
                0,
                128,
                0,
                0,
                0.125,
                16);
            TimelineRasterColumnSummary[] columns = new TimelineRasterColumnSummary[16];

            Assert.True(source.TryAccumulateNoteRasterColumns(
                projection,
                60,
                60,
                columns,
                excludedIds: null,
                out int sourceWorkCount));

            const ulong noteMask = 1UL << 60;
            Assert.Equal(noteMask, columns[1].StartLaneMaskLow & noteMask);
            Assert.Equal(noteMask, columns[5].StartLaneMaskLow & noteMask);
            Assert.Equal(noteMask, columns[4].EndLaneMaskLow & noteMask);
            Assert.Equal(noteMask, columns[8].EndLaneMaskLow & noteMask);
            Assert.InRange(sourceWorkCount, 1, 2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExactOverviewKeepsSingleDeviceColumnPagesOnTheDirectoryFastPath()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "overview-fast-path.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            using PureMidiContentPackWriter writer = new(path);
            for (int index = 0; index < 20_000; index++)
            {
                writer.AddNote(segment.Id, new(
                    project.AllocateStableId(),
                    100 + index % 2,
                    1,
                    index % 128,
                    100,
                    0,
                    index * 2L,
                    index * 2L + 1));
            }

            using PureMidiContentPack pack = writer.Complete();
            IPureMidiContentOverviewSource source =
                Assert.IsAssignableFrom<IPureMidiContentOverviewSource>(
                    pack.GetSegmentSource(segment.Id));
            byte[] notes = new byte[10];

            Assert.True(source.TryAccumulateNoteStartColumns(
                1_000,
                notes,
                excludedIds: null));

            Assert.Equal(1, notes[1]);
            Assert.Equal(0, pack.PageCacheMissCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(64L)]
    [InlineData(65535L)]
    [InlineData(65536L)]
    [InlineData(long.MaxValue - 1)]
    public void CheckedPageReadStillRejectsDuplicateIdsAcrossDenseAndSparseIntervals(long distance)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, ".tmp", "duplicate-page", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "bad.mpk");
        try
        {
            using var writer = new PureMidiContentPackWriter(path);
            MidoraId segment = new(100);
            foreach (long id in new[] { 1L, 1 + distance, 1 + distance })
                writer.AddNote(segment, new(new(id), 10, 20, 60, 100, 0, 1, 2));
            using var pack = writer.Complete();
            var source = pack.GetSegmentSource(segment);
            Assert.Throws<InvalidDataException>(() => source.GetNote(0));
            var endpoints = Assert.IsAssignableFrom<IPureMidiPlaybackEndpointSource>(source);
            Assert.Throws<InvalidDataException>(() => endpoints.QueryNoteStarts(0, 20).ToArray());
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void DecodeFullNotePagesAndTailPreservesEveryFieldInAllThreeOrders()
    {
        const int full = PureMidiContentPackWriter.MaximumPageRecordCount;
        const int count = full + 3;
        const long origin = (1L << 53) + 55;
        var id = new MidoraId(5);
        string dir = Path.Combine(AppContext.BaseDirectory, ".tmp", "note-pages", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "notes.mpk");
        static DirectMidiNoteValue Note(int i) => new(
            new(long.MaxValue - i), origin + count - i, 1 + i * 3L,
            i % 128, 1 + i % 127, (i * 13) % 128, (1L << 55) + i, long.MaxValue - i);
        try
        {
            using var writer = new PureMidiContentPackWriter(path);
            for (int i = 0; i < count; i++) writer.AddNote(id, Note(i));
            using var pack = writer.Complete();
            var notes = pack.GetSegmentSource(id);
            Assert.Equal(Note(0), notes.GetNote(0));
            Assert.Equal(24L + full * (long)System.Runtime.CompilerServices.Unsafe.SizeOf<DirectMidiNoteValue>(),
                pack.DecodedCacheByteCount);
            for (int i = 1; i < count; i++) Assert.Equal(Note(i), notes.GetNote(i));
            var endpoints = Assert.IsAssignableFrom<IPureMidiPlaybackEndpointSource>(notes);
            Assert.Equal(Enumerable.Range(0, count).Reverse().Select(Note), endpoints.QueryNoteStarts(origin, long.MaxValue));
            Assert.Equal(Enumerable.Range(0, count).Select(Note), endpoints.QueryNoteEnds(origin, long.MaxValue));
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(dir);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConcurrentEndpointWindowsResumeAfterSharedPagesAreEvictedAndCollected(bool closeCache)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rolling-eviction-{Guid.NewGuid():N}.mpk");
        try
        {
            using MidoraProject p = new(1000);
            MidiSegment segment = new(p);
            using PureMidiContentPackDecodedCache cache = new();
            using PureMidiContentPackWriter writer = new(path);
            var notes = Enumerable.Range(0, 1000)
                .Select(i => new DirectMidiNoteValue(p.AllocateStableId(), i, 3, 60, 80, 21, i * 3, i * 3 + 1)).ToArray();
            foreach (var note in notes) writer.AddNote(segment.Id, note);
            using var pack = writer.Complete(cache);
            segment.AttachPagedContent(pack.GetSegmentSource(segment.Id));
            cache.RemoveOwner(pack);
        long before = pack.PageCacheMissCount;
        var readers = Enumerable.Range(0, 6).Select(_ => new PureMidiContentPack.EndpointReader()).ToArray();
            void Read(int index, int offset)
            {
                long tick = 50 * index + offset;
                int n = 0;
                foreach (var value in readers[index].Notes(segment.Notes, tick, tick + 10, index % 2 == 0, default))
                    Assert.Equal(notes[tick + n++ - index % 2 * 3], value);
                Assert.Equal(10, n);
            }
            Parallel.For(0, readers.Length, index => Read(index, 0));
            Assert.Equal(2, pack.PageCacheMissCount - before);
            cache.RemoveOwner(pack);
            Assert.Equal(0, cache.ByteCount);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            Parallel.For(0, readers.Length, index => Read(index, 10));
            Assert.Equal(4, pack.PageCacheMissCount - before);
            Parallel.For(0, readers.Length, index => Read(index, 20));
            Assert.All(readers, reader => Assert.Equal(1, reader.Reuses));
            if (closeCache) cache.Dispose();
            else pack.Dispose();
            Assert.Throws<ObjectDisposedException>(() => Read(0, 30));
            Assert.Equal(0, cache.ByteCount);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NoteOffPagesChargeTheirRealSizeAndFitRepeatedAlternatingBoundaryReads()
    {
        // A 4 MiB pool fits 2 On + 3 compact Off pages, but not 5 aligned
        // DirectMidiNoteValue[] pages. The third On page is outside our read.
        const int page = PureMidiContentPackWriter.MaximumEndpointPageRecordCount;
        const int count = 3 * page;
        var segment = new MidoraId(3);
        string dir = Path.Combine(AppContext.BaseDirectory, ".tmp", "note-ends", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "notes.mpk");
        static DirectMidiNoteValue Note(int i) => new(new(long.MaxValue - i), i,
            count + 42 - i, i % 128, 1 + i % 127, (i * 13) % 128, i, long.MaxValue - i);
        try
        {
            using var writer = new PureMidiContentPackWriter(path);
            for (int i = 0; i < count; i++) writer.AddNote(segment, Note(i));
            using var cache = new PureMidiContentPackDecodedCache(4 * 1024 * 1024);
            using var pack = writer.Complete(cache);
            var source = Assert.IsAssignableFrom<IPureMidiPlaybackEndpointSource>(pack.GetSegmentSource(segment));
            for (int iteration = 0; iteration < 3; iteration++)
            {
                Assert.Equal(Enumerable.Range(0, page * 2).Select(Note), source.QueryNoteStarts(0, page * 2));
                Assert.Equal(Enumerable.Range(0, count).Reverse().Select(Note),
                    source.QueryNoteEnds(count + 42, count + 43));
                Assert.Equal(5, pack.PageCacheMissCount);
                Assert.Equal(5 * 24L + page * (2L * 56 + 3L * 44), cache.ByteCount);
            }

            // A merge cursor must not pin every decoded page. After eviction
            // it reloads the same page type and continues at the exact local
            // ordinal, including the mask made before collection.
            var filtered = Assert.IsAssignableFrom<IPureMidiNoteEndpointExclusionSource>(source);
            HashSet<MidoraId> skip = Enumerable.Range(0, count).Where(i => i % 5 == 2)
                .Select(i => Note(i).Id).ToHashSet();
            using var cursor = filtered.QueryNoteEndpointsExcluding(count + 42, count + 43,
                noteOn: false, skip).GetEnumerator();
            int read = 0;
            for (int i = count - 1; i >= 0; i--)
            {
                if (i % 5 == 2) continue;
                Assert.True(cursor.MoveNext());
                Assert.Equal(Note(i), cursor.Current);
                if (++read != 50) continue;
                cache.RemoveOwner(pack);
                Assert.Equal(0, cache.ByteCount);
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            }
            Assert.False(cursor.MoveNext());
            Assert.True(pack.PageCacheMissCount > 5);
            Assert.InRange(cache.ByteCount, 1, cache.ByteLimit);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(dir);
        }
    }

    [Theory]
    [InlineData(-256, 100, 0)]
    [InlineData(256, 100, 0)]
    [InlineData(0, 257, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 127, 256)]
    public void CompactNoteOffNeverTruncatesInvalidValues(int key, int on, int off)
    {
        DirectMidiNoteValue note = new(new(1), 0, 1, key, on, off, 0, 1);
        Assert.Throws<InvalidDataException>(() => new PackedNoteOff(note));
    }

    [Fact]
    public void CorruptedDecodedPageIsRejectedWhenRead()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "track.mpk");
        try
        {
            MidoraProject project = new(192);
            MidiSegment segment = new(project);
            using (PureMidiContentPackWriter writer = new(path))
            {
                writer.AddNote(segment.Id, new(
                    project.AllocateStableId(), 10, 20, 60, 100, 0, 1, 2));
                using PureMidiContentPack completed = writer.Complete();
            }
            byte[] bytes = File.ReadAllBytes(path);
            bytes[48] ^= 0x40;
            File.WriteAllBytes(path, bytes);
            using PureMidiContentPack pack = PureMidiContentPack.Open(path);
            IPureMidiSegmentContentSource source = pack.GetSegmentSource(segment.Id);
            Assert.Throws<InvalidDataException>(() => source.GetNote(0));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClosingPackDuringDecodeCannotRestoreItsPagesInSharedCache()
    {
        string directory = Directory.CreateTempSubdirectory("midora-decode-").FullName;
        try
        {
            using PureMidiContentPackDecodedCache cache = new();
            using MidoraProject project = new(192);
            MidiSegment segment = new(project);
            using PureMidiContentPackWriter writer = new(Path.Combine(directory, "source.mpk"));
            writer.AddOpaqueEvent(segment.Id, new(project.AllocateStableId(), 0,
                OpaqueMidiEventKind.Meta, 1, new byte[] { 42 }, 0));
            using PureMidiContentPack closing = writer.Complete(cache);
            using PureMidiContentPack survivor = PureMidiContentPack.Open(closing.Path, cache);
            var remainingSource = survivor.GetSegmentSource(segment.Id);
            _ = remainingSource.GetOpaqueEvent(0);
            long resident = cache.ByteCount;
            Assert.True(resident > 0);

            // Pause between decompress and cache publication, without racing a timer.
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using ManualResetEventSlim release = new(false);
            byte[] value = [23];
            var reader = Task.Run(() => cache.GetOrAdd(closing, 0, value.Length, (producer, index) =>
            {
                Assert.Same(closing, producer);
                Assert.Equal(0, index);
                started.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                return value;
            }, out _));
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                closing.Dispose();
            }
            finally { release.Set(); }
            Assert.Same(value, await reader.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(resident, cache.ByteCount);
            Assert.Throws<ObjectDisposedException>(() => cache.GetOrAdd(closing, 0, 1, (_, _) => value, out _));
            Assert.Throws<ObjectDisposedException>(() => cache.TryGetMany(closing, [0], out _));
            _ = remainingSource.GetOpaqueEvent(0);
            Assert.Equal(1, survivor.PageCacheMissCount);
            Assert.Equal(1, survivor.PageCacheHitCount);
            survivor.Dispose();
            Assert.Equal(0, cache.ByteCount);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SharedDecodedCacheAppliesOneProjectWideByteLimitAcrossPacks()
    {
        string directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "midora-paged-content-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using PureMidiContentPackDecodedCache cache = new(
                PureMidiContentPackWriter.MaximumDecodedPageByteCount);
            MidoraProject project = new(192);
            MidiSegment firstSegment = new(project);
            MidiSegment secondSegment = new(project);
            byte[] payload = new byte[3 * 1024 * 1024];
            using PureMidiContentPack first = WritePack("first", firstSegment);
            using PureMidiContentPack second = WritePack("second", secondSegment);

            _ = first.GetSegmentSource(firstSegment.Id).GetOpaqueEvent(0);
            Assert.InRange(cache.ByteCount, payload.Length, cache.ByteLimit);
            _ = second.GetSegmentSource(secondSegment.Id).GetOpaqueEvent(0);

            Assert.InRange(cache.ByteCount, payload.Length, cache.ByteLimit);
            Assert.Equal(2, first.PageCacheMissCount + second.PageCacheMissCount);
            Assert.Equal(cache.ByteCount, first.DecodedCacheByteCount);
            Assert.Equal(cache.ByteCount, second.DecodedCacheByteCount);

            PureMidiContentPack WritePack(string name, MidiSegment segment)
            {
                string path = System.IO.Path.Combine(directory, name + ".mpk");
                using PureMidiContentPackWriter writer = new(path);
                writer.AddOpaqueEvent(segment.Id, new(
                    project.AllocateStableId(),
                    0,
                    OpaqueMidiEventKind.Meta,
                    1,
                    payload,
                    0));
                return writer.Complete(cache);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
