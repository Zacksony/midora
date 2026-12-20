using System.Runtime.CompilerServices;
using Midora.Domain;

namespace Midora.Application.Tests;

// Force the same GC boundary that can fall between undo and the first read of
// an adopted root. Do not introduce process-wide collections into other tests.
[Collection("MemoryStage4LogicalValueRoots")]
public sealed class PagedTimelineCacheConcurrencyTests
{
    private const int Page = 4096;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void SnapshotSweepCanOverlapFirstIndexedReadOfAdoptedRoot()
    {
        using MidoraProject project = new(768);
        LogicalNoteQuerySnapshot source = MakeSource(project);
        for (int attempt = 0; attempt < 10; attempt++)
        {
            LogicalNoteCollection notes = new Segment(project).Notes;
            notes.AdoptSnapshot(project, source);
            LogicalNote held = notes[0];
            using ManualResetEventSlim started = new();
            int trigger = 1024 + attempt % 5 * 400;
            Parallel.Invoke(
                () =>
                {
                    for (int i = 0; i < notes.Count; i++)
                    {
                        if (i == trigger) started.Set();
                        LogicalNote note = notes[i];
                        if (note.StartTick != i * 2L || note.Id != source.GetByOrdinal(i).Id)
                            throw new InvalidOperationException($"Wrong logical note at {i}.");
                    }
                },
                () =>
                {
                    Assert.True(started.Wait(Timeout));
                    for (int round = 0; round < 6; round++)
                    {
                        GC.Collect(0);
                        Assert.True(source.SharesStorageWith(notes.CreateQuerySnapshot()));
                    }
                });
            Assert.Same(held, notes[0]);
            Assert.Equal(source.Generation, notes.Generation);
            Assert.Equal(0, notes.IndexOf(held));
        }
    }

    [Fact]
    public void ConcurrentFirstReadersShareOneObjectAndCanStillEditIt()
    {
        using MidoraProject project = new(768);
        LogicalNoteQuerySnapshot source = MakeSource(project);
        LogicalNoteCollection notes = new Segment(project).Notes;
        notes.AdoptSnapshot(project, source);
        LogicalNoteCollection sibling = new Segment(project).Notes;
        sibling.AdoptSnapshot(project, source);
        LogicalNote[] byIndex = new LogicalNote[Page];
        LogicalNote?[] byId = new LogicalNote[Page];
        LogicalNote[] byEnumeration = new LogicalNote[Page];

        using Barrier start = new(3);
        Parallel.Invoke(
            () =>
            {
                Assert.True(start.SignalAndWait(Timeout));
                for (int i = 0; i < Page; i++) byIndex[i] = notes[i];
            },
            () =>
            {
                Assert.True(start.SignalAndWait(Timeout));
                for (int i = 0; i < Page; i++)
                    Assert.True(notes.TryGetById(source.GetByOrdinal(i).Id, out byId[i]));
            },
            () =>
            {
                Assert.True(start.SignalAndWait(Timeout));
                int index = 0;
                foreach (LogicalNote value in notes) byEnumeration[index++] = value;
                Assert.Equal(Page, index);
            });
        for (int i = 0; i < Page; i++)
        {
            Assert.Same(byIndex[i], byId[i]);
            Assert.Same(byIndex[i], byEnumeration[i]);
            Assert.Equal(i, notes.IndexOf(byId[i]!));
        }
        Assert.True(source.SharesStorageWith(notes.CreateQuerySnapshot()));
        Assert.NotSame(byIndex[42], sibling[42]);
        Assert.Equal(-1, notes.IndexOf(sibling[42]));
        byEnumeration[42].Velocity = 3;
        Assert.Equal(3, notes.CreateQuerySnapshot().GetByOrdinal(42).Velocity);
        Assert.Equal(100, source.GetByOrdinal(42).Velocity);
        Assert.Equal(100, sibling[42].Velocity);
    }

