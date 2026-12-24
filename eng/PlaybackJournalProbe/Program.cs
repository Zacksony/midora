using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Midora.Audio;
using Midora.AudioDevice;
using Midora.PlaybackChecks;
using static Midora.Audio.AudioCachePackStore;

internal static partial class Program
{
    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Journal verification failed.");
    }

    private static void Log(object row) => Console.WriteLine(JsonSerializer.Serialize(row));

    public static int Main(string[] args)
    {
        try
        {
            Require(Environment.Is64BitProcess && OperatingSystem.IsWindows()
                && Path.GetFileName(Environment.ProcessPath) == "dotnet.exe");
            Require(args.Length == 1 && args[0] is "guard" or "child" or "coordination" or "race" or "peer"
                or "volume-fault" or "rollback");
            string root = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
            Require(Path.GetFileName(root) == "journal-probe" && File.Exists(Path.Combine(root, "subject.json")));
            if (args[0] is "guard" or "coordination" or "volume-fault")
                return MemoryGuard.Run([Directory.GetParent(root)!.FullName, "8192", "2048",
                    Environment.ProcessPath!, typeof(Program).Assembly.Location,
                    args[0] switch { "guard" => "child", "volume-fault" => "rollback", _ => "race" }]);
            string work = Path.Combine(root, ".tmp");
            if (args[0] == "peer") return Respond(work);
            Require(!Directory.Exists(work));
            if (args[0] == "race") return VerifyCoordinatedAdoption(work);
            if (args[0] == "rollback")
            {
                Require(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace >= 9L << 30);
                var result = VerifyVolumeRollback(work);
                int residual = Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Count();
                Require(residual == 0);
                Log(new { test = "rollback", result, residual });
                return 0;
            }
            using var process = Process.GetCurrentProcess();
            foreach (int channels in new[] { 1, 16 })
                foreach (int seconds in new[] { 60, 600, 1800 })
                {
                    Require(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace >=
                        (8L << 30) + 48_000L * channels * seconds * 8);
                    Check(work, channels, seconds, process);
                    Require(!Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Any());
                }
            Log(new { test = "complete", cases = 6, rejected = 30 });
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static void Check(string work, int channels, int seconds, Process process)
    {
        long frames = seconds * 48_000L;
        long length = AudioPcmCachePayload.HeaderByteCount + 8 * frames;
        int blocks = checked((int)ComputeBlockCount(length));
        using var store = new AudioCacheSessionStore(work, 16L << 30);
        using var spool = store.CreateRecoverySpool(0);
        string path = spool.CreateJournalDirectory();
        var generation = spool.JournalIdentity!.Value;
        string[] keys = Enumerable.Range(1, channels).Select(i => i.ToString("x64")).ToArray();
        byte[] pcm = new byte[BlockPayloadBytes];
        byte[] head = new byte[AudioPcmCachePayload.HeaderByteCount];
        AudioPcmCachePayload.WriteHeader(head, new(48_000, 2, AudioSampleFormat.Float32), frames);
        var original = Snapshot.Of(process);
        using (var writer = new AudioCachePackJournalWriter(path))
        {
            for (int block = 0; block < blocks; block++)
                for (int i = 0; i < channels; i++)
                    writer.WriteBlock(keys[i], block, blocks, length, Sample(pcm, head, i, block, length));
            writer.Complete();
        }
        var generated = Snapshot.Of(process);
        string[] files = Directory.GetFiles(path, AudioCachePackJournal.JournalFilePattern).Order().ToArray();
        string index = Path.Combine(path, AudioCacheJournalDirectory.Name);
        long disk = files.Sum(f => new FileInfo(f).Length);
        long directory = new FileInfo(index).Length;
        Require(disk == channels * ComputeRecordLength(length) + files.Length * PackHeaderSize);
        Require(directory == (channels * blocks + files.Length + 2) * (long)EntryHeaderSize);

        // Independent, old physical-header scan. No offsets are shared.
        var old = Reader.Run(files, keys, 1, FileOptions.RandomAccess);
        var scanned = Snapshot.Of(process);
        var current = PrepareJournal(path, generation, keys, null);
        var prepared = Snapshot.Of(process);
        Require(old.keys == channels && current.Entries.Length == channels
            && current.Volumes.Length == files.Length && old.blocks == blocks * channels
            && current.Entries.Sum(e => e.Bytes) == old.total);
        foreach (var item in current.Entries)
        {
            int i = Array.IndexOf(keys, item.Key);
            Require(i >= 0 && item.Length == length && item.Blocks.Length == blocks);
            for (int j = 0; j < blocks; j++)
            {
                var expected = old.extents[i * blocks + j];
                var actual = item.Blocks[j];
                Require(expected.FileIndex == actual.Generation && expected.RecordOffset == actual.RecordOffset
                    && expected.PayloadLength == actual.PayloadLength && expected.RecordLength == actual.RecordLength);
            }
        }
        CheckDamaged(index, files[^1], () => PrepareJournal(path, generation, keys, null));
        var verified = Snapshot.Of(process);
        store.AdoptReusableAudioPackJournals(spool, path, keys);
        var adopted = Snapshot.Of(process);
        var snap = store.GetSnapshot();
        Require(snap.JournalPublishedEntryCount == channels && snap.ReusableBytes == old.total
            && !Directory.Exists(path) && snap.TransientBytes == 0 && snap.PeakTransientBytes == disk + directory);
        using var lease = store.AcquireReusableReadLease(keys)!;
        using var streams = new Packs();
        for (int i = 0; i < channels; i++)
            for (int block = 0; block < blocks; block++)
                streams.Compare(lease.Entries[keys[i]].Extents[block], old.extents[i * blocks + block],
                    Sample(pcm, head, i, block, length));
        Log(new { test = "paired", channels, seconds, blocks = old.blocks, volumes = files.Length, disk,
            directory, snap.PeakTransientBytes, snap.ReusableBytes, rejected = 5, checkedPcmBytes = length * channels,
            generate = generated.Minus(original), legacy = scanned.Minus(generated), parse = prepared.Minus(scanned),
            adopt = adopted.Minus(verified), verify = Snapshot.Of(process).Minus(adopted) });
    }

    private static ReadOnlySpan<byte> Sample(byte[] pcm, byte[] header, int owner, int block, long length)
    {
        if (block == 0) return header;
        int size = (int)Math.Min(pcm.Length, length - header.Length - (block - 1L) * pcm.Length);
        // Different, finite stereo frame at both ends distinguishes swaps
        // between equal-sized owners, blocks and volumes.
        pcm.AsSpan(0, size).Clear();
        BinaryPrimitives.WriteSingleLittleEndian(pcm, owner / 16f);
        BinaryPrimitives.WriteSingleLittleEndian(pcm.AsSpan(4), block / 8192f);
        BinaryPrimitives.WriteSingleLittleEndian(pcm.AsSpan(size - 4), -block / 8192f);
        return pcm.AsSpan(0, size);
    }

    private static void CheckDamaged(string path, string volume, Func<PreparedJournal> read)
    {
        const int R = EntryHeaderSize;
        byte[] original = File.ReadAllBytes(path);
        using var last = File.OpenRead(volume);
        last.Position = last.Length - 1;
        byte saved = checked((byte)last.ReadByte());
        last.Dispose();
        for (int scenario = 0; scenario < 5; scenario++)
        {
            byte[] data = original.ToArray();
            switch (scenario)
            {
                case 0: data[R + 12] ^= 1; break;
                case 1: data[R + 65] ^= 1; break;
                case 2: Array.Resize(ref data, data.Length - 1); break;
                case 3:
                    Array.Copy(data, R, data, 2 * R, R);
                    SHA256.HashData(data.AsSpan(0, data.Length - 32), data.AsSpan(data.Length - 32));
                    break;
                case 4:
                    using (var tail = File.OpenWrite(volume)) tail.SetLength(tail.Length - 1);
                    break;
            }
            File.WriteAllBytes(path, data);
            try
            {
                _ = read();
                throw new InvalidOperationException($"Corrupt journal accepted: {scenario}");
            }
            catch (InvalidDataException) { }
            if (scenario == 4)
            {
                using var tail = File.OpenWrite(volume);
                tail.Position = tail.Length;
                tail.WriteByte(saved);
            }
        }
        File.WriteAllBytes(path, original);
    }

    private sealed class Packs : IDisposable
    {
        private readonly byte[] _block = new byte[BlockPayloadBytes + EntryHeaderSize];
        private readonly Dictionary<string, FileStream> _handles = new();

        internal void Compare(ReusableAudioReadExtent extent, Reader.JournalExtent old, ReadOnlySpan<byte> expected)
        {
            if (!_handles.TryGetValue(extent.Path, out var stream))
            {
                stream = new FileStream(extent.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.RandomAccess);
                _handles.Add(extent.Path, stream);
            }
            Require(Path.GetFileName(extent.Path) == $"pack-{old.FileIndex + 2:D8}.mcap"
                && old.RecordOffset == extent.FileOffset && extent.PayloadLength == expected.Length);
            stream.Position = extent.FileOffset;
            Span<byte> block = _block.AsSpan(0, EntryHeaderSize + expected.Length);
            stream.ReadExactly(block);
            Require(block[EntryHeaderSize..].SequenceEqual(expected));
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(expected, digest);
            Require(block[64..96].SequenceEqual(digest) && extent.Checksum == AudioBlockDigest.From(digest));
        }

        public void Dispose()
        {
            foreach (var stream in _handles.Values) stream.Dispose();
        }
    }
}
