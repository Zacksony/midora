using System.Runtime.InteropServices;
using Midora.AudioDevice;
using Bridge = Midora.Audio.Bass.SegmentPcmCacheIoBridge;
using PackReader = Midora.Audio.Bass.SegmentPcmCacheIoBridge.ReusableAudioPackReader;
using Block = Midora.Audio.Bass.SegmentPcmCacheIoBridge.ReusableAudioPackReader.VerifiedBlock;

namespace Midora.Audio.Bass.Tests;

public sealed class VerifiedPackReadTests
{
    private static readonly AudioFormat Format = new(48000, 2, AudioSampleFormat.Float32);
    private const int Header = AudioPcmCachePayload.HeaderByteCount;
    private const int Step = AudioCachePackStore.BlockPayloadBytes;
    private const int Frames = Step / 8;

    [Fact]
    public void EverySequentialSliceOfSixteenSourcesMatchesItsPcmAndEachRecordIsVerifiedOnce()
    {
        using var files = new Files();
        const int length = 18 * 48000;
        var segments = new MidiSegmentRenderPlan[16];
        var expected = new byte[16][];
        for (int i = 0; i < segments.Length; i++)
        {
            expected[i] = Pcm(length, i + 1);
            var entry = files.Publish(i, expected[i]);
            segments[i] = Hit(entry, i);
        }
        files.WriteManifest();
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(segments));
        int[] sizes = [1, 257, 512, 2400, 12000, Frames, 7, 8191];
        float[] output = new float[2 * Frames];
        int step = 0;
        long before = 0;
        for (int pos = 0; pos < length;)
        {
            int frames = Math.Min(sizes[step++ % sizes.Length], length - pos);
            if (pos == 1) before = GC.GetAllocatedBytesForCurrentThread();
            for (int channel = 0; channel < segments.Length; channel++)
            {
                Check(bridge, segments[channel], pos, frames, expected[channel], output);
            }
            pos += frames;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        bridge.CompleteWritesAndWait();
        Assert.Equal(0, allocated);
        Assert.False(bridge.ReadFaulted);
        var stats = bridge.CompletedReads;
        Assert.Equal(16, stats.SlotCount);
        Assert.Equal(864, stats.Blocks);
        Assert.Equal(110_592_512, stats.PayloadBytes);
        Assert.InRange(stats.PeakHeld, 1, 16);
        Assert.True(stats.Direct >= 32);
        Assert.True(stats.Reused > 0);
        Assert.Equal(0, stats.Fallback);
        Assert.Equal(0, stats.Held);
    }

