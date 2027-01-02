using System.Buffers.Binary;
using Midora.Domain;
using Reader = Midora.Domain.PureMidiContentPack.EndpointReader;

namespace Midora.Application.Tests;

public sealed class ColdEndpointBatchTests
{
    [Fact]
    public void OnlyColdEndpointsAreStagedAndCannotBeReadTwiceAfterEviction()
    {
        WithPack((segments, cache, pack) =>
        {
            Read(new(), segments[0]); // first two endpoints warm
            var reader = Plan(segments);
            long misses = pack.PageCacheMissCount;
            reader.DecodeFirstNotes(default);
            if (Environment.ProcessorCount < 4)
            {
                Assert.Equal(0, reader.ColdPages);
                return;
            }

            int expected = 2 * (segments.Length - 1);
            Assert.Equal(expected, reader.ColdPages);
            Assert.Equal(expected, pack.PageCacheMissCount - misses);
            Assert.InRange(reader.ColdLanes, 2, Math.Min(4, Environment.ProcessorCount - 2));
            var hot = Plan(segments);
            hot.DecodeFirstNotes(default);
            Assert.Equal(0, hot.ColdPages);
            Read(reader, segments[0]);
            cache.RemoveOwner(pack);
            foreach (var segment in segments.Skip(1)) Read(reader, segment);
            Assert.Equal(expected, pack.PageCacheMissCount - misses);
            reader.Reset();
            Read(reader, segments[^1]);
            Assert.Equal(expected + 2, pack.PageCacheMissCount - misses);

            var tiny = Plan(segments[..1]);
            tiny.DecodeFirstNotes(default);
            Assert.Equal(0, tiny.ColdPages);
            Assert.Equal(expected + 2, pack.PageCacheMissCount - misses);
        });
    }

    [Fact]
    public void DescriptorLimitAppliesEvenWhenTheDecodedByteBudgetIsNotFull()
    {
        // Exactly two endpoint pages per segment. The final segment is
        // deliberately beyond the batch and must stay readable on demand.
        WithPack((segments, cache, pack) =>
        {
            var reader = Plan(segments);
            long misses = pack.PageCacheMissCount;
            reader.DecodeFirstNotes(default);
            Assert.Equal(Environment.ProcessorCount < 4 ? 0 : 1024, reader.ColdPages);
            Assert.True(reader.ColdBytes < 32 * 1024 * 1024);
            Assert.Equal(reader.ColdPages, pack.PageCacheMissCount - misses);
            foreach (var segment in segments) Read(reader, segment);
            Assert.Equal(2 * segments.Length, pack.PageCacheMissCount - misses);
            Assert.InRange(cache.ByteCount, 0, cache.ByteLimit);
        }, count: 513, notes: 128);
    }

    [Fact]
    public void OversizedBatchReadsTheRemainderOnDemand()
    {
        WithPack((segments, cache, pack) =>
        {
            var reader = Plan(segments);
            long misses = pack.PageCacheMissCount;
            reader.DecodeFirstNotes(default);
            Assert.InRange(reader.ColdPages, Environment.ProcessorCount < 4 ? 0 : 4, segments.Length * 2 - 1);
            Assert.InRange(reader.ColdBytes, 0, 32 * 1024 * 1024);
            Assert.Equal(reader.ColdPages, pack.PageCacheMissCount - misses);
            foreach (var segment in segments) Read(reader, segment);
            Assert.Equal(segments.Length * 2, pack.PageCacheMissCount - misses);
            Assert.InRange(cache.ByteCount, 0, cache.ByteLimit);
        }, count: 26, notes: 15500);
    }

