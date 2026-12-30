using System.Reflection;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed class LogicalRangeWindowTests
{
    [Theory]
    [InlineData(39, 79)]
    [InlineData(40, 80)]
    [InlineData(41, 40)]
    public void SharedLifetimeUsesOnlySelectedSegments(long secondStart, long firstEnd)
    {
        var f = CompilerTestProject.Create(segmentLength: 40);
        f.Voice.Events.Add(TemplateEvent.Note(f.Project, 0, 8, 60, 100));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 0, 11, 40));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 10);
        LogicalTrack b = AddSharedTrack(f.Project, f.Track, secondStart, 40);
        CompilerTestProject.AddNote(b.Segments[0], f.Instrument, 0, 10);
        using MidoraCompiler compiler = new();
        CompilationRequest onlyA = new() { EndTick = 100, IncludedTrackIds = [f.Track.Id] };
        CanonicalCompiledResult solo = compiler.CompileFull(f.Project, onlyA);
        Assert.True(solo.IsConsumable);
        Assert.Equal(40, Assert.Single(solo.Allocations.ToArray()).EndTick);
        Assert.Equal([40L], CleanupTicks(solo));

        CanonicalCompiledResult both = CheckIncremental(compiler, f.Project,
            new() { EndTick = 100, IncludedTrackIds = [b.Id, f.Track.Id] });
        Assert.Equal(firstEnd, both.Allocations[0].EndTick);
        Assert.Equal(secondStart == 41 ? [40L, 81L] : new[] { firstEnd }, CleanupTicks(both));
        CanonicalCompiledResult afterA = CheckIncremental(compiler, f.Project,
            new() { StartTick = 45, EndTick = 55, IncludedTrackIds = [f.Track.Id] });
        Assert.Empty(afterA.Allocations.ToArray());
        Assert.Empty(afterA.Events.ToArray());
        Assert.Equal(0, afterA.Statistics.PeakChannelUnitCount);
    }

    [Fact]
    public void SilentBridgeExtendsOnlyConnectedSharedLifetimesIncludingNaturalEndAndHistory()
    {
        var f = CompilerTestProject.Create(segmentLength: 40);
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 0, 11, 40));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 10);
        LogicalTrack b = AddSharedTrack(f.Project, f.Track, 40, 40);
        using MidoraCompiler compiler = new();
        Assert.Equal(80, compiler.CompileFull(f.Project).EndTick);
        CanonicalCompiledResult tail = CheckIncremental(compiler, f.Project, new() { StartTick = 45 });
        Assert.Equal(80, tail.EndTick);
        Assert.Contains(tail.Events.ToArray(), e => e.Tick == 45 && e.Role == CanonicalEventRole.RangeRestore
            && e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 11 && e.Message.Byte2 == 40);
        Assert.Equal(1, tail.Statistics.LogicalPeakChannelUnitCount);
        f.Project.ArrangementTracks.Reverse();
        ProjectChangeSet moved = new() { TrackIds = { b.Id } };
        b.Segments[0].ProjectStartTick = 41;
        Assert.Equal(40, CheckIncremental(compiler, f.Project, new(), moved).EndTick);
        Segment bridge = new(f.Project) { ProjectStartTick = 40, LengthTicks = 1 };
        b.Segments.Insert(0, bridge);
        Assert.Equal(81, CheckIncremental(compiler, f.Project, new(), moved).EndTick);
        Assert.Equal(40, CheckIncremental(compiler, f.Project, new() { IncludedTrackIds = [f.Track.Id] }).EndTick);
        b.Segments.Remove(bridge);
        Assert.Equal(40, CheckIncremental(compiler, f.Project, new(), moved).EndTick);
        b.Segments[0].ProjectStartTick = 40;
        f.Instrument.RequiresChannelIsolation = true;
        Assert.Equal(40, CheckIncremental(compiler, f.Project, new(),
            new() { TrackIds = { b.Id }, EventInstrumentIds = { f.Instrument.Id } }).EndTick);
    }

    [Theory]
    [InlineData(false, OverlapPolicy.Reject, false)]
    [InlineData(true, OverlapPolicy.Reject, false)]
    [InlineData(false, OverlapPolicy.Warn, false)]
    [InlineData(true, OverlapPolicy.Warn, true)]
    [InlineData(false, OverlapPolicy.Warn, true)]
    [InlineData(false, OverlapPolicy.CutNewRejectNew, true)]
    public void OverlapAndEmptyVoiceDiagnosticsNeedLiveParticipantsNotHistory(
        bool isolated, OverlapPolicy policy, bool strict)
    {
        var f = CompilerTestProject.Create(subVoiceCount: 2, segmentLength: 480);
        f.Instrument.RequiresChannelIsolation = isolated;
        f.Instrument.ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff;
        f.Instrument.OverlapPolicy = policy;
        f.Instrument.SubVoices[1].Events.Add(TemplateEvent.ControlChange(f.Project, 0, 11, 67));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 10);
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 2, 8);
        using MidoraCompiler compiler = new();
        foreach ((long start, long end) in new[] { (10L, 30L), (120L, 240L), (480L, 520L) })
        {
            CanonicalCompiledResult history = CheckIncremental(compiler, f.Project, new()
            {
                StartTick = start, EndTick = end, TreatWarningsAsErrors = strict
            });
            Assert.DoesNotContain(history.Diagnostics, d => d.Code is "MIDORA1225" or "MIDORA2201" or "MIDORA2203");
            Assert.Equal(0, history.Statistics.ExpandedInstanceCount);
            bool activeUsage = !isolated && start < 480;
            Assert.Equal(activeUsage ? 2 : 0, history.Statistics.LogicalPeakChannelUnitCount);
            Assert.Equal(activeUsage, history.Events.ToArray().Any(e =>
                e.Tick == start && e.Role == CanonicalEventRole.RangeRestore
                && e.Message.MessageType == MidiMessageType.ControlChange
                && e.Message.Byte1 == 11 && e.Message.Byte2 == 67));
        }
        CanonicalCompiledResult live = compiler.CompileFull(f.Project, new()
        {
            StartTick = 9, EndTick = 11, IncludedSubVoiceIds = [f.Voice.Id],
            TreatWarningsAsErrors = strict
        });
        Assert.Equal(policy != OverlapPolicy.Reject && !strict, live.IsConsumable);
        Assert.Equal(f.Voice.Id, Assert.Single(live.Diagnostics, d => d.Code == "MIDORA1225").Source.SubVoiceId);
        CompilerDiagnostic overlap = Assert.Single(live.Diagnostics, d => d.Code is "MIDORA2201" or "MIDORA2203");
        Assert.Equal(policy == OverlapPolicy.Reject ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning, overlap.Severity);
        CanonicalCompiledResult filtered = compiler.CompileFull(f.Project, new()
        {
            StartTick = 9, EndTick = 11, IncludedSubVoiceIds = [f.Instrument.SubVoices[1].Id]
        });
        Assert.DoesNotContain(filtered.Diagnostics, d => d.Code == "MIDORA1225");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyRequestInsideOrAfterInstancesDoesNotProduceMusicDiagnosticsOrAllocations(bool isolated)
    {
        var f = CompilerTestProject.Create(subVoiceCount: 2, segmentLength: 480);
        f.Instrument.RequiresChannelIsolation = isolated;
        f.Instrument.ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff;
        f.Instrument.OverlapPolicy = OverlapPolicy.Reject;
        f.Voice.Events.Add(TemplateEvent.Note(f.Project, 0, 9, 60, 100));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 10);
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 2, 8);
        using MidoraCompiler compiler = new();
        foreach (long tick in new long[] { 0, 5, 10, 120, 480, 501 })
        {
            CanonicalCompiledResult empty = CheckIncremental(compiler, f.Project,
                new() { StartTick = tick, EndTick = tick });
            Assert.Empty(empty.Events.ToArray());
            Assert.Empty(empty.Allocations.ToArray());
            Assert.Equal(0, empty.Statistics.PeakChannelUnitCount);
            Assert.Equal(0, empty.Statistics.ExpandedInstanceCount);
            Assert.DoesNotContain(empty.Diagnostics, d => d.Code is "MIDORA1225" or "MIDORA2201");
        }
        f.Instrument.TemplateLengthTicks = 0;
        CanonicalCompiledResult invalid = compiler.CompileFull(f.Project, new() { StartTick = 5, EndTick = 5 });
        Assert.False(invalid.IsConsumable);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "MIDORA1210" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void CutPreviousSimultaneousStartsAreAnErrorOnlyWhileTheyParticipate()
    {
        var f = CompilerTestProject.Create(segmentLength: 480);
        using var project = f.Project;
        f.Instrument.ShortLifecycle = ShortNoteLifecycle.CutAtNoteOff;
        f.Instrument.OverlapPolicy = OverlapPolicy.CutPrevious;
        f.Instrument.OverlapScope = OverlapScope.AnyPitch;
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 0, 11, 50));
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 10);
        CompilerTestProject.AddNote(f.Segment, f.Instrument, 0, 12, 62);
        using MidoraCompiler compiler = new();
        foreach ((int start, int end) in new[] { (10, 12), (12, 30), (5, 5), (0, 0) })
        {
            var result = CheckIncremental(compiler, project, new() { StartTick = start, EndTick = end });
            Assert.DoesNotContain(result.Diagnostics, d => d.Code == "MIDORA2204");
            Assert.Equal(start == 10 ? 1 : 0, result.Statistics.ExpandedInstanceCount);
        }
        var active = compiler.CompileIncremental(project, new(), new() { StartTick = 9, EndTick = 11 });
        Assert.False(active.IsConsumable);
        Assert.Contains(active.Diagnostics, d => d.Code == "MIDORA2204" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void SharedPreRollCanParticipateBeforeTheLogicalNoteButNotBeforeItsSelectedSegment()
    {
        var f = CompilerTestProject.Create(segmentLength: 40);
        using var project = f.Project;
        f.Instrument.PreRollTicks = 5;
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 0, 11, 52));
        LogicalTrack b = AddSharedTrack(project, f.Track, 40, 40);
        CompilerTestProject.AddNote(b.Segments[0], f.Instrument, 5, 12);
        using MidoraCompiler compiler = new();
        var prefix = CheckIncremental(compiler, project, new() { StartTick = 40, EndTick = 42, IncludedTrackIds = [b.Id] });
        Assert.Equal(1, prefix.Statistics.ExpandedInstanceCount);
        Assert.Contains(prefix.Events.ToArray(), e => e.Tick == 40 && e.Message.MessageType == MidiMessageType.ControlChange
            && e.Message.Byte1 == 11 && e.Message.Byte2 == 52);
        Assert.Empty(CheckIncremental(compiler, project, new() { StartTick = 39, EndTick = 40 }).Events.ToArray());
        Assert.Empty(CheckIncremental(compiler, project,
            new() { StartTick = 40, EndTick = 42, IncludedTrackIds = [f.Track.Id] }).Events.ToArray());
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(-1, -1)]
    [InlineData(0, -1)]
    [InlineData(10, 9)]
    public void InvalidRangesDoNotBecomeValidEmptyRequests(long start, long end)
    {
        var f = CompilerTestProject.Create();
        using var project = f.Project;
        using MidoraCompiler compiler = new();
        var result = compiler.CompileFull(project, new() { StartTick = start, EndTick = end });
        Assert.False(result.IsConsumable);
        Assert.Equal(CompilationFailureStage.SemanticValidation, result.FailureStage);
        Assert.Contains(result.Diagnostics, d => d.Code == "MIDORA1002" && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(result.Events.ToArray());
    }

    private static LogicalTrack AddSharedTrack(MidoraProject project, LogicalTrack first, long start, long length)
    {
        LogicalTrack track = new(project) { Name = "B", EventInstrumentUsageId = first.EventInstrumentUsageId };
        Segment segment = new(project) { ProjectStartTick = start, LengthTicks = length };
        track.Segments.Add(segment);
        project.Tracks.Add(track);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, track.Id));
        CompilerTestProject.RegisterSegment(project, segment);
        return track;
    }

    private static long[] CleanupTicks(CanonicalCompiledResult result) => result.Events.ToArray()
        .Where(e => e.Role == CanonicalEventRole.Reset && e.Message.MessageType == MidiMessageType.ControlChange
            && e.Message.Byte1 == 120).Select(e => e.Tick).ToArray();

    private static CanonicalCompiledResult CheckIncremental(
        MidoraCompiler compiler, MidoraProject project, CompilationRequest request, ProjectChangeSet? changes = null)
    {
        CanonicalCompiledResult result = compiler.CompileIncremental(project, changes ?? new(), request);
        using MidoraCompiler fresh = new();
        CanonicalCompiledResult full = fresh.CompileFull(project, request);
        Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Equal(full.Fingerprint, result.Fingerprint);
        Assert.Equal(full.Allocations.ToArray(), result.Allocations.ToArray());
        Assert.Equal(full.Events.ToArray(), result.Events.ToArray());
        Assert.Equal(full.Diagnostics.ToArray(), result.Diagnostics.ToArray());
        return result;
    }

    private delegate CompactCanonicalStore ApplyRange(
        CompactCanonicalStore source, ReadOnlySpan<ChannelUnitAllocation> allocations,
        long start, long end, MidiInitialState defaults, CompilerStorageBudget budget,
        LogicalCanonicalPageIndex index, bool held, CancellationToken cancellation);

    private static readonly ApplyRange Range = typeof(MidoraCompiler)
        .GetMethod("ApplyRange", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<ApplyRange>();
    private static readonly IComparer<CanonicalMidiEvent> Comparer =
        (IComparer<CanonicalMidiEvent>)typeof(MidoraCompiler)
            .GetNestedType("CanonicalComparer", BindingFlags.NonPublic)!
            .GetProperty("Instance")!.GetValue(null)!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RangeDoesNotDecodeUnrelatedSuffixAndPreservesColdStartAndHardEnd(bool held)
    {
        CompilerStorageBudget budget = new(0);
        using CompactCanonicalStore source = new(budget);
        for (int tick = 16383; tick >= 0; tick--)
            source.Add(Note(tick, 60, tick));
        source.Seal();
        // The first physical page contains only the far-future suffix. A range
        // ending at 50 must not touch it (ascending reads begin at the file tail).
        FileStream file = (FileStream)typeof(CompilerValueStore<CompactCanonicalEvent>)
            .GetField("_file", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(source.Values)!;
        RandomAccess.Write(file.SafeFileHandle, new byte[] { 0x93, 0x27, 0xff }, 0);
        using LogicalCanonicalPageIndex index = new(budget);
        using CompactCanonicalStore result = Range(source, [], 10, 50, new(), budget, index, held, default);
        LogicalCanonicalEventSource published = new(result, default, index);
        CanonicalMidiEvent[] output = published.EnumerateForPublication(default).ToArray();
        Assert.Equal(Enumerable.Range(10, 40).Select(t => (long)t), output
            .Where(e => e.Message.MessageType == MidiMessageType.NoteOn).Select(e => e.Tick));
        CanonicalMidiEvent[] offs = output.Where(e => e.Message.MessageType == MidiMessageType.NoteOff).ToArray();
        Assert.Equal(held ? 0 : 50, offs.Length);
        Assert.All(offs, e => { Assert.Equal(50, e.Tick); Assert.Equal(50, e.Source.Tick);
            Assert.Equal(SourceOrigin.CompilerBoundaryCleanup, e.Source.Origin); });
        Assert.Equal(held ? 40 : 91, output.Length);
        Assert.Throws<InvalidDataException>(() => source.Enumerate().First());
    }

    [Fact]
    public void OrdinalWindowExcludesInterleavedBoundaryStateButPreservesExactDirectEndpoints()
    {
        CompilerStorageBudget budget = new(0);
        using CompactCanonicalStore source = new(budget);
        CanonicalMidiEvent[] input =
        [
            Note(0, 60, 0), Note(0, 61, 1),
            new(5, 0, 0, MidiMessage.ControlChange(0, 11, 10), CanonicalEventRole.ControlChange,
                2, 0x1000b, 2, new(Tick: 5)),
            Direct(10, MidiMessage.NoteOff(0, 60, 73), 3),
            Direct(10, MidiMessage.ControlChange(0, 11, 99), 4),
            Direct(10, MidiMessage.NoteOff(0, 61, 42), 5),
            Note(11, 62, 6)
        ];
        Array.Sort(input, Comparer);
        foreach (CanonicalMidiEvent value in input.Reverse()) source.Add(value);
        source.Seal();
        using LogicalCanonicalPageIndex index = new(budget);
        ChannelUnitAllocation[] allocations = [new(default, default, default, default, default, default, 0, 20, 0, 0)];
        using CompactCanonicalStore result = Range(source, allocations, 0, 10, new(), budget, index, false, default);
        CanonicalMidiEvent[] actual = result.Enumerate(reverse: true).ToArray();
        Assert.Equal(new byte[] { 73, 42 }, actual.Where(e => e.Role == CanonicalEventRole.DirectMidi).Select(e => e.Message.Byte2));
        Assert.DoesNotContain(actual, e => e.Tick > 10 || e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte2 == 99);
        Assert.DoesNotContain(actual, e => e.Message.MessageType == MidiMessageType.NoteOff && e.Role != CanonicalEventRole.DirectMidi);
        Assert.Equal(actual.OrderBy(e => e, Comparer), actual);
    }

    [Fact]
    public void RangeCancellationLeavesSealedSourceReadableAndOnlyReleasesItsNewIndex()
    {
        CompilerStorageBudget budget = new(0);
        using CompactCanonicalStore source = new(budget);
        source.Add(Note(0, 60, 0)); source.Seal();
        long metadata = budget.MetadataBytes, spill = budget.SpillBytes;
        using LogicalCanonicalPageIndex index = new(budget);
        using CancellationTokenSource cancel = new(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => Range(source, [], 0, 10, new(), budget, index, false, cancel.Token));
        Assert.Equal(Note(0, 60, 0), source.Single());
        Assert.Equal(metadata, budget.MetadataBytes);
        Assert.Equal(spill, budget.SpillBytes);
    }

    private static CanonicalMidiEvent Note(long tick, byte key, long order) =>
        new(tick, 0, 0, MidiMessage.NoteOn(0, key, 100), CanonicalEventRole.NoteOn, order,
            long.MinValue, order, new(LogicalNoteId: new(order + 1), Tick: tick, Origin: SourceOrigin.TemplateEvent));
    private static CanonicalMidiEvent Direct(long tick, MidiMessage message, long order) =>
        new(tick, 0, 0, message, CanonicalEventRole.DirectMidi, order, long.MinValue, order,
            new(Tick: tick), ExportTrackId: new(100), SmfTrackOrder: 0, SmfEventOrder: order);
}
