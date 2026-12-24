using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Midora.Audio;
using Midora.Audio.Bass;
using Midora.AudioDevice;
using Midora.Midi;

// Decode only. No WASAPI, endpoint, recording, or user project. Cold, hot and
// mixed paths use the identical two-source sample schedule and hardware limits.
internal static class Program
{
    private const int Rate = 48000;
    private static readonly string Root = AppContext.BaseDirectory;
    private static readonly string Native = Path.Combine(Root, "audio-worker");

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    public static int Main(string[] args)
    {
        try
        {
            Require(args is ["guard" or "child"] && Environment.Is64BitProcess && OperatingSystem.IsWindows()
                && Path.GetFileName(Environment.ProcessPath) == "dotnet.exe"
                && File.Exists(Path.Combine(Root, "subject.json")), "Use the guarded stem runner.");
            if (args[0] == "guard")
                return MemoryGuard.Run([Directory.GetParent(Path.TrimEndingDirectorySeparator(Root))!.FullName,
                    "8192", "2048", Environment.ProcessPath!, typeof(Program).Assembly.Location, "child"]);

            NativeLibrary.Load(Path.Combine(Native, "bass.dll"));
            NativeLibrary.Load(Path.Combine(Native, "bassmidi.dll"));
            string? bank = Environment.GetEnvironmentVariable("MIDORA_VI_TEST_BANK");
            bool large = string.IsNullOrEmpty(bank);
            Require(new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace >= (12L << 30), "Insufficient disk reserve.");
            SoundFontConfiguration font = large ? new(Tone(), new SoundFontTarget(0, 0, 0)) : new(bank!, null);
            Verify(large, font);
            // The exchange manifests are owned by the harness, not the renderer.
            // The store must reclaim all spool, journal and Pack files itself.
            Require(!Directory.EnumerateFiles(Path.Combine(Root, ".tmp"), "*", SearchOption.AllDirectories).Any(),
                "Temporary playback data survived store disposal.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static string Tone()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Root, "generated")).FullName;
        string font = Path.Combine(dir, "test.sfz");
        if (File.Exists(font)) return font;
        using (var w = new BinaryWriter(File.Create(Path.Combine(dir, "tone.wav"))))
        {
            const int n = 9600;
            w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8);
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(n * 2);
            for (int i = 0; i < n; i++) w.Write((short)(11500 * Math.Sin(2 * Math.PI * 261.63 * i / 48000) * Math.Min(1, Math.Min(i, n - i) / 100d)));
        }
        File.WriteAllText(font, "<region> sample=tone.wav lokey=0 hikey=127 pitch_keycenter=60 ampeg_release=0.002\n");
        return font;
    }

    private static MidiRenderPlan Build(int frames, bool nextGeneration = false)
    {
        var events = new List<ScheduledMidiMessage>();
        var fragments = new MidiUnitFragmentRenderPlan[2];
        var segments = new MidiSegmentRenderPlan[2];
        for (byte i = 0; i < 2; i++)
        {
            var part = new List<ScheduledMidiMessage>();
            void Add(int at, Func<byte, MidiMessage> midi)
            {
                part.Add(new(at, midi(0), i));
                events.Add(new(at, midi(i), i));
            }

            Add(0, ch => MidiMessage.ProgramChange(ch, 0));
            // 2896 s passes a combined 2 GiB. Use coprime periods so equal
            // size blocks cannot line up solely because their lengths match.
            int count = 0;
            for (int t = 811 * i; t + 11800 < frames; t += i == 0 ? 9713 : 10007)
            {
                byte key = (byte)(42 + 17 * i + (count++ % 13));
                Add(t, ch => MidiMessage.NoteOn(ch, key, 37));
                Add(t + 4801, ch => MidiMessage.NoteOff(ch, key));
            }
            Add(frames - 3601, ch => MidiMessage.NoteOn(ch, (byte)(51 + 20 * i), 58));
            Add(frames - 19, ch => MidiMessage.NoteOff(ch, (byte)(51 + 20 * i)));
            string hash = new(i == 1 && nextGeneration ? 'c' : (char)('a' + i), 64);
            fragments[i] = new(0, i, 1 + i, 3 + i, 5 + i, 7 + i, 9 + i, i, 0, frames, hash, part.ToArray());
            segments[i] = new(1 + i, 3 + i, i, 0, frames, hash);
        }
        return new(Rate, frames, [new MidiPortRenderPlan(0, events.OrderBy(e => e.SampleFrame).ToArray())],
            sourceIds: [1, 2], unitFragments: fragments, segments: segments);
    }

    private static void Verify(bool large, SoundFontConfiguration font)
    {
        int frames = (large ? 2896 : 7) * Rate + 1433;
        var plan = Build(frames);
        var fonts = new[] { font };
        string identity = SoundFontSetDefinition.Create(fonts).CacheIdentity;
        string cache = Path.Combine(Root, ".tmp", "AudioCache");
        string exchange = Directory.CreateDirectory(Path.Combine(Root, ".tmp", "AudioWorkerExchange")).FullName;
        using var golden = new FileStream(Path.Combine(exchange, "reference.tmp"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 128 * 1024, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        using var store = new AudioCacheSessionStore(cache, 5L << 30);
        var access = new CacheAccess(store);
        for (int pass = 0; pass < 5; ++pass)
        {
            // Keep the audio identical, but advance the second owner's identity.
            // InvalidateReusable is the damage path, not a normal source edit.
            if (pass == 3) plan = Build(frames, nextGeneration: true);
            int expected = pass switch { 0 or 1 => 0, 3 => 1, _ => 2 };
            string folder = Directory.CreateDirectory(Path.Combine(exchange, pass.ToString())).FullName;
            using var stage = pass == 0 ? null : AudioSegmentCacheStaging.Create(plan, access, identity, Native, 500, folder)
                ?? throw new InvalidOperationException("No Segment staging.");
            var current = stage?.Plan ?? plan;
            int hits = current.Segments.ToArray().Count(x => x.PcmCacheHit);
            Require(hits == expected, "Wrong hit schedule.");
            if (pass == 3) Require(current.Segments[0].PcmCacheHit && !current.Segments[1].PcmCacheHit,
                "The unchanged stem must be the only hit.");
            var clock = Stopwatch.StartNew();
            var (nonzero, synthesized) = Render(current, stage, fonts, golden, hits, pass);
            int volumes = pass is 1 or 3 ? Directory.GetFiles(AudioCachePackJournal.GetDirectoryPath(stage!.FilePath),
                AudioCachePackJournal.JournalFilePattern).Length : 0;
            Require(volumes == (pass == 1 && large ? 2 : pass is 1 or 3 ? 1 : 0), "Wrong volume count.");
            stage?.PublishCompleted(access, frames);
            var snap = store.GetSnapshot();
            Require(snap.RetentionState == AudioCacheRetentionState.Enabled
                && snap.JournalPublishedEntryCount == (pass == 0 ? 0 : pass < 3 ? 2 : 3)
                && snap.ReusableBytes == (pass == 0 ? 0 : AudioCachePackStore.ComputeRecordLength(32 + 8L * frames) * 2)
                && snap.Warning.Code == AudioCacheWarningCode.None, $"Bad publication after pass {pass}: {snap.Warning.Code}.");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                test = "stem", pass, frames, hits, synthesized, nonzero, volumes,
                verifiedBytes = pass == 0 ? 0 : frames * 8L,
                snap.JournalPublishedEntryCount, snap.ReusableBytes, seconds = clock.Elapsed.TotalSeconds
            }));
            if (stage?.ReadManifestPath is { } manifest)
            {
                stage.Dispose();
                File.Delete(manifest);
            }
        }
    }

