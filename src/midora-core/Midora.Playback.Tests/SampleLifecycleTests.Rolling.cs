using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Playback.Tests;

public sealed partial class SampleLifecycleTests
{
    [Theory]
    [InlineData(false, false, 8192)]
    [InlineData(false, true, 7)]
    [InlineData(true, false, 8192)]
    [InlineData(true, true, 7)]
    public void CursorMatchesRequestedSlicesAcrossSeekMonitoringAndCancellation(bool mixed, bool edit, int positions)
    {
        using var project = Score(1000, 120);
        project.Conductor.Tempos.Add(new(project, 3001, 150));
        for (int t = 0; t < 6; t++)
        {
            var segment = Add(project, t, 6000 - t, t is 0 or 3 ? null : project.MidiChannelRoots[^1]);
            for (int n = 0; n < 60; n++)
            {
                AddNote(project, segment, 100 * n, n % 3 == 0 ? 300 : 50, 60 + t, 3 * n);
                AddExpression(project, segment, 100 * n + 1, n, 3 * n + 2);
            }
        }
        if (mixed) AddLogic(project);
        string path = Path.Combine(Path.GetTempPath(), $"midi-cursor-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(project, path);
            if (edit)
            {
                var segment = project.PureMidiTracks[0].Segments[0];
                segment.Notes.RemoveAt(0);
                segment.Notes[2].StartTick++;
                AddNote(project, segment, 95, 39, 74, 45678);
                segment.ChannelEvents[0].Data2 = 55;
            }
            using var compiler = new MidoraCompiler();
            var result = Compile(project, compiler, 42, 6000);
            var plan = MidiRenderPlanAdapter.CreateRealtime(result, 48000);
            var provider = Assert.IsType<CanonicalMidiRenderEventPageProvider>(plan.EventPageProvider);
            var reader = new CanonicalMidiRenderEventPageProvider.RollingReader(provider, 12000, positions);
            var state = new MidiRenderEventDemandState(plan);
            var original = state.Capture();
            Assert.Same(original, state.Capture());
            var rng = new Random(3391);
            long start = 0;
            for (int i = 0; i < 1440; i++)
            {
                if (i % 65 == 53) state.ApplyMonitoringCommands([MidiMonitoringCommand.DisableSource(0)]);
                if (i % 65 == 58) state.ApplyMonitoringCommands([MidiMonitoringCommand.EnableSource(0)]);
                var mask = state.Capture();
                if (i % 79 == 78) start = rng.NextInt64(plan.TotalFrameCount);
                if (start >= plan.TotalFrameCount) start = 0;
                long end = Math.Min(start + rng.Next(1, 1201), plan.TotalFrameCount);
                int demanded = mask.CountDemandedSources(start, end);
                var expected = provider.Query(start, end, mask).ToArray();
                if (i % 181 == 0)
                {
                    using var cancel = new CancellationTokenSource();
                    using (var partial = reader.Query(start, end, mask, demanded, cancel.Token).GetEnumerator())
                    {
                        partial.MoveNext();
                        cancel.Cancel();
                    }
                    Assert.Throws<OperationCanceledException>(() =>
                        reader.Query(start, end, mask, demanded, cancel.Token).ToArray());
                }
                Assert.Equal(expected, reader.Query(start, end, mask, demanded, default).ToArray());
                start = end;
            }
            Assert.NotSame(original, state.Capture());
            var stats = reader.Statistics;
            Assert.True(stats.ReusedSlices > 0);
            Assert.InRange(stats.PeakPositions, 1, positions);
            Assert.True(stats.DemandPages < stats.QueryWindows);
            Assert.Equal(positions == 7, stats.CapacityFallbacks > 0);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(8000, 0)]
    [InlineData(44100, 378)]
    [InlineData(48000, 0)]
    [InlineData(192000, 521)]
    public void IrregularSlicesMatchResidentEventsAcrossOverlappingTracksAndChangingCacheOwners(
        int rate, int origin)
    {
        const int end = 18_000;
        using var p = Score();
        p.Conductor.Tempos.Add(new(p, 6500, 150));
        // Three simultaneous units, five lifetimes per unit. The overlap within
        // one Root is real, but one tick between two lifetimes is still a gap
        // even when both sides map to the same sample frame.
        for (int ch = 0; ch < 3; ch++)
        {
            MidiChannelRoot? root = null;
            for (int group = 4; group >= 0; group--)
            {
                int start = group * 3600 + ch * 17;
                var a = Add(p, start, 2500, root);
                root ??= p.MidiChannelRoots[^1];
                root.RoutingMode = MidiChannelRootRoutingMode.Fixed;
                root.FixedZeroBasedPort = 0;
                root.FixedZeroBasedChannel = (byte)ch;
                var b = Add(p, start + 1000, 2599, root);
                AddNote(p, a, 60, 4000, 60 + ch);
                AddNote(p, b, 500, 3000, 73 + ch);
                AddExpression(p, b, 0, 30 + group, 3);
                AddExpression(p, a, 2499, 84 + ch, 3);
                AddExpression(p, b, 2598, 100 + group, 4);
            }
        }
        using var compiler = new MidoraCompiler();
        var truth = Inline(MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler, origin, end), rate));
        Assert.Contains(truth, e => e.IsTerminal);
        string path = Path.Combine(Path.GetTempPath(), $"midora-lifetimes-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            using var second = new MidoraCompiler();
            var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(p, second, origin, end), rate);
            var units = plan.UnitFragments.ToArray().GroupBy(f => f.CanonicalUnitNumber)
                .ToDictionary(g => g.Key, g => g.ToArray());
            Assert.Equal(15, plan.Segments.Length);
            Assert.All(units.Values, group => Assert.Equal(5, group.Length));
            Assert.Equal(truth, Slice(plan, [], null));

