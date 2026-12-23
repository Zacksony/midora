using System.Diagnostics;
using System.Reflection;
using Midora.Audio;
using Midora.Audio.Bass;
using Midora.AudioDevice;

namespace Midora.PlaybackChecks;

// Invoked exclusively by the guarded, silent test executable. All files are
// isolated journals, never the user's session or the installed audio cache.
public static partial class CacheBench
{
    private static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;
    private static double Ms(double start) => Math.Round(Now - start, 3);
    public static void ReadSlices(string directory, int repeat, Action<object> log)
    {
        var channels = 16; int step = AudioCachePackStore.BlockPayloadBytes;
        int hdr = AudioPcmCachePayload.HeaderByteCount;
        int frames = 2 * 48000 + 937; // partial final record
        long length = frames * 8 + hdr;
        var keys = Enumerable.Range(1, channels).Select(i => i.ToString("x64")).ToArray();
        using var proc = Process.GetCurrentProcess();
        using var session = new AudioCacheSessionStore(directory, 16L << 30);
        var spool = session.CreateRecoverySpool(0, true); spool.ReleaseFileHandleForExternalUse();
        var dir = AudioCachePackJournal.GetDirectoryPath(spool.Path);
        int blocks = (int)AudioCachePackStore.ComputeBlockCount(length);
        byte[] head = new byte[hdr];
        AudioPcmCachePayload.WriteHeader(head, new(48000, 2, AudioSampleFormat.Float32), frames);
        byte[][] wanted = keys.Select((k, i) => { var x = new byte[frames * 8]; new Random(19 + i).NextBytes(x); return x; }).ToArray();
        using (var writer = new AudioCachePackJournalWriter(dir))
        {
            foreach (var k in keys) writer.WriteBlock(k, 0, blocks, length, head);
            for (int i = 1; i < blocks; i++) for (int ch = 0; ch < channels; ch++)
                writer.WriteBlock(keys[ch], i, blocks, length, wanted[ch].AsSpan((i - 1) * step, Math.Min(step, frames * 8 - (i - 1) * step)));
            writer.Complete();
        }
        session.AdoptReusableAudioPackJournals(spool, dir, keys);
        using var lease = session.AcquireReusableReadLease(keys)!;
        var type = typeof(SegmentPcmCacheIoBridge).GetNestedType("ReusableAudioPackReader", BindingFlags.NonPublic)!;
        using var reader = (IDisposable)Activator.CreateInstance(type, lease.Entries)!;
        var load = type.GetMethod("ReadExactly", BindingFlags.Instance | BindingFlags.Public)!.CreateDelegate<Read>(reader);
        byte[][] slots = keys.Select(_ => new byte[step]).ToArray();
        byte[] scratch = new byte[step];
        foreach (int chunk in new[] { 512, 16384, 257, 2400, 4096 }) foreach (bool hold in repeat % 2 == 1 ? new[] { true, false } : new[] { false, true })
        {
            int calls = 0;
            var prev = Snapshot.Of(proc); var start = Now;
            for (int offset = 0; offset < frames * 8; offset += step)
            {
                int count = Math.Min(step, frames * 8 - offset);
                for (int pos = 0; pos < count; pos += chunk * 8)
                {
                    int bytes = Math.Min(chunk * 8, count - pos);
                    for (int ch = 0; ch < channels; ch++)
                    {
                        if (!hold) { load(keys[ch], hdr + offset + pos, scratch.AsSpan(0, bytes)); calls++; }
                        else
                        {
                            if (pos == 0) { load(keys[ch], hdr + offset, slots[ch].AsSpan(0, count)); calls++; }
                            slots[ch].AsSpan(pos, bytes).CopyTo(scratch);
                        }
                        if (!scratch.AsSpan(0, bytes).SequenceEqual(wanted[ch].AsSpan(offset + pos, bytes))) throw new Exception();
                    }
                }
            }
            double ms = Ms(start); var io = Snapshot.Of(proc).Minus(prev);
            log(new { test = "cache", repeat, chunk, hold, calls, channels, frames, blocks, ms, io });
        }

    }
    private delegate void Read(string key, long position, Span<byte> dest);
}