    [Fact]
    public void PendingTailAndShiftedOrdinalsPublishOnceAcrossReaders()
    {
        using MidoraProject project = new(480);
        var notes = new Segment(project).Notes;
        var old = MakeSource(project);
        notes.AdoptSnapshot(project, old);
        LogicalNote shifted = notes[2000];
        LogicalNote inserted = new(project) { StartTick = 1, LengthTicks = 1 };
        notes.Insert(1, inserted);
        LogicalNote[] tail = Enumerable.Range(0, 97)
            .Select(i => new LogicalNote(project) { StartTick = 2L * (Page + i), LengthTicks = 1 }).ToArray();
        notes.AddRange(tail);
        Assert.Equal(tail.Length, notes.StorageCounts.RetainedObjects);
        long generation = notes.Generation;
        LogicalNoteQuerySnapshot? publication = null;
        using Barrier ready = new(4);
        Parallel.Invoke(
            () =>
            {
                Assert.True(ready.SignalAndWait(Timeout));
                publication = notes.CreateQuerySnapshot();
            },
            () =>
            {
                Assert.True(ready.SignalAndWait(Timeout));
                Assert.Equal(2001, notes.IndexOf(shifted));
                Assert.Same(shifted, notes[2001]);
            },
            () =>
            {
                Assert.True(ready.SignalAndWait(Timeout));
                Assert.Same(tail[^1], notes[^1]);
                Assert.True(notes.TryGetById(tail[0].Id, out var found));
                Assert.Same(tail[0], found);
            },
            () =>
            {
                Assert.True(ready.SignalAndWait(Timeout));
                var resolved = notes.ResolveByIdsWithIndicesInCollectionOrder(
                    [tail[^1].Id, shifted.Id, inserted.Id, shifted.Id, new MidoraId(long.MaxValue)]);
                Assert.Equal([1, 2001, Page + tail.Length], resolved.Select(r => r.Index));
            });
        Assert.NotNull(publication);
        Assert.True(publication.SharesStorageWith(notes.CreateQuerySnapshot()));
        Assert.Equal(generation, publication.Generation);
        Assert.Equal(Page + 1 + tail.Length, publication.Count);
        Assert.Equal(0, notes.StorageCounts.RetainedObjects);
        Assert.Equal(shifted.Id, old.GetByOrdinal(2000).Id);
        Assert.Equal(shifted.Id, publication.GetByOrdinal(2001).Id);
        for (int i = 0; i < tail.Length; i++) Assert.Equal(tail[i].Id, publication.GetByOrdinal(Page + 1 + i).Id);

        Assert.True(notes.Remove(inserted));
        Assert.Equal(-1, notes.IndexOf(inserted));
        Assert.Equal(2000, notes.IndexOf(shifted));
        Assert.Equal(inserted.Id, publication.GetByOrdinal(1).Id);
        Assert.Equal(Page, old.Count);
    }