    private static unsafe (int Nonzero, long Synthesized) Render(MidiRenderPlan plan, AudioSegmentCacheStaging? stage,
        SoundFontConfiguration[] fonts, FileStream golden, int hits, int pass)
    {
        using var renderer = new BassMidiRenderer(plan, fonts, new(500, 256), AudioMasterSettings.LimiterV2,
            stage?.FilePath, cacheReadManifestPath: stage?.ReadManifestPath);
        golden.Position = 0;
        int step = pass % 2 == 1 ? 4093 : 8192;
        var samples = new float[step * 2];
        var compare = new byte[step * 8];
        int processed = 0, nonzero = 0;
        long last = Environment.TickCount64;
        fixed (float* buffer = samples)
        {
            while (processed < plan.TotalFrameCount)
            {
                int request = (int)Math.Min(step, plan.TotalFrameCount - processed);
                var result = renderer.PullFrames(buffer, request);
                Require(result.IsValidForRequest(request), "Invalid PCM result.");
                if (result.Status == AudioPullStatus.Buffering)
                {
                    Require(Environment.TickCount64 - last < 30000, "No I/O progress.");
                    Thread.Yield();
                    continue;
                }
                if (result.FrameCount == 0 || result.Status == AudioPullStatus.Fault)
                    throw new IOException($"Render fault in pass {pass}, frame {processed}: {renderer.Fault}.",
                        renderer.CacheReadFaultForDiagnostics);
                last = Environment.TickCount64;
                var data = samples.AsSpan(0, result.FrameCount * 2);
                var bytes = MemoryMarshal.AsBytes(data);
                foreach (float sample in data)
                {
                    Require(float.IsFinite(sample), "Non-finite output.");
                    if (sample != 0f) nonzero++;
                }
                if (pass == 0) golden.Write(bytes);
                else
                {
                    var reference = compare.AsSpan(0, bytes.Length);
                    golden.ReadExactly(reference);
                    if (!reference.SequenceEqual(bytes))
                        throw new InvalidDataException($"PCM differs in pass {pass} near frame {processed}.");
                }
                processed += result.FrameCount;
            }
        }
        renderer.FinalizeCacheCapture();
        Require(!renderer.CacheCaptureInvalidated && nonzero > 0 && golden.Length == 8L * processed
            && renderer.NativeSynthesisFrameCountForDiagnostics == plan.TotalFrameCount * (2 - hits),
            "Incorrect end, silent result, capture failure or unexpected synthesis.");
        return (nonzero, renderer.NativeSynthesisFrameCountForDiagnostics);
    }

