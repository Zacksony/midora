using System.Reflection;
using Midora.Compiler;
using Midora.Midi;
using Midora.Domain;

namespace Midora.Application.Tests;

public sealed class BoundedDirectMidiQueryRegressionTests
{
    private sealed class MemoryIds(IEnumerable<MidoraId> ids)
        : HashSet<MidoraId>(ids), ITimelineInMemoryIdSet;

    [Fact]
    public void TemporalDisplayIncludesSustainedNotesAndKeepsVelocityOnsetsAndOriginalOrderSeparate()
    {
        using var fixture = new Fixture(32_768);
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var baseline = BoundedDirectMidiNoteSource.Capture(fixture.Segment.Notes);
        using var patchStore = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
        var expected = new List<DirectMidiNoteValue>();
        for (int i = 0; i < baseline.NoteCount; i++)
        {
            var old = baseline.GetNote(i);
            if (i % 7 == 0) { expected.Add(old); continue; }
            bool delete = i % 13 == 0;
            var value = old with { LengthTicks = i == 1 ? 118_000 : 3, StartTick = old.StartTick + 11L };
            patchStore.Add(new(i, delete, old, delete ? old : value), default);
            if (!delete) expected.Add(value);
        }
        patchStore.Seal();
        using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(patchStore);
        var source = baseline.Apply(patch, context.Resources, default);
        var collection = new DirectMidiNoteCollection(fixture.Project);
        collection.AttachSource(source);
        collection.RemoveAt(16_391);
        expected.RemoveAt(16_391);
        var query = collection.CreateQuerySnapshot();
        var head = expected[1];
        var editorOrder = source.QueryNotes(80_000, 80_256).ToArray();
        long misses = fixture.Pack.PageCacheMissCount;
        Evict(source, "_starts");
        List<DirectMidiNoteValue> existing = [head];
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.False(query.TryQueryDisplayValuesCached(80_000, 80_256, 0, 127, existing));
        Assert.Equal([head], existing);
        Assert.Equal(misses, fixture.Pack.PageCacheMissCount);
        Assert.Throws<OperationCanceledException>(() => query.PrefetchDisplayRange(0, 100_000, 0, 127, new(true)));

        foreach (var (start, end) in new[] { (0L, 123L), (80_000, 80_256), (118_015, 119_000), (127_000, long.MaxValue) })
        {
            query.PrefetchDisplayRange(start, end, 0, 127, default);
            foreach (bool velocity in new[] { false, true })
            {
                var desired = expected.Where(n => n.StartTick < end &&
                    (velocity ? n.StartTick >= start : n.StartTick + n.LengthTicks > start)).OrderBy(n => n.Id);
                List<DirectMidiNoteValue> actual = [];
                using (TimelineValueReadScope.EnterCacheOnly())
                    Assert.True(query.TryQueryDisplayValuesCached(start, end, 0, 127, actual, velocity));
                Assert.Equal(desired, actual.OrderBy(n => n.Id));
                Assert.Equal(actual, query.QueryDisplayValues(start, end, 0, 127, velocity));
            }
        }
        Assert.Contains(head, query.QueryDisplayValues(80_000, 80_256, 0, 127));
        Assert.DoesNotContain(head, query.QueryDisplayValues(80_000, 80_256, 0, 127, true));
        Assert.Equal(editorOrder, source.QueryNotes(80_000, 80_256));
        ulong far = source.GetNoteRangeFingerprint(127_000, 127_001);
        using var nextStore = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
        nextStore.Add(new(1, false, head, head with { LengthTicks = 50_000 }), default);
        nextStore.Seal();
        using var nextPatch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(nextStore);
        var next = source.Apply(nextPatch, context.Resources, default);
        Assert.Equal(far, next.GetNoteRangeFingerprint(127_000, 127_001));
        Assert.NotEqual(source.GetNoteRangeFingerprint(80_000, 80_256), next.GetNoteRangeFingerprint(80_000, 80_256));
        Assert.DoesNotContain(head, next.QueryDisplayNotes(80_000, 80_256, 0, 127, false, null));
    }

    [Fact]
    public async Task SharedReadsPublishOnceAndCannotResurrectReleasedPages()
    {
        long id = BoundedEditPageCache.AllocateIdentity();
        int reads = 0;
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        int[] Read()
        {
            Interlocked.Increment(ref reads);
            entered.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return [7];
        }
        try
        {
            var first = Task.Run(() => BoundedEditPageCache.Get(id, 3, Read));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(BoundedEditPageCache.TryGet<int>(id, 3, out _));
            var second = Task.Run(() => BoundedEditPageCache.Get(id, 3, Read));
            resume.Set();
            Assert.Same(await first, await second);
            Assert.Equal(1, reads);
            Assert.Throws<IOException>(() => BoundedEditPageCache.Get<int>(id, 4, () => throw new IOException()));
            Assert.Equal([7], BoundedEditPageCache.Get(id, 4, Read));
            entered.Reset(); resume.Reset();
            var last = Task.Run(() => BoundedEditPageCache.Get(id, 5, Read));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            BoundedEditPageCache.Remove(id);
            resume.Set();
            int[] result = await last;
            Assert.Equal([7], result);
            Assert.False(BoundedEditPageCache.TryGet<int>(id, 5, out _));
        }
        finally { resume.Set(); BoundedEditPageCache.Remove(id); }
    }

