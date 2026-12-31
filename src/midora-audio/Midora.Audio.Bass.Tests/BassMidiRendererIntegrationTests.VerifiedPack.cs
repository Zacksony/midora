using Midora.AudioDevice;
using Midora.Compiler;
using Midora.Domain;
using Midora.Playback;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    [Theory]
    [InlineData(8000, false)]
    [InlineData(44100, true)]
    [InlineData(48000, false)]
    [InlineData(48000, true)]
    [InlineData(48001, true)]
    [InlineData(192000, false)]
    public void VerifiedReadThroughMixedStemsIsBitExactForMultipleBlocksOfPcm(int rate, bool paged)
    {
        EnsureEnvironment();
        var dir = Directory.CreateTempSubdirectory("midora-pack-pcm-");
        try
        {
            using var store = new AudioCacheSessionStore(dir.FullName, 128L << 20);
            var access = new CacheAccess(store);
            using var project = new MidoraProject(1000);
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 120 };
            const int end = 10013;
            project.Conductor.EndMarker = new(project, end);
            Fragment(project, 0, end, 50);
            var control = Fragment(project, 732, 8174, -1, 61);
            Fragment(project, 0, end, 68, separateRoot: true);
            Fragment(project, 0, end, 54, separateRoot: true);
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "content")) : null;
            int generation = 0;
            foreach (int hitCount in new[] { 0, 3, 2, 3 })
            {
                if (hitCount == 2) control.ChannelEvents[0].Data2 = 9;
                using var compiler = new MidoraCompiler();
                var plan = BoundaryPlan(project, compiler, end, rate);
                Assert.Equal(3, plan.Segments.Length);
                Assert.True(plan.TotalFrameCount > 2 * RollingAudioPreparationPolicy.SegmentBlockFrameCount);
                float[] reference;
                using (var stream = MidiRenderEventStreamProducer.Create(plan, dir.FullName))
                    reference = PullToBoundary(CrossWire(plan, dir.FullName, stream), 4093);
                using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                    plan, access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, dir.CreateSubdirectory($"stage-{generation++}").FullName));
                Assert.Equal(hitCount, staged.Plan.Segments.ToArray().Count(s => s.PcmCacheHit));
                using var producer = MidiRenderEventStreamProducer.Create(staged.Plan, dir.FullName);
                var actual = RenderCachePlan(CrossWire(staged.Plan, dir.FullName, producer), staged.FilePath,
                    500, out long synthesized, staged.ReadManifestPath);
                Assert.Equal((3 - hitCount) * plan.TotalFrameCount, synthesized);
                SamePcm(reference, actual);
                if (hitCount == 3 && producer is not null)
                {
                    Assert.Equal(0, producer.Snapshot.EmittedRecordCount);
                    Assert.Equal(producer.Snapshot.QueriedWindowCount, producer.Snapshot.FullySuppressedWindowCount);
                    if (producer.ReadStatistics is { } stats)
                    {
                        Assert.Equal(0, stats.QueryWindows);
                        Assert.Equal(0, stats.DecodedPageRequests);
                    }
                }
                staged.PublishCompleted(access, plan.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MutingASharedSourceOnlyFiltersItsNotesAndRetainsAnotherRootsHit(bool paged, bool hasNote)
    {
        EnsureEnvironment();
        var dir = Directory.CreateTempSubdirectory("midora-shared-hit-");
        try
        {
            using var store = new AudioCacheSessionStore(dir.FullName, 16L << 20);
            var cache = new CacheAccess(store);
            using var project = new MidoraProject(1000);
            const int end = 3539;
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 120 };
            project.Conductor.EndMarker = new(project, end);
            Fragment(project, 0, end, 60);
            Fragment(project, 0, end, hasNote ? 64 : -1, cc: hasNote ? 63 : 0);
            Fragment(project, 0, end, 71, separateRoot: true);
            using var pack = paged ? PackFragments(project, Path.Combine(dir.FullName, "content")) : null;
            using var compiler = new MidoraCompiler();
            var all = BoundaryPlan(project, compiler, end);
            int controller = all.SourceIds.IndexOf(project.PureMidiTracks[1].Id.Value);
            Assert.True(controller >= 0);
            var filtered = all.WithInitiallyDisabledSourceIndices([controller]);
            float[] RenderFresh(MidiRenderPlan plan)
            {
                using var stream = MidiRenderEventStreamProducer.Create(plan, dir.FullName);
                return PullToBoundary(CrossWire(plan, dir.FullName, stream), 8191);
            }
            float[] both = RenderFresh(all);
            float[] one = RenderFresh(filtered);
            Assert.Contains(both, sample => sample != 0);
            // A muted CC-only track still controls the first root, including
            // when its PCM is cached. A note from that same source must vanish.
            if (hasNote)
                Assert.False(one.AsSpan().SequenceEqual(both));
            else
                SamePcm(both, one);
            int pass = 0;
            foreach (var plan in new[] { all, filtered, all })
            {
                using var staged = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                    plan, cache, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                    500, dir.CreateSubdirectory($"stage-{pass}").FullName));
                Assert.Equal(2, staged.Plan.Segments.Length);
                Assert.All(staged.Plan.Segments.ToArray(), s => Assert.Equal(pass > 0, s.PcmCacheHit));
                using var producer = MidiRenderEventStreamProducer.Create(staged.Plan, dir.FullName);
                var samples = RenderCachePlan(CrossWire(staged.Plan, dir.FullName, producer), staged.FilePath,
                    500, out long native, staged.ReadManifestPath);
                Assert.Equal((2 - pass) * plan.TotalFrameCount, native);
                SamePcm(pass == 1 ? one : both, samples);
                staged.PublishCompleted(cache, plan.TotalFrameCount);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
                pass++;
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task FileWorkerRejectsDamagedPackAndRecoversOnTheNextColdThenHotRender()
    {
        EnsureEnvironment();
        var dir = Directory.CreateTempSubdirectory("midora-pack-worker-");
        try
        {
            using var project = new MidoraProject(1000);
            project.Conductor.Tempos[0] = project.Conductor.Tempos[0] with { BeatsPerMinute = 120 };
            const int end = 3013;
            project.Conductor.EndMarker = new(project, end);
            Fragment(project, 0, end);
            using var compiler = new MidoraCompiler();
            var compiled = compiler.CompileFull(project, new CompilationRequest
            {
                Purpose = CompilationPurpose.AudioRender, StartTick = 0, EndTick = end
            });
            Assert.True(compiled.IsConsumable);
            var plan = MidiRenderPlanAdapter.Create(compiled, SampleRate);
            string? formal = Environment.GetEnvironmentVariable("MIDORA_TEST_NATIVE_AOT_FILE_WORKER");
            bool managed = string.IsNullOrWhiteSpace(formal);
            var native = NativeAudioIntegrationEnvironment.RequireNativeDirectory();
            var worker = new BassMidiAudioFileRenderWorker(
                managed ? NativeAudioIntegrationEnvironment.RequireManagedWorkerPath() : formal!,
                native, TimeSpan.FromSeconds(30), allowManagedTestWorker: managed);
            using var store = new AudioCacheSessionStore(dir.CreateSubdirectory("cache").FullName, 8L << 20);
            var access = new CacheAccess(store);
            SoundFontConfiguration[] fonts = [new(SoundFontPath, null)];
            const int voices = 500;
            await worker.PrepareAsync(new(fonts, SampleRate, voices, -0.1f));

            async Task<byte[]> Render(string name)
            {
                string target = Path.Combine(dir.FullName, name + ".wav");
                var rendered = await worker.RenderAsync(new(plan, fonts, SoundFontSetCacheIdentity, target,
                    voices, -0.1f, access));
                Assert.Equal(plan.TotalFrameCount, rendered.FrameCount);
                Assert.Equal(0, rendered.RenderingThreadAllocatedBytes);
                Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
                return File.ReadAllBytes(target);
            }

            var reference = await Render("cold");
            string key;
            using (var hot = Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                plan, access, SoundFontSetCacheIdentity, native, voices, dir.CreateSubdirectory("probe").FullName)))
            {
                var segment = Assert.Single(hot.Plan.Segments.ToArray());
                Assert.True(segment.PcmCacheHit);
                var entry = Assert.Single(ReusableAudioReadManifest.Read(hot.ReadManifestPath!).Values);
                key = entry.Key;
                var last = entry.Extents[^1];
                Assert.True(last.BlockIndex >= 4);
                Assert.Equal(ReusableAudioReadExtentKind.PackBlock, last.Kind);
                // The only modified file belongs to this test's isolated store.
                Assert.StartsWith(dir.FullName + Path.DirectorySeparatorChar, last.Path, StringComparison.OrdinalIgnoreCase);
                using var file = File.Open(last.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                file.Position = last.FileOffset + AudioCachePackStore.EntryHeaderSize + last.PayloadLength - 1;
                int value = file.ReadByte();
                Assert.InRange(value, 0, 255);
                file.Position--;
                file.WriteByte((byte)(value ^ 1));
            }
            await Assert.ThrowsAsync<AudioFileRenderWorkerException>(() => Render("broken"));
            Assert.False(File.Exists(Path.Combine(dir.FullName, "broken.wav")));
            Assert.Null(store.AcquireReusableReadLease([key]));

            Assert.Equal(reference, await Render("recovered"));
            using var repaired = Assert.IsType<ReusableAudioReadLease>(store.AcquireReusableReadLease([key]));
            Assert.Equal(ReusableAudioReadExtentKind.PackBlock, repaired.Entries[key].Extents[0].Kind);
            Assert.Equal(reference, await Render("hit"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public unsafe void MonitoringBypassAndRewindCannotBringBackOldSlicesOrDisableFutureLease()
    {
        EnsureEnvironment();
        var dir = Directory.CreateTempSubdirectory("midora-pack-bypass-");
        try
        {
            using var store = new AudioCacheSessionStore(dir.FullName, 4L << 20);
            var access = new CacheAccess(store);
            var plan = CreateCacheableSingleNotePlan();
            AudioSegmentCacheStaging Stage(string name) => Assert.IsType<AudioSegmentCacheStaging>(AudioSegmentCacheStaging.Create(
                plan, access, SoundFontSetCacheIdentity, NativeAudioIntegrationEnvironment.RequireNativeDirectory(),
                500, dir.CreateSubdirectory(name).FullName));
            float[] expected;
            using (var cold = Stage("cold"))
            {
                expected = RenderCachePlan(cold.Plan, cold.FilePath, 500, out long native);
                Assert.Equal(plan.TotalFrameCount, native);
                cold.PublishCompleted(access, plan.TotalFrameCount);
            }
            Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0, 5000));
            using (var hot = Stage("hot"))
            using (var renderer = new BassMidiRenderer(hot.Plan, SoundFontPath, new BassMidiRendererSettings(500, 256),
                AudioMasterSettings.LimiterV2, hot.FilePath, cacheReadManifestPath: hot.ReadManifestPath))
            {
                Assert.True(hot.Plan.Segments[0].PcmCacheHit);
                float[] Pull(int count)
                {
                    float[] buffer = new float[count * 2];
                    long deadline = Environment.TickCount64 + 5000;
                    fixed (float* samples = buffer)
                    {
                        int at = 0;
                        while (at < count)
                        {
                            int wanted = Math.Min(count - at, 257);
                            var result = renderer.PullFrames(samples + at * 2, wanted);
                            Assert.True(result.Status != AudioPullStatus.Fault && result.IsValidForRequest(wanted),
                                renderer.Fault.ToString());
                            Assert.True(Environment.TickCount64 < deadline);
                            at += result.FrameCount;
                            if (result.Status == AudioPullStatus.Buffering) Thread.Yield();
                        }
                    }
                    return buffer;
                }
                var reset = (IMonitoringResettableRenderSource)renderer;
                SamePcm(expected[..4096], Pull(2048));
                Assert.Equal(0, renderer.NativeSynthesisFrameCountForDiagnostics);
                reset.ResetForMonitoringColdStart(0, [MidiMonitoringCommand.DisableSource(0)]);
                Assert.All(Pull(4096), sample => Assert.Equal(0f, sample));
                reset.ResetForMonitoringColdStart(0, [MidiMonitoringCommand.EnableSource(0)]);
                long prior = renderer.NativeSynthesisFrameCountForDiagnostics;
                SamePcm(expected, Pull((int)plan.TotalFrameCount));
                Assert.Equal(plan.TotalFrameCount, renderer.NativeSynthesisFrameCountForDiagnostics - prior);
                renderer.FinalizeCacheCapture();
                Assert.True(renderer.CacheCaptureInvalidated);
                Assert.Null(renderer.CacheReadFaultForDiagnostics);
            }
            using var next = Stage("next");
            SamePcm(expected, RenderCachePlan(next.Plan, next.FilePath, 500, out long after, next.ReadManifestPath));
            Assert.Equal(0, after);
        }
        finally { dir.Delete(recursive: true); }
    }
}