    [Fact]
    public void PreCanceledBatchHonorsTheTokenEvenWhenThereIsNothingToParallelize()
    {
        WithPack((segments, _, pack) =>
        {
            var token = new CancellationToken(canceled: true);
            // No descriptors, and then one segment (at most two cold pages).
            foreach (int count in new[] { 0, 1 })
            {
                var reader = Plan(segments[..count]);
                long misses = pack.PageCacheMissCount;
                long hits = pack.PageCacheHitCount;
                var error = Assert.Throws<OperationCanceledException>(() => reader.DecodeFirstNotes(token));
                Assert.Equal(token, error.CancellationToken);
                Assert.False(reader.CanBatch);
                Assert.Equal(0, reader.ColdPages);
                Assert.Equal(0, reader.ColdBytes);
                Assert.Equal(0, reader.ColdLanes);
                Assert.Equal(misses, pack.PageCacheMissCount);
                Assert.Equal(hits, pack.PageCacheHitCount);
            }
            // All descriptors already hot: no new read or stale staged page.
            Read(new(), segments[0]);
            var hot = Plan(segments[..1]);
            long before = pack.PageCacheMissCount;
            Assert.Throws<OperationCanceledException>(() => hot.DecodeFirstNotes(token));
            Assert.False(hot.CanBatch);
            Assert.Equal(before, pack.PageCacheMissCount);
        }, count: 1);
    }

    [Fact]
    public void CancelAndCloseReleaseStagedPages()
    {
        WithPack((segments, cache, pack) =>
        {
            var reader = Plan(segments);
            long misses = pack.PageCacheMissCount;
            var token = new CancellationToken(canceled: true);
            Assert.ThrowsAny<OperationCanceledException>(() => reader.DecodeFirstNotes(token));
            Assert.False(reader.CanBatch);
            Assert.Equal(misses, pack.PageCacheMissCount);
            Read(reader, segments[0]);
            var closed = Plan(segments);
            closed.DecodeFirstNotes(default);
            cache.Dispose();
            Assert.Throws<ObjectDisposedException>(() => Read(closed, segments[1]));
            closed.Reset();
        });
    }