    [Fact]
    public void ClosingAnEditSourceRefusesLateMissesAndLetsTheLastReadReleaseTheFile()
    {
        var resources = new BoundedEditResources();
        using var storage = new BoundedEditRecordStore<int>(resources);
        storage.Add(17, default);
        storage.Seal();
        storage.SpillResidentPages(default);
        using var source = new BoundedImmutableValueSource<int>(storage);
        Assert.Equal(sizeof(int), resources.SpillBytes);
        var first = source.ReadPage(0);
        using var paused = source.GetEnumerator();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        long identity = (long)source.GetType().GetField("_cacheIdentity", flags)!.GetValue(source)!;
        var miss = source.GetType().GetMethod("ReadUncachedPage", flags)!
            .CreateDelegate<Func<int, ReadOnlyMemory<int>>>(source);
        source.EnterRead();
        source.EnterRead();
        try
        {
            source.Dispose();
            source.Dispose();
            Assert.True(source.IsClosed);
            Assert.False(storage.IsDisposed);
            Assert.False(BoundedEditPageCache.TryGet<int>(identity, 0, out _));
            Assert.Throws<ObjectDisposedException>(() => miss(0));
            Assert.Throws<ObjectDisposedException>(() => source.ReadPage(0));
            Assert.Throws<ObjectDisposedException>(() => paused.MoveNext());
            Assert.False(BoundedEditPageCache.TryGet<int>(identity, 0, out _));
            Assert.Equal(17, storage[0]);
        }
        finally
        {
            source.ExitRead();
            Assert.False(storage.IsDisposed);
            source.ExitRead();
        }
        Assert.True(storage.IsDisposed);
        Assert.Equal(17, first.Span[0]);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuspendedEnumerationDoesNotKeepClosedStorageAlive(bool spill)
    {
        var resources = new BoundedEditResources();
        using var storage = new BoundedEditRecordStore<int>(resources);
        int size = storage.PageCapacity;
        for (int i = 0; i <= size; i++) storage.Add(i, default);
        storage.Seal();
        if (spill) storage.SpillResidentPages(default);
        using var source = new BoundedImmutableValueSource<int>(storage);
        using var iterator = source.GetEnumerator();
        Assert.True(iterator.MoveNext());
        source.Dispose();
        Assert.True(storage.IsDisposed);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.ResidentBytes);
        for (int i = 1; i < size; i++)
        {
            Assert.True(iterator.MoveNext());
            Assert.Equal(i, iterator.Current);
        }
        Assert.Throws<ObjectDisposedException>(() => iterator.MoveNext());
        Assert.Equal(0, resources.WorkingBytes);
    }

    [Fact]
    public void MixedPointAndBulkRootsKeepHistoricalSelectionsEndpointsAndOverviewsExact()
    {
        const int count = 17_149;
        const int extent = 131_072;
        using var fixture = new Fixture(count, transform: (i, n) => n with
        {
            StartTick = (i * 7919L % count) * 3, LengthTicks = i % 193 + 1,
            NoteOnOrder = i % 9, NoteOffOrder = i % 7
        });
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        DirectMidiNoteCollection notes = fixture.Segment.Notes;
        var oracle = notes.EnumerateValues().ToList();
        List<(DirectMidiNoteQuerySnapshot Query, DirectMidiNoteValue[] Values)> history = [];
        var random = new Random(316);
        for (int round = 0; round < 3; round++)
        {
            // Ordinary edits before and between bulk edits. A replacement can
            // hide a source record without changing its physical source slot.
            foreach (int index in new[] { notes.Count - 1, 8191, 4095, 27, 0 })
            {
                notes.RemoveAt(index);
                oracle.RemoveAt(index);
            }
            for (int j = 0; j < 15; j++)
            {
                int i = random.Next(notes.Count);
                var next = oracle[i] with { StartTick = 32 + j, LengthTicks = 90_000, Key = 0 };
                notes[i].StartTick = next.StartTick;
                notes[i].LengthTicks = next.LengthTicks;
                notes[i].Key = next.Key;
                oracle[i] = next;
            }
            var added = new DirectMidiNote(fixture.Project) { StartTick = 99_500 + round, LengthTicks = 7, Key = 127 };
            notes.Add(added);
            oracle.Add(new(added.Id, added.StartTick, 7, 127, 100, 0, 0, 0));
            history.Add((notes.CreateQuerySnapshot(), oracle.ToArray()));

            var root = BoundedDirectMidiNoteSource.Capture(notes);
            using var store = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
            var nextOracle = new List<DirectMidiNoteValue>();
            var positions = root.ResolveValues(oracle, default).ToDictionary(n => n.Value.Id, n => n.Ordinal);
            for (int i = 0; i < oracle.Count; i++)
            {
                var old = oracle[i];
                if (i % 4 == round) { nextOracle.Add(old); continue; }
                bool remove = i % 19 == 0;
                var value = remove ? old : old with
                {
                    StartTick = random.Next(0, 92_000), LengthTicks = random.Next(1, 500),
                    Key = random.Next(0, 128), NoteOnVelocity = random.Next(1, 128)
                };
                store.Add(new(positions[old.Id],
                    remove, old, value), default);
                if (!remove) nextOracle.Add(value);
            }
            store.Seal();
            using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(store);
            var changed = root.Apply(patch, context.Resources, default);
            notes = new DirectMidiNoteCollection(fixture.Project);
            notes.AttachSource(changed);
            oracle = nextOracle;
            history.Add((notes.CreateQuerySnapshot(), oracle.ToArray()));
        }

        // Read earlier frozen snapshots after every newer edit, in Undo and
        // Redo order. The oracle has no page or exclusion machinery.
        foreach (var (query, values) in history.AsEnumerable().Reverse().Concat(history))
        {
            var selected = new MemoryIds(values.Where((_, i) => i % 5 != 0).Select(n => n.Id));
            var actual = new List<DirectMidiNoteValue>();
            Assert.True(query.TryVisitSelectedValues(selected, actual.Add));
            Assert.Equal(values.Where(n => selected.Contains(n.Id)).OrderBy(n => n.Id), actual.OrderBy(n => n.Id));
            byte[] marks = new byte[100_003], expected = new byte[marks.Length];
            query.AccumulateOverviewColumns(extent, marks);
            foreach (var n in values) expected[n.StartTick * marks.Length / extent] = 1;
            Assert.Equal(expected, marks);
            foreach (var (left, right) in new[] { (0, 32), (32, 500), (44_353, 63_250), (92_000, extent) })
            {
                var on = values.Where(n => n.StartTick >= left && n.StartTick < right)
                    .OrderBy(n => n.StartTick).ThenBy(n => n.NoteOnOrder).ThenBy(n => n.Id).ToArray();
                Assert.Equal(on.LongLength, query.CountStarts(left, right));
                Assert.Equal(on, query.QueryStartValues(left, right));
                Assert.Equal(values.Where(n => n.StartTick + n.LengthTicks >= left && n.StartTick + n.LengthTicks < right)
                    .OrderBy(n => n.StartTick + n.LengthTicks).ThenBy(n => n.NoteOffOrder).ThenBy(n => n.Id),
                    query.QueryEndValues(left, right));
                Assert.Equal(on.OrderBy(n => n.Id), query.QueryDisplayValues(left, right, 0, 127, true).OrderBy(n => n.Id));
                Assert.Equal(values.Where(n => n.StartTick + n.LengthTicks > left && n.StartTick < right)
                    .OrderBy(n => n.Id), query.QueryDisplayValues(left, right, 0, 127).OrderBy(n => n.Id));
            }
        }
    }