    private sealed class CacheAccess(AudioCacheSessionStore store) : IAudioPcmCacheSessionAccess
    {
        public AudioCacheSessionSnapshot? AudioCacheSnapshot => store.GetSnapshot();
        public bool SupportsReusableAudioPackJournals =>
            store.SupportsReusableAudioPackJournals;

        public bool TryCopyReusableAudio(
            string key,
            Stream destination,
            out long payloadLength) => store.TryCopyReusable(key, destination, out payloadLength);
        public ReusableAudioReadLease? AcquireReusableAudioReadLease(
            IReadOnlyList<string> keys) => store.AcquireReusableReadLease(keys);

        public AudioCachePublishResult PublishReusableAudio(
            string key,
            Stream source,
            long payloadLength) => store.PublishReusable(key, source, payloadLength);

        public void RegisterReusableAudioGenerations(IReadOnlyList<AudioCacheGenerationBinding> bindings)
            => store.RegisterReusableGenerations(bindings);

        public void InvalidateReusableAudio(string key) => store.InvalidateReusable(key);

        public AudioCacheSessionStore.AudioRecoverySpool CreateTransientAudioSpool(
            long lengthBytes) => store.CreateRecoverySpool(lengthBytes);

        public AudioCacheSessionStore.AudioRecoverySpool CreateSparseTransientAudioSpool(
            long lengthBytes) => store.CreateRecoverySpool(lengthBytes, sparse: true);

        public void AdoptReusableAudioPackJournals(
            AudioCacheSessionStore.AudioRecoverySpool spool,
            string journalDirectory,
            IReadOnlyCollection<string> completedKeys) =>
            store.AdoptReusableAudioPackJournals(
                spool,
                journalDirectory,
                completedKeys);

        public void DisableReusableAudioRetention(string reason) =>
            store.DisableReusableRetention(reason);
    }
}