    [Fact]
    public void CorruptLaterPagesAreThrownInConsumerOrderAndNotFromParallelFor()
    {
        int firstDamaged = -1;
        WithPack((segments, _, _) =>
        {
            for (int i = 0; i < 4; i++)
            {
                var reader = Plan(segments);
                reader.DecodeFirstNotes(default);
                Read(reader, segments[0]);
                var error = Assert.Throws<InvalidDataException>(() => Read(reader, segments[1]));
                Assert.Contains($"page {firstDamaged} ", error.Message, StringComparison.Ordinal);
                reader.Reset();
            }
        }, damage: (bytes, segments) =>
        {
            long directory = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(24));
            int pages = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
            int damaged = 0;
            // Content Pack v4: directory entry 140 bytes; stored payload offset at +92.
            for (int i = 0; i < pages; i++)
            {
                int entry = checked((int)directory + i * 140);
                if (bytes[entry] != (byte)PureMidiContentRecordKind.NoteOnEndpoint) continue;
                long segmentId = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(entry + 4));
                if (segmentId == segments[0].Id.Value) continue;
                if (segmentId == segments[1].Id.Value) firstDamaged = i;
                long offset = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(entry + 92));
                bytes[offset] ^= 0x40;
                damaged++;
            }
            Assert.Equal(segments.Length - 1, damaged);
            Assert.True(firstDamaged >= 0);
        });
    }

    [Fact]
    public async Task CanceledBatchDetachesWithoutCancelingAnExistingSingleFlightDecode()
    {
        if (Environment.ProcessorCount < 4) return;
        using var p = new MidoraProject(1000);
        string path = Path.Combine(Path.GetTempPath(), $"rolling-share-{Guid.NewGuid():N}.mpk");
        try
        {
            using var cache = new PureMidiContentPackDecodedCache();
            var segments = Generate(path, p, 7, 5200);
            using var pack = PureMidiContentPack.Open(path, cache);
            foreach (var segment in segments) segment.AttachPagedContent(pack.GetSegmentSource(segment.Id));

            var original = segments[0].Notes.QueryStartValues(0, 5200).ToArray();
            Assert.Equal(5200, original.Length);
            cache.RemoveOwner(pack);
            var reader = Plan(segments);
            int pageIndex = FirstStartPage(File.ReadAllBytes(path), segments[0].Id);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim(false);
            using var cancel = new CancellationTokenSource();
            var timeout = TimeSpan.FromSeconds(15);
            var external = Task.Factory.StartNew(() => cache.GetOrAdd(pack, pageIndex, 52 * original.Length,
                (producer, index) =>
                {
                    Assert.Same(pack, producer);
                    Assert.Equal(pageIndex, index);
                    started.SetResult();
                    Assert.True(release.Wait(timeout + timeout));
                    return original;
                }, out _), default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try
            {
                await started.Task.WaitAsync(timeout);
                long misses = pack.PageCacheMissCount;
                var preparing = Task.Factory.StartNew(() => reader.DecodeFirstNotes(cancel.Token),
                    default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                try
                {
                    // Another batch slot has actually joined and finished.
                    Assert.True(SpinWait.SpinUntil(() => pack.PageCacheMissCount > misses, timeout));
                    Assert.False(preparing.IsCompleted);
                }
                finally { cancel.Cancel(); }
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preparing.WaitAsync(timeout));
                Assert.False(external.IsCompleted);
            }
            finally
            {
                release.Set();
                Assert.Same(original, await external.WaitAsync(timeout));
            }

            Assert.Equal(0, reader.ColdPages);
            reader.Reset();
            long hits = pack.PageCacheHitCount;
            Read(reader, segments[0]);
            Assert.True(pack.PageCacheHitCount > hits);
        }
        finally { File.Delete(path); }
    }

    private static int FirstStartPage(byte[] bytes, MidoraId segment)
    {
        int pageCount = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
        int directory = checked((int)BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(24)));
        return Enumerable.Range(0, pageCount).Single(i =>
            bytes[directory + 140 * i] == (byte)PureMidiContentRecordKind.NoteOnEndpoint &&
            BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(directory + 140 * i + 4)) == segment.Value);
    }

    private static MidiSegment[] Generate(string path, MidoraProject p, int count, int notes)
    {
        var segments = Enumerable.Range(0, count).Select(_ => new MidiSegment(p)).ToArray();
        using var writer = new PureMidiContentPackWriter(path);
        foreach (var segment in segments)
        {
            for (int n = 0; n < notes; n++)
                writer.AddNote(segment.Id, new(p.AllocateStableId(), n, 3, 60, 80, 21, 3 * n, 3 * n + 1));
        }
        using var completed = writer.Complete();
        return segments;
    }

    private static Reader Plan(MidiSegment[] segments)
    {
        var reader = new Reader { CanBatch = true };
        foreach (var segment in segments)
        {
            reader.ConsiderFirstNotes(segment.Notes, 0, 128);
            reader.ConsiderFirstNotes(segment.Notes, 0, 128); // deduplicate the same descriptors
        }
        return reader;
    }

    private static void Read(Reader reader, MidiSegment segment)
    {
        int count = 0;
        foreach (var note in reader.Notes(segment.Notes, 0, 128, true, default))
            Assert.Equal(count++, note.StartTick);
        Assert.Equal(128, count);
        count = 0;
        foreach (var note in reader.Notes(segment.Notes, 0, 128, false, default))
            Assert.Equal(count++, note.StartTick);
        Assert.Equal(125, count);
    }

    private static void WithPack(Action<MidiSegment[], PureMidiContentPackDecodedCache, PureMidiContentPack> verify,
        int count = 7, int notes = 5200, Action<byte[], MidiSegment[]>? damage = null)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rolling-first-{Guid.NewGuid():N}.mpk");
        try
        {
            using MidoraProject p = new(1000);
            var segments = Generate(path, p, count, notes);
            using PureMidiContentPackDecodedCache cache = new();

            if (damage is not null)
            {
                byte[] bytes = File.ReadAllBytes(path);
                damage(bytes, segments);
                File.WriteAllBytes(path, bytes);
            }
            using var pack = PureMidiContentPack.Open(path, cache);
            foreach (var segment in segments) segment.AttachPagedContent(pack.GetSegmentSource(segment.Id));
            cache.RemoveOwner(pack);
            verify(segments, cache, pack);
        }
        finally { File.Delete(path); }
    }
}
