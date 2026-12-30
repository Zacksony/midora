using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Playback.Tests;

public sealed partial class SampleLifecycleTests
{
    internal static PureMidiContentPack Page(MidoraProject p, string path,
        PureMidiContentPackDecodedCache? cache = null)
    {
        using var writer = new PureMidiContentPackWriter(path);
        var segments = p.PureMidiTracks.SelectMany(t => t.Segments).ToArray();
        foreach (var s in segments)
        {
            foreach (var n in s.Notes)
                writer.AddNote(s.Id, new(n.Id, n.StartTick, n.LengthTicks, n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOnOrder, n.NoteOffOrder));
            foreach (var e in s.ChannelEvents)
                writer.AddChannelEvent(s.Id, new(e.Id, e.Tick, e.Kind, e.Data1, e.Data2, e.Order));
            foreach (var e in s.OpaqueEvents)
                writer.AddOpaqueEvent(s.Id, new(e.Id, e.Tick, e.Kind, e.MetaType, e.Payload, e.Order));
        }
        var pack = writer.Complete(cache);
        foreach (var s in segments)
        {
            s.Notes.Clear();
            s.ChannelEvents.Clear();
            s.OpaqueEvents.Clear();
            s.AttachPagedContent(pack.GetSegmentSource(s.Id));
        }
        return pack;
    }

    private static MidiRenderPlan Cache(MidiRenderPlan p, Func<MidiSegmentRenderPlan, bool> hit)
    {
        var owners = p.Segments.ToArray().Select(s => new MidiSegmentRenderPlan(s.TrackId, s.SegmentId,
            s.SourceIndex, s.StartFrame, s.EndFrame, s.SemanticFingerprint, new string('a', 64), 0, hit(s))).ToArray();
        return new(p.SampleRate, p.TotalFrameCount, p.Ports, p.SourceIds, p.InitiallyDisabledSourceIndices,
            p.UnitFragments, owners, p.UnitDescriptors, p.EventPageProvider, null, p.CacheSourceBindings, p.ReferencedPresetKeys);
    }

    private static ScheduledPortMidiMessage[] Slice(MidiRenderPlan p, long[] cuts, MidiRenderEventDemandSnapshot? demand)
    {
        var provider = Assert.IsAssignableFrom<IMidiRenderEventDemandAwarePageProvider>(p.EventPageProvider);
        var cursor = (provider as IRollingMidiEventSource)?.OpenReader(p.SampleRate / 4);
        List<ScheduledPortMidiMessage> result = [];
        long first = 0;
        foreach (long next in cuts.Append(p.TotalFrameCount).Distinct().Order())
        {
            if (next <= first || next > p.TotalFrameCount) continue;
            var records = demand is null ? provider.Query(first, next) : provider.Query(first, next, demand);
            if (cursor is not null && demand is not null)
            {
                var expected = records.ToArray();
                records = cursor.Query(first, next, demand, demand.CountDemandedSources(first, next), default).ToArray();
                Assert.Equal(expected, records);
            }
            foreach (var item in records)
            {
                Assert.False(item.IsTerminal);
                Assert.InRange(item.Scheduled.SampleFrame, first, next - 1);
                result.Add(item);
            }
            first = next;
        }
        Assert.Empty(provider.Query(p.TotalFrameCount, p.TotalFrameCount + 1));
        foreach (var item in Assert.IsAssignableFrom<IMidiRenderTerminalEventProvider>(provider).QueryTerminal(demand))
        {
            Assert.True(item.IsTerminal);
            Assert.Equal(p.TotalFrameCount, item.Scheduled.SampleFrame);
            result.Add(item);
        }
        return result.ToArray();
    }

    private static ScheduledPortMidiMessage[] Inline(MidiRenderPlan p) => p.Ports.ToArray()
        .SelectMany(port => port.Events.ToArray().Select(e => new ScheduledPortMidiMessage(port.ZeroBasedPortNumber, e)
            { IsTerminal = e.SampleFrame == p.TotalFrameCount })).ToArray();

