using System.Buffers.Binary;
using Midora.Audio;
using Midora.AudioDevice;
using static Midora.Audio.AudioCachePackStore;

internal static partial class Program
{
    // Exercise the real 2 GiB rollover. One new owner fits entirely on the
    // first volume; neither may become visible if moving the second fails.
    private static object VerifyVolumeRollback(string work)
    {
        const long quota = 4L << 30;
        const int blocks = 16_384;
        const int headerBytes = AudioPcmCachePayload.HeaderByteCount;
        const long payload = (long)blocks * BlockPayloadBytes + headerBytes;
        string large = new('a', 64), small = new('b', 64), old = new('c', 64);
        AudioFormat format = new(48_000, 2, AudioSampleFormat.Float32);
        byte[] original = AudioPcmCachePayload.Encode(format, [0.25f, 0.75f, -1, 0.5f]);
        long cost = ComputeRecordLength(original.Length);
        using var store = new AudioCacheSessionStore(work, quota);
        using (var stream = new MemoryStream(original))
            Require(store.PublishReusable(old, stream, stream.Length).Published);
        using var lease = store.AcquireReusableReadLease([old])!;
        string oldPath = lease.Entries[old].Extents[0].Path;
        var before = store.GetSnapshot();
        Require(before.ReusableBytes == cost && before.PackFileCount == 1 && before.DeadReusableBytes == 0);
        using var spool = store.CreateRecoverySpool(0);
        string directory = spool.CreateJournalDirectory();
        using (var writer = new AudioCachePackJournalWriter(directory))
        {
            writer.WriteBlock(small, 0, 2, original.Length, original.AsSpan(0, headerBytes));
            writer.WriteBlock(small, 1, 2, original.Length, original.AsSpan(headerBytes));
            byte[] header = new byte[headerBytes], block = new byte[BlockPayloadBytes];
            AudioPcmCachePayload.WriteHeader(header, format, (payload - headerBytes) / 8);
            writer.WriteBlock(large, 0, blocks + 1, payload, header);
            for (int i = 1; i <= blocks; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(block, i);
                writer.WriteBlock(large, i, blocks + 1, payload, block);
            }
            writer.Complete();
        }
        string[] volumes = Directory.GetFiles(directory, "*.mcap").Order().ToArray();
        Require(volumes.Length == 2);
        long first = new FileInfo(volumes[0]).Length, second = new FileInfo(volumes[1]).Length;
        long index = new FileInfo(Path.Combine(directory, AudioCacheJournalDirectory.Name)).Length;
        string conflict = Path.Combine(store.SessionPath, "reusable", "pack-00000003.mcap");
        Require(!Path.Exists(conflict));
        Directory.CreateDirectory(conflict);
        try
        {
            store.AdoptReusableAudioPackJournals(spool, directory, [large, small]);
            Require(Directory.Exists(conflict));
        }
        finally { Directory.Delete(conflict); }

        var failed = store.GetSnapshot();
        Require(failed.RetentionState == AudioCacheRetentionState.DisabledByWriteFailure
            && failed.Warning.Code == AudioCacheWarningCode.AudioCacheRetentionDisabled
            && failed.JournalPublishedEntryCount == 0 && failed.JournalPublishedLiveBytes == 0
            && failed.TransientBytes == 0 && failed.PeakTransientBytes == first + second + index
            && !Directory.Exists(directory) && !File.Exists(spool.Path)
            && failed.ReusableBytes == cost && failed.PackFileCount == 2
            && failed.PhysicalReusableBytes == before.PhysicalReusableBytes + first
            && failed.DeadReusableBytes == first - PackHeaderSize);
        var balance = store.ReadSharedBudget();
        Require(balance == new ReusableBudget(cost, 0, quota));
        using var unexpected = store.AcquireReusableReadLease([large, small]);
        Require(unexpected is null && !store.TryReadReusable(small, out _));
        Require(store.TryReadReusable(old, out var hit) && original.SequenceEqual(hit));
        Require(store.TryCompactReusable(true, TimeSpan.Zero)
            && store.GetSnapshot().CompactionPending && File.Exists(oldPath));
        lease.Dispose();
        Require(SpinWait.SpinUntil(() => store.GetSnapshot() is
            { CompactionPending: false, DeadReusableBytes: 0, PackFileCount: 1 }, 15_000));
        var final = store.GetSnapshot();
        Require(!File.Exists(oldPath) && final.PhysicalReusableBytes == before.PhysicalReusableBytes
            && store.ReadSharedBudget() == balance && store.TryReadReusable(old, out hit)
            && original.SequenceEqual(hit));
        using var compacted = store.AcquireReusableReadLease([old])!;
        var previous = lease.Entries[old].Extents;
        var relocated = compacted.Entries[old].Extents;
        Require(relocated.Count == 2 && previous.Count == relocated.Count);
        for (int i = 0; i < relocated.Count; i++)
        {
            var record = relocated[i];
            Require(record.Path != oldPath && File.Exists(record.Path)
                && record == (previous[i] with { Path = record.Path })
                && record.Checksum == AudioBlockDigest.From(System.Security.Cryptography.SHA256.HashData(
                    original.AsSpan(checked((int)record.LogicalOffset), checked((int)record.PayloadLength)))));
        }
        return new
        {
            first, second, index, balance.Live, balance.Reserved, failed.PeakTransientBytes,
            failed.DeadReusableBytes, failed.JournalPublishedEntryCount, failed.TransientBytes,
            compacted = final.PhysicalReusableBytes, oldHit = true
        };
    }
}