    [Theory]
    [InlineData("velocity", 0, 2)]
    [InlineData("key", 1, 9)]
    [InlineData("length", 7, 39)]
    [InlineData("start", 11, 43)]
    public void OpposingEditsInOneLeafCannotReuseTheOldPianoOrVelocityTile(string field, int a, int b)
    {
        // FNV alone can differ by the same amount for two different records.
        // Moving one value up and the other down must not cancel at page level.
        using var fixture = new Fixture(64, transform: (i, _) =>
            new(new(11 + i), 192L * i, 97, 60 + i, 90, 0, 2L * i, 2L * i + 1));
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var baseline = BoundedDirectMidiNoteSource.Capture(fixture.Segment.Notes);
        var one = Build(a);
        var two = Build(b);
        Assert.NotEqual(one.ContentFingerprint, two.ContentFingerprint);
        Assert.NotEqual(one.GetNoteRangeFingerprint(0, 16384), two.GetNoteRangeFingerprint(0, 16384));
        Assert.Equal(one.GetNoteRangeFingerprint(20000, 30000), two.GetNoteRangeFingerprint(20000, 30000));

        BoundedDirectMidiNoteSource Build(int up)
        {
            using var changes = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
            foreach (int i in new[] { a, b })
            {
                var v = baseline.GetNote(i);
                var next = up == i ? field switch
                {
                    "key" => v with { Key = v.Key + 1 },
                    "length" => v with { LengthTicks = v.LengthTicks + 1 },
                    "start" => v with { StartTick = v.StartTick + 1 },
                    _ => v with { NoteOnVelocity = v.NoteOnVelocity + 1 }
                } : v;
                changes.Add(new(i, false, v, next), default);
            }
            changes.Seal();
            using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(changes);
            return baseline.Apply(patch, context.Resources, default);
        }
    }

    [Fact]
    public void VelocitySummaryReadsNoHeldPagesAndExcludesSustainsFromSameColumnExtrema()
    {
        using var fixture = new Fixture(3, transform: (i, n) => n with
        {
            StartTick = i, LengthTicks = 8_192, Key = 60 + i, NoteOnVelocity = 10 + i * 50
        });
        long misses = fixture.Pack.PageCacheMissCount;
        var columns = new TimelineRasterColumnSummary[256];
        void Read(long left)
        {
            var projection = new TimelineRasterColumnProjection(left, left + 4_096, left, 0, 0.0625, columns.Length)
                { OnsetsOnly = true };
            Assert.True(fixture.Original.TryAccumulateRasterColumns(projection, 0, 127, columns, out _));
        }

        Read(0);
        var all = Assert.Single(columns, c => c.HasContent);
        Assert.Equal(10 / 127d, all.MinimumValue);
        Assert.Equal(110 / 127d, all.MaximumValue);
        Read(4_096);
        Assert.DoesNotContain(columns, c => c.HasContent);
        Assert.Equal(misses, fixture.Pack.PageCacheMissCount);

        Read(1);
        var clipped = Assert.Single(columns, c => c.HasContent);
        Assert.Equal(60 / 127d, clipped.MinimumValue);
        Assert.Equal(110 / 127d, clipped.MaximumValue);
    }

    [Theory]
    [InlineData(0, 16, .125, 0, 127, false)]  // 7 rounds to column 1; Gate still has a 1px minimum.
    [InlineData(3, 16, .0125, 0, 127, false)] // Clip away the first note; its key must disappear.
    [InlineData(0, 16, .0125, 0, 60, false)]  // A key slice must not borrow velocity from another key.
    [InlineData(0, 16, .0125, 0, 127, true)]  // True single-pixel page needs no decoded data.
    public void OnlyExactSingleColumnCoverageMaySkipDecodingThePage(
        long start, long end, double scale, int low, int high, bool directoryOnly)
    {
        using var fixture = new Fixture(2, transform: (i, n) => n with
        {
            StartTick = 7L * i, LengthTicks = 1, Key = 60 + i, NoteOnVelocity = i == 0 ? 10 : 125
        });
        var projection = new TimelineRasterColumnProjection(start, end, 0, 0, scale, 3);
        TimelineRasterColumnSummary[] expected = new TimelineRasterColumnSummary[3], actual = new TimelineRasterColumnSummary[3];
        for (int i = 0; i < 2; i++)
        {
            if (60 + i > high) continue;
            double value = (i == 0 ? 10 : 125) / 127d;
            PagedTimelineRasterProjection.IncludeExact(expected, projection, 7L * i, 7L * i + 1,
                1UL << (60 + i), 0, value, value, 1);
        }
        long misses = fixture.Pack.PageCacheMissCount;
        Assert.True(fixture.Original.TryAccumulateRasterColumns(projection, low, high, actual, out _));
        Assert.Equal(expected, actual);
        if (directoryOnly) Assert.Equal(misses, fixture.Pack.PageCacheMissCount);
    }