    [Fact]
    public void SweepsKeepOnlyLiveFacadesAndNeverResurrectDetachedObjects()
    {
        using MidoraProject project = new(480);
        var source = MakeSource(project);
        var notes = new Segment(project).Notes;
        notes.AdoptSnapshot(project, source);
        var held = notes[44];
        WeakReference discarded = PopulateTransientFacades(notes);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(discarded.IsAlive);
        Assert.True(source.SharesStorageWith(notes.CreateQuerySnapshot()));
        Assert.Equal((0, 1), notes.StorageCounts);
        Assert.Same(held, notes[44]);
        Assert.True(notes.Remove(held));
        Assert.False(notes.TryGetById(held.Id, out _));
        var after = notes.CreateQuerySnapshot();
        held.Velocity = 85;
        Assert.True(after.SharesStorageWith(notes.CreateQuerySnapshot()));
        Assert.Equal(100, source.GetByOrdinal(44).Velocity);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PopulateTransientFacades(LogicalNoteCollection notes)
    {
        for (int i = 0; i < notes.Count; i++) _ = notes[i];
        return new WeakReference(notes[7]);
    }

    [Fact]
    public void CompilationCaptureAlongsideLogicalTemplateAndPointReadersKeepsOriginalValues()
    {
        using MidoraProject project = new(480);
        LogicalTrack track = new(project) { Name = "Track" };
        Segment segment = new(project) { LengthTicks = 2 * Page };
        segment.Notes.AdoptSnapshot(project, MakeSource(project));
        track.Segments.Add(segment);
        project.Tracks.Add(track);

        EventInstrument instrument = new(project) { Name = "Instrument", TemplateLengthTicks = 2 * Page };
        SubVoice voice = new(project);
        ValueCurve curve = new(project) { Target = MidiValueTarget.ControlChange(1) };
        voice.Events.AddRange(Enumerable.Range(0, Page)
            .Select(i => TemplateEvent.Note(project, 2L * i, 1, i % 128, 80)));
        curve.Points.AddRange(Enumerable.Range(0, Page)
            .Select(i => new CurvePoint(project, 2L * i, 0.25, CurveInterpolation.Step)));
        voice.Curves.Add(curve);
        instrument.SubVoices.Add(voice);
        project.EventInstruments.Add(instrument);
        // Flush original pages, then clear transient references left by promotion.
        var events = voice.Events.CreateQuerySnapshot();
        var points = curve.Points.CreateQuerySnapshot();
        GC.Collect();

        using MidoraProject mirror = new(480, project.NextStableId, project.Metadata.CreatedAtUtc);
        ProjectChangeSet changes = new();
        changes.TrackIds.Add(track.Id);
        changes.EventInstrumentIds.Add(instrument.Id);
        using ManualResetEventSlim reading = new();
        Parallel.Invoke(
            () =>
            {
                for (int i = 0; i < Page; i++)
                {
                    if (i == Page / 4) reading.Set();
                    Assert.Equal(i * 2L, segment.Notes[i].StartTick);
                    Assert.Equal(events.GetByOrdinal(i).Id, voice.Events[i].Id);
                    Assert.Equal(points.GetByOrdinal(i).Id, curve.Points[i].Id);
                }
            },
            () =>
            {
                Assert.True(reading.Wait(Timeout));
                for (int round = 0; round < 4; round++)
                {
                    GC.Collect(0);
                    var capture = ProjectCompilationSnapshot.CaptureRevision(mirror, project, changes);
                    Assert.Same(mirror, ProjectCompilationSnapshot.MaterializeRevision(capture));
                }
            });
        segment.Notes[11].Velocity = 1;
        voice.Events[11].Value = 2;
        curve.Points[11] = curve.Points[11] with { Value = 0.5 };
        Assert.Equal(1, segment.Notes.CreateQuerySnapshot().GetByOrdinal(11).Velocity);
        Assert.Equal(2, voice.Events.CreateQuerySnapshot().GetByOrdinal(11).Value);
        Assert.Equal(0.5, curve.Points.CreateQuerySnapshot().GetByOrdinal(11).Value);
        Assert.Equal(100, mirror.Tracks[0].Segments[0].Notes[11].Velocity);
        var frozen = mirror.EventInstruments[0].SubVoices[0];
        Assert.Equal(80, frozen.Events[11].Value);
        Assert.Equal(0.25, frozen.Curves[0].Points[11].Value);
    }

    [Fact]
    public void ColdReadsStayPendingWithoutIoOrPublishingPhantomObjects()
    {
        using MidoraProject project = new(480);
        var notes = new Segment(project).Notes;
        var pages = new PausableSource(MakeSource(project).EnumerateAll().ToArray());
        notes.AdoptSource(project, pages);
        var published = notes.CreateQuerySnapshot();
        MidoraId id = published.GetByOrdinal(0).Id;
        pages.OnRead = () => throw new InvalidOperationException("Cache-only reads must not load pages.");
        using (TimelineValueReadScope.EnterCacheOnly())
        {
            Assert.Throws<TimelineValueReadPendingException>(() => notes[0]);
            Assert.Throws<TimelineValueReadPendingException>(() => notes.TryGetById(id, out _));
            Assert.Throws<TimelineValueReadPendingException>(() => notes.ResolveByIdsInCollectionOrder([id]));
            Assert.Empty(notes.ResolveByIdsInCollectionOrder([]));
        }
        Assert.Equal((0, 0), notes.StorageCounts);
        Assert.True(published.SharesStorageWith(notes.CreateQuerySnapshot()));
        pages.OnRead = null;
        Assert.Same(notes[0], Assert.Single(notes.ResolveByIdsInCollectionOrder([id])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedReaderDoesNotBlockSnapshotPublication(bool useExternalPage)
    {
        using MidoraProject project = new(480);
        var notes = new Segment(project).Notes;
        var source = MakeSource(project);
        using ManualResetEventSlim release = new();
        TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Pause()
        {
            paused.TrySetResult();
            Assert.True(release.Wait(Timeout + Timeout));
        }

        PausableSource pages = new(source.EnumerateAll().ToArray());
        if (useExternalPage) notes.AdoptSource(project, pages);
        else notes.AdoptSnapshot(project, source);
        var initial = notes.CreateQuerySnapshot();
        pages.OnRead = Pause;
        Task<LogicalNote> read = Task.Run(() =>
        {
            if (useExternalPage) return notes[0];
            using var it = notes.GetEnumerator();
            Assert.True(it.MoveNext());
            Pause();
            return it.Current;
        });
        try
        {
            await paused.Task.WaitAsync(Timeout);
            var current = await Task.Run(notes.CreateQuerySnapshot).WaitAsync(Timeout);
            Assert.True(initial.SharesStorageWith(current));
        }
        finally
        {
            release.Set();
            await read;
        }
        Assert.Same(await read, notes[0]);
    }

    private sealed class PausableSource(LogicalNoteSnapshotValue[] values)
        : IImmutableTimelineValueSource<LogicalNoteSnapshotValue>
    {
        public Action? OnRead { get; set; }
        public int Count => values.Length;
        public int PageCapacity => Page;
        public LogicalNoteSnapshotValue this[int index]
        {
            get { OnRead?.Invoke(); return values[index]; }
        }

        public ReadOnlyMemory<LogicalNoteSnapshotValue> ReadPage(int pageIndex)
        {
            OnRead?.Invoke();
            return values.AsMemory(pageIndex * PageCapacity, PageCapacity);
        }

        public IEnumerator<LogicalNoteSnapshotValue> GetEnumerator() =>
            ((IEnumerable<LogicalNoteSnapshotValue>)values).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static LogicalNoteQuerySnapshot MakeSource(MidoraProject project)
    {
        LogicalNoteCollection original = new Segment(project).Notes;
        original.AddRange(Enumerable.Range(0, Page).Select(i =>
            new LogicalNote(project) { StartTick = i * 2L, LengthTicks = 1, Note = i % 128, Velocity = 100 }));
        return original.CreateQuerySnapshot();
    }
}