            var random = new Random(941);
            for (int sample = 0; sample < 12; sample++)
            {
                var cached = Cache(plan, _ => random.Next(2) == 0);
                var policies = cached.Segments.ToArray().ToDictionary(s => (s.TrackId, s.SegmentId),
                    s => s.PcmCacheHit);
                bool Miss(ScheduledPortMidiMessage e)
                {
                    var m = e.Scheduled;
                    var fragments = units[m.Message.ChannelNumber];
                    var owner = m.EndingFragmentOrdinal != 0
                        ? fragments[m.EndingFragmentOrdinal - 1]
                        : fragments.Single(f => m.SampleFrame >= f.StartFrame && m.SampleFrame < f.EndFrame);
                    return !policies[(owner.TrackId, owner.SegmentId)];
                }

                var cuts = Enumerable.Range(0, 70).Select(_ => random.NextInt64(plan.TotalFrameCount))
                    .Concat(plan.Segments.ToArray().SelectMany(s => new[] { s.EndFrame, s.EndFrame + 1 }))
                    .ToArray();
                Assert.Equal(truth.Where(Miss).ToArray(),
                    Slice(plan, cuts, new MidiRenderEventDemandState(cached).Capture()));
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AContinuousThirdOwnerCannotHideDemandChangesAtAnotherOwnersSameFrameSeam()
    {
        using var p = Score();
        for (int ch = 0; ch < 2; ch++)
        {
            var left = Add(p, 0, 829);
            var root = p.MidiChannelRoots[ch];
            root.RoutingMode = MidiChannelRootRoutingMode.Fixed;
            root.FixedZeroBasedPort = 0;
            root.FixedZeroBasedChannel = (byte)ch;
            var right = Add(p, 830, 9170, root);
            AddNote(p, left, 0, 829, 50 + ch);
            AddExpression(p, left, 427, 7 + ch, 3);
            AddNote(p, right, 0, 100, 72 + ch);
            AddExpression(p, right, 15, 51 + ch, 3);
        }
        AddNote(p, Add(p, 0, 10000), 0, 9999, 40);
        var always = p.MidiChannelRoots[2];
        always.RoutingMode = MidiChannelRootRoutingMode.Fixed;
        always.FixedZeroBasedPort = 0;
        always.FixedZeroBasedChannel = 2;
        using var original = new MidoraCompiler();
        var truth = Inline(MidiRenderPlanAdapter.CreateRealtime(Compile(p, original), 48000));
        // Both groups close and restart on frame 243, one original tick apart.
        // Cache one side of each independently. Channel 2 is always live,
        // ensuring the cursor cannot reset merely because of global silence.
        string path = Path.Combine(Path.GetTempPath(), $"midora-mask-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            using var compiler = new MidoraCompiler();
            var stream = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler), 48000);
            var fragments = stream.UnitFragments.ToArray();
            Assert.Equal(5, stream.Segments.Length);
            bool Right(ScheduledMidiMessage m) => m.SampleFrame > 243
                || m.SampleFrame == 243 && m.EndingFragmentOrdinal == 0;
            long[] cuts = [1, 32, 84, 130, 237, 241, 242, 243, 244, 245, 248, 291, 410, 2900];
            for (int mask = 0; mask < 16; mask++)
            {
                bool Miss(int channel, bool right) => (mask & (1 << (2 * channel + (right ? 1 : 0)))) == 0;
                var cache = Cache(stream, s =>
                {
                    var f = fragments.Single(f => s.SegmentId == f.SegmentId && s.TrackId == f.TrackId);
                    return !Miss(f.CanonicalUnitNumber, s.StartFrame != 0);
                });
                var demand = new MidiRenderEventDemandState(cache).Capture();
                var expected = truth.Where(m => Miss(m.Scheduled.Message.ChannelNumber, Right(m.Scheduled))).ToArray();
                Assert.Equal(expected, Slice(stream, cuts, demand));
                Assert.Equal(expected, Slice(stream, [28, 220, 247, 262, 340], demand));
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(97)]
    [InlineData(119)]
    [InlineData(221)]
    public void SegmentPruningKeepsAdjacentReleasesUnorderedSegmentsAndSharedState(int origin)
    {
        using var p = Score(1000, 120);
        var first = Add(p, 0, 97);
        var track = p.PureMidiTracks[0];
        var sibling = Add(p, 14, 230, p.MidiChannelRoots[0]);
        AddExpression(p, sibling, 1, 29);
        AddNote(p, sibling, 29, 100, 80, 2);
        AddExpression(p, first, 10, 61);
        AddNote(p, first, 0, 97, 43, 3);
        AddNote(p, first, 2, 1234, 50, 6);
        var random = new Random(137);
        var starts = Enumerable.Range(0, 30).OrderBy(_ => random.Next()).ToArray();
        foreach (int i in starts)
        {
            var segment = new MidiSegment(p)
            {
                ProjectStartTick = 97 + 31 * i, ContentOffsetTick = 3,
                LengthTicks = i % 3 == 0 ? 31 : 22
            };
            track.Segments.Add(segment);
            if (i % 7 == 2) continue; // an empty segment still contributes to Root intervals
            if (i % 7 == 3)
                segment.OpaqueEvents.Add(new(p) { Tick = 5, Kind = OpaqueMidiEventKind.SystemExclusive,
                    Payload = [0x43, 0x10, 0x4c, 0x08, 0, 0x07, 0x01, 0xf7], Order = i * 4 });
            else if (i % 7 == 4) AddExpression(p, segment, 3, i);
            else if (i % 7 == 5)
                segment.ChannelEvents.Add(new(p) { Tick = 4, Kind = DirectMidiChannelEventKind.NoteOn,
                    Data1 = 63, Data2 = 70, Order = i * 4 });
            else AddNote(p, segment, 3, i % 2 == 0 ? 1000 : 22, 64, i * 4);
        }
        const int end = 1030;
        using var compiler = new MidoraCompiler();
        var resident = Compile(p, compiler, origin, end);
        Assert.False(resident.HasPagedEvents);
        var expected = Inline(MidiRenderPlanAdapter.CreateRealtime(resident, 48000));
        string path = Path.Combine(Path.GetTempPath(), $"midi-multipart-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            using var second = new MidoraCompiler();
            var streamed = MidiRenderPlanAdapter.CreateRealtime(Compile(p, second, origin, end), 48000);
            var cuts = Enumerable.Range(0, end - origin).Select(i => 24L * i).ToArray();
            Assert.Equal(expected, Slice(streamed, cuts, new MidiRenderEventDemandState(streamed).Capture()));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(8192)]
    [InlineData(8193)]
    public void OverBudgetDemandFallsBackWithoutAdvancingOrLosingTheNextSlice(int sources)
    {
        using var project = Score(1000, 120);
        var segment = Add(project, 0, 200);
        AddNote(project, segment, 0, 2, 60, 0);
        AddNote(project, segment, 1, 3, 61, 2);
        string path = Path.Combine(Path.GetTempPath(), $"midi-many-sources-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(project, path);
            using var compiler = new MidoraCompiler();
            var p = MidiRenderPlanAdapter.CreateRealtime(Compile(project, compiler, end: 200), 48000);
            var provider = Assert.IsType<CanonicalMidiRenderEventPageProvider>(p.EventPageProvider);
            var reader = Assert.IsType<CanonicalMidiRenderEventPageProvider.RollingReader>(
                ((IRollingMidiEventSource)provider).OpenReader(12000));
            // Additional enabled identities without cache owners are always
            // demanded. Retain all actual source indices and cache bindings.
            var ids = p.SourceIds.ToArray();
            var padding = Enumerable.Range(0, sources - ids.Length).Select(i => long.MaxValue - i);
            var padded = new MidiRenderPlan(p.SampleRate, p.TotalFrameCount, p.Ports, ids.Concat(padding).ToArray(),
                p.InitiallyDisabledSourceIndices, p.UnitFragments, p.Segments, p.UnitDescriptors, provider, null,
                p.CacheSourceBindings, p.ReferencedPresetKeys);
            var mask = new MidiRenderEventDemandState(padded).Capture();
            int count = mask.CountDemandedSources(0, 24);
            Assert.Equal(sources, count);
            var first = reader.Query(0, 24, mask, count, default).ToArray();
            Assert.NotEmpty(first);
            Assert.Equal(provider.Query(0, 24, mask), first);
            Assert.Equal(sources == 8192 ? 1 : 0, reader.Statistics.DemandPages);
            var next = new MidiRenderEventDemandState(p).Capture();
            var tail = reader.Query(24, 150, next, next.CountDemandedSources(24, 150), default).ToArray();
            Assert.NotEmpty(tail);
            Assert.Equal(provider.Query(24, 150, next), tail);
            Assert.Equal(sources == 8192 ? 2 : 1, reader.Statistics.DemandPages);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OverlappingEndpointPagesDoNotDropOrRepeatEqualTicks()
    {
        using var project = Score(1000, 120);
        var segment = Add(project, 0, 200);
        const int count = PureMidiContentPackWriter.MaximumEndpointPageRecordCount + 5;
        for (int n = 0; n < count; n++)
        {
            AddNote(project, segment, n % 2, 10, n % 128, n * 3);
            AddExpression(project, segment, n % 3, n % 128, n * 3 + 2);
        }
        string path = Path.Combine(Path.GetTempPath(), $"midi-pages-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(project, path);
            using var compiler = new MidoraCompiler();
            var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(project, compiler, end: 200), 48000);
            var provider = Assert.IsType<CanonicalMidiRenderEventPageProvider>(plan.EventPageProvider);
            var reader = ((IRollingMidiEventSource)provider).OpenReader(12000);
            var demand = new MidiRenderEventDemandState(plan).Capture();
            long first = 0;
            foreach (long end in new long[] { 24, 48, 232, 240, 241, 301, plan.TotalFrameCount })
            {
                var actual = reader.Query(first, end, demand, demand.CountDemandedSources(first, end), default);
                Assert.Equal(provider.Query(first, end, demand), actual);
                first = end;
            }
            Assert.True(reader.Statistics.MultiPageFallbacks > 0);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MonitoringRewindsMatchCompletePagedWindowsAndTerminalAfterHotBypass(int initialHits)
    {
        if (!OperatingSystem.IsWindows()) return; // Stream protocol uses named memory.
        using var score = Score(1000, 120);
        var notes = Add(score, 0, 6000);
        var shared = Add(score, 0, 6000, score.MidiChannelRoots[0]);
        var separate = Add(score, 0, 6000);
        score.MidiChannelRoots[0].RoutingMode = MidiChannelRootRoutingMode.Fixed;
        score.MidiChannelRoots[0].FixedZeroBasedPort = 0;
        score.MidiChannelRoots[0].FixedZeroBasedChannel = 0;
        for (int n = 0; n < 240; n++)
        {
            AddNote(score, notes, 25 * n, 50, 60 + n % 12, n * 2);
            AddExpression(score, shared, 25 * n, n % 128, n);
            AddNote(score, separate, 25 * n, 25, 78, n * 2);
        }
        shared.OpaqueEvents.Add(new(score) { Tick = 500, Kind = OpaqueMidiEventKind.SystemExclusive,
            Payload = [0x43, 0x10, 0x4c, 0x08, 0, 0x07, 0x01, 0xf7], Order = 999 });
        AddLogic(score);
        string dir = Directory.CreateTempSubdirectory("midora-stream-rewind-").FullName;
        try
        {
            using var pack = Page(score, Path.Combine(dir, "source.mpk"));
            using var compiler = new MidoraCompiler();
            var source = MidiRenderPlanAdapter.CreateRealtime(Compile(score, compiler, end: 6000), 48000);
            var provider = Assert.IsType<CanonicalMidiRenderEventPageProvider>(source.EventPageProvider);
            var plan = Cache(source, s => initialHits == 2 ||
                (initialHits == 1 && s.SourceIndex == source.Segments[0].SourceIndex));
            var mask = new MidiRenderEventDemandState(plan);
            int track = Array.IndexOf(plan.SourceIds.ToArray(), score.PureMidiTracks[1].Id.Value);
            Assert.True(track >= 0);
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(
                MidiRenderEventStreamProducer.Create(plan, dir));
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            long end = plan.TotalFrameCount;
            reader.RequestThrough(end);

            ScheduledPortMidiMessage[] Check(long frame)
            {
                Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted || reader.IsFaulted, 5000));
                Assert.False(reader.IsFaulted);
                Assert.False(producer.Snapshot.IsFaulted);
                Assert.Equal(end, reader.SafeThroughFrame);
                var expected = provider.Query(frame, end, mask.Capture())
                    .Concat(provider.QueryTerminal(mask.Capture())).ToArray();
                var actual = new List<ScheduledPortMidiMessage>();
                while (reader.TryDequeue(out var item)) actual.Add(item);
                Assert.Equal(expected, actual);
                return expected;
            }
            var original = Check(0);
            Assert.Equal(initialHits == 2, original.Length == 0);
            for (int i = 0; i < 24; i++)
            {
                // Both the rewind point and the Worker's later seek may move
                // backwards. Some generations should contain only releases.
                long frame = (i / 2 % 6) switch
                {
                    0 => 0, 1 => 11999, 2 => 12000, 3 => 12001, 4 => end - 1, _ => 19920
                };
                bool enable = (i & 1) != 0;
                MidiMonitoringCommand[] changes = [enable
                    ? MidiMonitoringCommand.EnableSource(track) : MidiMonitoringCommand.DisableSource(track)];
                Assert.True(mask.ApplyMonitoringCommands(changes));
                producer.ApplyMonitoringCommands(changes, Math.Max(0, frame - 17));
                reader.Seek(frame);
                var values = Check(frame);
                Assert.Contains(values, item => item.IsTerminal);
                Assert.Equal(frame <= 239 * 600, values.Any(item =>
                    item.Scheduled.SourceIndex == track && item.Scheduled.Message.MessageType == MidiMessageType.ControlChange
                    && item.Scheduled.Message.Byte1 == 11));
                if (!enable) Assert.DoesNotContain(values, item => item.Scheduled.SourceIndex == track
                    && MidiRenderEventDemandSnapshot.IsNote(item.Scheduled.Message));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("all", 7)]
    [InlineData("part", 5)]
    [InlineData("none", 0)]
    [InlineData("edited", 6)]
    [InlineData("rewound", 0)]
    [InlineData("small", 0)]
    public void FirstSliceOnlyDecodesItsDemandedColdPagesOnce(string mode, int staged)
    {
        using var p = Score(1000, 120);
        for (int t = 0; t < 8; t++)
        {
            int start = t == 7 ? 500 : 0;
            var segment = Add(p, start, 7000 - start);
            for (int n = 0; n < 5200; n++) AddNote(p, segment, n, 2, 40 + t, 2 * n);
        }

        string path = Path.Combine(Path.GetTempPath(), $"midora-first-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pages = new PureMidiContentPackDecodedCache();
            using var pack = Page(p, path, pages);
            if (mode == "edited") AddNote(p, p.PureMidiTracks[1].Segments[0], 42, 42, 80, 24001);
            using var compiler = new MidoraCompiler();
            var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler, end: 7000), 48000);
            var demand = new MidiRenderEventDemandState(mode switch
            {
                "none" => Cache(plan, _ => true),
                "part" => Cache(plan, s => p.PureMidiTracks.Take(2).Any(t => t.Id.Value == s.TrackId)),
                _ => plan
            }).Capture();
            var provider = Assert.IsType<CanonicalMidiRenderEventPageProvider>(plan.EventPageProvider);
            var reader = mode == "small"
                ? new CanonicalMidiRenderEventPageProvider.RollingReader(provider, 12000, 4) { FirstRequest = true }
                : ((IRollingMidiEventSource)provider).OpenReader(12000);
            if (mode == "rewound") reader.Reset();
            pages.RemoveOwner(pack);
            long misses = pack.PageCacheMissCount;
            var result = reader.Query(0, 12000, demand, demand.CountDemandedSources(0, 12000), default).ToArray();
            if (mode is "all" or "part" or "none") Assert.Equal(2 * staged, pack.PageCacheMissCount - misses);
            Assert.Equal(Environment.ProcessorCount >= 4 ? 2 * staged : 0, reader.Statistics.ColdPages);
            Assert.Equal(provider.Query(0, 12000, demand), result);
            int firstPages = reader.Statistics.ColdPages;
            pages.RemoveOwner(pack);
            reader.Reset();
            var all = new MidiRenderEventDemandState(plan).Capture();
            var again = reader.Query(0, 12000, all, all.CountDemandedSources(0, 12000), default).ToArray();
            Assert.Equal(provider.Query(0, 12000, all), again);
            Assert.Equal(firstPages, reader.Statistics.ColdPages);
        }
        finally { File.Delete(path); }
    }
}