    [Fact]
    public void PianoOnlySingleColumnPageClipsBothHalvesOfTheKeyboardWithoutLoadingValues()
    {
        using var fixture = new Fixture(128, transform: (i, n) => n with
        {
            StartTick = i / 64, LengthTicks = 1, Key = i, NoteOnVelocity = 1 + i / 2
        });
        var projection = new TimelineRasterColumnProjection(0, 10, 0, 0, .125, 2) { NoteMasksOnly = true };
        long misses = fixture.Pack.PageCacheMissCount;
        foreach (var (low, high) in new[] { (0, 0), (0, 63), (63, 64), (37, 85), (64, 127), (127, 127) })
        {
            TimelineRasterColumnSummary[] actual = new TimelineRasterColumnSummary[2];
            Assert.True(fixture.Original.TryAccumulateRasterColumns(projection, low, high, actual, out _));
            ulong left = 0, right = 0;
            for (int key = low; key <= high; key++)
                if (key < 64) left |= 1UL << key;
                else right |= 1UL << (key - 64);
            Assert.Equal((left, right), (actual[0].LaneMaskLow, actual[0].LaneMaskHigh));
            Assert.Equal((left, right), (actual[0].StartLaneMaskLow, actual[0].StartLaneMaskHigh));
            Assert.Equal((left, right), (actual[0].EndLaneMaskLow, actual[0].EndLaneMaskHigh));
            Assert.False(actual[1].HasContent);
        }
        Assert.Equal(misses, fixture.Pack.PageCacheMissCount);
    }

    [Fact]
    public void RepeatedChangesAppendAndDeleteCountOnlyLiveOnsetsInRange()
    {
        using var fixture = new Fixture(9_008, transform: (i, note) =>
            note with { StartTick = i / 3L * 7, LengthTicks = i % 197 + 1 });
        fixture.Segment.Notes.RemoveAt(8);
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var source = BoundedDirectMidiNoteSource.Capture(fixture.Segment.Notes);
        var values = Enumerable.Range(0, source.NoteCount).Select(source.GetNote).ToList();
        var deleted = new HashSet<int>();
        for (int round = 0; round < 3; round++)
        {
            using var store = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
            for (int i = 0; i < values.Count; i++)
            {
                if (deleted.Contains(i) || (i + round) % 7 == 0) continue;
                var old = values[i];
                bool remove = (i + round) % 11 == 0;
                var next = remove ? old : old with { StartTick = old.StartTick + round * 31L + 10 };
                if (remove) deleted.Add(i);
                values[i] = next;
                store.Add(new(i, remove, old, next), default);
            }
            var extra = new DirectMidiNoteValue(fixture.Project.AllocateStableId(), round * 30L, 100_000, 7,
                71, 6, long.MinValue, 1);
            store.Add(new(values.Count, false, default, extra), default);
            values.Add(extra);
            store.Seal();
            using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(store);
            source = source.Apply(patch, context.Resources, default, values.Count);
            long[] starts = values.Where((_, index) => !deleted.Contains(index)).Select(n => n.StartTick).ToArray();
            Assert.Equal(starts.Length, source.NoteCount);
            long[] boundaries = [0, 1, 10, 11, 30, 31, 60, 61, 315, 14_336, 21_020, 21_200, long.MaxValue];
            foreach (long first in boundaries)
                foreach (long last in boundaries)
                    Assert.Equal(starts.LongCount(t => t >= first && t < last), source.CountNoteStarts(first, last));
            Assert.Throws<OperationCanceledException>(() => source.CountNoteStarts(0, 12, new(true)));
        }
    }

