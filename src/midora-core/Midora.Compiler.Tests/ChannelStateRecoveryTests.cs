using Midora.Domain;
using Midora.Midi;
using Xunit.Abstractions;

namespace Midora.Compiler.Tests;

public sealed partial class ChannelStateRecoveryTests(ITestOutputHelper output)
{
    // Independent receiver for the generated examples. Feed it the ORIGINAL track
    // rows in wire order, not the compiler's idea of which controls are persistent.
    private sealed class Receiver
    {
        private readonly int?[] _selectors = new int?[4];
        private readonly Dictionary<int, (int? High, int? Low)> _values = [];
        private int _family = -1;
        public int? Target => _family < 0 || _selectors[_family] is not int hi
            || _selectors[_family + 1] is not int lo || (_family == 0 && hi == 127 && lo == 127)
            ? null : _family * 8192 + hi * 128 + lo;
        public (int? High, int? Low) Parameter(int id) => _values.GetValueOrDefault(id);
        public int Bend { get; private set; } = 8192;
        public int Pressure { get; private set; }
        public int Volume { get; private set; } = 100;
        public int Pan { get; private set; } = 64;
        public int Expression { get; private set; } = 127;
        public int Modulation { get; private set; }
        public int Hold { get; private set; }
        public int Omni { get; private set; }
        public int Poly { get; private set; }

        public void Receive(MidiMessage message)
        {
            switch (message.MessageType)
            {
                case MidiMessageType.PitchWheelChange: Bend = message.Byte1 + message.Byte2 * 128; break;
                case MidiMessageType.ChannelPressure: Pressure = message.Byte1; break;
                case MidiMessageType.ControlChange: Control(message.Byte1, message.Byte2); break;
            }
        }

        public void Control(int cc, int data)
        {
            switch (cc)
            {
                case >= 98 and <= 101:
                    _selectors[101 - cc] = data;
                    _family = cc >= 100 ? 0 : 2;
                    break;
                case 6 when Target is int p: _values[p] = (data, Parameter(p).Low); break;
                case 38 when Target is int p: _values[p] = (Parameter(p).High, data); break;
                case 1: Modulation = data; break;
                case 7: Volume = data; break;
                case 10: Pan = data; break;
                case 11: Expression = data; break;
                case 64: Hold = data; break;
                case 121:
                    Bend = 8192;
                    Pressure = Hold = Modulation = 0;
                    Expression = 127;
                    Array.Clear(_selectors);
                    _family = -1;
                    break;
                case 124 or 125: Omni = cc; break;
                case 126 or 127: Poly = cc; break;
            }
        }

        public void Check(Receiver other)
        {
            Assert.Equal(_values.OrderBy(x => x.Key), other._values.OrderBy(x => x.Key));
            Assert.Equal(Target, other.Target);
            Assert.Equal((Bend, Pressure, Volume, Pan, Expression, Modulation, Hold, Omni, Poly),
                (other.Bend, other.Pressure, other.Volume, other.Pan, other.Expression, other.Modulation,
                 other.Hold, other.Omni, other.Poly));
        }
    }

    private sealed class Fixture : IDisposable
    {
        public readonly MidoraProject Project = new(480);
        public readonly MidoraCompiler Compiler = new();
        public readonly MidiChannelRoot Root;
        public readonly MidiSegment A, B;
        private readonly List<(long Tick, int Track, long Order, MidiMessage Message)> _sent = [];
        private string? _directory;
        private PureMidiContentPack? _pack;
        public long Reads => _pack is null ? 0 : _pack.PageCacheHitCount + _pack.PageCacheMissCount;

        public Fixture(bool auto = false, int firstEnd = 200, int secondStart = 0)
        {
            Root = new(Project) { Name = "Root", RoutingMode = auto
                ? MidiChannelRootRoutingMode.Auto : MidiChannelRootRoutingMode.Fixed, FixedZeroBasedChannel = 0 };
            Project.MidiChannelRoots.Add(Root);
            A = Add(Root, 0, firstEnd);
            B = Add(Root, secondStart, 200);
        }

        public MidiSegment Add(MidiChannelRoot owner, long start, long length)
        {
            PureMidiTrack track = new(Project) { Name = "T" + Project.PureMidiTracks.Count, MidiChannelRootId = owner.Id };
            MidiSegment segment = new(Project) { ProjectStartTick = start, LengthTicks = length };
            track.Segments.Add(segment);
            Project.PureMidiTracks.Add(track);
            Project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
            return segment;
        }

        public MidoraId Cc(MidiSegment segment, long tick, int cc, int data) =>
            Write(segment, tick, DirectMidiChannelEventKind.ControlChange, cc, data);

        public MidoraId Write(MidiSegment segment, long tick, DirectMidiChannelEventKind kind, int a, int b = 0)
        {
            long order = _sent.Count;
            DirectMidiChannelEvent e = new(Project) { Tick = tick, Kind = kind, Data1 = a, Data2 = b, Order = order };
            segment.ChannelEvents.Add(e);
            MidiMessage message = kind switch
            {
                DirectMidiChannelEventKind.ChannelPressure => MidiMessage.ChannelPressure(0, (byte)a),
                DirectMidiChannelEventKind.ProgramChange => MidiMessage.ProgramChange(0, (byte)a),
                DirectMidiChannelEventKind.PolyphonicKeyPressure => MidiMessage.PolyphonicKeyPressure(0, (byte)a, (byte)b),
                DirectMidiChannelEventKind.PitchBend => MidiMessage.PitchWheelChange(0, (ushort)(a + b * 128)),
                _ => MidiMessage.ControlChange(0, (byte)a, (byte)b)
            };
            _sent.Add((segment.ProjectStartTick + tick - segment.ContentOffsetTick, segment == A ? 0 : 1, order, message));
            return e.Id;
        }

        public void Page()
        {
            _directory = Directory.CreateTempSubdirectory("channel-state-").FullName;
            using PureMidiContentPackWriter writer = new(Path.Combine(_directory, "source.mpk"));
            foreach (MidiSegment segment in new[] { A, B })
                foreach (var e in segment.ChannelEvents)
                    writer.AddChannelEvent(segment.Id, new(e.Id, e.Tick, e.Kind, e.Data1, e.Data2, e.Order));
            _pack = writer.Complete();
            foreach (MidiSegment segment in new[] { A, B })
            {
                segment.ChannelEvents.Clear();
                segment.AttachPagedContent(_pack.GetSegmentSource(segment.Id));
            }
        }

