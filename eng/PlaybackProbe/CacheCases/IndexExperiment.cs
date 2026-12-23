using System.Diagnostics;
using Midora.Audio;
using static Midora.Audio.AudioCachePackStore;
using Midora.AudioDevice;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Midora.PlaybackChecks;

// Historical header-only experiment. No product index is created or consumed.
public static partial class CacheBench
{
    public static void MeasureIndex(string directory, Action<object> log)
    {
        using var proc = Process.GetCurrentProcess();
        foreach (int channels in new[] { 1, 16 })
            foreach (int sec in new[] { 60, 600, 1800 })
            {
                var item = $"{channels}x{sec}";
                long frames = 48000L * sec, bytes = frames * 8, full = bytes + AudioPcmCachePayload.HeaderByteCount;
                int blocks = (int)ComputeBlockCount(full);
                var keys = Enumerable.Range(1, channels).Select(i => i.ToString("x64")).ToArray();
                byte[] pcm = new byte[BlockPayloadBytes], head = new byte[AudioPcmCachePayload.HeaderByteCount];
                new Random(15).NextBytes(pcm);
                AudioPcmCachePayload.WriteHeader(head, new(48000, 2, AudioSampleFormat.Float32), frames);
                var buf = new byte[96];
                var expect = new Dictionary<(string key, int n), (int index, long pos, int size)>();
                var sizes = new List<long> { PackHeaderSize };
                int file = 0;
                using var tmp = new FileStream(Path.Combine(directory, $"{Guid.NewGuid():N}.headers"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 65536, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
                for (int i = 0; i < blocks; i++)
                {
                    int size = i == 0 ? head.Length : (int)Math.Min(BlockPayloadBytes, bytes - (long)(i - 1) * BlockPayloadBytes);
                    AudioCachePackJournal.WriteEntryHeader(buf, keys[0], i, blocks, full, i == 0 ? head : pcm.AsSpan(0, size));
                    foreach (var k in keys)
                    {
                        Convert.FromHexString(k).CopyTo(buf, 32);
                        if (sizes[file] + 96 + size > MaximumGenerationBytes) { file++; sizes.Add(PackHeaderSize); }
                        expect.Add((k, i), (file, sizes[file], size));
                        sizes[file] += 96 + size;
                        tmp.Write(buf);
                    }
                }
                tmp.Flush(true);
                tmp.Position = 0;
                byte[] digest = SHA256.HashData(tmp);
                int rejected = 0;
                for (int i = 0; i < 6; i++)
                {
                    tmp.Position = 0;
                    var prev = Snapshot.Of(proc);
                    var t = Now;
                    var records = Parse(tmp, digest, sizes, keys);
                    double ms = Ms(t);
                    var io = Snapshot.Of(proc).Minus(prev);
                    if (records.Count != expect.Count || records.Any(r => expect[r.Key] != r.Value)) throw new Exception("extent");
                    log(new { test = "index", item, channels, sec, i, blocks, bytes = tmp.Length, records = records.Count, files = sizes.Count, ms, io });
                }
                tmp.Position = 0; byte[] data = new byte[tmp.Length]; tmp.ReadExactly(data);
                for (int j = 0; j < 5; j++) try
                    {
                        var copy = data.ToArray();
                        if (j == 0) copy[12] ^= 1;
                        if (j == 1) copy[65] ^= 1;
                        if (j == 2) Array.Resize(ref copy, copy.Length - 1);
                        if (j == 3) Array.Copy(copy, 0, copy, 96, 96);
                        if (j == 4) sizes[^1]--;
                        Parse(new MemoryStream(copy), j <= 2 ? digest : SHA256.HashData(copy), sizes, keys);
                    }
                    catch (InvalidDataException) { rejected++; }
                if (rejected != 5) throw new Exception("accepted corrupt");
                log(new { test = "corruption", item, rejected });
            }
    }
    static Dictionary<(string key, int n), (int index, long pos, int size)> Parse(Stream s, byte[] digest, List<long> sizes, string[] keys)
    {
        if (s.Length % 96 != 0 || s.Length > 64 * 1024 * 1024) throw new InvalidDataException();
        byte[] headers = GC.AllocateUninitializedArray<byte>((int)s.Length); s.ReadExactly(headers);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(headers), digest)) throw new InvalidDataException();
        var ids = keys.ToHashSet(StringComparer.Ordinal);
        var counts = new Dictionary<string, (long len, int total, int seen)>();
        var records = new Dictionary<(string, int), (int, long, int)>();
        int generation = 0; long offset = PackHeaderSize;
        for (int i = 0; i < headers.Length; i += 96)
        {
            if (offset == sizes[generation]) { if (++generation >= sizes.Count) throw new InvalidDataException(); offset = PackHeaderSize; }
            ReadOnlySpan<byte> h = headers.AsSpan(i, 96);
            int b = BinaryPrimitives.ReadInt32LittleEndian(h[8..]), n = BinaryPrimitives.ReadInt32LittleEndian(h[12..]);
            long length = BinaryPrimitives.ReadInt64LittleEndian(h[16..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(h[24..]);
            string key = Convert.ToHexStringLower(h[32..64]);
            int hdr = AudioPcmCachePayload.HeaderByteCount;
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != EntryMagic || BinaryPrimitives.ReadInt32LittleEndian(h[4..]) != AudioCachePackStore.Version ||
               BinaryPrimitives.ReadInt32LittleEndian(h[28..]) != 0 || length < hdr || n != ComputeBlockCount(length) || b < 0 || b >= n ||
               size != (b == 0 ? hdr : Math.Min(BlockPayloadBytes, length - hdr - (long)(b - 1) * BlockPayloadBytes)) ||
               offset + size + 96 > sizes[generation] || !ids.Contains(key) || !records.TryAdd((key, b), (generation, offset, size))) throw new InvalidDataException();
            var count = counts.GetValueOrDefault(key);
            if (count.seen != 0 && (count.len != length || count.total != n)) throw new InvalidDataException();
            counts[key] = (length, n, count.seen + 1);
            offset += 96 + size;
        }
        if (offset != sizes[^1] || generation != sizes.Count - 1 || ids.Count != counts.Count || counts.Any(x => x.Value.total != x.Value.seen)) throw new InvalidDataException();
        return records;
    }
}
