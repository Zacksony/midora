using Midora.Domain;

namespace Midora.Compiler.Tests;

public sealed class TimelineObjectListCandidateTests
{
    [Fact]
    public void LogicalPrefixStreamMatchesFormalValuesAcrossPagesAndReplacementOverlay()
    {
        using MidoraProject project = new(192);
        Segment segment = new(project);
        for (int i = 0; i < 2300; i++)
            segment.Notes.Add(new(project) { StartTick = i % 719, LengthTicks = 1 + i % 91, Note = i % 128, Velocity = 90 });
        var original = segment.Notes.CreateQuerySnapshot();
        var originalValues = original.EnumerateAll().ToArray();
        for (int i = 0; i < 2300; i += 17)
        { segment.Notes[i].StartTick += 10000; segment.Notes[i].Velocity = 40; }
        for (int i = 2299; i >= 0; i -= 29) segment.Notes.RemoveAt(i);
        segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 7, Note = 61, Velocity = 120 });
        var edited = segment.Notes.CreateQuerySnapshot();
        foreach (long end in new long[] { 0, 1, 16, 256, 719, 10000, long.MaxValue })
        {
            Assert.Equal(originalValues.Where(value => value.StartTick < end).OrderBy(value => value.Id),
                original.EnumerateListCandidates(end).OrderBy(value => value.Id));
            Assert.Equal(edited.EnumerateAll().Where(value => value.StartTick < end).OrderBy(value => value.Id),
                edited.EnumerateListCandidates(end).OrderBy(value => value.Id));
            Assert.Equal(originalValues.Index().Where(item => item.Item.StartTick < end), original.EnumerateListEntries(end));
            Assert.Equal(edited.EnumerateAll().Index().Where(item => item.Item.StartTick < end), edited.EnumerateListEntries(end));
        }
    }

    [Fact]
    public void TemplatePrefixIncludesNotesAndZeroLengthEventsWithoutDuplicates()
    {
        using MidoraProject project = new(192);
        SubVoice voice = new(project);
        for (int i = 0; i < 1800; i++)
            voice.Events.Add(new(project) { Tick = i % 149, Kind = i % 2 == 0 ? TemplateEventKind.Note : TemplateEventKind.ControlChange,
                LengthTicks = i % 2 == 0 ? 9000 : 0, Number = i % 2 == 0 ? i % 128 : 11, Value = i % 127 + 1 });
        _ = voice.Events.CreateQuerySnapshot();
        for (int i = 0; i < 1800; i += 31) { voice.Events[i].Tick += 2000; voice.Events[i].Value = 3; }
        for (int i = 1799; i >= 0; i -= 47) voice.Events.RemoveAt(i);
        var snapshot = voice.Events.CreateQuerySnapshot();
        foreach (long end in new long[] { 0, 1, 16, 149, 2000, long.MaxValue })
        {
            Assert.Equal(snapshot.EnumerateAll().Where(value => value.Tick < end).OrderBy(value => value.Id),
                snapshot.EnumerateListCandidates(end).OrderBy(value => value.Id));
            Assert.Equal(snapshot.EnumerateAll().Index().Where(item => item.Item.Tick < end), snapshot.EnumerateListEntries(end));
        }
    }

    [Fact]
    public void OverlayCanMoveIntoAnOtherwiseSkippedPrefixWithoutPerObjectBaseReads()
    {
        using MidoraProject project = new(192);
        Segment segment = new(project);
        // Prime relative to the sequence leaf size; one matching leaf spans two source pages.
        var source = new CountedNotes(Enumerable.Range(0, 4096)
            .Select(i => new LogicalNoteSnapshotValue(project.AllocateStableId(), i < 128 ? 1 : 50000 + i, 4, i % 128, 100)).ToArray());
        segment.Notes.AdoptSource(project, source);
        var original = segment.Notes.CreateQuerySnapshot();
        segment.Notes[4001].StartTick = 0;
        segment.Notes[3].StartTick = 88;
        var moved = segment.Notes.CreateQuerySnapshot();
        segment.Notes[4001].StartTick = 54001;
        var reverted = segment.Notes.CreateQuerySnapshot();
        source.Reads = 0;
        Assert.Empty(original.EnumerateListEntries(1));
        Assert.Equal(0, source.Reads);
        var first = Assert.Single(moved.EnumerateListEntries(1));
        Assert.Equal(4001, first.Ordinal);
        Assert.Equal(0, first.Value.StartTick);
        Assert.Empty(reverted.EnumerateListEntries(1));
        Assert.InRange(source.Reads, 0, 6);
        source.Reads = 0;
        Assert.Equal(Enumerable.Range(0, 128).Except([3]).Append(4001),
            moved.EnumerateListEntries(2).Select(pair => pair.Ordinal));
        Assert.InRange(source.Reads, 2, 6);
        Assert.Equal(Enumerable.Range(0, 128), original.EnumerateListEntries(2).Select(pair => pair.Ordinal));
    }

    private sealed class CountedNotes(LogicalNoteSnapshotValue[] source) : IImmutableTimelineValueSource<LogicalNoteSnapshotValue>
    {
        public int Count => source.Length;
        public int Reads { get; set; }
        public int PageCapacity => 83;
        public LogicalNoteSnapshotValue this[int index] { get { Reads++; return source[index]; } }
        public ReadOnlyMemory<LogicalNoteSnapshotValue> ReadPage(int pageIndex)
        {
            Reads++;
            int at = pageIndex * PageCapacity;
            return source.AsMemory(at, Math.Min(source.Length - at, PageCapacity));
        }
        public IEnumerator<LogicalNoteSnapshotValue> GetEnumerator() => source.AsEnumerable().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void PointPrefixPreservesFrozenValuesAndSupportsCancellation()
    {
        using MidoraProject project = new(192);
        LogicalParameterLane lane = new(project) { ParameterId = new(12345) };
        for (int i = 0; i < 2000; i++) lane.Points.Add(new(project, i % 127, i, CurveInterpolation.Step));
        var original = lane.Points.CreateQuerySnapshot();
        var values = original.EnumerateAll().ToArray();
        for (int i = 0; i < 2000; i += 17) lane.Points[i] = lane.Points[i] with { Tick = lane.Points[i].Tick + 1000, Value = -9 };
        var edited = lane.Points.CreateQuerySnapshot();
        foreach (long end in new long[] { 0, 1, 16, 127, 1000, long.MaxValue })
        {
            Assert.Equal(values.Where(value => value.Tick < end).OrderBy(value => value.Id),
                original.EnumerateListCandidates(end).OrderBy(value => value.Id));
            Assert.Equal(edited.EnumerateAll().Where(value => value.Tick < end).OrderBy(value => value.Id),
                edited.EnumerateListCandidates(end).OrderBy(value => value.Id));
            Assert.Equal(values.Index().Where(item => item.Item.Tick < end), original.EnumerateListEntries(end));
            Assert.Equal(edited.EnumerateAll().Index().Where(item => item.Item.Tick < end), edited.EnumerateListEntries(end));
        }
        using CancellationTokenSource cancel = new(); cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => edited.EnumerateListCandidates(long.MaxValue, cancel.Token).ToArray());
        Assert.ThrowsAny<OperationCanceledException>(() => edited.EnumerateListEntries(long.MaxValue, cancel.Token).ToArray());
        Assert.Equal(edited.Count, edited.EnumerateListCandidates(long.MaxValue).Count());
    }
}