        public CanonicalCompiledResult Range(long tick, long end = 160, bool strict = false)
        {
            CanonicalCompiledResult result = Compiler.CompileFull(Project, new()
                { StartTick = tick, EndTick = end, TreatWarningsAsErrors = strict });
            Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
            return result;
        }

        public CanonicalMidiEvent[] At(long tick)
        {
            var result = Range(tick);
            return result.QueryEventPages(tick, tick + 1, false).SelectMany(p => p.Items).ToArray();
        }

        public Receiver Compare(long tick)
        {
            var events = At(tick);
            Receiver continuous = new(), cut = new();
            var original = _sent.OrderBy(r => r.Tick).ThenBy(r => r.Track).ThenBy(r => r.Order).ToArray();
            foreach (var row in original.Where(r => r.Tick < tick)) continuous.Receive(row.Message);
            foreach (var e in events.TakeWhile(e => e.Role != CanonicalEventRole.DirectMidi)) cut.Receive(e.Message);
            continuous.Check(cut);
            var here = original.Where(r => r.Tick == tick).Select(r => r.Message).ToArray();
            Assert.Equal(here, events.Where(e => e.Role == CanonicalEventRole.DirectMidi).Select(e => e.Message));
            foreach (var message in here) continuous.Receive(message);
            foreach (var e in events.SkipWhile(e => e.Role != CanonicalEventRole.DirectMidi)) cut.Receive(e.Message);
            continuous.Check(cut);
            foreach (int cc in new[] { 6, 38, 100, 6, 99, 38 })
            {
                continuous.Control(cc, 33);
                cut.Control(cc, 33);
                continuous.Check(cut);
            }
            return cut;
        }

