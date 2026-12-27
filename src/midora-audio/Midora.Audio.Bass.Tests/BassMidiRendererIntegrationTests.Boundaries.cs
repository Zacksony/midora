using Midora.Audio.Bass.Tests.Console;
using Midora.AudioDevice;
using Midora.AudioDevice.Wave;
using Midora.Compiler;
using Midora.Domain;
using Midora.Playback;
using System.Runtime.InteropServices;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    private static MidiSegment Fragment(MidoraProject p, long start, long end, int key = 60, int cc = -1,
        bool separateRoot = false)
    {
        var t = new PureMidiTrack(p) { Name = "Fragment" };
        bool addRoot = separateRoot || p.MidiChannelRoots.Count == 0;
        ProjectGraphConstruction.AddPureMidiTrack(p,
            addRoot ? new MidiChannelRoot(p) { Name = "Root" } : p.MidiChannelRoots[0],
            t, addRoot: addRoot);
        var s = new MidiSegment(p) { ProjectStartTick = start, LengthTicks = end - start };
        t.Segments.Add(s);
        if (key >= 0)
            s.Notes.Add(new(p)
            {
                StartTick = 0, LengthTicks = end - start, Key = key, NoteOnVelocity = 100,
                NoteOffVelocity = 50, NoteOnOrder = 1, NoteOffOrder = 2
            });
        if (cc >= 0)
            s.ChannelEvents.Add(new(p)
            {
                Tick = 0, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = cc, Order = 0
            });
        return s;
    }

    private static PureMidiContentPack PackFragments(MidoraProject p, string path, PureMidiContentPackDecodedCache? cache = null)
    {
        using var writer = new PureMidiContentPackWriter(path);
        var segments = p.PureMidiTracks.SelectMany(t => t.Segments).ToArray();
        foreach (var s in segments)
        {
            foreach (var n in s.Notes)
                writer.AddNote(s.Id, new(n.Id, n.StartTick, n.LengthTicks, n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOnOrder, n.NoteOffOrder));
            foreach (var e in s.ChannelEvents)
                writer.AddChannelEvent(s.Id, new(e.Id, e.Tick, e.Kind, e.Data1, e.Data2, e.Order));
        }
        var pack = writer.Complete(cache);
        foreach (var s in segments)
        {
            s.Notes.Clear();
            s.ChannelEvents.Clear();
            s.AttachPagedContent(pack.GetSegmentSource(s.Id));
        }
        return pack;
    }

    private static MidiRenderPlan BoundaryPlan(MidoraProject p, MidoraCompiler compiler, long end, int sampleRate = SampleRate)
    {
        var compiled = compiler.CompileFull(p, new()
        {
            Purpose = CompilationPurpose.Playback, StartTick = 0, EndTick = end
        });
        Assert.True(compiled.IsConsumable, string.Join("; ", compiled.Diagnostics.Take(3)));
        return MidiRenderPlanAdapter.CreateRealtime(compiled, sampleRate);
    }

    private static void SamePcm(float[] reference, float[] samples)
    {
        if (MemoryMarshal.AsBytes(reference.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(samples.AsSpan()))) return;
        Assert.Equal(reference.Length, samples.Length);
        for (int i = 0; i < samples.Length; i++)
            Assert.True(BitConverter.SingleToInt32Bits(reference[i]) == BitConverter.SingleToInt32Bits(samples[i]),
                $"PCM mismatch at sample {i}: {reference[i]} vs {samples[i]}.");
    }

    private static MidiRenderPlan CrossWire(MidiRenderPlan plan, string dir, MidiRenderEventStreamProducer? producer)
    {
        string path = Path.Combine(dir, $"{Guid.NewGuid():N}.mdap");
        MidiRenderPlanFile.Write(path, producer is null ? plan : plan.WithEventStreamDescriptor(producer.Descriptor));
        var transferred = MidiRenderPlanFile.Read(path);
        Assert.Equal(plan.UnitFragments.Length, transferred.UnitFragments.Length);
        Assert.Equal(plan.Segments.Length, transferred.Segments.Length);
        return transferred;
    }

    private static unsafe float[] PullToBoundary(MidiRenderPlan plan, int block)
    {
        using var renderer = CreateRenderer(plan, 256);
        float[] samples = new float[checked((int)plan.TotalFrameCount * 2)];
        fixed (float* output = samples)
        {
            int frames = 0;
            long deadline = Environment.TickCount64 + 10000;
            while (frames < plan.TotalFrameCount)
            {
                int requested = Math.Min(block, samples.Length / 2 - frames);
                var result = renderer.PullFrames(output + frames * 2, requested);
                Assert.True(result.IsValidForRequest(requested));
                Assert.True(result.Status != AudioPullStatus.Fault, renderer.Fault.ToString());
                Assert.True(Environment.TickCount64 < deadline, "The renderer did not drain its terminal suffix.");
                frames += result.FrameCount;
                if (result.Status == AudioPullStatus.Buffering) Thread.Yield();
            }
        }
        Assert.Equal(AudioRenderFaultCode.None, renderer.Fault.Code);
        Assert.Equal(0u, renderer.GetPressedKeyCountForDiagnostics(0, 0));
        return samples;
    }

    [Theory]
    [InlineData("detached")]
    [InlineData("suffix")]
    [InlineData("empty")]
    [InlineData("one")]
    [InlineData("shared")]
    public void SubFrameBoundariesDrainAndMatchAcrossNativeWireAndPagedMidi(string shape)
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-native-boundary-").FullName;
        try
        {
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            long end = shape == "one" ? 2 : 10001;
            p.Conductor.EndMarker = new(p, end);
            switch (shape)
            {
                case "one":
                    Fragment(p, 0, 2);
                    break;
                case "empty":
                    Fragment(p, 830, 831);
                    break;
                case "detached":
                    Fragment(p, 831, end, 60);
                    Fragment(p, 829, 830, 61, 0);
                    Fragment(p, 0, 828, 60);
                    break;
                case "suffix":
                    Fragment(p, 0, end);
                    Fragment(p, 10000, end, 61, 50);
                    break;
                case "shared":
                    Fragment(p, 0, end);
                    Fragment(p, 830, 831, -1, 0);
                    break;
            }
            using var compiler = new MidoraCompiler();
            var plan = BoundaryPlan(p, compiler, end);
            Assert.Equal(end == 2 ? 1 : 2930, plan.TotalFrameCount);
            float[] samples = PullToBoundary(CrossWire(plan, dir, null), 257);
            if (shape == "empty") Assert.All(samples, s => Assert.Equal(0, s));
            if (shape is "shared" or "detached" or "suffix") Assert.Contains(samples, s => s != 0);
            using var pack = PackFragments(p, Path.Combine(dir, "content"));
            using var second = new MidoraCompiler();
            var paged = BoundaryPlan(p, second, end);
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(MidiRenderEventStreamProducer.Create(paged, dir));
            SamePcm(samples, PullToBoundary(CrossWire(paged, dir, producer), 31));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void FirstColdEndpointBatchKeepsOffGridPcmAndIgnoresOutOfSegmentPayload()
    {
        EnsureEnvironment();
        const int end = 1501;
        string dir = Directory.CreateTempSubdirectory("midora-cold-endpoints-").FullName;
        try
        {
            using var project = new MidoraProject(1000);
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 120 };
            project.Conductor.EndMarker = new(project, end);
            var segments = Enumerable.Range(0, 12).Select(i => Fragment(project, 0, end, 52 + i, 60 + i)).ToArray();
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i].Notes[0].LengthTicks = 231 + i;
                segments[i].Notes.Add(new(project)
                {
                    StartTick = 498 + i, LengthTicks = 903, Key = 52 + i, NoteOnVelocity = 80,
                    NoteOffVelocity = 20, NoteOnOrder = 3, NoteOffOrder = 4
                });
            }
            using var referenceCompiler = new MidoraCompiler();
            var reference = BoundaryPlan(project, referenceCompiler, end);
            float[] expected = PullToBoundary(CrossWire(reference, dir, null), 256);
            Assert.Contains(expected, v => v != 0);

            // The first on/off pages now contain far more data than the cache can keep.
            // The extra endpoints must trigger actual cold work, but none may be heard.
            foreach (var segment in segments)
            for (int i = 0; i < 9000; i++)
                segment.Notes.Add(new(project)
                {
                    StartTick = end + 1 + i, LengthTicks = 2, Key = 80, NoteOnVelocity = 90,
                    NoteOffVelocity = 64, NoteOnOrder = i * 2 + 10, NoteOffOrder = i * 2 + 11
                });
            using var pages = new PureMidiContentPackDecodedCache(PureMidiContentPackWriter.MaximumDecodedPageByteCount);
            using var pack = PackFragments(project, Path.Combine(dir, "content"), pages);
            using var compiler = new MidoraCompiler();
            var plan = BoundaryPlan(project, compiler, end);
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(MidiRenderEventStreamProducer.Create(plan, dir));
            SamePcm(expected, PullToBoundary(CrossWire(plan, dir, producer), 31));
            var stats = Assert.IsType<RollingMidiReadStatistics>(producer.ReadStatistics);
            Assert.True(stats.QueryWindows > 1);
            if (Environment.ProcessorCount >= 4)
            {
                Assert.InRange(stats.ColdPages, 4, 24);
                Assert.InRange(stats.ColdLanes, 2, 4);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RollingSilenceCannotAdvanceOrDelayTheFirstSound(bool muted)
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-rolling-silence-").FullName;
        try
        {
            using var project = new MidoraProject(1000);
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 120 };
            project.Conductor.EndMarker = new(project, 8000);
            var segment = Fragment(project, 0, 8000, muted ? 64 : 60);
            segment.Notes[0].StartTick = muted ? 0 : 4000;
            segment.Notes[0].LengthTicks = 1000;
            MidiRenderPlan Plan(MidoraCompiler compiler)
            {
                var value = BoundaryPlan(project, compiler, 8000, 48000);
                int track = value.SourceIds.IndexOf(project.PureMidiTracks[0].Id.Value);
                Assert.True(track >= 0);
                return muted ? value.WithInitiallyDisabledSourceIndices([track]) : value;
            }

            using var referenceCompiler = new MidoraCompiler();
            var expected = PullToBoundary(CrossWire(Plan(referenceCompiler), dir, null), 256);
            Assert.Equal(192000 * 2, expected.Length);
            int first = Array.FindIndex(expected, value => value != 0);
            if (muted) Assert.Equal(-1, first);
            else Assert.InRange(first / 2, 96000, 119999);

            using var pack = PackFragments(project, Path.Combine(dir, "content"));
            using var compiler = new MidoraCompiler();
            var plan = Plan(compiler);
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(MidiRenderEventStreamProducer.Create(plan, dir));
            var result = PullToBoundary(CrossWire(plan, dir, producer), 127);
            SamePcm(expected, result);
            Assert.Equal(first, Array.FindIndex(result, value => value != 0));
            if (muted)
            {
                // Muting the member does not mute the Root's lifecycle.
                // The only allowed records are its initial Reset and terminal CC120.
                var demand = new MidiRenderEventDemandState(plan).Capture();
                var normal = Assert.IsAssignableFrom<IMidiRenderEventDemandAwarePageProvider>(plan.EventPageProvider);
                var ending = Assert.IsAssignableFrom<IMidiRenderTerminalEventProvider>(plan.EventPageProvider);
                var reset = Assert.Single(normal.Query(0, plan.TotalFrameCount, demand));
                var cleanup = Assert.Single(ending.QueryTerminal(demand));
                int root = plan.SourceIds.IndexOf(project.MidiChannelRoots[0].Id.Value);
                Assert.True(root >= 0);
                Assert.Equal(root, reset.Scheduled.SourceIndex);
                Assert.Equal(0, reset.Scheduled.SampleFrame);
                Assert.Equal(121, reset.Scheduled.Message.Byte1);
                Assert.Equal(root, cleanup.Scheduled.SourceIndex);
                Assert.True(cleanup.IsTerminal);
                Assert.Equal(plan.TotalFrameCount, cleanup.Scheduled.SampleFrame);
                Assert.Equal(120, cleanup.Scheduled.Message.Byte1);
                Assert.Equal(2, producer.Snapshot.EmittedRecordCount);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void PagedTerminalSpillCrossesTheRingWithoutChangingTheLastAudibleFrame()
    {
        EnsureEnvironment();
        const int count = 262_147;
        string dir = Directory.CreateTempSubdirectory("midora-terminal-spill-").FullName;
        try
        {
            using var project = new MidoraProject(32767);
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            project.Conductor.EndMarker = new(project, 10001);
            var s = Fragment(project, 0, 10001);
            using var referenceCompiler = new MidoraCompiler();
            var reference = BoundaryPlan(project, referenceCompiler, 10001);
            var expected = PullToBoundary(CrossWire(reference, dir, null), 256);
            Assert.Contains(expected, value => value != 0);

            // Tick 10000 belongs to the range but rounds to the exclusive frame
            // (2930). Force multiple external sort runs, real pages and ring
            // pressure without constructing a resident list of all the events.
            PureMidiContentPack CompletePack()
            {
                using var writer = new PureMidiContentPackWriter(Path.Combine(dir, "content"));
                var note = s.Notes[0];
                writer.AddNote(s.Id, new(note.Id, note.StartTick, note.LengthTicks, note.Key,
                    note.NoteOnVelocity, note.NoteOffVelocity, note.NoteOnOrder, note.NoteOffOrder));
                for (int i = 0; i < count; i++)
                    writer.AddChannelEvent(s.Id, new(project.AllocateStableId(), 10000,
                        DirectMidiChannelEventKind.ControlChange, 11, i % 128, 3 + i));
                return writer.Complete();
            }
            using var pack = CompletePack();
            s.Notes.Clear();
            s.AttachPagedContent(pack.GetSegmentSource(s.Id));
            using var compiler = new MidoraCompiler();
            var plan = BoundaryPlan(project, compiler, 10001);
            Assert.Equal(2930, plan.TotalFrameCount);
            var provider = Assert.IsAssignableFrom<IMidiRenderTerminalEventProvider>(plan.EventPageProvider);
            int suffix = 0;
            foreach (var record in provider.QueryTerminal())
            {
                var item = record.Scheduled;
                Assert.True(record.IsTerminal);
                Assert.Equal(2930, item.SampleFrame);
                Assert.Equal(1, item.EndingFragmentOrdinal);
                if (suffix < count)
                {
                    Assert.Equal(0xb0, item.Message.Byte0);
                    Assert.Equal(11, item.Message.Byte1);
                    Assert.Equal(suffix % 128, item.Message.Byte2);
                }
                suffix++;
            }
            Assert.True(suffix > count);
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(MidiRenderEventStreamProducer.Create(plan, dir));
            SamePcm(expected, PullToBoundary(CrossWire(plan, dir, producer), 31));
            Assert.Equal(suffix + plan.EventPageProvider!.Query(0, 2930).LongCount(), producer.Snapshot.EmittedRecordCount);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [InlineData(false, 2)]
    [InlineData(false, 60000)]
    [InlineData(true, 60000)]
    public async Task FileWorkerPreservesProjectedFramesAndDecodedPcm(bool perTrack, long end)
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-file-boundary-").FullName;
        try
        {
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            p.Conductor.EndMarker = new(p, end);
            var segment = Fragment(p, 0, end, 60);
            if (end > 2)
            {
                int order = 2;
                foreach (long tick in new long[] { 829, 830, 831, 40958, 40959, 40960, 59999 })
                    segment.ChannelEvents.Add(new(p)
                    {
                        Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = order * 10, Order = ++order
                    });
                Fragment(p, 830, 831, 61);
            }
            var request = new CompilationRequest
            {
                Purpose = perTrack ? CompilationPurpose.LogicalTrackAudioRender : CompilationPurpose.AudioRender,
                StartTick = 0, EndTick = end,
                IncludedTrackIds = p.PureMidiTracks.Take(perTrack ? 1 : p.PureMidiTracks.Count).Select(t => t.Id).ToHashSet()
            };
            MidiRenderPlan FilePlan(MidoraCompiler compiler)
            {
                var c = compiler.CompileFull(p, request);
                Assert.True(c.IsConsumable, string.Join("; ", c.Diagnostics.Take(3)));
                return MidiRenderPlanAdapter.Create(c, SampleRate);
            }
            using var first = new MidoraCompiler();
            var expected = PullToBoundary(FilePlan(first), 256);
            Assert.Equal(end == 2 ? 2 : 35158, expected.Length);
            if (end > 2) Assert.Contains(expected, x => x != 0);
            using var pack = PackFragments(p, Path.Combine(dir, "content"));
            using var second = new MidoraCompiler();
            var plan = FilePlan(second);
            string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_FILE_WORKER");
            bool managed = string.IsNullOrWhiteSpace(formal);
            var worker = new BassMidiAudioFileRenderWorker(
                managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal!,
                NativeAudioIntegrationEnvironment.RequireNativeDirectory(), TimeSpan.FromSeconds(30),
                allowManagedTestWorker: managed);
            string output = Path.Combine(dir, "render.wav");
            SoundFontConfiguration[] fonts = [new(SoundFontPath, null)];
            int voices = BassMidiPolyphonyConfiguration.DefaultMaximumSampleVoicesPerUnitStream;
            await worker.PrepareAsync(new(fonts, SampleRate, voices, -0.1f));
            var result = await worker.RenderAsync(new(plan, fonts, SoundFontSetCacheIdentity, output, voices, -0.1f));
            var size = WaveFileValidation.ValidateInitialReleaseFile(output, SampleRate, plan.TotalFrameCount);
            Assert.Equal(size.FileByteCount, result.FileByteCount);
            Assert.Equal(plan.TotalFrameCount, result.FrameCount);
            Assert.Equal(0, result.RenderingThreadAllocatedBytes);
            var wave = File.ReadAllBytes(output);
            SamePcm(expected, MemoryMarshal.Cast<byte, float>(wave.AsSpan(WaveFileSize.HeaderByteCount)).ToArray());
            using AudioCacheSessionStore store = new(Path.Combine(dir, "cache"), 4 * 1024 * 1024);
            var access = new CacheAccess(store);
            foreach (var pass in new[] { "cold", "hot" })
            {
                string target = Path.Combine(dir, pass + ".wav");
                var cached = await worker.RenderAsync(new(plan, fonts, SoundFontSetCacheIdentity, target, voices, -0.1f, access));
                Assert.Equal(0, cached.RenderingThreadAllocatedBytes);
                Assert.Equal(wave, File.ReadAllBytes(target));
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
                // A correct WAV alone is not enough: the retained payload must reproduce it
                // without another BASS synthesis pass or an unpopulated Unit cache entry.
                using var staging = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                    plan, access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    voices, Directory.CreateDirectory(Path.Combine(dir, pass)).FullName));
                Assert.All(staging.Plan.Segments.ToArray(), segment => Assert.True(segment.PcmCacheHit));
                using var producer = MidiRenderEventStreamProducer.Create(staging.Plan, dir);
                float[] hit = RenderCachePlan(CrossWire(staging.Plan, dir, producer), staging.FilePath, voices,
                    out long synthesized, staging.ReadManifestPath);
                Assert.Equal(0, synthesized);
                SamePcm(expected, hit);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SubFrameQuotaKeepsDirectHitButNeverReservesTwoUnretainedMisses()
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-quota-boundary-").FullName;
        try
        {
            const int budget = 4 * 1024 * 1024;
            using AudioCacheSessionStore store = new(dir, budget);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            p.Conductor.EndMarker = new(p, 10001);
            Fragment(p, 0, 10001);
            var control = Fragment(p, 830, 831, -1, 33);
            var other = Fragment(p, 0, 10001, 65, separateRoot: true);
            Fragment(p, 0, 10001, 67, separateRoot: true);
            using var pack = PackFragments(p, Path.Combine(dir, "content"));
            for (int pass = 0; pass < 2; ++pass)
            {
                if (pass == 1)
                {
                    // A real direct Pack lease stays readable when new retention is disabled.
                    Assert.False(store.PublishReusable(AudioCacheSessionStore.ComputeKey([57]), Stream.Null, budget).Published);
                    Assert.Equal(AudioCacheRetentionState.DisabledByQuota, store.GetSnapshot().RetentionState);
                    control.ChannelEvents[0].Data2 = 89;
                    other.Notes[0].Key = 74;
                }
                using var compiler = new MidoraCompiler();
                var source = BoundaryPlan(p, compiler, 10001);
                float[] expected;
                using (var stream = MidiRenderEventStreamProducer.Create(source, dir))
                    expected = PullToBoundary(CrossWire(source, dir, stream), 31);
                using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                    source, access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, Directory.CreateDirectory(Path.Combine(dir, $"pass-{pass}")).FullName));
                if (pass == 1)
                {
                    Assert.NotNull(staged.ReadManifestPath);
                    Assert.Single(staged.Plan.Segments.ToArray(), s => s.PcmCacheHit);
                    Assert.Equal(2, staged.Plan.Segments.ToArray().Count(s => s.PcmCacheKey is null));
                    Assert.Equal(0, new FileInfo(staged.FilePath).Length);
                }
                using var producer = MidiRenderEventStreamProducer.Create(staged.Plan, dir);
                var pcm = RenderCachePlan(CrossWire(staged.Plan, dir, producer), staged.FilePath,
                    500, out long synthesized, staged.ReadManifestPath);
                Assert.Equal((3 - pass) * source.TotalFrameCount, synthesized);
                SamePcm(expected, pcm);
                staged.PublishCompleted(access, source.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static (LogicalTrack Primary, LogicalTrack Sibling) AddSharedVoices(MidoraProject p, int pitch)
    {
        EventInstrument instrument = new(p) { Name = "Shared", TemplateLengthTicks = 9600, PreRollTicks = 1 };
        SubVoice voice = new(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 9600, 60, 100));
        instrument.SubVoices.Add(voice);
        p.EventInstruments.Add(instrument);
        LogicalTrack primary = new(p) { Name = "Primary" }, sibling = new(p) { Name = "Sibling" };
        var usage = ProjectGraphConstruction.AddIndependentLogicalTrack(p, primary, instrument.Id);
        ProjectGraphConstruction.AddLogicalTrack(p, sibling, usage);
        void Place(LogicalTrack track, int tick, int pitch)
        {
            var segment = new Segment(p) { ProjectStartTick = 0, LengthTicks = 10001 };
            segment.Notes.Add(new(p) { StartTick = tick, LengthTicks = 9000, Note = pitch, Velocity = 100 });
            track.Segments.Add(segment);
        }
        Place(primary, 1, pitch);
        Place(sibling, 831, 65);
        return (primary, sibling);
    }

    [Fact]
    public void SubFrameMixedLogicalAndPagedMidiKeepBothDirectionsOfPartialReuseBitExact()
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-mixed-boundary-").FullName;
        try
        {
            using AudioCacheSessionStore store = new(dir, 4 * 1024 * 1024);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            p.Conductor.EndMarker = new(p, 10001);
            Fragment(p, 0, 10001, 60);
            var controller = Fragment(p, 830, 831, -1, 0);
            var (_, sibling) = AddSharedVoices(p, 67);
            using var original = new MidoraCompiler();
            var resident = BoundaryPlan(p, original, 10001);
            float[] before = PullToBoundary(CrossWire(resident, dir, null), 257);
            using var pack = PackFragments(p, Path.Combine(dir, "content"));
            for (int pass = 0; pass < 4; ++pass)
            {
                if (pass == 1) controller.ChannelEvents[0].Data2 = 127;
                if (pass == 2) sibling.Segments[0].Notes[0].Note = 74;
                using var compiler = new MidoraCompiler();
                var source = BoundaryPlan(p, compiler, 10001);
                Assert.Equal(2, source.Segments.Length);
                float[] expected;
                using (var stream = MidiRenderEventStreamProducer.Create(source, dir))
                    expected = PullToBoundary(CrossWire(source, dir, stream), 31);
                if (pass is 1 or 2) Assert.False(expected.AsSpan().SequenceEqual(before));
                else SamePcm(before, expected);
                before = expected;
                using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                    source, access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, Directory.CreateDirectory(Path.Combine(dir, $"pass-{pass}")).FullName));
                int hits = pass is 1 or 2 ? 1 : pass == 3 ? 2 : 0;
                Assert.Equal(hits, staged.Plan.Segments.ToArray().Count(s => s.PcmCacheHit));
                using var producer = MidiRenderEventStreamProducer.Create(staged.Plan, dir);
                var pcm = RenderCachePlan(CrossWire(staged.Plan, dir, producer), staged.FilePath,
                    500, out long synthesized, staged.ReadManifestPath);
                SamePcm(expected, pcm);
                Assert.Equal((2 - hits) * source.TotalFrameCount, synthesized);
                staged.PublishCompleted(access, source.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SharedLogicalMutedOwnerDoesNotSilenceEnabledSiblingOrPublishFilteredPcm()
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-stem-shared-").FullName;
        try
        {
            using AudioCacheSessionStore store = new(dir, 4 * 1024 * 1024);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            p.Conductor.EndMarker = new(p, 10001);
            var (primary, sibling) = AddSharedVoices(p, 60);
            using var compiler = new MidoraCompiler();
            var compiled = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, EndTick = 10001 });
            Assert.True(compiled.IsConsumable, string.Join("; ", compiled.Diagnostics.Take(3)));
            var complete = MidiRenderPlanAdapter.CreateRealtime(compiled, SampleRate);
            var owner = Assert.Single(complete.Segments.ToArray());
            Assert.Equal(primary.Id.Value, complete.SourceIds[owner.SourceIndex]);
            var muted = MidiRenderPlanAdapter.CreateRealtime(compiled, SampleRate, new HashSet<MidoraId> { sibling.Id });
            float[] both = PullToBoundary(complete, 256), one = PullToBoundary(muted, 256);
            Assert.Contains(one, x => x != 0);
            Assert.False(one.AsSpan().SequenceEqual(both));
            Assert.All(one.Take(243 * 2), x => Assert.Equal(0f, x));
            int pass = 0;
            foreach (var source in new[] { muted, complete, muted, complete })
            {
                using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(source,
                    access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, Directory.CreateDirectory(Path.Combine(dir, $"pass-{pass}")).FullName));
                Assert.Equal(pass >= 2, staged.Plan.Segments[0].PcmCacheHit);
                float[] pcm = RenderCachePlan(staged.Plan, staged.FilePath, 500, out long synthesized, staged.ReadManifestPath);
                Assert.Equal(pass == 3 ? 0L : source.TotalFrameCount, synthesized);
                SamePcm(source == complete ? both : one, pcm);
                staged.PublishCompleted(access, source.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
                pass++;
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AdjacentLogicalUnitsKeepIndependentStateWhenTrackAndTimeOrderDiffer(bool reverse, bool zeroBetween)
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-logical-owner-").FullName;
        try
        {
            using AudioCacheSessionStore store = new(dir, 1024 * 1024);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            p.Conductor.EndMarker = new(p, 10001);
            TemplateEvent Place(long start, long end, int key, int value)
            {
                EventInstrument instrument = new(p) { Name = $"Definition {key}", TemplateLengthTicks = end - start };
                SubVoice voice = new(p);
                var control = TemplateEvent.ControlChange(p, 0, 11, value);
                voice.Events.Add(control);
                voice.Events.Add(TemplateEvent.Note(p, 0, end - start, 60, 100));
                instrument.SubVoices.Add(voice);
                p.EventInstruments.Add(instrument);
                LogicalTrack track = new(p) { Name = "Logical" };
                ProjectGraphConstruction.AddIndependentLogicalTrack(p, track, instrument.Id);
                Segment segment = new(p) { ProjectStartTick = start, LengthTicks = end - start };
                segment.Notes.Add(new(p) { StartTick = 0, LengthTicks = end - start, Note = key, Velocity = 100 });
                track.Segments.Add(segment);
                return control;
            }
            TemplateEvent? left = reverse ? null : Place(0, 830, 60, 110);
            if (zeroBetween) Place(830, 831, 63, 0);
            var right = Place(zeroBetween ? 831 : 830, 10001, 65, 115);
            left ??= Place(0, 830, 60, 110);
            float[]? previous = null;
            for (int run = 0; run < 4; run++)
            {
                if (run == 1) left.Value = 37;
                if (run == 2) right.Value = 30;
                using var compiler = new MidoraCompiler();
                var plan = BoundaryPlan(p, compiler, 10001);
                Assert.Single(plan.Units.ToArray());
                Assert.Equal(zeroBetween ? 3 : 2, plan.UnitFragments.Length);
                Assert.Equal(2, plan.Segments.Length);
                var expected = PullToBoundary(CrossWire(plan, dir, null), 93);
                Assert.Contains(expected.AsSpan(2 * 243).ToArray(), s => s != 0);
                if (previous is not null && run != 3)
                    Assert.False(previous.AsSpan().SequenceEqual(expected));
                previous = expected;
                using var stage = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                    plan, access, SoundFontSetCacheIdentity,
                    NativeAudioIntegrationEnvironment.RequireNativeDirectory(), 500,
                    Directory.CreateDirectory(Path.Combine(dir, $"round-{run}")).FullName));
                Assert.Equal(run == 0 ? 0 : run == 3 ? 2 : 1,
                    stage.Plan.Segments.ToArray().Count(s => s.PcmCacheHit));
                var actual = RenderCachePlan(CrossWire(stage.Plan, dir, null), stage.FilePath,
                    500, out long frames, stage.ReadManifestPath);
                Assert.Equal(new long[] { 2930, 243, 2687, 0 }[run], frames);
                SamePcm(expected, actual);
                stage.PublishCompleted(access, plan.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialCacheHitKeepsSameMixOrderAcrossAllSources(bool paged)
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-stem-mix-").FullName;
        try
        {
            using AudioCacheSessionStore store = new(dir, 4 * 1024 * 1024);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = 300 };
            p.Conductor.EndMarker = new(p, 10001);
            Fragment(p, 0, 10001, 60);
            var controller = Fragment(p, 830, 831, -1, 52);
            foreach (int key in new[] { 62, 65, 71, 72 })
                Fragment(p, 0, 10001, key, separateRoot: true);
            using var pack = paged ? PackFragments(p, Path.Combine(dir, "content")) : null;
            foreach (int hits in new[] { 0, 4, 5 })
            {
                if (hits == 4) controller.ChannelEvents[0].Data2 = 93;
                using var compiler = new MidoraCompiler();
                var source = BoundaryPlan(p, compiler, 10001);
                float[] expected;
                using (var stream = MidiRenderEventStreamProducer.Create(source, dir))
                    expected = PullToBoundary(CrossWire(source, dir, stream), 256);
                using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(source,
                    access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, Directory.CreateDirectory(Path.Combine(dir, $"hit-{hits}")).FullName));
                Assert.Equal(hits, staged.Plan.Segments.ToArray().Count(s => s.PcmCacheHit));
                using var producer = MidiRenderEventStreamProducer.Create(staged.Plan, dir);
                var pcm = RenderCachePlan(CrossWire(staged.Plan, dir, producer), staged.FilePath,
                    500, out long synthesized, staged.ReadManifestPath);
                Assert.Equal((5 - hits) * source.TotalFrameCount, synthesized);
                SamePcm(expected, pcm);
                staged.PublishCompleted(access, source.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(true, true, 48000)]
    [InlineData(true, false, 48000)]
    [InlineData(false, true, 48000)]
    [InlineData(false, false, 48000)]
    [InlineData(false, true, 8000)]
    [InlineData(false, true, 44100)]
    [InlineData(false, true, 45671)]
    [InlineData(false, true, 192000)]
    public void SubFrameCacheHitsDoNotHideMissesOrRepeatTheirNeighbour(bool shared, bool paged, int rate)
    {
        EnsureEnvironment();
        string dir = Directory.CreateTempSubdirectory("midora-physical-owner-").FullName;
        string manifest = Directory.CreateDirectory(Path.Combine(dir, "manifests")).FullName;
        try
        {
            using AudioCacheSessionStore store = new(dir, 1024 * 1024);
            var access = new CacheAccess(store);
            using var p = new MidoraProject(32767);
            p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = rate / 160m };
            p.Conductor.EndMarker = new(p, 10001);
            MidiSegment updated;
            if (shared)
            {
                Fragment(p, 0, 10001, 60);
                updated = Fragment(p, 830, 831, -1, 0);
            }
            else
            {
                updated = Fragment(p, 831, 10001, 60, 0);
                Fragment(p, 829, 830, 61);
                Fragment(p, 0, 828, 62);
            }
            using var pack = paged ? PackFragments(p, Path.Combine(dir, "content")) : null;
            float[]? original = null;
            foreach (int value in new[] { 0, 127 })
            {
                if (value != 0) updated.ChannelEvents[0].Data2 = value;
                using var compiler = new MidoraCompiler();
                var source = BoundaryPlan(p, compiler, 10001, rate);
                Assert.Equal(shared ? 1 : 2, source.Segments.Length);
                float[] expected;
                using (var raw = MidiRenderEventStreamProducer.Create(source, dir))
                    expected = PullToBoundary(CrossWire(source, dir, raw), 128);
                if (original is null) original = expected;
                else Assert.False(original.AsSpan().SequenceEqual(expected));

                foreach (bool hot in new[] { false, true })
                {
                    using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                        source, access, SoundFontSetCacheIdentity,
                        NativeAudioIntegrationEnvironment.RequireNativeDirectory(), 500,
                        Directory.CreateDirectory(Path.Combine(manifest, $"{value}-{hot}")).FullName));
                    var stagedOwners = staged.Plan.Segments.ToArray();
                    Assert.Equal(hot ? stagedOwners.Length : value == 127 && !shared ? 1 : 0,
                        stagedOwners.Count(s => s.PcmCacheHit));
                    using var producer = MidiRenderEventStreamProducer.Create(staged.Plan, dir);
                    float[] pcm = RenderCachePlan(CrossWire(staged.Plan, dir, producer), staged.FilePath, 500,
                        out long synthesized, staged.ReadManifestPath);
                    SamePcm(expected, pcm);
                    Assert.Equal(stagedOwners.Where(s => !s.PcmCacheHit).Sum(s => s.EndFrame - s.StartFrame), synthesized);
                    staged.PublishCompleted(access, staged.Plan.TotalFrameCount);
                    Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
                }
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