    [Theory]
    [InlineData(0, 0, 24_000)]
    [InlineData(0, 503, 17_777)]
    [InlineData(21, 5_121, 20_987)]
    public void CroppedStartsAndOverhangingGatesMatchCanonicalStream(int contentOffset, long start, long end)
    {
        using var fixture = new Fixture(6_000);
        fixture.Segment.ContentOffsetTick = contentOffset;
        fixture.Segment.LengthTicks = 24_000;
        using var compiler = new MidoraCompiler();
        var request = new CompilationRequest { StartTick = start, EndTick = end };
        Assert.True(compiler.CompileFull(fixture.Project, request).IsConsumable);
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var ids = fixture.Original.QueryValues(0, long.MaxValue).Select(static note => note.Id).ToHashSet();
        var edit = ProjectDomainEditCommands.AdjustDirectMidiNoteEdges(fixture.Segment.Id, ids, 0, 17)
            .Prepare(fixture.Project);
        edit.Apply(fixture.Project);
        Assert.IsType<BoundedDirectMidiNoteSource>(fixture.Current.Notes.PagedSource);
        var incremental = compiler.CompileIncremental(fixture.Project, edit.Changes, request);
        using var fresh = new MidoraCompiler();
        var full = fresh.CompileFull(fixture.Project, request);
        Assert.True(full.IsConsumable, string.Join("\n", full.Diagnostics));
        Assert.Equal(full.Fingerprint, incremental.Fingerprint);
        var actual = full.QueryEventPages(full.StartTick, full.EndTick).SelectMany(p => p.Items).ToArray();
        Assert.Equal(actual, incremental.QueryEventPages(full.StartTick, full.EndTick).SelectMany(p => p.Items));
        Assert.Equal(actual.LongLength, full.TotalEventCount);
        Assert.Equal(actual.LongCount(e => e.Message.MessageType == MidiMessageType.NoteOn && e.Message.Byte2 != 0),
            full.TotalNoteOnEventCount);
        Assert.Equal(full.TotalNoteOnEventCount, incremental.TotalNoteOnEventCount);
        Assert.Equal(full.TotalEventCount, incremental.TotalEventCount);
        edit.Undo(fixture.Project);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(100_003, true)]
    public void ReorderedEndpointMasksPreserveEveryBoundaryAfterDeletesInBothLayers(int stride, bool preDelete)
    {
        const int count = 66_013;
        using var fixture = new Fixture(count, transform: (i, note) => note with
        {
            Id = new(long.MaxValue - (long)i * stride),
            StartTick = (i * 379L % count) * 4, LengthTicks = i % 173 + 1,
            NoteOnVelocity = (i % 127) + 1
        });
        if (preDelete)
        {
            fixture.Segment.Notes.RemoveAt(16_383);
            fixture.Segment.Notes.RemoveAt(1);
        }
        var baseline = BoundedDirectMidiNoteSource.Capture(fixture.Segment.Notes);
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        using var store = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
        var expected = new List<DirectMidiNoteValue>();
        for (int i = 0; i < baseline.NoteCount; i++)
        {
            var old = baseline.GetNote(i);
            if (i % 3 == 1) { expected.Add(old); continue; }
            var changed = old with { StartTick = old.StartTick + 1_500, NoteOnVelocity = 90 };
            bool delete = i % 3 == 0;
            store.Add(new(i, delete, old, delete ? old : changed), default);
            if (!delete) expected.Add(changed);
        }
        store.Seal();
        using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(store);
        var result = baseline.Apply(patch, context.Resources, default);
        var collection = new DirectMidiNoteCollection(fixture.Project);
        collection.AttachSource(result);
        collection.RemoveAt(10);
        expected.RemoveAt(10);
        var query = collection.CreateQuerySnapshot();
        var ordered = expected.OrderBy(static n => n.Id).ToArray();
        Assert.Equal(ordered, query.QueryValues(0, long.MaxValue).OrderBy(static n => n.Id));
        // Includes changes, untouched notes, pre/post-root removals and an
        // unrelated ID. The fast path must be exact without an emitted set.
        var ids = new MemoryIds(Enumerable.Range(0, count)
            .Where(i => i % 4 != 0)
            .Select(i => new MidoraId(long.MaxValue - (long)i * stride))) { new(7) };
        List<DirectMidiNoteValue> selected = [];
        Assert.True(query.TryVisitSelectedValues(ids, selected.Add));
        Assert.Equal(ordered.Where(note => ids.Contains(note.Id)), selected.OrderBy(note => note.Id));
        using var cancel = new CancellationTokenSource();
        int visits = 0;
        Assert.Throws<OperationCanceledException>(() => query.TryVisitSelectedValues(
            ids, _ => { if (++visits == 25) cancel.Cancel(); }, cancel.Token));
        Assert.InRange(visits, 25, 281);
        foreach ((long from, long until) in new[] { (0L, long.MaxValue), (16_381L, 16_397L), (3_127L, 74_001L) })
        {
            Assert.Equal(expected.Where(n => n.StartTick >= from && n.StartTick < until)
                .OrderBy(n => n.StartTick).ThenBy(n => n.NoteOnOrder).ThenBy(n => n.Id),
                query.QueryStartValues(from, until));
            Assert.Equal(expected.Where(n => n.StartTick + n.LengthTicks >= from && n.StartTick + n.LengthTicks < until)
                .OrderBy(n => n.StartTick + n.LengthTicks).ThenBy(n => n.NoteOffOrder).ThenBy(n => n.Id),
                query.QueryEndValues(from, until));
        }

        const int extent = count * 4 + 2000;
        var actualMarks = new byte[extent];
        var expectedMarks = new byte[extent];
        var projection = new TimelineRasterColumnProjection(1234, 65_536 + 1234, 1234, 0, .0625, 4096);
        var actualRaster = new TimelineRasterColumnSummary[4096];
        var reference = new TimelineRasterColumnSummary[4096];
        foreach (var note in expected)
        {
            PureMidiOverviewProjection.Mark(expectedMarks, note.StartTick, extent);
            if (note.Key is < 15 or > 112) continue;
            PagedTimelineRasterProjection.IncludeExact(reference, projection, note.StartTick,
                note.StartTick + note.LengthTicks, note.Key < 64 ? 1UL << note.Key : 0,
                note.Key >= 64 ? 1UL << (note.Key - 64) : 0, note.NoteOnVelocity / 127d, note.NoteOnVelocity / 127d, 1);
        }
        collection.AccumulateOverviewColumns(extent, actualMarks);
        Assert.Equal(expectedMarks, actualMarks);
        Assert.True(query.TryAccumulateRasterColumns(projection, 15, 112, actualRaster, out _));
        Assert.Equal(reference, actualRaster);
        Evict(result, "_ids");
        using (TimelineValueReadScope.EnterCacheOnly())
        {
            List<DirectMidiNoteValue> cached = [];
            Assert.True(query.TryQueryValuesCached(0, long.MaxValue, 0, 127, cached));
            Assert.Equal(ordered, cached.OrderBy(static n => n.Id));
        }
    }