        public void Dispose()
        {
            Compiler.Dispose();
            Project.Dispose();
            _pack?.Dispose();
            if (_directory is not null) Directory.Delete(_directory, true);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(38)]
    public void FutureSelectorsDoNotInstallAParameterAtActivationOrCleanup(int data)
    {
        using Fixture f = new();
        f.Cc(f.A, 10, data, 9);
        f.Cc(f.A, 80, 101, 0);
        f.Cc(f.B, 80, 100, 0);
        f.Cc(f.B, 81, data, 0);
        foreach (int cc in new[] { 96, 97, 98, 99, 120, 121, 122, 123, 124, 125, 126, 127 })
            f.Cc(f.A, 90, cc, 0);
        foreach (long start in new long[] { 0, 7, 22 })
        {
            var events = f.Range(start).Events.ToArray();
            Assert.Single(events, e => e.Tick == start && IsControl(e, 121));
            Assert.DoesNotContain(events, e => e.Role != CanonicalEventRole.DirectMidi
                && e.Message.MessageType == MidiMessageType.ControlChange
                && e.Message.Byte1 is 6 or 38 or >= 96 and <= 101 or >= 122);
            Assert.Contains(events, e => e.Tick == 81 && IsControl(e, data)
                && e.Message.Byte2 == 0 && e.Role == CanonicalEventRole.DirectMidi);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MergedHistoryAndFollowupDataKeepTargetsAndNullDistinct(bool paged, bool nrpn)
    {
        using Fixture f = new(paged);
        f.Cc(f.A, 0, 101, 0); f.Cc(f.A, 0, 100, 0);
        f.Cc(f.B, 0, 6, 12); f.Cc(f.B, 0, 38, 35);
        f.Cc(f.A, 2, 101, 127); f.Cc(f.B, 2, 100, 127);
        f.Cc(f.A, 3, 6, 9);
        f.Cc(f.B, 10, 99, 1); f.Cc(f.B, 10, 98, 2);
        f.Cc(f.B, 10, 6, 5); f.Cc(f.B, 10, 38, 6);
        f.Cc(f.B, 12, nrpn ? 99 : 101, 127); f.Cc(f.B, 12, nrpn ? 98 : 100, 127);
        f.Cc(f.A, 13, 38, 42);
        f.Cc(f.B, 14, 101, 0); f.Cc(f.A, 15, 100, 0);
        f.Cc(f.B, 17, 6, 11);
        if (paged) f.Page();
        foreach (long t in new long[] { 1, 2, 3, 10, 11, 12, 13, 14, 15, 17, 22 }) f.Compare(t);
        Assert.Single(f.At(1), e => IsControl(e, 6) && e.Source.Tick == 0 && e.Source.MidiSegmentId == f.B.Id);
        Assert.DoesNotContain(f.At(1), e => IsControl(e, 101) && e.Message.Byte2 == 127);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CommandBarriersDoNotReviveOldValuesOrReapplySoundOff(bool paged)
    {
        using Fixture f = new();
        f.Cc(f.A, 1, 7, 84); f.Cc(f.A, 1, 10, 39); f.Cc(f.A, 1, 11, 42);
        f.Cc(f.A, 2, 1, 23); f.Cc(f.B, 2, 64, 127);
        f.Write(f.A, 4, DirectMidiChannelEventKind.PitchBend, 0, 96);
        f.Cc(f.A, 5, 125, 0); f.Cc(f.A, 5, 127, 0);
        f.Cc(f.A, 6, 124, 0); f.Cc(f.A, 6, 126, 1);
        f.Cc(f.B, 9, 120, 0); f.Cc(f.B, 10, 123, 0);
        f.Cc(f.B, 25, 121, 0);
        f.Cc(f.A, 30, 11, 58); f.Cc(f.A, 40, 1, 44); f.Cc(f.B, 45, 64, 127);
        f.Write(f.B, 50, DirectMidiChannelEventKind.PitchBend, 0, 80);
        f.Cc(f.A, 60, 121, 0); f.Cc(f.B, 60, 11, 21);
        if (paged) f.Page();
        foreach (long t in new long[] { 9, 10, 25, 26, 46, 50, 51, 60, 61 })
        {
            f.Compare(t);
            Assert.DoesNotContain(f.At(t), e => e.Role == CanonicalEventRole.RangeRestore
                && (IsControl(e, 120) || IsControl(e, 123)));
        }
    }

    [Fact]
    public void PressureIsChannelStateButHistoricalPerKeyPressureIsNot()
    {
        using Fixture f = new();
        f.Write(f.A, 1, DirectMidiChannelEventKind.ChannelPressure, 61);
        f.Write(f.A, 3, DirectMidiChannelEventKind.PolyphonicKeyPressure, 62, 80);
        MidoraId sourceId = f.Write(f.B, 15, DirectMidiChannelEventKind.ChannelPressure, 71);
        f.Write(f.A, 22, DirectMidiChannelEventKind.ChannelPressure, 9);
        f.Write(f.A, 24, DirectMidiChannelEventKind.PolyphonicKeyPressure, 62, 46);
        foreach (int t in new[] { 22, 23, 24 }) f.Compare(t);
        var only = Assert.Single(f.At(22), e => e.Role == CanonicalEventRole.RangeRestore
            && e.Message.MessageType == MidiMessageType.ChannelPressure);
        Assert.Equal(sourceId, only.Source.DirectMidiObjectId);
        Assert.Equal(15, only.Source.Tick);
        Assert.DoesNotContain(f.At(22), e => e.Message.MessageType == MidiMessageType.PolyphonicKeyPressure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncrementUncertaintyIsScopedToTheRemainingUnknownComponents(bool paged)
    {
        using Fixture f = new();
        f.Cc(f.A, 1, 101, 0); f.Cc(f.B, 1, 100, 0);
        var id = f.Cc(f.A, 3, 96, 0); f.Cc(f.A, 4, 96, 0); f.Cc(f.B, 5, 97, 0);
        f.Cc(f.A, 6, 11, 39);
        f.Cc(f.A, 8, 6, 40);
        f.Cc(f.A, 10, 38, 10);
        f.Cc(f.A, 12, 101, 127); f.Cc(f.A, 12, 100, 127);
        f.Cc(f.A, 13, 96, 0);
        if (paged) f.Page();
        foreach (long tick in new long[] { 0, 3, 7, 9, 11, 15 })
        {
            var r = f.Range(tick, strict: true);
            var info = r.Diagnostics.Where(d => d.Code == "MIDORA2252").ToArray();
            if (tick is 7 or 9)
            {
                var single = Assert.Single(info);
                Assert.Equal(DiagnosticSeverity.Info, single.Severity);
                Assert.Equal(id, single.Source.DirectMidiObjectId);
                Assert.Equal(f.Root.Id, single.Source.MidiChannelRootId);
                Assert.Contains("3", single.Message);
                Assert.Contains("5", single.Message);
            }
            else Assert.Empty(info);
            var events = r.QueryEventPages(tick, 160, false).SelectMany(p => p.Items).ToArray();
            Assert.DoesNotContain(events, e => e.Role == CanonicalEventRole.RangeRestore
                && (IsControl(e, 96) || IsControl(e, 97)));
            if (tick == 3) Assert.Equal(4, events.Count(e => IsControl(e, 96) || IsControl(e, 97)));
            if (tick >= 7) Assert.Contains(events, e => IsControl(e, 11) && e.Message.Byte2 == 39);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplateParameterWritesFollowTheirRealOrder(bool dedicatedLast)
    {
        var f = CompilerTestProject.Create();
        using var project = f.Project;
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 190);
        f.Voice.Events.Add(new(project)
            { Tick = dedicatedLast ? 40 : 4, Kind = TemplateEventKind.PitchBendRange, Value = 13, SecondaryValue = 7 });
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 10, 101, 0));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 11, 100, 0));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 12, 6, 12));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 13, 38, 21));
        using MidoraCompiler compiler = new();
        foreach (int tick in new[] { 0, 12, 14, 50 })
        {
            var compiled = compiler.CompileFull(project, new() { StartTick = tick, EndTick = 150 });
            Assert.True(compiled.IsConsumable, string.Join(Environment.NewLine, compiled.Diagnostics));
            Receiver receiver = new();
            foreach (var e in compiled.Events.ToArray().Where(e => e.Tick <= 50)) receiver.Receive(e.Message);
            Assert.Equal(dedicatedLast ? (13, 7) : (12, 21), receiver.Parameter(0));
            Assert.Equal(dedicatedLast ? null : (int?)0, receiver.Target);
        }
    }

    [Theory]
    [InlineData(16_417, false)]
    [InlineData(16_417, true)]
    [InlineData(65_569, true)]
    public void CheckpointInsideTickNeverRequiresReplayingTheTick(int size, bool paged)
    {
        using Fixture f = new();
        f.Cc(f.A, 3, 101, 0); f.Cc(f.A, 3, 100, 0);
        f.Cc(f.B, 3, 6, 12); f.Cc(f.B, 3, 38, 35);
        f.Write(f.A, 11, DirectMidiChannelEventKind.PitchBend, 0, 80);
        f.Cc(f.B, 13, 121, 0);
        using (f.A.ChannelEvents.BeginBatchChangeAll())
            for (int i = 0; i < size; i++) f.Cc(f.A, 15, 1, i & 127);
        f.Cc(f.B, 18, 11, 41);
        f.Write(f.B, 19, DirectMidiChannelEventKind.ChannelPressure, 73);
        if (paged) f.Page();
        var warm = f.Range(0);
        Assert.Equal(size + 8, f.Compiler.ChannelHistory.BuiltRecords);
        Assert.Equal(16_384, f.Compiler.ChannelHistory.MaxStride);
        long before = f.Reads;
        var actual = f.At(22);
        Receiver r = new();
        foreach (var e in actual) r.Receive(e.Message);
        Assert.Equal((12, 8192, 32, 41, 73),
            (r.Parameter(0).High, r.Bend, r.Modulation, r.Expression, r.Pressure));
        var stats = f.Compiler.ChannelHistory;
        output.WriteLine($"dense={size}, paged={paged}: hits={stats.Hits}, built={stats.BuiltRecords}, suffix={stats.MaxSuffix}, pages={f.Reads - before}");
        Assert.Equal(0, stats.BuiltRecords);
        Assert.Equal(1, stats.Hits);
        Assert.Equal(2, stats.MaxSuffix);
        if (paged)
        {
            long from = f.Reads;
            var query = warm.QueryEventPages(22, 23, true).SelectMany(p => p.Items).ToArray();
            Assert.Equal(actual, query);
            output.WriteLine($"direct query: pages={f.Reads - from}");
            Assert.InRange(f.Reads - from, 0, 2);
        }
        foreach (int t in new[] { 14, 15, 16, 18, 19, 22 }) f.Compare(t);
    }

    [Fact]
    public void LocalControlEditsMustConvergeBeforeReusingTheSuffix()
    {
        const int n = 84_000;
        using Fixture f = new(firstEnd: n + 2);
        using (f.A.ChannelEvents.BeginBatchChangeAll())
            for (int i = 0; i < n; i++) f.Cc(f.A, i, 11, i % 128);
        f.Page();
        var original = f.Range(0, n);
        void Measure(string label, int start, int end, int expected, long built)
        {
            long pages = f.Reads;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = f.Range(start, end);
            var stats = f.Compiler.ChannelHistory;
            output.WriteLine($"{label}: {watch.Elapsed.TotalMilliseconds:F2}ms, hits={stats.Hits}, records={stats.BuiltRecords}, max suffix={stats.MaxSuffix}, reused={stats.ReusedCheckpoints}, repairs={stats.Repairs}, convergence={stats.Convergences}, pages={f.Reads - pages}, budget={stats.RetainedBytes}");
            Assert.Equal(built, stats.BuiltRecords);
            Assert.InRange(stats.MaxSuffix, 0, 16_384);
            var actual = result.QueryEventPages(start, end).SelectMany(p => p.Items).ToArray();
            Assert.Equal(expected, Assert.Single(actual, e => e.Role == CanonicalEventRole.RangeRestore
                && IsControl(e, 11)).Message.Byte2);
            Assert.Equal(result.TotalEventCount, actual.LongLength);
            using MidoraCompiler fresh = new();
            var oracle = fresh.CompileFull(f.Project, new() { StartTick = start, EndTick = end });
            Assert.Equal(oracle.Fingerprint, result.Fingerprint);
            Assert.Equal(oracle.QueryEventPages(start, end).SelectMany(p => p.Items), actual);
        }
        Measure("warm", 73_001, n, 73_000 % 128, 0);
        f.A.ChannelEvents[17_000].Data2 = 125;
        Measure("change then overwrite", 17_001, 17_040, 125, 16_384);
        Assert.Equal(1, f.Compiler.ChannelHistory.Convergences);
        Assert.Equal(4, f.Compiler.ChannelHistory.ReusedCheckpoints);
        Assert.Equal((byte)(17_000 % 128), Assert.Single(original.QueryEventPages(17_001, 17_002, true)
            .SelectMany(p => p.Items), e => e.Role == CanonicalEventRole.RangeRestore && IsControl(e, 11)).Message.Byte2);
        f.A.ChannelEvents[32_767].Data2 = 8;
        Measure("visible at checkpoint", 32_768, 33_000, 8, 32_768);
        f.A.ChannelEvents[32_767].Order = long.MaxValue;
        Measure("order changed", 32_768, 33_000, 8, n);
        f.Compiler.ClearCache();
        Assert.Equal(0, f.Compiler.ChannelHistory.RetainedBytes);
        Measure("clear", 32_768, 33_000, 8, n);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoredBendComesAfterItsRangeAndBeforeTheUserEvent(bool logical)
    {
        using Fixture f = new();
        f.Cc(f.A, 2, 101, 0);
        f.Cc(f.A, 3, 100, 0);
        f.Cc(f.B, 4, 6, 12);
        f.Write(f.B, 9, DirectMidiChannelEventKind.PitchBend, 0, 60);
        f.Write(f.B, 22, DirectMidiChannelEventKind.PitchBend, 0, 70);

        var h = CompilerTestProject.Create();
        using var project = h.Project;
        CompilerTestProject.AddNote(h.Segment, h.Instrument, 0, 190);
        h.Voice.Events.Add(TemplateEvent.ControlChange(project, 2, 101, 0));
        h.Voice.Events.Add(TemplateEvent.ControlChange(project, 3, 100, 0));
        h.Voice.Events.Add(TemplateEvent.ControlChange(project, 4, 6, 12));
        h.Voice.Events.Add(new(project) { Tick = 9, Kind = TemplateEventKind.PitchBend, Value = -512 });
        h.Voice.Events.Add(new(project) { Tick = 22, Kind = TemplateEventKind.PitchBend, Value = 768 });
        var events = logical ? f.Compiler.CompileFull(project, new() { StartTick = 22, EndTick = 150 })
            .QueryEventPages(22, 23).Single().Items.ToArray() : f.At(22);
        var selected = events.Where(e => e.Message.MessageType == MidiMessageType.PitchWheelChange
            || IsControl(e, 6) && e.Message.Byte2 == 12).ToArray();
        Assert.Equal(new byte[] { 12, 60, 70 }, selected.Select(e => e.Message.Byte2));
        Assert.Equal(CanonicalEventRole.RangeRestore, selected[1].Role);
        Assert.NotEqual(CanonicalEventRole.RangeRestore, selected[2].Role);
    }

    [Theory]
    [InlineData(90, 40, false)]
    [InlineData(120, 77, false)]
    [InlineData(180, 77, false)]
    [InlineData(120, 77, true)]
    public void SharedLaneAtTheCutUsesTheNewActivationOnlyAfterTheLastGate(int next, int expected, bool paged)
    {
        var f = CompilerTestProject.Create(segmentLength: 480);
        using var project = f.Project;
        project.GlobalResetDefaults.Controllers[11] = 77;
        f.Instrument.RequiresChannelIsolation = false;
        f.Instrument.ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff;
        f.Voice.Events.Add(TemplateEvent.Note(project, 0, 120, 60, 80));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 60, 11, 40));
        if (paged)
            for (int tick = 1; tick <= 70; tick++)
                for (int key = 10; key < 42; key++)
                    f.Voice.Events.Add(TemplateEvent.Note(project, tick, 1, key, 80));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 120);
        CompilerTestProject.AddNote(f.Segment, f.Instrument, next, 120, 67);
        using MidoraCompiler compiler = new();
        var full = compiler.CompileFull(project);
        Assert.True(full.IsConsumable, string.Join(Environment.NewLine, full.Diagnostics));
        Assert.Equal((byte)expected, full.EnumerateLogicalEvents(0, next, true)
            .Last(e => IsControl(e, 11)).Message.Byte2);
        foreach (int t in paged ? new[] { next } : new[] { next - 1, next, next + 1, next + 59, next + 60 })
        {
            var cut = compiler.CompileFull(project, new() { StartTick = t, EndTick = 400 });
            Assert.True(cut.IsConsumable, string.Join(Environment.NewLine, cut.Diagnostics));
            var controls = cut.QueryEventPages(t, t + 1).SelectMany(p => p.Items)
                .Where(e => IsControl(e, 11)).ToArray();
            Assert.Equal(full.EnumerateLogicalEvents(0, t, true).Last(e => IsControl(e, 11)).Message.Byte2,
                controls.Last().Message.Byte2);
            if (t != next) continue;
            Assert.Equal(paged, cut.HasPagedLogicalEvents);
            var roles = next >= 120
                ? new[] { CanonicalEventRole.RangeRestore, CanonicalEventRole.Reset }
                : new[] { CanonicalEventRole.RangeRestore };
            Assert.Equal(roles, controls.Select(e => e.Role));
            Assert.Equal(controls, cut.EnumerateResidentAndLogicalUnitEvents(0, 0)
                .TakeWhile(e => e.Tick == t).Where(e => IsControl(e, 11)));
            if (paged)
                Assert.Equal(roles, cut.QueryMidiRenderEventPages(t, t + 1).SelectMany(p => p.Items)
                    .Where(e => e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 11)
                    .Select(e => e.Role));
        }
    }

    [Fact]
    public void ExplicitResetSelectorWorksWithoutInventingMissingBytesOrReusingStaleDefaults()
    {
        using Fixture f = new();
        f.Cc(f.A, 4, 6, 12);
        f.Cc(f.A, 10, 99, 0);
        f.Cc(f.B, 14, 98, 7);
        f.Cc(f.B, 70, 100, 3);
        f.Cc(f.B, 71, 101, 1);
        var state = f.Project.GlobalResetDefaults;
        state.Controllers[101] = 0;
        state.Controllers[100] = 0;
        Receiver receiver = new();
        foreach (var e in f.At(22)) receiver.Receive(e.Message);
        Assert.Equal(12, receiver.Parameter(0).High);
        Assert.Equal(16_391, receiver.Target);
        state.Controllers[100] = 1;
        receiver = new();
        foreach (var e in f.At(22)) receiver.Receive(e.Message);
        Assert.Equal(12, receiver.Parameter(1).High);
        Assert.Null(receiver.Parameter(0).High);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(38)]
    public void FutureSubVoiceSelectorsDoNotIntroduceAZeroWrite(int data)
    {
        var f = CompilerTestProject.Create();
        using var project = f.Project;
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 190);
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 10, data, 9));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 80, 101, 0));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 81, 100, 0));
        using MidoraCompiler compiler = new();
        foreach (int tick in new[] { 0, 7, 22 })
        {
            var r = compiler.CompileFull(project, new() { StartTick = tick, EndTick = 150 });
            Assert.True(r.IsConsumable, string.Join(Environment.NewLine, r.Diagnostics));
            var events = r.Events.ToArray();
            // The advanced pitch-range default legitimately writes RPN 0
            // followed by Null. It is not an independent CC reset.
            foreach (int cc in new[] { data, 101, 100 })
                Assert.DoesNotContain(events, e => IsControl(e, cc) && e.SemanticTargetKey == 0x1_0000 + cc
                    && e.Message.Byte2 == 0 && e.Tick != 80 && e.Tick != 81);
            Assert.Contains(events, e => e.Tick == 80 && IsControl(e, 101));
            if (tick < 10) Assert.Contains(events, e => e.Tick == 10 && IsControl(e, data) && e.Message.Byte2 == 9);
        }
    }

    [Theory]
    [InlineData(79, true)]
    [InlineData(80, true)]
    [InlineData(81, false)]
    public void FixedAndAutomaticRootsObserveCropsAndContinuity(int start, bool connected)
    {
        foreach (bool auto in new[] { false, true })
        foreach (bool paged in new[] { false, true })
        {
            using Fixture f = new(auto, 80, start);
            f.A.ContentOffsetTick = 20;
            f.Cc(f.A, 19, 11, 21); // hidden by left trim
            f.Cc(f.A, 20, 101, 0);
            f.Cc(f.A, 21, 100, 0);
            f.Cc(f.A, 98, 6, 12);
            f.Write(f.A, 99, DirectMidiChannelEventKind.ChannelPressure, 73);
            f.Cc(f.A, 100, 6, 23); // hidden by right trim
            f.Cc(f.B, 20, 38, 35);
            if (paged) f.Page();
            var events = f.At(100);
            Receiver r = new();
            foreach (var e in events) r.Receive(e.Message);
            Assert.Equal(connected ? 12 : (int?)null, r.Parameter(0).High);
            Assert.Equal(connected ? 35 : (int?)null, r.Parameter(0).Low);
            Assert.Equal(connected ? 73 : 0, r.Pressure);
            Assert.Equal(127, r.Expression);
            Assert.DoesNotContain(events, e => e.Source.MidiSegmentId == f.A.Id && !connected);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoleAndOrderedMembershipControlWhichBytesAreInTheSameTransaction(bool paged)
    {
        using Fixture f = new();
        f.Cc(f.A, 1, 101, 0);
        f.Cc(f.A, 1, 100, 0);
        f.Cc(f.B, 1, 6, 24);
        f.Cc(f.B, 4, 11, 14);
        if (paged) f.Page();
        var cut = new CompilationRequest { StartTick = 10, EndTick = 150 };
        var original = f.Compiler.CompileFull(f.Project, cut);
        var a = f.Project.ArrangementTracks;
        (a[0], a[1]) = (a[1], a[0]);
        var reversed = f.Compiler.CompileIncremental(f.Project, ProjectChangeSet.Everything, cut);
        Assert.Equal(0, f.Compiler.ChannelHistory.Hits);
        Assert.Null(Read(reversed).Parameter(0).High);
        Assert.Equal(24, Read(original).Parameter(0).High);
        (a[0], a[1]) = (a[1], a[0]);
        var onlyB = f.Compiler.CompileIncremental(f.Project, ProjectChangeSet.Everything, new()
        {
            StartTick = 10, EndTick = 150, IncludedTrackIds = new HashSet<MidoraId> { f.Project.PureMidiTracks[1].Id }
        });
        Assert.Null(Read(onlyB).Parameter(0).High);
        Assert.Equal(14, Read(onlyB).Expression);
        Assert.Equal(24, Read(f.Compiler.CompileIncremental(f.Project, ProjectChangeSet.Everything, cut)).Parameter(0).High);

        static Receiver Read(CanonicalCompiledResult result)
        {
            Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
            Receiver r = new();
            foreach (var e in result.QueryEventPages(10, 11).SelectMany(p => p.Items)) r.Receive(e.Message);
            return r;
        }
    }

    [Fact]
    public void SparseParameterChangesDoNotChargeEveryCheckpointForTheEntireTable()
    {
        const int names = 6144, size = 16_384 * 15;
        using Fixture f = new(firstEnd: size + 100);
        // Fill the address space once, then vary one parameter per page.
        // These are source values, not 240k DirectMidiChannelEvent facades.
        var dir = Directory.CreateTempSubdirectory("midora-parameter-table-");
        try
        {
            using PureMidiContentPackWriter writer = new(Path.Combine(dir.FullName, "source.mpk"));
            for (int i = 0; i < size; i++)
            {
                int target = i / 3 < names ? i / 3 : 200;
                var (cc, value) = i < 3 * names || i % 16_384 < 3
                    ? ((i < 3 * names ? i : i % 16_384) % 3) switch
                    {
                        0 => (99, target >> 7), 1 => (98, target & 127), _ => (6, target & 127)
                    } : (11, i % 128);
                writer.AddChannelEvent(f.A.Id, new(f.Project.AllocateStableId(), i,
                    DirectMidiChannelEventKind.ControlChange, cc, value, i));
            }
            using var pack = writer.Complete();
            f.A.AttachPagedContent(pack.GetSegmentSource(f.A.Id));
            _ = f.Range(0, size);
            long retained = f.Compiler.ChannelHistory.RetainedBytes;
            var before = pack.PageCacheHitCount + pack.PageCacheMissCount;
            var result = f.Range(size, size + 2);
            var stats = f.Compiler.ChannelHistory;
            var restored = result.QueryEventPages(size, size + 1).SelectMany(p => p.Items).ToArray();
            output.WriteLine($"targets={names}; input={size}; hits={stats.Hits}; retained={retained}; " +
                $"pages={pack.PageCacheHitCount + pack.PageCacheMissCount - before}; rebuilt={stats.BuiltRecords}");
            Assert.Equal(names, restored.Count(e => IsControl(e, 6)));
            Assert.Equal(1, stats.Hits);
            Assert.Equal(0, stats.BuiltRecords);
            Assert.InRange(retained, 1, 64L << 20);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TerminalTickCountsExcludeNonEndpointsAcrossWholeAndPartialPages(bool paged)
    {
        using Fixture f = new();
        f.Write(f.A, 5, DirectMidiChannelEventKind.NoteOn, 60, 100);
        f.Write(f.A, 6, DirectMidiChannelEventKind.NoteOn, 61, 100);
        f.Write(f.A, 30, DirectMidiChannelEventKind.NoteOff, 60, 40);
        using (f.A.ChannelEvents.BeginBatchChangeAll())
            for (int i = 0; i < 34_000; i++) f.Cc(f.A, 30, 11, i % 128);
        f.Write(f.A, 30, DirectMidiChannelEventKind.NoteOn, 61, 0);
        f.Write(f.A, 30, DirectMidiChannelEventKind.NoteOn, 62, 70);
        f.Cc(f.B, 31, 11, 59);
        if (paged) f.Page();
        foreach (int end in new[] { 30, 31, 29, 32 })
        {
            var range = f.Range(2, end);
            var rows = range.QueryEventPages(2, end, false).SelectMany(p => p.Items).ToArray();
            Assert.Equal(range.TotalEventCount, rows.LongLength);
            Assert.Equal(end <= 30 ? 2 : 3, range.TotalNoteOnEventCount);
            if (end == 30)
            {
                Assert.Equal(2, rows.Count(e => e.Tick == end && e.Role == CanonicalEventRole.DirectMidi));
                Assert.InRange(f.Compiler.ChannelHistory.SuffixRecords, 0, 3);
            }
        }
    }

    [Theory]
    [InlineData(80)]
    [InlineData(81)]
    public void NewLogicalOwnerDoesNotReplayThePreviousOwnersStateOrCleanup(int start)
    {
        var f = CompilerTestProject.Create(segmentLength: 80);
        using var p = f.Project;
        f.Instrument.RequiresChannelIsolation = true;
        f.Voice.Events.Add(TemplateEvent.ControlChange(p, 4, 1, 79));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 80);
        EventInstrument other = new(p) { Name = "Other", RootNote = 60, TemplateLengthTicks = 480, RequiresChannelIsolation = true };
        SubVoice voice = new(p) { Name = "Other" };
        voice.Events.Add(TemplateEvent.ControlChange(p, 4, 11, 53));
        other.SubVoices.Add(voice);
        p.EventInstruments.Add(other);
        EventInstrumentUsage usage = new(p) { EventInstrumentId = other.Id };
        p.EventInstrumentUsages.Add(usage);
        LogicalTrack track = new(p) { Name = "Other", EventInstrumentUsageId = usage.Id };
        p.Tracks.Add(track);
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
        Segment segment = new(p) { LengthTicks = 200, ProjectStartTick = start };
        track.Segments.Add(segment);
        CompilerTestProject.RegisterSegment(p, segment);
        CompilerTestProject.AddNote(segment, other, 0, 150);
        using MidoraCompiler compiler = new();
        var full = compiler.CompileFull(p);
        Assert.True(full.IsConsumable, string.Join(Environment.NewLine, full.Diagnostics));
        Assert.Equal(2, full.Allocations.Length);
        Assert.Equal(full.Allocations[0].ZeroBasedChannel, full.Allocations[1].ZeroBasedChannel);
        var cut = compiler.CompileFull(p, new() { StartTick = 100, EndTick = 160 });
        Assert.True(cut.IsConsumable, string.Join(Environment.NewLine, cut.Diagnostics));
        var restored = cut.Events.ToArray().Where(e => e.Role == CanonicalEventRole.RangeRestore).ToArray();
        Assert.Contains(restored, e => IsControl(e, 11) && e.Message.Byte2 == 53);
        Assert.DoesNotContain(restored, e => e.Source.EventInstrumentId == f.Instrument.Id);
    }

    [Theory]
    [InlineData(1802, false)]
    [InlineData(7245, true)]
    [InlineData(241, true)]
    public void ArbitraryInterleavingAgreesWithAnIndependentReceiverBeforeAtAndAfterTheCut(int seed, bool paged)
    {
        using Fixture f = new();
        Random random = new(seed);
        int[] controllers = [101, 100, 99, 98, 101, 100, 6, 38, 6, 38, 7, 10, 11, 1, 64, 121, 120, 123, 124, 125, 126, 127];
        for (int i = 0; i < 400; i++)
        {
            int tick = random.Next(90);
            MidiSegment owner = random.Next(2) == 0 ? f.A : f.B;
            switch (random.Next(12))
            {
                case 0: f.Write(owner, tick, DirectMidiChannelEventKind.ChannelPressure, random.Next(128)); break;
                case 1: f.Write(owner, tick, DirectMidiChannelEventKind.PitchBend, random.Next(128), random.Next(128)); break;
                default:
                    int cc = controllers[random.Next(controllers.Length)];
                    int datum = cc switch
                    {
                        >= 98 and <= 101 => random.Next(4) == 0 ? 127 : random.Next(3),
                        >= 120 => 0,
                        _ => random.Next(128)
                    };
                    f.Cc(owner, tick, cc, datum);
                    break;
            }
        }
        if (paged) f.Page();
        foreach (int t in Enumerable.Range(0, 92).OrderBy(_ => random.Next())) f.Compare(t);
    }

    [Fact]
    public void OversizedHistoryCanBorrowTheStillLiveFullResultWithoutASecondStrongCache()
    {
        const int size = 16_384 * 21;
        using Fixture f = new(firstEnd: size + 10);
        var dir = Directory.CreateTempSubdirectory("midora-checkpoint-ownership-");
        try
        {
            using PureMidiContentPackWriter writer = new(Path.Combine(dir.FullName, "source.mpk"));
            for (int i = 0; i < size; i++)
            {
                int n = (i / 3) % 5000;
                var (cc, value) = (i % 3) switch
                {
                    0 => (99, n >> 7), 1 => (98, n & 127), _ => (6, (i / 15000) & 127)
                };
                writer.AddChannelEvent(f.A.Id, new(f.Project.AllocateStableId(), i,
                    DirectMidiChannelEventKind.ControlChange, cc, value, i));
            }
            using var pack = writer.Complete();
            f.A.AttachPagedContent(pack.GetSegmentSource(f.A.Id));
            var full = f.Compiler.CompileFull(f.Project);
            Assert.True(full.IsConsumable);
            Assert.Equal(size, f.Compiler.ChannelHistory.BuiltRecords);
            Assert.Equal(0, f.Compiler.ChannelHistory.RetainedBytes);
            long before = pack.PageCacheHitCount + pack.PageCacheMissCount;
            var range = f.Range(size, size + 1);
            var stats = f.Compiler.ChannelHistory;
            output.WriteLine($"oversize={size}; hits={stats.Hits}; rebuilt={stats.BuiltRecords}; retained={stats.RetainedBytes}");
            Assert.Equal(0, stats.BuiltRecords);
            Assert.Equal(0, stats.RetainedBytes);
            Assert.Equal(before, pack.PageCacheHitCount + pack.PageCacheMissCount);
            Assert.Equal(5000, range.QueryEventPages(size, size + 1).SelectMany(p => p.Items).Count(e => IsControl(e, 6)));
            f.Compiler.ClearCache();
            _ = f.Range(size, size + 1);
            Assert.Equal(size, f.Compiler.ChannelHistory.BuiltRecords);
            GC.KeepAlive(full);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActivationBendAtTheCutWaitsForTheRecoveredRangeButNotAcrossAReset(bool reset)
    {
        using Fixture f = new();
        f.Project.GlobalResetDefaults.PitchBend = 1024;
        f.Cc(f.A, 2, 101, 0); f.Cc(f.B, 2, 100, 0); f.Cc(f.A, 3, 6, 12);
        if (reset) f.Cc(f.A, 8, 121, 0);
        f.Write(f.A, 12, DirectMidiChannelEventKind.PitchBend, 0, 97);
        var events = f.At(12);
        var slice = events.Where(e => e.Message.MessageType == MidiMessageType.PitchWheelChange
            || IsControl(e, 6) || IsControl(e, 121)).Select(e => (int)e.Message.Byte2).ToArray();
        Assert.Equal(reset ? [0, 12, 72, 0, 97] : new[] { 0, 12, 72, 97 }, slice);
    }

    [Fact]
    public void SeparateRootsAggregateOnlySurvivingUnknownEffectsAndHonorExplicitInputOrder()
    {
        using Fixture f = new();
        MidiChannelRoot second = new(f.Project)
        {
            Name = "Other", RoutingMode = MidiChannelRootRoutingMode.Fixed, FixedZeroBasedChannel = 1
        };
        f.Project.MidiChannelRoots.Add(second);
        var segment = f.Add(second, 0, 160);
        f.Cc(f.A, 1, 101, 0); f.Cc(f.A, 1, 100, 0);
        f.Cc(f.A, 2, 96, 0);
        f.Cc(f.B, 3, 100, 1);
        var first = f.Cc(f.B, 3, 97, 1);
        f.Cc(f.A, 4, 100, 0);
        f.Cc(f.A, 4, 6, 12); f.Cc(f.A, 4, 38, 22);
        f.Cc(segment, 6, 99, 1); f.Cc(segment, 6, 98, 0);
        var later = f.Cc(segment, 7, 97, 0);
        f.Cc(segment, 7, 96, 0);
        var result = f.Range(8, strict: true);
        var infos = result.Diagnostics.Where(d => d.Code == "MIDORA2252").ToArray();
        Assert.Equal(2, infos.Length);
        Assert.Equal(first, Assert.Single(infos, d => d.Source.MidiChannelRootId == f.Root.Id).Source.DirectMidiObjectId);
        Assert.Equal(later, Assert.Single(infos, d => d.Source.MidiChannelRootId == second.Id).Source.DirectMidiObjectId);
        Assert.DoesNotContain(result.Events.ToArray(), e => IsControl(e, 96) || IsControl(e, 97));
        Assert.Contains(result.Events.ToArray(), e => IsControl(e, 6) && e.Message.Byte2 == 12);
    }

    [Theory]
    [InlineData(16_382, false)]
    [InlineData(16_380, false)]
    [InlineData(16_378, false)]
    [InlineData(16_382, true)]
    [InlineData(16_380, true)]
    [InlineData(16_378, true)]
    public void AddressRelativeCommandsAndResetRemainAtomicAcrossCheckpoint(int prefix, bool oneTick)
    {
        using Fixture f = new();
        using (f.A.ChannelEvents.BeginBatchChangeAll())
            for (int i = 0; i < prefix; i++) f.Cc(f.A, 1, 1, i & 127);
        // The 16,384th record is a selector, the first increment or the reset.
        // Split the address and the data between tracks, never their execution order.
        int T(int step) => oneTick ? 3 : 3 + step;
        f.Cc(f.A, 3, 101, 0); f.Cc(f.A, 3, 100, 0);
        f.Cc(f.B, T(1), 6, 12);
        var unresolved = f.Cc(f.B, T(2), 96, 0);
        f.Cc(f.B, T(2), 97, 0);
        f.Cc(f.B, T(3), 121, 0);
        f.Cc(f.B, T(4), 6, 90); // no selection now
        f.Cc(f.A, 12, 101, 0); f.Cc(f.A, 12, 100, 0);
        f.Cc(f.B, 12, 6, 48); f.Cc(f.B, 13, 38, 21);
        f.Page();
        var full = f.Range(0);
        Assert.Equal(16_384, f.Compiler.ChannelHistory.MaxStride);
        foreach (int tick in new[] { 14, 10, 3, 4, 5, 6, 7, 12, 13, 14 })
        {
            var result = f.Range(tick);
            var info = result.Diagnostics.Where(d => d.Code == "MIDORA2252");
            if (tick > T(2) && tick <= 13)
                Assert.Equal(unresolved, Assert.Single(info).Source.DirectMidiObjectId);
            else Assert.Empty(info);
            Assert.Equal(0, f.Compiler.ChannelHistory.BuiltRecords);
            Assert.InRange(f.Compiler.ChannelHistory.MaxSuffix, 0, 16_384);
            var events = result.QueryEventPages(tick, tick + 1).SelectMany(p => p.Items).ToArray();
            Assert.Equal(full.QueryEventPages(tick, tick + 1, true).SelectMany(p => p.Items), events);
            Assert.Equal(tick == T(2) ? 2 : 0, events.Count(e => IsControl(e, 96) || IsControl(e, 97)));
            var data = events.Where(e => e.Role == CanonicalEventRole.RangeRestore && IsControl(e, 6))
                .Select(e => (int)e.Message.Byte2).ToArray();
            if (tick > T(1) && tick <= T(2)) Assert.Equal([12], data);
            else if (tick >= 13) Assert.Equal([48], data);
            else Assert.Empty(data);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledIncrementalAndRevertingDataDoNotChangePublishedSnapshots(bool paged)
    {
        using Fixture f = new();
        f.Cc(f.A, 1, 101, 0); f.Cc(f.A, 1, 100, 0);
        f.Cc(f.B, 2, 6, 12);
        if (paged) f.Page();
        var request = new CompilationRequest { StartTick = 10, EndTick = 24 };
        var original = f.Compiler.CompileFull(f.Project, request);
        static CanonicalMidiEvent[] Read(CanonicalCompiledResult r) =>
            r.QueryEventPages(10, 24).SelectMany(p => p.Items).ToArray();
        var old = Read(original);
        Assert.Equal(12, Assert.Single(old, e => IsControl(e, 6)).Message.Byte2);
        ProjectChangeSet changed = new();
        changed.PureMidiTrackIds.Add(f.Project.PureMidiTracks[1].Id);
        f.B.ChannelEvents[0].Data2 = 48;
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            f.Compiler.CompileIncremental(f.Project, changed, request, cancel.Token));
        Assert.Equal(0, f.Compiler.ChannelHistory.RetainedBytes);
        var branch = f.Compiler.CompileIncremental(f.Project, changed, request);
        var edited = Read(branch);
        Assert.Equal(48, Assert.Single(edited, e => IsControl(e, 6)).Message.Byte2);
        f.B.ChannelEvents[0].Data2 = 12;
        var undo = f.Compiler.CompileIncremental(f.Project, changed, request);
        // Writing the original value back can leave a replacement in the paged
        // overlay, which also contributes to the audio fragment cache identity.
        // Always compare fingerprints against a clean Full of the same revision.
        using MidoraCompiler fresh = new();
        var reference = fresh.CompileFull(f.Project, request);
        Assert.Equal(reference.Fingerprint, undo.Fingerprint);
        if (!paged) Assert.Equal(original.Fingerprint, undo.Fingerprint);
        Assert.Equal(old, Read(reference));
        Assert.Equal(old, Read(undo));
        f.Compiler.ClearCache();
        Assert.Equal(old, Read(original));
        Assert.Equal(edited, Read(branch));
    }

    private static bool IsControl(CanonicalMidiEvent e, int cc) =>
        e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == cc;
}
