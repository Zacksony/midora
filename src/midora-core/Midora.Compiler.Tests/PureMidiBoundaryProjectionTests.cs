using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class PureMidiBoundaryProjectionTests
{
    [Theory]
    [InlineData(MidiChannelRootRoutingMode.Fixed, true)]
    [InlineData(MidiChannelRootRoutingMode.Fixed, false)]
    [InlineData(MidiChannelRootRoutingMode.Auto, true)]
    [InlineData(MidiChannelRootRoutingMode.Auto, false)]
    public void EmptyTicksNeverActivateASegmentButKeepFixedReservationsAndTrackStructure(
        MidiChannelRootRoutingMode mode, bool blank)
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Root", RoutingMode = mode, FixedZeroBasedChannel = 3 };
        project.MidiChannelRoots.Add(root);
        PureMidiTrack track = new(project) { Name = "Track", MidiChannelRootId = root.Id };
        project.PureMidiTracks.Add(track);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        MidiSegment segment = new(project) { LengthTicks = 100 };
        track.Segments.Add(segment);
        if (!blank)
        {
            segment.Notes.Add(new(project) { StartTick = 1, LengthTicks = 98, Key = 60, NoteOnVelocity = 90 });
            segment.OpaqueEvents.Add(new(project)
            {
                Tick = 4, Kind = OpaqueMidiEventKind.SystemExclusive,
                Payload = [0x43, 0x10, 0x4c, 0x08, 0x03, 0x07, 0x01, 0xf7], Order = 7
            });
        }
        using MidoraCompiler compiler = new();
        foreach (long tick in new long[] { 0, 22, 99, 100, 101 })
        {
            CanonicalCompiledResult result = compiler.CompileIncremental(project, new(),
                new() { StartTick = tick, EndTick = tick, IncludedTrackIds = [track.Id] });
            Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
            Assert.Empty(result.Events.ToArray());
            Assert.Empty(result.Allocations.ToArray());
            Assert.Empty(result.ChannelModeSystemExclusiveEvents.ToArray());
            Assert.Empty(result.OpaqueMidiEvents.ToArray());
            Assert.Equal(0, Assert.Single(result.SmfTracks.ToArray()).EndTick);
            int reserved = mode == MidiChannelRootRoutingMode.Fixed ? 1 : 0;
            Assert.Equal(reserved, result.Statistics.ReservedMidiRootUnitCount);
            Assert.Equal(reserved, result.Statistics.PeakChannelUnitCount);
            Assert.Equal(reserved, result.Statistics.AllocatedMidiRootUnitCount);
        }
        CanonicalCompiledResult active = compiler.CompileFull(project, new() { StartTick = 22, EndTick = 23 });
        Assert.True(active.IsConsumable);
        Assert.Single(active.Allocations.ToArray());
        Assert.Equal(1, active.Statistics.PeakChannelUnitCount);
        Assert.Equal(blank ? 0 : 1, active.ChannelModeSystemExclusiveEvents.Length);
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("text")]
    [InlineData("control")]
    [InlineData("ended")]
    [InlineData("explicit")]
    public void OneHardStopRegardlessOfRequestEndOrLastSound(string content)
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Root" };
        project.MidiChannelRoots.Add(root);
        MidiSegment segment = AddMember(project, root, 0, 10);
        switch (content)
        {
            case "control":
                segment.ChannelEvents.Add(new(project)
                    { Tick = 1, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 40 });
                break;
            case "ended":
                segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 4, Key = 60, NoteOnVelocity = 90 });
                break;
            case "text":
                segment.OpaqueEvents.Add(new(project)
                    { Tick = 3, Kind = OpaqueMidiEventKind.Meta, MetaType = 1, Payload = "text"u8.ToArray() });
                break;
            case "explicit":
                for (int i = 0; i < 2; i++) segment.ChannelEvents.Add(new(project)
                    { Tick = 2, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 120, Data2 = i, Order = i });
                break;
        }
        MidoraId owner = project.PureMidiTracks[0].Id;
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "gp2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            CanonicalMidiEvent[][] expected = Verify();
            using PureMidiContentPack pack = Page(project, Path.Combine(folder, "source.mpk"));
            CanonicalMidiEvent[][] actual = Verify();
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i]);
        }
        finally { Directory.Delete(folder, true); }

        CanonicalMidiEvent[][] Verify()
        {
            using MidoraCompiler compiler = new();
            List<CanonicalMidiEvent[]> results = [];
            project.SetEndMarker(null);
            foreach ((long start, long? end, long stop) in new (long, long?, long)[]
                { (0, null, 10), (0, 10, 10), (0, 11, 10), (0, 6, 6), (5, 10, 10), (2, 10, 10), (0, null, 7) })
            {
                if (stop == 7) project.SetEndMarker(7);
                CanonicalCompiledResult result = compiler.CompileFull(project, new() { StartTick = start, EndTick = end });
                Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
                CanonicalMidiEvent[] events = result.QueryEventPages(start, result.EndTick).SelectMany(p => p.Items).ToArray();
                Assert.Equal(events.LongLength, result.TotalEventCount);
                Assert.Equal(content == "text" && start <= 3 ? 1 : 0,
                    result.QuerySmfTrackOpaqueEventPages(owner).SelectMany(p => p.Items).Count());
                CanonicalMidiEvent[] stops = events.Where(IsSoundOff).ToArray();
                CanonicalMidiEvent cleanup = Assert.Single(stops, e => e.Role == CanonicalEventRole.RootBoundaryCleanup);
                Assert.Equal(stop, cleanup.Tick);
                Assert.Equal(0, cleanup.Message.Byte2);
                Assert.Equal(SourceOrigin.MidiChannelRootLifecycle, cleanup.Source.Origin);
                Assert.Equal(root.Id, cleanup.Source.MidiChannelRootId);
                Assert.Equal(owner, cleanup.ExportTrackId);
                Assert.Equal(segment.Id, cleanup.Source.MidiSegmentId);
                Assert.Equal(content == "explicit" && start <= 2 ? 3 : 1, stops.Length);
                Assert.All(stops[..^1], e => Assert.Equal(CanonicalEventRole.DirectMidi, e.Role));
                if (content == "control")
                    Assert.Equal(new byte[] { 120, 11 }, events.Where(e => e.Tick == stop).Select(e => e.Message.Byte1));
                if (result.EndTick == 11)
                    Assert.Equal(events, result.QueryEventPages(0, 10).Concat(result.QueryEventPages(10, 11))
                        .SelectMany(p => p.Items).ToArray());
                results.Add(events);
            }
            return results.ToArray();
        }
    }

    private static bool IsSoundOff(CanonicalMidiEvent e) =>
        e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 120;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectedRootFreezesBoundaryOwnerAndResetTargetsPerConnectedComponent(bool paged)
    {
        using MidoraProject p = new(480);
        MidiChannelRoot root = new(p) { Name = "Shared" };
        p.MidiChannelRoots.Add(root);
        MidiSegment a = AddMember(p, root, 0, 10);
        MidiSegment b = AddMember(p, root, 10, 10);
        MidiSegment c = AddMember(p, root, 25, 10);
        MidiSegment d = AddMember(p, root, 5, 15);
        a.ChannelEvents.Add(new(p) { Tick = 1, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 7, Data2 = 41 });
        b.ChannelEvents.Add(new(p) { Tick = 2, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 10, Data2 = 56 });
        c.ChannelEvents.Add(new(p) { Tick = 3, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 97 });
        d.Notes.Add(new(p) { StartTick = 0, LengthTicks = 1, Key = 40, NoteOnVelocity = 71 });
        MidoraId[] ids = p.PureMidiTracks.Select(t => t.Id).ToArray();
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "gp2-owner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using PureMidiContentPack? pack = paged ? Page(p, Path.Combine(folder, "source.mpk")) : null;
            using MidoraCompiler compiler = new();
            Check([ids[0]], 35, (10, 0, [120, 7]));
            Check([ids[1], ids[0]], 35, (20, 1, [120, 7, 10]));
            Check(ids, 35, (20, 1, [120, 7, 10]), (35, 2, [120, 11]));
            Check(ids, 10, (10, 0, [120, 7]));
            Check(ids, 14, (14, 1, [120, 7, 10]));
            p.ArrangementTracks.Reverse();
            Check(ids, 14, (14, 3, [120, 7, 10]));
            Check(ids, 36, (20, 3, [120, 7, 10]), (35, 2, [120, 11]));
            p.ArrangementTracks.Reverse();
            Check(ids, 35, (20, 1, [120, 7, 10]), (35, 2, [120, 11]));

            void Check(MidoraId[] selected, long end, params (long Tick, int Track, byte[] Ccs)[] boundaries)
            {
                CompilationRequest request = new() { EndTick = end, IncludedTrackIds = [.. selected] };
                CanonicalCompiledResult result = compiler.CompileIncremental(p, new(), request);
                using MidoraCompiler independent = new();
                CanonicalCompiledResult full = independent.CompileFull(p, request);
                Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
                Assert.Equal(full.Fingerprint, result.Fingerprint);
                CanonicalMidiEvent[] events = result.QueryEventPages(0, end).SelectMany(page => page.Items).ToArray();
                Assert.Equal(full.QueryEventPages(0, end).SelectMany(page => page.Items), events);
                Assert.Equal(events.LongLength, result.TotalEventCount);
                var cleanups = events.Where(e => e.Role == CanonicalEventRole.RootBoundaryCleanup).ToArray();
                Assert.Equal(boundaries.Select(b => b.Tick), cleanups.Where(IsSoundOff).Select(e => e.Tick));
                foreach ((long tick, int track, byte[] ccs) in boundaries)
                {
                    var at = cleanups.Where(e => e.Tick == tick).ToArray();
                    Assert.Equal(ccs, at.Select(e => e.Message.Byte1));
                    Assert.All(at, e =>
                    {
                        Assert.Equal(ids[track], e.ExportTrackId);
                        Assert.Equal(p.PureMidiTracks[track].Segments[0].Id, e.Source.MidiSegmentId);
                    });
                }
                foreach (MidoraId track in selected)
                    Assert.Equal(cleanups.Where(e => e.ExportTrackId == track).Select(e => (e.Tick, e.Message)),
                        result.QuerySmfTrackChannelEventPages(track).SelectMany(page => page.Items)
                            .Where(e => e.Role == CanonicalEventRole.RootBoundaryCleanup).Select(e => (e.Tick, e.Message)));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisconnectedPredecessorIsNotAStartReleaseButASliceStillClosesIt(bool paged)
    {
        using MidoraProject p = new(480);
        MidiChannelRoot root = new(p) { Name = "Shared" };
        p.MidiChannelRoots.Add(root);
        MidiSegment previous = AddMember(p, root, 0, 10);
        previous.Notes.Add(new(p) { StartTick = 1, LengthTicks = 9, Key = 60, NoteOnVelocity = 100 });
        previous.Notes.Add(new(p) { StartTick = 1, LengthTicks = 24, Key = 61, NoteOnVelocity = 90 });
        previous.ChannelEvents.Add(new(p) { Tick = 3, Kind = DirectMidiChannelEventKind.NoteOn, Data1 = 62, Data2 = 95 });
        MidiSegment next = AddMember(p, root, 20, 10);
        next.ChannelEvents.Add(new(p) { Tick = 2, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 71 });
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "gp2-disjoint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using PureMidiContentPack? pack = paged ? Page(p, Path.Combine(folder, "source.mpk")) : null;
            using MidoraCompiler compiler = new();
            CanonicalCompiledResult cut = compiler.CompileFull(p, new() { StartTick = 10, EndTick = 30 });
            Assert.True(cut.IsConsumable);
            var events = cut.QueryEventPages(10, 30).SelectMany(page => page.Items).ToArray();
            Assert.DoesNotContain(events, e => e.Tick < 20);
            Assert.Equal(events.LongLength, cut.TotalEventCount);
            Assert.Empty(cut.QuerySmfTrackChannelEventPages(p.PureMidiTracks[0].Id).SelectMany(page => page.Items));
            CanonicalCompiledResult whole = compiler.CompileFull(p);
            var slice = whole.QueryEventPages(10, 30).SelectMany(page => page.Items).Where(e => e.Tick == 10).ToArray();
            Assert.Equal(new byte[] { 60, 61, 62 }, slice.Where(e => e.Message.MessageType == MidiMessageType.NoteOff)
                .Select(e => e.Message.Byte1).Order());
            Assert.Single(slice, IsSoundOff);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryTrackSubsetClosesOnlyOnTheLastOccupiedTickOfEachRun(bool paged)
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Shared" };
        project.MidiChannelRoots.Add(root);
        // Ties at both ends, a bridge, a one-tick gap and blank members.
        foreach (var (start, length) in new[] { (2, 3), (0, 2), (4, 5), (6, 3), (10, 1) })
        {
            var segment = AddMember(project, root, start, length);
            if (length != 3) segment.ChannelEvents.Add(new(project)
            {
                Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 50, Tick = 0
            });
        }
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using PureMidiContentPack? pack = paged ? Page(project, Path.Combine(folder, "source.mpk")) : null;
            using MidoraCompiler compiler = new();
            for (int mask = 1; mask < (1 << project.PureMidiTracks.Count); mask++)
            {
                var selected = project.PureMidiTracks.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
                foreach (var (start, end) in new[] { (0, 12), (2, 5), (4, 7), (5, 11), (6, 6), (9, 11) })
                {
                    var request = new CompilationRequest
                    {
                        StartTick = start, EndTick = end,
                        IncludedTrackIds = selected.Reverse().Select(t => t.Id).ToHashSet()
                    };
                    var result = compiler.CompileIncremental(project, new(), request);
                    Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
                    // Independent discrete-time oracle: no interval merge, no compiler range helpers.
                    var expected = new List<(long Tick, MidoraId Owner)>();
                    PureMidiTrack? previous = null;
                    for (int tick = start; tick <= end; tick++)
                    {
                        var owner = tick == end ? null : selected.FirstOrDefault(t =>
                            t.Segments.Any(s => s.ProjectStartTick <= tick && tick < s.ProjectStartTick + s.LengthTicks));
                        if (previous is not null && owner is null) expected.Add((tick, previous.Id));
                        previous = owner;
                    }
                    Assert.Equal(start, result.StartTick);
                    Assert.Equal(end, result.EndTick);
                    if (start == end)
                    {
                        Assert.Empty(expected);
                        Assert.Equal(0, result.TotalEventCount);
                        continue; // The page API requires a nonempty subrange.
                    }
                    var events = result.QueryEventPages(start, end).SelectMany(p => p.Items).ToArray();
                    Assert.Equal(expected, events.Where(e => e.Role == CanonicalEventRole.RootBoundaryCleanup && IsSoundOff(e))
                        .Select(e => (e.Tick, e.ExportTrackId)));
                    Assert.Equal(events.LongLength, result.TotalEventCount);
                    Assert.Equal(events, Enumerable.Range(start, end - start)
                        .SelectMany(t => result.QueryEventPages(t, t + 1, false)).SelectMany(p => p.Items));
                }
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false, false, 16)]
    [InlineData(true, false, 16)]
    [InlineData(false, true, 16)]
    [InlineData(true, true, 16)]
    [InlineData(true, false, 1000002)]
    public void TerminalLookupStillUsesFifoOwnershipAcrossCropsAndRawPrefixes(
        bool paged, bool raw, long lookback)
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Root" };
        project.MidiChannelRoots.Add(root);
        const long end = 1_100_000;
        var first = AddMember(project, root, 20, end);
        var second = AddMember(project, root, 30, end);
        first.ContentOffsetTick = 80;
        second.ContentOffsetTick = 10;
        // A crosses the end but B's release consumes it. The survivor is B.
        var a = new DirectMidiNote(project)
        {
            StartTick = end - lookback + 60, LengthTicks = lookback + 1, Key = 66,
            NoteOnVelocity = 80, NoteOnOrder = 1, NoteOffOrder = 3
        };
        var b = new DirectMidiNote(project)
        {
            StartTick = end - 24, LengthTicks = 1, Key = 66,
            NoteOnVelocity = 90, NoteOnOrder = 2, NoteOffOrder = 4
        };
        first.Notes.Add(a);
        second.Notes.Add(b);
        var early = new DirectMidiChannelEvent(project)
            { Tick = 82, Kind = DirectMidiChannelEventKind.NoteOn, Data1 = 67, Data2 = 85, Order = 0 };
        if (raw) first.ChannelEvents.Add(early);
        var dir = Directory.CreateTempSubdirectory("midora-terminal-");
        try
        {
            using var data = paged ? Page(project, Path.Combine(dir.FullName, "test.mpk")) : null;
            using var compiler = new MidoraCompiler();
            foreach (long start in new long[] { 0, end - 1 })
            {
                var compiled = compiler.CompileIncremental(project, new(), new() { StartTick = start, EndTick = end });
                Assert.True(compiled.IsConsumable, string.Join(";", compiled.Diagnostics));
                var terminal = compiled.QueryEventPages(end - 1, end, false).SelectMany(page => page.Items)
                    .Where(e => e.Tick == end && e.Message.MessageType == MidiMessageType.NoteOff).ToArray();
                Assert.Equal(raw ? [b.Id, early.Id] : new[] { b.Id }, terminal.Select(e => e.Source.DirectMidiObjectId));
                Assert.Equal(second.Id, terminal[0].Source.MidiSegmentId);
                if (raw) Assert.Equal(first.Id, terminal[1].Source.MidiSegmentId);
            }
        }
        finally { dir.Delete(true); }
    }

    private static MidiSegment AddMember(MidoraProject p, MidiChannelRoot root, long start, long length)
    {
        PureMidiTrack track = new(p) { Name = "T" + p.PureMidiTracks.Count, MidiChannelRootId = root.Id };
        MidiSegment segment = new(p) { ProjectStartTick = start, LengthTicks = length };
        track.Segments.Add(segment);
        p.PureMidiTracks.Add(track);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        return segment;
    }

    [Fact]
    public void CowEditsInvalidateRawFifoPrefixesAndIncrementalMatchesFreshFullCompile()
    {
        using MidoraProject project = Create(4, raw: true);
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "cow-range-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using PureMidiContentPack pack = Page(project, Path.Combine(folder, "source.mpk"));
            using MidoraCompiler cached = new();
            CompilationRequest request = new() { Purpose = CompilationPurpose.Playback, StartTick = 23, EndTick = 57 };
            cached.CompileFull(project, request);
            for (int i = 0; i < 12; i++)
            {
                PureMidiTrack track = project.PureMidiTracks[i % 3];
                MidiSegment segment = track.Segments[0];
                DirectMidiChannelEvent raw = segment.ChannelEvents.First(e => e.Kind == DirectMidiChannelEventKind.NoteOff);
                raw.Tick = 10 + i * 3; raw.Data1 = 58 + i % 5;
                DirectMidiNote note = segment.Notes[0];
                note.StartTick = 10 + i; note.LengthTicks = 5 + i * 3; note.Key = 60 + i % 2;
                if (i == 4) segment.ChannelEvents.Add(new(project) { Tick = 30, Kind = DirectMidiChannelEventKind.NoteOn, Data1 = 60, Data2 = 80, Order = 1000 });
                if (i == 8) segment.Notes.RemoveAt(1);
                if (i == 9) track.Segments[1].ContentOffsetTick = 12;
                ProjectChangeSet changes = new(); changes.PureMidiTrackIds.Add(track.Id);
                CanonicalCompiledResult incremental = cached.CompileIncremental(project, changes, request);
                using MidoraCompiler fresh = new();
                CanonicalCompiledResult full = fresh.CompileFull(project, request);
                Assert.True(full.IsConsumable); Assert.True(incremental.IsConsumable);
                Assert.Equal(full.Fingerprint, incremental.Fingerprint);
                CanonicalMidiEvent[] expected = full.QueryEventPages(23, 57, true).SelectMany(p => p.Items).ToArray();
                CanonicalMidiEvent[] actual = incremental.QueryEventPages(23, 57, true).SelectMany(p => p.Items).ToArray();
                Assert.Equal(expected, actual);
                Assert.Equal(actual.LongLength, incremental.TotalEventCount);
                Assert.Equal(actual.LongCount(e => e.Message.MessageType == MidiMessageType.NoteOn && e.Message.Byte2 != 0), incremental.TotalNoteOnEventCount);
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void EarlierSiblingPresetAndStateRemainPartOfRangeAudioIdentity()
    {
        using MidoraProject p = new(480);
        MidiChannelRoot root = new(p) { Name = "Shared" };
        p.MidiChannelRoots.Add(root);
        for (int i = 0; i < 2; i++)
        {
            PureMidiTrack t = new(p) { Name = "T" + i, MidiChannelRootId = root.Id };
            MidiSegment s = new(p) { LengthTicks = i == 0 ? 100 : 20 };
            if (i == 0) s.Notes.Add(new(p) { StartTick = 45, LengthTicks = 40, Key = 60, NoteOnVelocity = 100 });
            else
            {
                s.ChannelEvents.Add(new(p) { Tick = 1, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 0, Data2 = 3 });
                s.ChannelEvents.Add(new(p) { Tick = 2, Kind = DirectMidiChannelEventKind.ProgramChange, Data1 = 41 });
            }
            t.Segments.Add(s); p.PureMidiTracks.Add(t); p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, t.Id));
        }
        string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "preset-range-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using PureMidiContentPack pack = Page(p, Path.Combine(folder, "source.mpk"));
            using MidoraCompiler compiler = new();
            CompilationRequest request = new() { StartTick = 40, EndTick = 60, Purpose = CompilationPurpose.Playback };
            CanonicalCompiledResult before = compiler.CompileFull(p, request);
            Assert.True(before.IsConsumable);
            Assert.Contains(before.PureMidiPresetReferences, r => r.Bank == 3 && r.Program == 41);
            var fragment = Assert.Single(before.PureMidiAudioFragments);
            CanonicalMidiEvent[] original = before.QueryEventPages(40, 60, true).SelectMany(p => p.Items).ToArray();
            Assert.Contains(p.PureMidiTracks[1].Id, fragment.ContributingTrackIds);
            p.PureMidiTracks[1].Segments[0].ChannelEvents.Single(e => e.Kind == DirectMidiChannelEventKind.ProgramChange).Data1 = 42;
            CanonicalCompiledResult after = compiler.CompileFull(p, request);
            Assert.Contains(after.PureMidiPresetReferences, r => r.Bank == 3 && r.Program == 42);
            Assert.NotEqual(fragment.SemanticFingerprint, Assert.Single(after.PureMidiAudioFragments).SemanticFingerprint);
            Assert.NotEqual(before.Fingerprint, after.Fingerprint);
            Assert.Equal(original, before.QueryEventPages(40, 60, true).SelectMany(p => p.Items).ToArray());
            p.PureMidiTracks[0].Segments[0].LengthTicks = 50;
            p.PureMidiTracks[1].Segments.Clear();
            p.MidiChannelRoots[0].ChannelMode = MidiChannelMode.Percussion;
            Assert.Equal(original, before.QueryEventPages(40, 60, true).SelectMany(p => p.Items).ToArray());
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomFifoCropsRangesAndWindowReadsAreIndependentOfSourceLayout(bool raw)
    {
        for (int seed = 0; seed < 12; seed++)
        {
            using MidoraProject resident = Create(seed, raw);
            using MidoraProject paged = Create(seed, raw);
            string folder = Path.Combine(AppContext.BaseDirectory, ".tmp", "range-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                using PureMidiContentPack pack = Page(paged, Path.Combine(folder, "source.mpk"));
                using MidoraCompiler a = new(), b = new();
                foreach ((long start, long end) in new[] { (0L, 100L), (23L, 57L), (40L, 80L), (50L, 100L), (49L, 50L) })
                {
                    CompilationRequest request = new() { StartTick = start, EndTick = end, Purpose = CompilationPurpose.Playback };
                    CanonicalCompiledResult x = a.CompileFull(resident, request), y = b.CompileFull(paged, request);
                    Assert.True(x.IsConsumable, string.Join("\n", x.Diagnostics));
                    Assert.True(y.IsConsumable, string.Join("\n", y.Diagnostics));
                    CanonicalMidiEvent[] xe = x.QueryEventPages(start, end, true).SelectMany(p => p.Items).ToArray();
                    CanonicalMidiEvent[] ye = y.QueryEventPages(start, end, true).SelectMany(p => p.Items).ToArray();
                    Assert.Equal(xe, ye);
                    Assert.True(ye.LongLength == y.TotalEventCount, $"seed={seed},raw={raw},range={start}..{end}: actual={ye.LongLength},declared={y.TotalEventCount}");
                    Assert.Equal(ye.LongCount(v => v.Message.MessageType == MidiMessageType.NoteOn && v.Message.Byte2 != 0), y.TotalNoteOnEventCount);
                    Assert.Equal(x.TotalEventCount, y.TotalEventCount);
                    var expected = ExpectedNotes(resident, start, end);
                    var actual = ye.Where(v => v.Message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff)
                        .Select(v => (v.Tick, v.Message.MessageType, v.Message.Byte1, v.Message.Byte2, v.Source.DirectMidiObjectId)).ToArray();
                    Assert.True(expected.SequenceEqual(actual), $"seed={seed},raw={raw},range={start}..{end}\nExpected: {string.Join(';', expected)}\nActual: {string.Join(';', actual)}");
                    List<CanonicalMidiEvent> windows = [];
                    for (long tick = start; tick < end; tick += 7)
                        windows.AddRange(y.QueryEventPages(tick, Math.Min(end, tick + 7), false).SelectMany(p => p.Items));
                    Assert.Equal(ye, windows);
                    foreach (PureMidiTrack track in resident.PureMidiTracks)
                        Assert.Equal(x.QuerySmfTrackChannelEventPages(track.Id).SelectMany(p => p.Items),
                            y.QuerySmfTrackChannelEventPages(track.Id).SelectMany(p => p.Items));
                    foreach (CanonicalMidiEvent restore in ye.Where(v => v.Role == CanonicalEventRole.RangeRestore && v.Message.Byte1 == 11))
                    {
                        int reset = Array.FindLastIndex(ye, v => v.Tick == start && v.Role == CanonicalEventRole.RangeRestore && v.Message.Byte1 == 121);
                        Assert.True(reset < Array.IndexOf(ye, restore));
                    }
                }
            }
            finally { Directory.Delete(folder, true); }
        }
    }

    private static MidoraProject Create(int seed, bool raw)
    {
        MidoraProject p = new(480);
        MidiChannelRoot root = new(p) { Name = "Root", RoutingMode = seed % 2 == 0 ? MidiChannelRootRoutingMode.Auto : MidiChannelRootRoutingMode.Fixed,
            FixedZeroBasedPort = 2, FixedZeroBasedChannel = 9 };
        p.MidiChannelRoots.Add(root);
        Random random = new(seed);
        for (int t = 0; t < 3; t++)
        {
            PureMidiTrack track = new(p) { Name = "T" + t, MidiChannelRootId = root.Id };
            p.PureMidiTracks.Add(track); p.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
            for (int s = 0; s < 2; s++)
            {
                MidiSegment segment = new(p) { ProjectStartTick = 50 * s, ContentOffsetTick = 10, LengthTicks = 50 };
                track.Segments.Add(segment);
                for (int n = 0; n < 25; n++) segment.Notes.Add(new(p) { StartTick = random.Next(0, 70), LengthTicks = random.Next(1, 60),
                    Key = random.Next(58, 63), NoteOnVelocity = random.Next(1, 128), NoteOffVelocity = random.Next(128),
                    NoteOnOrder = n * 3, NoteOffOrder = n * 3 + 2 });
                segment.ChannelEvents.Add(new(p) { Tick = 20, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 50 + t, Order = 80 });
                if (raw) for (int n = 0; n < 20; n++) segment.ChannelEvents.Add(new(p) { Tick = random.Next(10, 60),
                    Kind = n % 3 == 0 ? DirectMidiChannelEventKind.NoteOn : DirectMidiChannelEventKind.NoteOff,
                    Data1 = random.Next(58, 63), Data2 = n % 3 == 0 ? 90 : 32, Order = n + 90 });
            }
        }
        return p;
    }

    private static PureMidiContentPack Page(MidoraProject p, string path)
    {
        using PureMidiContentPackWriter writer = new(path);
        foreach (MidiSegment s in p.PureMidiTracks.SelectMany(t => t.Segments))
        {
            foreach (DirectMidiNote n in s.Notes) writer.AddNote(s.Id, new(n.Id, n.StartTick, n.LengthTicks, n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOnOrder, n.NoteOffOrder));
            foreach (DirectMidiChannelEvent e in s.ChannelEvents) writer.AddChannelEvent(s.Id, new(e.Id, e.Tick, e.Kind, e.Data1, e.Data2, e.Order));
            foreach (OpaqueMidiEvent e in s.OpaqueEvents) writer.AddOpaqueEvent(s.Id, new(e.Id, e.Tick, e.Kind, e.MetaType, e.Payload, e.Order));
        }
        PureMidiContentPack pack = writer.Complete();
        foreach (MidiSegment s in p.PureMidiTracks.SelectMany(t => t.Segments))
        { s.Notes.Clear(); s.ChannelEvents.Clear(); s.OpaqueEvents.Clear(); s.AttachPagedContent(pack.GetSegmentSource(s.Id)); }
        return pack;
    }

    // Independent small oracle: original endpoints, per-Segment raw FIFO closure,
    // then Channel FIFO. No production range/count/placement helpers are reused.
    private static (long, MidiMessageType, byte, byte, MidoraId)[] ExpectedNotes(MidoraProject p, long start, long end)
    {
        List<(long Tick, int Track, long Order, long Tie, bool On, byte Key, byte Velocity, MidoraId Id)> all = [];
        for (int t = 0; t < p.PureMidiTracks.Count; t++) foreach (MidiSegment s in p.PureMidiTracks[t].Segments)
        {
            if (s.ProjectStartTick >= end) continue;
            foreach (DirectMidiNote n in s.Notes.Where(n => n.StartTick >= s.ContentOffsetTick && n.StartTick < s.ContentOffsetTick + s.LengthTicks))
            {
                long tick = s.ProjectStartTick + n.StartTick - s.ContentOffsetTick;
                all.Add((tick, t, n.NoteOnOrder, n.Id.Value, true, (byte)n.Key, (byte)n.NoteOnVelocity, n.Id));
                all.Add((Math.Min(s.ProjectStartTick + s.LengthTicks, tick + n.LengthTicks), t, n.NoteOffOrder, long.MinValue + n.Id.Value, false, (byte)n.Key, (byte)n.NoteOffVelocity, n.Id));
            }
            Queue<MidoraId>[] rawActive = Enumerable.Range(0, 128).Select(_ => new Queue<MidoraId>()).ToArray();
            foreach (DirectMidiChannelEvent e in s.ChannelEvents.OrderBy(e => e.Tick).ThenBy(e => e.Order).ThenBy(e => e.Id))
            {
                if (e.Kind is not (DirectMidiChannelEventKind.NoteOn or DirectMidiChannelEventKind.NoteOff)) continue;
                bool on = e.Kind == DirectMidiChannelEventKind.NoteOn && e.Data2 != 0;
                all.Add((s.ProjectStartTick + e.Tick - s.ContentOffsetTick, t, e.Order, on ? e.Id.Value : long.MinValue + e.Id.Value,
                    on, (byte)e.Data1, (byte)e.Data2, e.Id));
                if (on) rawActive[e.Data1].Enqueue(e.Id); else if (rawActive[e.Data1].Count != 0) rawActive[e.Data1].Dequeue();
            }
            long order = long.MaxValue / 8;
            for (int key = 0; key < 128; key++) foreach (MidoraId id in rawActive[key])
                all.Add((s.ProjectStartTick + s.LengthTicks, t, order++, 0, false, (byte)key, 0, id));
        }
        Queue<MidoraId>[] active = Enumerable.Range(0, 128).Select(_ => new Queue<MidoraId>()).ToArray();
        List<(long, MidiMessageType, byte, byte, MidoraId)> actual = [], terminal = [];
        foreach (var e in all.OrderBy(e => e.Tick).ThenBy(e => e.Track).ThenBy(e => e.Order).ThenBy(e => e.Tie))
        {
            if (e.Tick > end || e.Tick == end && e.On) continue;
            if (e.On) active[e.Key].Enqueue(e.Id); else if (active[e.Key].Count != 0) active[e.Key].Dequeue();
            if (e.Tick >= start) actual.Add((e.Tick, e.On ? MidiMessageType.NoteOn : MidiMessageType.NoteOff, e.Key, e.Velocity, e.Id));
        }
        for (int key = 0; key < 128; key++) foreach (MidoraId id in active[key]) terminal.Add((end, MidiMessageType.NoteOff, (byte)key, 0, id));
        int firstEnd = actual.FindIndex(e => e.Item1 == end);
        actual.InsertRange(firstEnd < 0 ? actual.Count : firstEnd, terminal);
        return actual.ToArray();
    }
}