    [Fact]
    public void NarrowSpatialRequestsPreserveEditorOrderWithHeldReadersTiesLongGatesAndHoles()
    {
        const long start = 160_000, end = start + 256;
        using var fixture = new Fixture(98_304);
        var input = BoundedDirectMidiNoteSource.Capture(fixture.Segment.Notes);
        var oracle = new List<DirectMidiNoteValue>();
        BoundedDirectMidiNoteSource source;
        using (var context = BulkEditPreparationContext.Enter(project: fixture.Project))
        {
            using var changes = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
            for (int i = 0; i < input.NoteCount; i++)
            {
                var note = input.GetNote(i);
                var changed = note with
                {
                    StartTick = i is 40_000 or 40_001 ? start : note.StartTick,
                    Key = i is 40_000 or 40_001 ? 61 : note.Key,
                    LengthTicks = i == 3 ? start : 7,
                    NoteOnOrder = input.NoteCount - i
                };
                changes.Add(new(i, false, note, changed), default);
                oracle.Add(changed);
            }
            changes.Seal();
            using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(changes);
            source = input.Apply(patch, context.Resources, default);
        }

        var ordered = oracle.OrderBy(n => n.Key).ThenBy(n => n.StartTick).ThenBy(n => n.Id).ToArray();
        var expected = ordered.Where(n => n.StartTick < end && n.StartTick + n.LengthTicks > start).ToArray();
        var excluded = expected.Where((_, i) => i % 3 == 0).Select(n => n.Id).ToHashSet();
        Assert.Contains(oracle[3], expected);
        using (var first = source.QueryNotes(start, end).GetEnumerator())
        {
            Assert.True(first.MoveNext());
            Assert.Equal(expected[0], first.Current);
            Assert.Equal(expected, source.QueryNotes(start, end));
            Assert.Equal(expected.Where(n => !excluded.Contains(n.Id)),
                source.QueryNotesExcluding(start, end, 0, 127, excluded));
        }
        Assert.Equal(expected, source.QueryNotes(start, end));
        Assert.Equal(expected.Where(n => !excluded.Contains(n.Id)),
            source.QueryNotesExcluding(start, end, 0, 127, excluded));
        Assert.Equal(expected.Where(n => n.Key == 61), source.QueryNotes(start, end, 61, 61));
        Assert.Equal(ordered, source.QueryNotes(0, long.MaxValue));
        source.PrefetchNotes(start, end, 0, 127, default);
        Evict(source, "_starts");
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.Equal(expected, source.QueryNotes(start, end));
    }