    [Fact]
    public void WarmPackReaderCanRentVerifyAndReturnBlocksWithoutAllocatingPerSlice()
    {
        using var files = new Files();
        var pcm = Pcm(Frames * 2 + 9, 31);
        var entry = files.Publish(1, pcm);
        using var reader = files.Open(1);
        Block? block = null;
        byte[] buffer = new byte[257 * 8];
        void Pass()
        {
            for (int i = Header; i < pcm.Length; i += buffer.Length)
            {
                Span<byte> target = buffer.AsSpan(0, Math.Min(buffer.Length, pcm.Length - i));
                reader.ReadExactly(entry.Key, i, target, ref block);
                if (!target.SequenceEqual(pcm.AsSpan(i, target.Length)))
                    throw new InvalidOperationException("Wrong bytes in the hot loop.");
            }
        }
        Pass();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int round = 0; round < 12; ++round) Pass();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Null(block);
        Assert.Equal(1 + 13 * 3, reader.Counts.Blocks);
        Assert.Equal(0, reader.Counts.Held);
    }

    [Fact]
    public void OneSourceWithManyUnalignedHitsReadsEveryExtentOnceInTimelineOrder()
    {
        using var files = new Files(generationBytes: Step + 2048);
        int[] lengths = [1, 13, 512, 7, Frames - 9, 25, Frames + 1, 99, 2400, 3, Frames, 143];
        var pcm = new byte[96][];
        var segments = new MidiSegmentRenderPlan[pcm.Length];
        // Each entry has its own key and header. Its local PCM blocks and
        // the shared producer ring almost never wrap at the same frame.
        long start = 41;
        for (int i = 0; i < segments.Length; ++i)
        {
            pcm[i] = Pcm(lengths[i % lengths.Length], i + 1);
            segments[i] = Hit(files.Publish(i, pcm[i]), start: start);
            start = segments[i].EndFrame + i % 5;
        }
        files.WriteManifest();
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(segments));
        float[] output = new float[2 * Frames];
        for (int i = 0; i < segments.Length; ++i)
        {
            int length = lengths[i % lengths.Length];
            for (int p = 0; p < length; p += 503)
                Check(bridge, segments[i], p, Math.Min(503, length - p), pcm[i], output);
        }
        bridge.CompleteWritesAndWait();
        var counts = bridge.CompletedReads;
        Assert.False(bridge.ReadFaulted);
        Assert.Equal(1, counts.SlotCount);
        Assert.Equal(1, counts.PeakHeld);
        Assert.Equal(0, counts.Held);
        Assert.Equal(0, counts.Fallback);
        Assert.Equal(files.Entries.Values.Sum(e => (long)e.Extents.Count), counts.Blocks);
        Assert.Equal(pcm.Sum(data => data.LongLength), counts.PayloadBytes);
    }

    [Fact]
    public void WholeRecordsAreDirectAndPositionChangesCannotExposeStaleTailsOrAnotherVolume()
    {
        using var files = new Files(generationBytes: Step + 1024);
        var a = Pcm(Frames * 3 + 9, 1);
        var b = Pcm(Frames + 13, 10);
        var first = files.Publish(1, a);
        var second = files.Publish(2, b);
        Assert.True(first.Extents.Select(x => x.Path).Distinct().Count() >= 3);
        using var reader = files.Open(1);
        Block? block = null;
        byte[] actual = new byte[Step * 3 + 128];
        void Slice(ReusableAudioReadEntry entry, byte[] expected, int pos, int length)
        {
            Span<byte> buffer = actual.AsSpan(0, length);
            reader.ReadExactly(entry.Key, pos, buffer, ref block);
            Assert.True(buffer.SequenceEqual(expected.AsSpan(pos, length)));
        }
        Slice(first, a, Header, a.Length - Header);
        Assert.Null(block);
        Assert.Equal(6, reader.Counts.Direct); // two headers + 3 full PCM blocks + short tail
        Assert.Equal(0, reader.Counts.PeakHeld);
        Slice(first, a, Header + 19, 71);
        Slice(first, a, Header + 23, 13);
        Slice(first, a, Header, 3);
        Assert.Equal(7, reader.Counts.Blocks);
        Assert.Equal(2, reader.Counts.Reused);
        Slice(second, b, Header, 3);
        Slice(first, a, Header, 3);
        Assert.Equal(9, reader.Counts.Blocks);
        Slice(first, a, Header + Step * 2 - 4, Step + 8);
        Slice(second, b, b.Length - 2, 2);
        Assert.Null(block);
        var random = new Random(9411);
        for (int i = 0; i < 512; ++i)
        {
            var (entry, data) = i % 3 == 0 ? (first, a) : (second, b);
            int start = random.Next(data.Length);
            Slice(entry, data, start, Math.Min(random.Next(1, 2 * Step), data.Length - start));
        }
        reader.ReturnBlock(ref block);
        Assert.Equal(0, reader.Counts.Held);
        Assert.Equal(0, reader.Counts.Fallback);
        Assert.Throws<InvalidDataException>(() => reader.ReadExactly(first.Key, a.Length - 1, actual, ref block));
        Assert.Throws<InvalidDataException>(() => reader.ReadExactly(first.Key, long.MaxValue, actual, ref block));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(513)]
    public void WorkspaceLimitIncludesSerialScratchAndSlotsAreRecycled(int streams)
    {
        using var files = new Files();
        var source = Pcm(137, 3);
        var entry = files.Publish(15, source);
        var cursors = new Block?[streams];
        byte[] output = new byte[source.Length];
        using var warm = files.Open(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        using var reader = files.Open(streams);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        int capacity = Math.Min(streams, 256);
        Assert.Equal(capacity, reader.Counts.SlotCount);
        Assert.InRange(allocated, capacity * Step, capacity * Step + 256 * 1024);
        int retained = streams > 256 ? 255 : streams;
        for (int i = 0; i < streams; ++i)
        {
            reader.ReadExactly(entry.Key, Header + i % 53, output.AsSpan(0, 7), ref cursors[i]);
            Assert.True(output.AsSpan(0, 7).SequenceEqual(source.AsSpan(Header + i % 53, 7)));
        }
        Assert.Equal(retained, reader.Counts.PeakHeld);
        Assert.Equal(streams - retained, reader.Counts.Fallback);
        for (int i = streams - 1; i >= 0; --i)
        {
            reader.ReadExactly(entry.Key, Header + 62, output.AsSpan(Header + 62), ref cursors[i]);
            Assert.True(output.AsSpan(Header + 62).SequenceEqual(source.AsSpan(Header + 62)));
            Assert.Null(cursors[i]);
        }
        Assert.Equal(2L * (streams - retained), reader.Counts.Fallback);
        Assert.Equal(retained, reader.Counts.Reused);
        Assert.Equal(0, reader.Counts.Held);
        reader.ReadExactly(entry.Key, Header, output.AsSpan(0, 8), ref cursors[^1]);
        Assert.NotNull(cursors[^1]);
        reader.ReturnBlock(ref cursors[^1]);
    }

    [Fact]
    public void DisjointSourcesSharingTheActualBridgeCanExceedTheWorkspaceLimit()
    {
        // More than 256 scheduled sources is legal. Here no two ranges
        // overlap, but the read-ahead rings can all be active simultaneously.
        const int count = 257;
        const int length = Frames + 31;
        using var files = new Files();
        var segments = new MidiSegmentRenderPlan[count];
        var pcm = new byte[count][];
        for (int i = 0; i < count; ++i)
        {
            pcm[i] = Pcm(length, i + 1);
            segments[i] = Hit(files.Publish(i, pcm[i]), i, i * length);
        }
        files.WriteManifest();
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(segments));
        float[] output = new float[Frames * 2];
        // Release one frame of each ring. Each source needs its first
        // partial tail available before any one of them can return a slot.
        for (int i = 0; i < count; ++i)
            Check(bridge, segments[i], 0, 1, pcm[i], output);
        Assert.True(SpinWait.SpinUntil(() => segments.All(s =>
            bridge.IsReadReady(s, s.StartFrame + 1, Frames)), TimeSpan.FromSeconds(10)));
        for (int i = count - 1; i >= 0; --i)
        {
            Check(bridge, segments[i], 1, Frames, pcm[i], output);
            Check(bridge, segments[i], Frames + 1, 30, pcm[i], output);
        }
        bridge.CompleteWritesAndWait();
        Assert.False(bridge.ReadFaulted);
        var stats = bridge.CompletedReads;
        Assert.Equal(256, stats.SlotCount);
        Assert.Equal(255, stats.PeakHeld);
        Assert.InRange(stats.Fallback, 2, 4);
        Assert.Equal(count * 2, stats.Direct);
        Assert.Equal(count * 3 + 2, stats.Blocks);
        Assert.Equal(0, stats.Held);
    }

    [Fact]
    public void IdenticalKeyAndOffsetOnAnotherLeaseCannotBorrowAPreviousBlock()
    {
        using var left = new Files();
        using var right = new Files();
        byte[] a = Pcm(Frames, 7), b = Pcm(Frames, 9);
        var entry = left.Publish(2, a);
        right.Publish(2, b);
        using var first = left.Open(1);
        using var second = right.Open(1);
        Block? block = null;
        byte[] output = new byte[128];
        first.ReadExactly(entry.Key, Header, output, ref block);
        Assert.True(output.AsSpan().SequenceEqual(a.AsSpan(Header, output.Length)));
        Assert.Throws<InvalidOperationException>(() => second.ReadExactly(entry.Key, Header, output, ref block));
        first.ReturnBlock(ref block);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.ReadExactly(entry.Key, Header, output, ref block));
        second.ReadExactly(entry.Key, Header, output, ref block);
        Assert.True(output.AsSpan().SequenceEqual(b.AsSpan(Header, output.Length)));
        second.ReturnBlock(ref block);
    }

    [Fact]
    public void OneCursorAlternatesPackStagedAndRawPayloadsWithoutRevalidatingAdjacentRecords()
    {
        using var files = new Files(generationBytes: Step + 2048);
        var a = Pcm(Frames + 71, 1);
        var middle = Pcm(Frames + 7, 3);
        var c = Pcm(Frames * 2 - 19, 7);
        var raw = Pcm(73, 11);
        var e = Pcm(Frames + 1, 19);
        string path = Path.Combine(files.Folder, "raw.pcm");
        File.WriteAllBytes(path, raw);
        File.WriteAllBytes(files.Spool, middle);
        var s1 = Hit(files.Publish(1, a));
        var s2 = new MidiSegmentRenderPlan(1, 2, 0, s1.EndFrame, s1.EndFrame + Frames + 7,
            new string('c', 64), new string('c', 64), 0, true);
        var s3 = Hit(files.Publish(3, c), start: s2.EndFrame + 7);
        string key = new('d', 64);
        files.Entries.Add(key, new(key, raw.Length,
            [new(ReusableAudioReadExtentKind.RawPayload, path, 0, 0, raw.Length, 0, 1)]));
        var s4 = Hit(files.Entries[key], start: s3.EndFrame);
        var s5 = Hit(files.Publish(5, e), start: s4.EndFrame);
        files.WriteManifest();
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(s1, s2, s3, s4, s5));
        float[] samples = new float[2 * Frames];
        foreach (var (segment, bytes) in new[] { (s1, a), (s2, middle), (s3, c), (s4, raw), (s5, e) })
        {
            int length = (bytes.Length - Header) / 8;
            for (int pos = 0; pos < length; pos += 317)
                Check(bridge, segment, pos, Math.Min(317, length - pos), bytes, samples);
        }
        bridge.CompleteWritesAndWait();
        var stats = bridge.CompletedReads;
        Assert.False(bridge.ReadFaulted);
        Assert.Equal(1, stats.SlotCount);
        Assert.Equal(9, stats.Blocks); // Three Pack entries; never count spool or raw data.
        Assert.Equal(a.LongLength + c.Length + e.Length, stats.PayloadBytes);
        Assert.Equal(0, stats.Held);
        Assert.Equal(0, stats.Fallback);
    }

    [Fact]
    public void AnInitiallyBypassedOwnerReservesNoBlockAndReadsNoDamagedAudio()
    {
        using var files = new Files();
        var skipped = files.Publish(1, Pcm(Frames + 1, 1));
        var good = Pcm(Frames + 97, 2);
        var audible = Hit(files.Publish(2, good), 1);
        var plan = Plan(Hit(skipped), audible);
        files.WriteManifest();
        var bad = skipped.Extents[1];
        FlipByte(bad.Path, bad.FileOffset + AudioCachePackStore.EntryHeaderSize);
        Assert.Throws<ArgumentException>(() => new Bridge(files.Spool, files.Manifest, plan, [true]));
        using var bridge = new Bridge(files.Spool, files.Manifest, plan, [true, false]);
        float[] output = new float[2 * Frames];
        Check(bridge, audible, 0, 1, good, output);
        Check(bridge, audible, 1, Frames, good, output);
        Check(bridge, audible, Frames + 1, 96, good, output);
        bridge.CompleteWritesAndWait();
        Assert.False(bridge.ReadFaulted);
        Assert.Equal(1, bridge.CompletedReads.SlotCount);
        Assert.Equal(4, bridge.CompletedReads.Blocks); // Both headers, only the second source's PCM.
        Assert.Equal(0, bridge.CompletedReads.Held);
        Assert.False(File.Exists(files.Manifest + ".corrupt"));
    }

    [Fact]
    public void RawAndPackReadsShareNoVerifiedBytes()
    {
        using var files = new Files();
        byte[] a = Pcm(186, 7), b = Pcm(200, 9);
        var entry = files.Publish(2, a);
        File.WriteAllBytes(files.Spool, b);
        string raw = new('b', 64);
        files.Entries.Add(raw, new(raw, b.Length,
            [new(ReusableAudioReadExtentKind.RawPayload, files.Spool, 0, 0, b.Length, 0, 1)]));
        using var reader = files.Open(1);
        Block? block = null;
        byte[] output = new byte[32];
        reader.ReadExactly(entry.Key, Header, output, ref block);
        Assert.NotNull(block);
        reader.ReadExactly(raw, Header, output, ref block);
        Assert.Null(block);
        Assert.True(output.AsSpan().SequenceEqual(b.AsSpan(Header, output.Length)));
        reader.ReadExactly(entry.Key, Header, output, ref block);
        Assert.True(output.AsSpan().SequenceEqual(a.AsSpan(Header, output.Length)));
        Assert.Equal(3, reader.Counts.Blocks);
        reader.ReturnBlock(ref block);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BadHeaderOrChecksumCannotWarmEvenASingleByteAndTheSlotIsReturned(bool direct, bool damageHeader)
    {
        using var files = new Files();
        var a = Pcm(Frames * 2, 12);
        var entry = files.Publish(1, a);
        using var reader = files.Open(1);
        var corrupt = entry.Extents[2];
        long damageAt = corrupt.FileOffset + (damageHeader ? 8 : AudioCachePackStore.EntryHeaderSize + Step - 1);
        FlipByte(corrupt.Path, damageAt);
        Block? block = null;
        byte[] output = new byte[direct ? Step : 1];
        Assert.Throws<InvalidDataException>(() => reader.ReadExactly(entry.Key, Header + Step, output, ref block));
        Assert.Null(block);
        Assert.Equal(0, reader.Counts.Held);
        Assert.Equal(1, reader.Counts.Blocks);
        Assert.Equal(Convert.FromHexString(entry.Key), File.ReadAllBytes(files.Manifest + ".corrupt"));
        // Simulate a repaired extent to prove no failed prefix became a hit.
        FlipByte(corrupt.Path, damageAt);
        reader.ReadExactly(entry.Key, Header + Step, output, ref block);
        Assert.True(output.AsSpan().SequenceEqual(a.AsSpan(Header + Step, output.Length)));
        Assert.Equal(2, reader.Counts.Blocks);
        reader.ReturnBlock(ref block);
    }

    [Fact]
    public void BadTailRejectsTheFirstRequestedFrameBeforeItEntersTheRing()
    {
        using var files = new Files();
        var data = Pcm(2 * Frames, 23);
        var entry = files.Publish(41, data);
        files.WriteManifest();
        var damaged = entry.Extents[2];
        FlipByte(damaged.Path, damaged.FileOffset + AudioCachePackStore.EntryHeaderSize + Step - 1);
        var segment = Hit(entry);
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(segment));
        // Exactly one free frame. A reader verifying only the requested
        // slice would expose that frame before discovering the damaged tail.
        Check(bridge, segment, 0, 1, data, new float[2]);
        Assert.True(SpinWait.SpinUntil(() => bridge.ReadFaulted, TimeSpan.FromSeconds(5)));
        Assert.False(bridge.IsReadReady(segment, 1, Frames));
        Assert.IsType<InvalidDataException>(bridge.ReadFault);
        bridge.CompleteWritesAndWait();
        Assert.Equal(2, bridge.CompletedReads.Blocks);
        Assert.Equal(0, bridge.CompletedReads.PeakHeld);
        Assert.Equal(0, bridge.CompletedReads.Held);
        Assert.Equal(Convert.FromHexString(entry.Key), File.ReadAllBytes(files.Manifest + ".corrupt"));
    }

    [Fact]
    public void DirectDataInAnUnverifiedRingSlotIsNeverPublished()
    {
        using var files = new Files();
        var entry = files.Publish(0, Pcm(Frames + 31, 1));
        files.WriteManifest();
        var first = entry.Extents[1];
        FlipByte(first.Path, first.FileOffset + AudioCachePackStore.EntryHeaderSize + Step - 1);
        var segment = Hit(entry);
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(segment));
        Assert.True(SpinWait.SpinUntil(() => bridge.ReadFaulted, TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidDataException>(bridge.ReadFault);
        Assert.False(bridge.IsReadReady(segment, 0, 1));
        bridge.CompleteWritesAndWait();
        Assert.Equal(1, bridge.CompletedReads.Blocks);
        Assert.Equal(0, bridge.CompletedReads.Held);
    }

    [Fact]
    public void MixedOrMisSizedPackExtentsAndInconsistentDirectBindingsAreRejectedBeforePublication()
    {
        using var files = new Files();
        var entry = files.Publish(0, Pcm(Frames + 31, 4));
        files.WriteManifest();
        var other = Hit(entry with { PayloadLength = entry.PayloadLength - 8 });
        Assert.Throws<InvalidDataException>(() => new Bridge(files.Spool, files.Manifest, Plan(other)));
        Assert.Throws<InvalidDataException>(() => new Bridge(files.Spool, null, Plan(Hit(entry))));
        Assert.Throws<InvalidDataException>(() => new PackReader(files.Entries, files.Manifest,
            Format with { SampleRate = 44100 }, 1));
        var extents = entry.Extents.ToArray();
        files.Entries[entry.Key] = entry with { Extents = extents };
        extents[1] = extents[1] with { Kind = ReusableAudioReadExtentKind.RawPayload };
        Assert.Throws<InvalidDataException>(() => files.Open(1));
        extents[1] = entry.Extents[1] with { PayloadLength = Step - 8 };
        extents[2] = entry.Extents[2] with { LogicalOffset = Header + Step - 8, PayloadLength = 32 * 8 };
        Assert.Throws<InvalidDataException>(() => files.Open(1));
    }

    [Fact]
    public void RepositioningAcrossUnalignedSegmentsRevalidatesTheRightVolumeAndStopsOnBypass()
    {
        using var files = new Files(generationBytes: Step + 2048);
        byte[] a = Pcm(Frames * 2 + 91, 1), b = Pcm(Frames * 2 + 1, 4);
        var s1 = Hit(files.Publish(1, a));
        var s2 = Hit(files.Publish(2, b), start: s1.EndFrame + 13);
        files.WriteManifest();
        var plan = Plan(s1, s2);
        using var bridge = new Bridge(files.Spool, files.Manifest, plan);
        float[] output = new float[2 * Frames];
        foreach (int pos in new[] { 0, 41, 16600, 41, 16380, 0, 16384 })
        {
            Check(bridge, s1, pos, 249, a, output);
            Check(bridge, s2, pos, 111, b, output);
        }
        Check(bridge, s2, Frames + 1, Frames, b, output);
        Check(bridge, s1, 0, 1, a, output);
        bridge.BypassReader(0);
        Assert.False(bridge.IsReadReady(s1, 1, 1));
        bridge.CompleteWritesAndWait();
        Assert.False(bridge.ReadFaulted);
        Assert.Equal(1, bridge.CompletedReads.SlotCount);
        Assert.Equal(1, bridge.CompletedReads.PeakHeld);
        Assert.Equal(0, bridge.CompletedReads.Held);
        using var disabled = new Bridge(files.Spool, files.Manifest, plan, [true]);
        disabled.CompleteWritesAndWait();
        Assert.Equal(0, disabled.CompletedReads.SlotCount);
        Assert.Equal(2, disabled.CompletedReads.Blocks); // PCM headers only
    }

    [Fact]
    public unsafe void SeekAndBypassOfOnePartialStreamPreserveItsReadySibling()
    {
        using var files = new Files(generationBytes: Step + 2048);
        const int length = 4 * Frames + 17;
        byte[] a = Pcm(length, 211), b = Pcm(length, 212);
        var moving = Hit(files.Publish(1, a));
        var stable = Hit(files.Publish(2, b), 1);
        files.WriteManifest();
        using var bridge = new Bridge(files.Spool, files.Manifest, Plan(moving, stable));
        float[] output = new float[2 * Frames];
        Check(bridge, moving, 0, 1, a, output);
        Check(bridge, stable, 0, 1, b, output);
        // Each ring ends one frame into the next Pack record. Both must
        // keep a different verified block while the second ring is full.
        Assert.True(SpinWait.SpinUntil(() =>
            bridge.IsReadReady(moving, 1, Frames) && bridge.IsReadReady(stable, 1, Frames),
            TimeSpan.FromSeconds(10)));
        foreach (int pos in new[] { Frames - 7, 0, Frames * 3 - 5, 1, length - 33, 1 })
        {
            _ = bridge.IsReadReady(moving, pos + 1, 1);
            Check(bridge, moving, pos, 33, a, output);
            Assert.True(bridge.IsReadReady(stable, 1, Frames));
        }
        _ = bridge.IsReadReady(moving, 2 * Frames + 1, 8);
        bridge.BypassReader(0);
        Assert.False(bridge.IsReadReady(moving, 2 * Frames + 1, 8));
        // No waiting, reissuing a seek, or rechecking the ready channel.
        fixed (float* ptr = output)
            Assert.True(bridge.TryReadFrames(stable, 1, ptr, Frames));
        Assert.True(MemoryMarshal.AsBytes(output.AsSpan()).SequenceEqual(b.AsSpan(Header + 8, Step)));
        for (int pos = 1 + Frames; pos < length; pos += 2399)
            Check(bridge, stable, pos, Math.Min(2399, length - pos), b, output);
        bridge.CompleteWritesAndWait();
        Assert.False(bridge.ReadFaulted);
        Assert.Equal(2, bridge.CompletedReads.PeakHeld);
        Assert.Equal(0, bridge.CompletedReads.Held);
        Assert.Equal(0, bridge.CompletedReads.Fallback);
    }

    [Fact]
    public void ShutdownReclaimsPartialReadsWithPendingSeekOrBypass()
    {
        using var files = new Files();
        var data = Pcm(4 * Frames + 31, 91);
        var segment = Hit(files.Publish(77, data));
        var plan = Plan(segment);
        files.WriteManifest();
        var output = new float[2];
        for (int n = 0; n < 32; ++n)
        {
            using var bridge = new Bridge(files.Spool, files.Manifest, plan);
            Check(bridge, segment, 0, 1, data, output);
            // This observes one frame from the second block. Neither the
            // consumer nor Dispose may return the remaining bytes to the pool.
            Assert.True(SpinWait.SpinUntil(() => bridge.IsReadReady(segment, 1, Frames),
                TimeSpan.FromSeconds(5)));
            if ((n & 1) != 0) Assert.False(bridge.IsReadReady(segment, Frames * 2 + n, 1));
            if ((n & 2) != 0) bridge.BypassReader(0);
            bridge.Dispose();
            Assert.False(bridge.ReadFaulted);
            Assert.Equal(1, bridge.CompletedReads.PeakHeld);
            Assert.Equal(0, bridge.CompletedReads.Held);
            Assert.Equal(0, bridge.CompletedReads.Fallback);
        }
    }

    [Fact]
    public async Task AbandonedPartialReadKeepsItsGenerationUntilReleaseDespiteConcurrentSameRootCleanup()
    {
        using var files = new Files();
        string root = Path.Combine(files.Folder, "sessions");
        using var first = new AudioCacheSessionStore(root, 8L << 20);
        using var second = new AudioCacheSessionStore(root, 8L << 20);
        byte[] data = Pcm(8 * Frames + 3, 114);
        string key = new('d', 64);
        Assert.True(first.PublishReusable(key, data).Published);
        using var lease = Assert.IsType<ReusableAudioReadLease>(first.AcquireReusableReadLease([key]));
        var entry = lease.Entries[key];
        ReusableAudioReadManifest.Write(files.Manifest, lease.Entries.Values);
        var segment = Hit(entry);
        using var reader = new Bridge(files.Spool, files.Manifest, Plan(segment));
        float[] batch = new float[2 * Frames];
        Check(reader, segment, 0, 257, data, batch);
        string packPath = entry.Extents[0].Path;
        first.Dispose();
        using var started = new ManualResetEventSlim();
        var cleanup = Task.Run(() =>
        {
            started.Set();
            for (int i = 0; i < 16; ++i)
                Assert.Equal(0, second.ClearInactiveSessions());
        });
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        Check(reader, segment, 257, Frames, data, batch);
        Check(reader, segment, Frames * 5 + 11, Frames, data, batch);
        Check(reader, segment, 0, 1, data, batch);
        reader.Dispose();
        await cleanup.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(File.Exists(packPath));
        Assert.Equal(0, reader.CompletedReads.Held);
        Assert.False(reader.ReadFaulted);
        lease.Dispose();
        Assert.False(File.Exists(packPath));
    }

    private static unsafe void Check(Bridge bridge, MidiSegmentRenderPlan segment, int pos,
        int count, byte[] expected, float[] samples)
    {
        long start = segment.StartFrame + pos;
        long deadline = Environment.TickCount64 + 10000;
        while (!bridge.IsReadReady(segment, start, count))
        {
            if (bridge.ReadFaulted || Environment.TickCount64 >= deadline)
                throw new TimeoutException($"Cannot read at {pos}.", bridge.ReadFault);
            Thread.Yield();
        }
        fixed (float* destination = samples)
        {
            if (!bridge.TryReadFrames(segment, start, destination, count)
                || !MemoryMarshal.AsBytes(samples.AsSpan(0, count * 2))
                    .SequenceEqual(expected.AsSpan(Header + pos * 8, count * 8)))
                throw new InvalidOperationException($"Wrong PCM at {pos}.");
        }
    }

    private static void FlipByte(string path, long offset)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        file.Position = offset;
        int value = file.ReadByte();
        Assert.True(value >= 0);
        file.Position = offset;
        file.WriteByte((byte)(value ^ 1));
    }

    private static MidiSegmentRenderPlan Hit(ReusableAudioReadEntry entry, int index = 0, long start = 0) =>
        new(index + 1, start + index + 1, index, start, start + (entry.PayloadLength - Header) / 8,
            entry.Key, entry.Key, -2, true);

    private static MidiRenderPlan Plan(params MidiSegmentRenderPlan[] hits) =>
        new(48000, hits.Max(x => x.EndFrame), [], hits.Select(x => x.TrackId).Distinct().ToArray(), segments: hits);

    private static byte[] Pcm(int frames, int seed)
    {
        byte[] data = new byte[Header + frames * 8];
        AudioPcmCachePayload.WriteHeader(data, Format, frames);
        var random = new Random(seed);
        var pcm = MemoryMarshal.Cast<byte, float>(data.AsSpan(Header));
        for (int i = 0; i < pcm.Length; ++i)
            pcm[i] = random.NextSingle() - 0.5f;
        return data;
    }

    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("midora-pack-read-");
        private readonly AudioCachePackStore _store;
        public readonly Dictionary<string, ReusableAudioReadEntry> Entries = new(StringComparer.Ordinal);
        public string Folder => _directory.FullName;
        public string Manifest => Path.Combine(_directory.FullName, "reads.marm");
        public string Spool => Path.Combine(_directory.FullName, "spool");

        public Files(long generationBytes = 1L << 30)
        {
            _store = new(_directory.FullName, 1L << 30, generationBytes);
            File.Create(Spool).Dispose();
        }

        public ReusableAudioReadEntry Publish(int i, byte[] bytes)
        {
            string key = i.ToString("x64");
            using var stream = new MemoryStream(bytes, writable: false);
            _store.Publish(key, stream, bytes.Length, true);
            Assert.True(_store.TryGetReadEntry(key, out var entry));
            Entries.Add(key, entry!);
            return entry!;
        }

        public PackReader Open(int streams) => new(Entries, Manifest, Format, streams);
        public void WriteManifest() => ReusableAudioReadManifest.Write(Manifest, Entries.Values);
        public void Dispose()
        {
            _store.Dispose();
            _directory.Delete(recursive: true);
        }
    }
}
