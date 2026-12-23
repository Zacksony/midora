using Midora.Audio;
using Midora.AudioDevice;
using System.Diagnostics;

namespace Midora.PlaybackChecks;

public static partial class CacheBench
{
    public static void Journal(string directory, int index, Action<object> log)
    {
        // 0: matrix, 1/2: fresh files, opposite order. No attempt to evict OS pages.
        using var proc = Process.GetCurrentProcess();
        (int, int)[] sizes = index switch
        {
            0 => [(1, 60), (1, 600), (1, 1800), (16, 600)],
            1 or 2 => [(1, 1), (16, 600)],
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        foreach (var (n, sec) in sizes)
        {
            long frames = 48000L * sec;
            long length = frames * 8 + AudioPcmCachePayload.HeaderByteCount;
            var keys = Enumerable.Range(1, n).Select(i => i.ToString("x64")).ToArray();
            using var session = new AudioCacheSessionStore(directory, 16L << 30);
            var spool = session.CreateRecoverySpool(0, true); spool.ReleaseFileHandleForExternalUse();
            var dir = AudioCachePackJournal.GetDirectoryPath(spool.Path);
            int blocks = (int)AudioCachePackStore.ComputeBlockCount(length);
            byte[] buf = new byte[AudioCachePackStore.BlockPayloadBytes];
            byte[] head = new byte[AudioPcmCachePayload.HeaderByteCount];
            AudioPcmCachePayload.WriteHeader(head, new(48000, 2, AudioSampleFormat.Float32), frames);
            double gen = Now;
            using (var writer = new AudioCachePackJournalWriter(dir))
            {
                foreach (var k in keys)
                {
                    writer.WriteBlock(k, 0, blocks, length, head);
                    long remain = length - head.Length;
                    for (int i = 1; i < blocks; i++)
                    {
                        int count = (int)Math.Min(remain, buf.Length);
                        writer.WriteBlock(k, i, blocks, length, buf.AsSpan(0, count));
                        remain -= count;
                    }
                    if (remain != 0) throw new Exception();
                }
                writer.Complete();
            }
            var paths = Directory.GetFiles(dir, AudioCachePackJournal.JournalFilePattern).Order().ToArray();
            log(new { test = "generate", n, sec, gen = Ms(gen), length, blocks, files = paths.Length });
            var trials = new[] { (65536, FileOptions.SequentialScan), (1, FileOptions.RandomAccess), (1, FileOptions.SequentialScan), (4096, FileOptions.RandomAccess), (96, FileOptions.RandomAccess) };

            Reader.JournalExtent[]? gold = null;
            (int, FileOptions)[][] orders = index switch
            {
                0 => new[] { trials, trials.Reverse().ToArray(), trials },
                1 => [[trials[2], trials[0], trials[0], trials[2]]],
                _ => [[trials[0], trials[2], trials[2], trials[0]]]
            };
            int position = 0;
            for (int iter = 0; iter < orders.Length; iter++)
            {
                foreach (var (buffer, opt) in orders[iter])
                {
                    var a = Snapshot.Of(proc);
                    double t = Now;
                    var v = Reader.Run(paths, keys, buffer, opt);
                    double ms = Ms(t);
                    var b = Snapshot.Of(proc);
                    if (v.keys != n || v.blocks != n * blocks || v.total != n * AudioCachePackStore.ComputeRecordLength(length)) throw new Exception("counts");

                    if (gold != null && !gold.AsSpan().SequenceEqual(v.extents)) throw new InvalidDataException("Different extents");
                    gold = v.extents;
                    log(new { test = "read", n, sec, index, iter, position = position++, v.keys, v.total, v.blocks, buffer, opt = opt.ToString(), ms, io = b.Minus(a) });
                }
            }
            var u = Snapshot.Of(proc);
            double t0 = Now;
            session.AdoptReusableAudioPackJournals(spool, dir, keys);
            var elapsed = Ms(t0);
            var st = session.GetSnapshot(); if (st.JournalPublishedEntryCount != n) throw new InvalidOperationException("failed " + st.Warning);
            log(new { test = "real", n, sec, elapsed, st.JournalPublishedEntryCount, st.JournalPublishedLiveBytes, io = Snapshot.Of(proc).Minus(u) });
        }


    }
}