    [Fact]
    public void VelocityHolesUseCachedOrdinalMasksEvenWhenTheIdIndexIsCold()
    {
        using var fixture = new Fixture(70_000);
        var selected = fixture.Original.QueryValues(0, long.MaxValue).Select(static v => v.Id).ToHashSet();
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var edit = ProjectDomainEditCommands.HumanizeDirectMidiNotes(fixture.Segment.Id, selected,
            new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-1, 1), 123))
            .Prepare(fixture.Project);
        edit.Apply(fixture.Project);
        var source = Assert.IsType<BoundedDirectMidiNoteSource>(fixture.Current.Notes.PagedSource);
        Assert.InRange(source.Count, 1, selected.Count - 1); // Genuine unchanged holes, not a full-page replacement.
        Assert.Equal(selected.Count, source.NoteCount);
        const long start = 120_000, end = 122_048;
        var expected = source.QueryNotes(start, end, 52, 76).OrderBy(static v => v.Id).ToArray();
        source.PrefetchNotes(start, end, 52, 76, default);
        Evict(source, "_ids");
        long misses = fixture.Pack.PageCacheMissCount;
        List<DirectMidiNoteValue> actual = [];
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.True(source.TryQueryCachedNotes(start, end, 52, 76, actual));
        Assert.Equal(misses, fixture.Pack.PageCacheMissCount);
        Assert.Equal(expected, actual.OrderBy(static v => v.Id));

        // A selection/exclusion union must retain the known ordinal portion;
        // unknown IDs are checked only in the additional selection set.
        HashSet<MidoraId> excluded = expected.Where(static (_, i) => i % 3 == 0).Select(static v => v.Id).ToHashSet();
        actual.Clear();
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.True(source.TryQueryCachedNotesExcluding(start, end, 52, 76, excluded, actual));
        Assert.Equal(expected.Where(v => !excluded.Contains(v.Id)), actual.OrderBy(static v => v.Id));
        edit.Undo(fixture.Project);
        Assert.Same(fixture.Segment, fixture.Current);
        Assert.Equal(70_000, fixture.Current.Notes.Count);
    }

    [Fact]
    public void ColdOrdinalMaskIsPendingWithoutPartialOutputOrIoAndPrefetchMakesItReady()
    {
        using var fixture = new Fixture(70_000);
        var selected = fixture.Original.QueryValues(0, long.MaxValue).Select(static v => v.Id).ToHashSet();
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var edit = ProjectDomainEditCommands.HumanizeDirectMidiNotes(fixture.Segment.Id, selected,
            new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-1, 1), 321))
            .Prepare(fixture.Project);
        edit.Apply(fixture.Project);
        var source = Assert.IsType<BoundedDirectMidiNoteSource>(fixture.Current.Notes.PagedSource);
        source.PrefetchNotes(0, 280_000, 0, 127, default);
        var expected = source.QueryNotes(0, 280_000).OrderBy(static v => v.Id).ToArray();
        Evict(source, "_ordinals");
        long misses = fixture.Pack.PageCacheMissCount;
        DirectMidiNoteValue sentinel = new(new(9_000_000), 0, 1, 60, 1, 0, 0, 0);
        List<DirectMidiNoteValue> actual = [sentinel];
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.False(source.TryQueryCachedNotes(0, 280_000, 0, 127, actual));
        Assert.Equal([sentinel], actual);
        Assert.Equal(misses, fixture.Pack.PageCacheMissCount);
        source.PrefetchNotes(0, 280_000, 0, 127, default);
        actual.Clear();
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.True(source.TryQueryCachedNotes(0, 280_000, 0, 127, actual));
        Assert.Equal(expected, actual.OrderBy(static v => v.Id));
    }

    [Fact]
    public void QuantizeTombstoneRankSelectAndSelectionMatchEverySurvivorThroughUndoRedo()
    {
        using var fixture = new Fixture(18_000, sameKey: true);
        DirectMidiNoteValue[] original = fixture.Original.QueryValues(0, long.MaxValue).ToArray();
        var selected = original.Select(static v => v.Id).ToHashSet();
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var command = ProjectDomainEditCommands.QuantizeDirectMidiNotes(fixture.Segment.Id, selected,
            new(TimelineQuantizeGrid.FromCustomTicks(16)));
        var edit = command.Prepare(fixture.Project);
        edit.Apply(fixture.Project);
        MidiSegment applied = fixture.Current;
        var source = Assert.IsType<BoundedDirectMidiNoteSource>(applied.Notes.PagedSource);
        DirectMidiNoteValue[] expected = original
            .Select(v => v with { StartTick = (v.StartTick + 7) / 16 * 16 })
            .GroupBy(static v => (v.StartTick, v.Key)).Select(static group => group.First()).ToArray();
        Assert.Equal(expected.Length, source.NoteCount);
        Assert.Equal(expected.Select(static v => v.Id), command.ResultSelectionIds);
        for (int ordinal = 0; ordinal < expected.Length; ordinal++)
        {
            Assert.Equal(expected[ordinal], source.GetNote(ordinal));
            Assert.Equal(ordinal, source.FindNoteIndex(expected[ordinal].Id));
        }
        Assert.Equal(expected, source.QueryNotesByIds(selected).OrderBy(static v => v.Index).Select(static v => v.Value));
        Assert.Equal(expected.OrderBy(static v => v.Id), source.QueryNotes(0, long.MaxValue).OrderBy(static v => v.Id));
        source.PrefetchNotes(0, 80_000, 0, 127, default);
        List<DirectMidiNoteValue> actual = [];
        using (TimelineValueReadScope.EnterCacheOnly())
            Assert.True(source.TryQueryCachedNotes(0, 80_000, 0, 127, actual));
        Assert.Equal(expected.OrderBy(static v => v.Id), actual.OrderBy(static v => v.Id));
        edit.Undo(fixture.Project);
        Assert.Same(fixture.Segment, fixture.Current);
        Assert.Equal(original, fixture.Current.Notes.CreateObjectSource().QueryTickRange(new(0, long.MaxValue)));
        edit.Apply(fixture.Project);
        Assert.Same(applied, fixture.Current);
        Assert.Equal(expected[^1], source.GetNote(expected.Length - 1));
    }

    [Fact]
    public void RankSelectHandlesSparseDeletedRunsAndSharesOldLeafIndexes()
    {
        using var fixture = new Fixture(20_000);
        var original = fixture.Original.QueryValues(0, long.MaxValue).ToArray();
        using var context = BulkEditPreparationContext.Enter(project: fixture.Project);
        var source = BoundedDirectMidiNoteSource.Capture(fixture.Segment.Notes);
        static bool Deleted(int ordinal) => ordinal < 5 || ordinal % 11 == 0 || ordinal >= 19_990;
        using var store = new BoundedEditRecordStore<BoundedDirectNoteDelta>(context.Resources);
        for (int i = 0; i < original.Length; i++)
            if (Deleted(i)) store.Add(new(i, true, original[i], original[i]), default);
        store.Seal();
        using var patch = new BoundedImmutableValueSource<BoundedDirectNoteDelta>(store);
        var result = source.Apply(patch, context.Resources, default);
        var expected = original.Where(static (_, ordinal) => !Deleted(ordinal)).ToArray();
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], result.GetNote(i));
            Assert.Equal(i, result.FindNoteIndex(expected[i].Id));
        }
        foreach (var value in original.Where(static (_, ordinal) => Deleted(ordinal))) Assert.Equal(-1, result.FindNoteIndex(value.Id));
        Assert.Equal(original[0], source.GetNote(0));
        Assert.Equal(original[^1], source.GetNote(original.Length - 1));
        Assert.True(context.Resources.PeakResidentBytes <= context.Resources.Budget.MaximumResidentBytes);
        Assert.True(context.Resources.PeakWorkingBytes <= context.Resources.Budget.MaximumWorkingBytes);
    }

    [Theory]
    [InlineData(0)] // one complete deleted leaf
    [InlineData(1)] // three contiguous deleted leaves have the same survivor position
    [InlineData(2)] // deletion through the final physical ordinal
    [InlineData(3)] // no survivors
    [InlineData(4)] // deletions followed by appended physical ordinals
    public void RankSelectHandlesDeletedLeafBoundariesAndAppend(int pattern)
    {
        using var context = BulkEditPreparationContext.Enter();
        using var resources = context.Resources.BeginResourceLease();
        const int count = 16_384;
        bool Deleted(int ordinal) => pattern switch
        {
            0 => ordinal >= 4096 && ordinal < 8192,
            1 => ordinal >= 4096,
            2 => ordinal >= count - 17,
            3 => true,
            _ => ordinal < 8192 || ordinal >= count - 17 && ordinal < count
        };
        int extent = pattern == 4 ? count + 32 : count;
        var empty = BoundedDirectMidiIndex<RankValue>.Empty(
            Comparer<RankValue>.Create(static (a, b) => a.Ordinal.CompareTo(b.Ordinal)),
            static v => (v.Ordinal, v.Ordinal + 1L, 0), static _ => 0,
            static v => v.Deleted, ordinal: static v => v.Ordinal);
        var index = empty.ApplyPatch(Enumerable.Range(0, extent).Select(i => new RankValue(i, Deleted(i))),
            context.Resources, default);
        int[] survivors = Enumerable.Range(0, extent).Where(i => !Deleted(i)).ToArray();
        Assert.Equal(extent - survivors.Length, index.DeletedCount);
        for (int i = 0; i < survivors.Length; i++)
        {
            Assert.Equal(survivors[i], index.SelectUndeletedOrdinal(i));
            Assert.Equal(survivors[i] - i, index.CountDeletedBefore(new(survivors[i], false)));
        }
        Assert.Equal(index.DeletedCount, index.CountDeletedBefore(new(extent, false)));

        // Restore one tombstone without mutating its previous index. Untouched
        // leaves (and their compact deletion pages) remain reference-shared.
        int restore = Enumerable.Range(0, count).First(Deleted);
        var restored = index.ApplyPatch([new(restore, false)], context.Resources, default);
        Assert.Equal(index.DeletedCount - 1, restored.DeletedCount);
        Assert.Contains(index.Leaves, old => restored.Leaves.Any(current => ReferenceEquals(old, current)));
        var restoredSurvivors = survivors.Append(restore).Order().ToArray();
        for (int i = 0; i < restoredSurvivors.Length; i++)
            Assert.Equal(restoredSurvivors[i], restored.SelectUndeletedOrdinal(i));
        Assert.Equal(extent - survivors.Length, index.DeletedCount);
        using var publication = resources.Complete();
        Assert.Equal(0, context.Resources.WorkingBytes);
    }

    [Fact]
    public void IndexDirectoriesAreAccountedTogetherUntilPublication()
    {
        using var context = BulkEditPreparationContext.Enter();
        using var resources = context.Resources.BeginResourceLease();
        var empty = BoundedDirectMidiIndex<RankValue>.Empty(
            Comparer<RankValue>.Create(static (a, b) => a.Ordinal.CompareTo(b.Ordinal)),
            static v => (v.Ordinal, v.Ordinal + 1L, 0), static _ => 0,
            static v => v.Deleted, ordinal: static v => v.Ordinal);
        var first = empty.ApplyPatch(Enumerable.Range(0, 12_288).Select(i => new RankValue(i, true)),
            context.Resources, default);
        long oneDirectory = context.Resources.WorkingBytes;
        Assert.True(oneDirectory >= 128 + (first.Leaves.Count + 1) * 8 + first.Leaves.Count * 8);
        var second = first.ApplyPatch([new(0, false)], context.Resources, default);
        Assert.True(context.Resources.WorkingBytes > oneDirectory);
        using var publication = resources.Complete();
        Assert.Equal(0, context.Resources.WorkingBytes);
        Assert.Equal(12_287, second.DeletedCount);
    }

    [Fact]
    public void OversizedIndexDirectoryFailsBeforeReplacingTheOldRoot()
    {
        var budget = new BoundedEditResources(new PagedEditResourceBudget(
            maximumWorkingBytes: 4096, maximumResidentBytes: 0, pageRecordCount: 64));
        using var context = BulkEditPreparationContext.Enter(resources: budget);
        using (var resources = budget.BeginResourceLease())
        {
            var empty = BoundedDirectMidiIndex<RankValue>.Empty(
                Comparer<RankValue>.Create(static (a, b) => a.Ordinal.CompareTo(b.Ordinal)),
                static v => (v.Ordinal, v.Ordinal + 1L, 0), static _ => 0,
                static v => v.Deleted, ordinal: static v => v.Ordinal);
            Assert.Throws<InvalidOperationException>(() => empty.ApplyPatch(
                Enumerable.Range(0, 16_384).Select(i => new RankValue(i, true)), budget, default));
            Assert.Equal(0, empty.Count);
            Assert.True(budget.PeakWorkingBytes <= budget.Budget.MaximumWorkingBytes);
        }
        Assert.Equal(0, budget.WorkingBytes);
        Assert.Equal(0, budget.SpillBytes);
    }

    private readonly record struct RankValue(int Ordinal, bool Deleted);

    private static void Evict(BoundedDirectMidiNoteSource source, string field)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object index = source.GetType().GetField(field, flags)!.GetValue(source)!;
        var leaves = (System.Collections.IEnumerable)index.GetType().GetProperty("Leaves", flags)!.GetValue(index)!;
        foreach (object leaf in leaves)
        {
            object values = leaf.GetType().GetProperty("Source", flags)!.GetValue(leaf)!;
            long identity = (long)values.GetType().GetField("_cacheIdentity", flags)!.GetValue(values)!;
            BoundedEditPageCache.Remove(identity);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(AppContext.BaseDirectory, ".tmp", "DirectQueryRegression", Guid.NewGuid().ToString("N"));
        public MidoraProject Project { get; } = new(480);
        public PureMidiTrack Track { get; }
        public MidiSegment Segment { get; }
        public MidiSegment Current => Track.Segments[0];
        public PureMidiContentPack Pack { get; }
        public DirectMidiNoteQuerySnapshot Original { get; }
        public Fixture(int count, bool sameKey = false, Func<int, DirectMidiNoteValue, DirectMidiNoteValue>? transform = null)
        {
            Directory.CreateDirectory(_directory);
            var root = new MidiChannelRoot(Project) { Name = "Root" };
            Track = new(Project) { Name = "Notes", MidiChannelRootId = root.Id };
            Segment = new(Project) { LengthTicks = count * 4L + 100 };
            Track.Segments.Add(Segment); Project.MidiChannelRoots.Add(root); Project.PureMidiTracks.Add(Track);
            Project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, Track.Id));
            using var writer = new PureMidiContentPackWriter(Path.Combine(_directory, "source.mpk"));
            for (int i = 0; i < count; i++)
            {
                DirectMidiNoteValue value = new(Project.AllocateStableId(), i * 4L, 2,
                    sameKey ? 60 : i % 128, 100, 23, i * 2L, i * 2L + 1);
                writer.AddNote(Segment.Id, transform?.Invoke(i, value) ?? value);
            }
            Pack = writer.Complete();
            Segment.AttachPagedContent(Pack.GetSegmentSource(Segment.Id));
            Original = Segment.Notes.CreateQuerySnapshot();
        }
        public void Dispose() { Project.Dispose(); Pack.Dispose(); Directory.Delete(_directory, recursive: true); }
    }
}