    [Theory]
    [InlineData(96, 96)]
    [InlineData(96, 97)]
    [InlineData(96, 105)]
    [InlineData(96, 64)]
    public void ControlOnlyRootHasOneCleanupAtItsHardFrameAndNotAtPageSeams(long length, long end)
    {
        const int hz = 48000;
        using var project = Score();
        var segment = Add(project, 0, length);
        AddExpression(project, segment, 5, 60, 1);
        using var compiler = new MidoraCompiler();
        var resident = MidiRenderPlanAdapter.CreateRealtime(Compile(project, compiler, 0, end), hz);
        var expected = Inline(resident);
        long stop = Frame(Math.Min(length, end), hz);
        var cleanup = Assert.Single(expected, e => e.Scheduled.Message.MessageType == MidiMessageType.ControlChange
            && e.Scheduled.Message.Byte1 == 120);
        Assert.Equal(stop, cleanup.Scheduled.SampleFrame);
        // At this TPQN, 96 and 97 map to the same frame; 105 does not.
        Assert.Equal(stop == Frame(end, hz), cleanup.IsTerminal);
        string directory = Path.Combine(AppContext.BaseDirectory, ".tmp", $"gp2-playback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var pack = Page(project, Path.Combine(directory, "controls.mpk"));
            using var second = new MidoraCompiler();
            var result = Compile(project, second, 0, end);
            Assert.True(result.HasPagedPureMidiEvents);
            var streamed = MidiRenderPlanAdapter.CreateRealtime(result, hz);
            long[] cuts = [1, stop - 1, stop];
            Assert.Equal(expected, Slice(streamed, cuts, null));
            Assert.Equal(expected, Slice(streamed, cuts, new MidiRenderEventDemandState(streamed).Capture()));
            var hot = Cache(streamed, _ => true);
            Assert.Empty(Slice(streamed, cuts, new MidiRenderEventDemandState(hot).Capture()));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(long.MaxValue - 60000L, 100000L)]
    [InlineData(100000L, long.MaxValue - 60000L)]
    public void PagedWindowsWithLargeOffsetsMatchTheSameLocalSchedule(long origin, long offset)
    {
        // Both axis ends are representable. An intermediate project + content
        // sum need not fit, and an indexed exclusive query can't use MaxValue+1.
        const int len = 60000;
        using var p = Score();
        var s = Add(p, origin, len);
        s.ContentOffsetTick = offset;
        AddNote(p, s, offset + 829, len - 829, 73);
        AddExpression(p, s, offset + 830, 47, 3);
        string path = Path.Combine(Path.GetTempPath(), $"late-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            using var compiler = new MidoraCompiler();
            var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler, origin, origin + len), 48000);
            Assert.Equal(17579, plan.TotalFrameCount);
            var events = Slice(plan, [1, 243, 244, 17578], new MidiRenderEventDemandState(plan).Capture());
            Assert.Single(events, e => e.Scheduled.SampleFrame == 243 && e.Scheduled.Message.PackedValue == MidiMessage.NoteOn(0, 73, 64).PackedValue);
            Assert.Single(events, e => e.Scheduled.SampleFrame == 243 && e.Scheduled.Message.PackedValue == MidiMessage.ControlChange(0, 11, 47).PackedValue);
            Assert.Single(events, e => e.IsTerminal && e.Scheduled.Message.PackedValue == MidiMessage.NoteOff(0, 73, 50).PackedValue);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NonzeroOriginRestoresParametersBeforeEveryOriginalTickOnTheFirstFrame()
    {
        using var p = Score();
        var selector = Add(p, 0, 640);
        var data = Add(p, 0, 640, p.MidiChannelRoots[0]);
        void Write(MidiSegment s, int tick, int cc, int value) => s.ChannelEvents.Add(new(p)
        {
            Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = cc,
            Data2 = value, Order = s.ChannelEvents.Count
        });
        Write(selector, 15, 101, 0); Write(selector, 15, 100, 0);
        Write(data, 16, 6, 12); Write(data, 100, 38, 8); Write(data, 101, 6, 24);
        Write(data, 102, 6, 36); Write(data, 500, 6, 49);
        AddNote(p, data, 160, 400, 70, 8);
        Assert.Equal(0, Frame(1, 48000));
        Assert.Equal(1, Frame(2, 48000));
        using var compiler = new MidoraCompiler();
        var inline = Inline(MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler, 100, 500), 48000));
        Assert.Equal(new[] { "0:101=0", "0:100=0", "0:6=12", "0:38=8", "0:6=24", "1:6=36" },
            inline.Select(x => x.Scheduled).Where(s => s.Message.MessageType == MidiMessageType.ControlChange
                && s.Message.Byte1 is 101 or 100 or 6 or 38)
                .Select(e => $"{e.SampleFrame}:{e.Message.Byte1}={e.Message.Byte2}"));
        string path = Path.Combine(Path.GetTempPath(), $"state-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler, 100, 500), 48000);
            Assert.Equal(inline, Slice(plan, [1, 2, 30, plan.TotalFrameCount - 1], new MidiRenderEventDemandState(plan).Capture()));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(8000, 0, false)]
    [InlineData(44100, 0, false)]
    [InlineData(48000, 0, false)]
    [InlineData(48000, 828, false)]
    [InlineData(192000, 0, false)]
    [InlineData(45671, 8, false)]
    [InlineData(48000, 828, true)]
    public void PagedWindowsMatchIndependentScheduleIncludingTheTerminalSuffix(int hz, int origin, bool tempo)
    {
        const long end = 60000;
        using var p = Score();
        var s = Add(p, 0, end + 100);
        var root = p.MidiChannelRoots[0];
        root.RoutingMode = MidiChannelRootRoutingMode.Fixed;
        root.FixedZeroBasedPort = 0;
        root.FixedZeroBasedChannel = 0;
        if (tempo) p.Conductor.Tempos.Add(new(p, 40958, 150));
        AddNote(p, s, 0, 25);
        AddExpression(p, s, 4, 5, 2);
        int i = 0;
        foreach (long tick in new long[] { 829, 830, 831, 40958, 40959, 40960, 59998, 59999 })
        {
            AddNote(p, s, tick, 25, 70 + i, 4 + i * 3);
            AddExpression(p, s, tick, 40 + i, 3 + i * 3);
            i++;
        }
        AddNote(p, s, end, 1, 108, 35);
        AddExpression(p, s, end, 99, 36);
        s.OpaqueEvents.Add(new(p) { Tick = 830, Kind = OpaqueMidiEventKind.SystemExclusive,
            Payload = [0x43, 0x10, 0x4c, 0x08, 0, 0x07, 0x01, 0xf7], Order = 6 });
        using var compiler = new MidoraCompiler();
        var resident = Compile(p, compiler, origin, end);
        long Gold(long tick) => Frame(tick - origin + (tempo ? Math.Max(0, tick - 40958) : 0), hz);
        var plan = MidiRenderPlanAdapter.CreateRealtime(resident, hz);
        var expected = Inline(plan);
        Assert.Equal(Gold(end), plan.TotalFrameCount);
        Assert.Single(expected, e => e.Scheduled.IsChannelModeSystemExclusive);
        Assert.DoesNotContain(expected, e => e.Scheduled.Message.MessageType == MidiMessageType.NoteOn && e.Scheduled.Message.Byte1 == 108);
        Assert.DoesNotContain(expected, e => e.Scheduled.Message.Byte1 == 11 && e.Scheduled.Message.Byte2 == 99);
        Assert.Equal(resident.Events.ToArray().Select(e => (Gold(e.Tick), e.ZeroBasedPort, e.Message)).ToArray(),
            expected.Where(e => !e.Scheduled.IsChannelModeSystemExclusive).Select(e =>
                (e.Scheduled.SampleFrame, e.ZeroBasedPortNumber, e.Scheduled.Message)).ToArray());
        Assert.Contains(expected, e => e.IsTerminal && e.Scheduled.Message.MessageType == MidiMessageType.NoteOff);
        string path = Path.Combine(Path.GetTempPath(), $"boundary-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            using var second = new MidoraCompiler();
            var compiled = Compile(p, second, origin, end);
            Assert.True(compiled.HasPagedPureMidiEvents);
            var streamed = MidiRenderPlanAdapter.CreateRealtime(compiled, hz);
            var rng = new Random(227);
            var cuts = Enumerable.Range(0, 24).Select(_ => rng.NextInt64(0, plan.TotalFrameCount))
                .Concat([1L, 243, 12000, Gold(829), Gold(40959), Gold(end) - 1]).ToArray();
            Assert.Equal(expected, Slice(streamed, [], null));
            Assert.Equal(expected, Slice(streamed, cuts, new MidiRenderEventDemandState(streamed).Capture()));
            var hot = Cache(streamed, _ => true);
            Assert.Empty(Slice(streamed, cuts, new MidiRenderEventDemandState(hot).Capture()));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingOnlyWindowIsCountedJustLikeTheEventsSentToTheRing(bool bothHot)
    {
        if (!OperatingSystem.IsWindows()) return; // Named shared memory.
        using var p = Score();
        var left = Add(p, 0, 40958);
        var right = Add(p, 40960, 60000 - 40960, p.MidiChannelRoots[0]);
        AddNote(p, left, 0, left.LengthTicks, 70);
        AddNote(p, right, 0, right.LengthTicks, 71);
        string dir = Directory.CreateTempSubdirectory("midora-closing-window-").FullName;
        try
        {
            using var pack = Page(p, Path.Combine(dir, "events.mpk"));
            using var compiler = new MidoraCompiler();
            var original = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler, end: 60000), 48000);
            var plan = Cache(original, s => bothHot || s.StartFrame == 12000);
            Assert.Equal(12000, plan.Segments[0].EndFrame);
            Assert.Equal(12000, plan.Segments[1].StartFrame);
            using var producer = Assert.IsType<MidiRenderEventStreamProducer>(MidiRenderEventStreamProducer.Create(plan, dir));
            using var reader = new MidiRenderEventStreamReader(producer.Descriptor);
            Assert.True(SpinWait.SpinUntil(() => reader.IsCompleted || reader.IsFaulted, 5000));
            Assert.False(reader.IsFaulted);
            List<ScheduledPortMidiMessage> sent = [];
            while (reader.TryDequeue(out var record)) sent.Add(record);
            if (bothHot) Assert.Empty(sent);
            else
            {
                Assert.Single(sent, e => e.Scheduled.SampleFrame == 12000 && e.Scheduled.EndingFragmentOrdinal == 1
                    && e.Scheduled.Message.PackedValue == MidiMessage.NoteOff(0, 70, 50).PackedValue);
                Assert.DoesNotContain(sent, e => e.Scheduled.SampleFrame >= 12000 && e.Scheduled.EndingFragmentOrdinal != 1);
            }
            var capture = producer.Snapshot;
            Assert.Equal(sent.Count, capture.EmittedRecordCount);
            Assert.Equal(2, capture.QueriedWindowCount);
            Assert.Equal(bothHot ? 2 : 0, capture.FullySuppressedWindowCount);
            var stats = producer.ReadStatistics!.Value;
            Assert.Equal(bothHot ? 0 : 2, stats.QueryWindows);
            if (bothHot) Assert.Equal(0, stats.EndpointLookups);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void AGapWhoseFramesTouchMustNotMergeAndMustRetainTheCorrectBoundaryOwner()
    {
        using var p = Score();
        // Reverse creation order ensures an ID sort cannot manufacture chronology.
        var right = Add(p, 830, 9170);
        var left = Add(p, 0, 829, p.MidiChannelRoots[0]);
        AddNote(p, left, 0, 829, 60);
        AddNote(p, right, 0, 20, 61);
        using var compiler = new MidoraCompiler();
        var plan = MidiRenderPlanAdapter.CreateRealtime(Compile(p, compiler), 48000);
        Assert.Equal(2, plan.UnitFragments.Length);
        var expected = Inline(plan);
        var boundary = expected.Where(e => e.Scheduled.SampleFrame == 243).ToArray();
        Assert.Contains(boundary, e => e.Scheduled.Message.MessageType == MidiMessageType.NoteOff
            && e.Scheduled.EndingFragmentOrdinal == 1);
        Assert.Contains(boundary, e => e.Scheduled.Message.MessageType == MidiMessageType.NoteOn
            && e.Scheduled.EndingFragmentOrdinal == 0);
        string path = Path.Combine(Path.GetTempPath(), $"gap-{Guid.NewGuid():N}.mpk");
        try
        {
            using var pack = Page(p, path);
            using var second = new MidoraCompiler();
            var streamed = MidiRenderPlanAdapter.CreateRealtime(Compile(p, second), 48000);
            Assert.Equal(expected, Slice(streamed, [243], null));
            var allHot = new MidiRenderEventDemandState(Cache(streamed, _ => true)).Capture();
            Assert.Equal(0, allHot.CountDemandedSources(243, 244));
            Assert.Empty(Slice(streamed, [243, 244], allHot));
            foreach (bool leftHot in new[] { true, false })
            {
                var cache = Cache(streamed, s => (s.StartFrame == 0) == leftHot);
                var demand = new MidiRenderEventDemandState(cache).Capture();
                // A cold left group and a cached right group still require the
                // left NoteOff/reset suffix, even though no new PCM is needed.
                Assert.True(demand.MayDemandSource(cache.Segments[0].SourceIndex, 243, 244));
                Assert.True(demand.CountDemandedSources(243, 244) > 0);
                Assert.Equal(leftHot, demand.CountDemandedSources(244, 245) > 0);
                var miss = Slice(streamed, [243, 244], demand);
                Assert.Equal(boundary.Where(e => (e.Scheduled.EndingFragmentOrdinal == 1) != leftHot),
                    miss.Where(e => e.Scheduled.SampleFrame == 243));
            }
        }
        finally { File.Delete(path); }
    }
}
