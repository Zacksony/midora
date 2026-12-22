using System.Diagnostics;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;
using Cc = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Desktop.Tests;

public sealed partial class TimelineObjectListTests
{
    private static ListIntervals<int> Seven(string s) => ListIntervals<int>.Parse(s, "value", 0, 127)!;
    private static ListIntervals<long> Times(string s) => ListIntervals<long>.Parse(s, "tick", 0, long.MaxValue)!;
    private static ListIntervals<double> Values(string s) => ListIntervals<double>.Parse(s, "value", double.MinValue, double.MaxValue)!;

    [Theory]
    [InlineData("0.2")]
    [InlineData("..")]
    [InlineData("1,")]
    [InlineData("-1")]
    [InlineData("3..2")]
    [InlineData("0..128")]
    [InlineData(",5")]
    [InlineData("4..8..9")]
    public void InvalidTermsRejectTheWholeFilter(string term) =>
        Assert.Throws<FormatException>(() => Seven(term));

    [Fact]
    public void RangesAreInclusiveStartOnlyAndDoNotReduceLargeTicksToDoubles()
    {
        Assert.Null(ListIntervals<int>.Parse("   ", "x", 0, 127));
        Assert.Throws<FormatException>(() => Values("NaN"));
        Assert.Throws<FormatException>(() => Values("1e309"));
        Assert.Throws<FormatException>(() => Seven(string.Join(',', Enumerable.Repeat("1", 129))));
        var filter = new ObjectListFilter { Types = [ObjectListType.Note, ObjectListType.Bend],
            Tick = Times("9007199254740993,9223372036854775806.."), Key = Seven("60, 64..67"),
            Velocity = Seven("..100"), Gate = Times("24..48"), NoteOff = Seven("13") };
        var note = new TimelineObjectListRow(new(1), TimelineItemKind.DirectMidiNote, 9007199254740993, 24, 60, 100,
            NoteOffVelocity: 13);
        Assert.True(filter.Matches(note));
        Assert.True(filter.Matches(note with { Key = 67, LengthTicks = 48, Tick = long.MaxValue - 1 }));
        Assert.False(filter.Matches(note with { Key = 61 }));
        Assert.False(filter.Matches(note with { Tick = note.Tick - 1 }));
        Assert.False(filter.Matches(note with { Velocity = 101 }));
        Assert.False(filter.Matches(note with { NoteOffVelocity = 12 }));
        Assert.False(filter.Matches(note with { Kind = TimelineItemKind.TemplateNote }));
        Assert.False(filter.Matches(note with { Kind = TimelineItemKind.LogicalNote }));
    }

    [Theory]
    [InlineData(0, "-8192")]
    [InlineData(8191, "-1")]
    [InlineData(8192, "0")]
    [InlineData(16383, "8191")]
    public async Task BendListLabelAndFilterUseTheSameSignedScale(int raw, string display)
    {
        using MidoraProject project = new(192);
        MidiSegment segment = new(project);
        segment.ChannelEvents.Add(new(project) { Kind = Cc.PitchBend, Data1 = raw & 127, Data2 = raw >> 7 });
        using var source = TimelineObjectListSource.CreateMidi(project, segment);
        source.ApplyFilter(new() { Value = Values(display) });
        var item = Assert.Single(await source.View.ReadRowsAsync(0, 1));
        Assert.Equal(raw, item.Value);
        Assert.Equal(display, TimelineObjectListSource.GetValueLabel(item));
        Assert.Equal(display, TimelineObjectListSource.GetValueLabel(new(new(1), TimelineItemKind.TemplateEvent,
            0, Value: raw - 8192, TemplateKind: TemplateEventKind.PitchBend)));
    }

    [Fact]
    public async Task TypedFilterFollowsDisplayDomainsAndRequiresRealFields()
    {
        using MidoraProject project = new(192);
        MidiSegment segment = new(project);
        segment.ChannelEvents.Add(new(project) { Kind = Cc.ControlChange, Data1 = 74, Data2 = 64 });
        segment.ChannelEvents.Add(new(project) { Kind = Cc.ControlChange, Data1 = 11, Data2 = 64 });
        segment.ChannelEvents.Add(new(project) { Kind = Cc.PitchBend, Data1 = 0, Data2 = 64 });
        segment.ChannelEvents.Add(new(project) { Kind = Cc.ProgramChange, Data1 = 0 });
        segment.ChannelEvents.Add(new(project) { Kind = Cc.PolyphonicKeyPressure, Data1 = 74, Data2 = 0 });
        segment.OpaqueEvents.Add(new(project) { Kind = OpaqueMidiEventKind.Meta, MetaType = 1, Payload = [0x42] });
        using var source = TimelineObjectListSource.CreateMidi(project, segment);
        var rows = await source.ReadRowsAsync(0, 6);
        var filter = new ObjectListFilter { Types = [ObjectListType.Controller, ObjectListType.Bend], Value = Values("0") };
        Assert.Equal(2, rows.Count(row => filter.Matches(row)));
        var cc = filter with { Controller = Seven("11,74") };
        Assert.Equal(74, Assert.Single(rows, row => cc.Matches(row)).Number);
        Assert.Equal(0, rows.Single(r => r.DirectKind == Cc.PitchBend).DisplayValue);
        Assert.Single(rows, r => (new ObjectListFilter { Key = Seven("74") }).Matches(r));
        Assert.Single(rows, r => (new ObjectListFilter { Program = Seven("0") }).Matches(r));
        Assert.Single(rows, r => (new ObjectListFilter { Types = [ObjectListType.Meta] }).Matches(r));
        var parameter = new TimelineObjectListRow(new(1), TimelineItemKind.LogicalParameterPoint, 3,
            ParameterId: new(42), IsEnum: true, Value: -1);
        var choice = new ObjectListFilter { Parameters = [new(42)], EnumValues = [(new(42), -1)] };
        Assert.True(choice.Matches(parameter));
        Assert.False(choice.Matches(parameter with { ParameterId = new(45) }));
        Assert.False((new ObjectListFilter { Value = Values("-1..1") }).Matches(parameter));
        Assert.True((new ObjectListFilter { Value = Values("-1..1") }).Matches(parameter with { IsEnum = false, Value = -0.5 }));
    }

    [Fact]
    public async Task FilterMatchesReferenceSortThroughSparseAndDensePagesAndLocatesByIdentity()
    {
        const int count = 17_035;
        using MidoraProject project = new(192);
        using var source = new TimelineObjectListSource(project, new SyntheticSource(count, i => (i * 17 % 241)));
        var all = new List<TimelineObjectListRow>(count);
        for (int i = 0; i < count; i += 4031) all.AddRange(await source.ReadRowsAsync(i, Math.Min(4031, count - i)));
        foreach (var spec in new[] { "60", "2..118, 122", "0..127" })
        {
            var predicate = new ObjectListFilter { Types = [ObjectListType.Note], Key = Seven(spec), Tick = Times("..15, 42..226") };
            source.ApplyFilter(predicate);
            var view = source.View;
            var expected = all.Where(row => predicate.Matches(row)).ToArray();
            await view.PrepareAsync(default);
            Assert.Equal(expected.Length, view.Count);
            for (int i = 0; i < expected.Length; i += 253)
            {
                int take = Math.Min(expected.Length - i, 253);
                Assert.Equal(expected[i..(i + take)], await view.ReadRowsAsync(i, take));
                Assert.Equal(expected.Skip(i).Take(take).Select(x => x.Id).OrderBy(id => id.Value),
                    (await view.ReadSelectionAsync(i, i + take - 1)).OrderBy(id => id.Value));
            }
            var visible = expected[^1].Id;
            var hidden = all.First(r => !predicate.Matches(r)).Id;
            var ids = CompressedMidoraIdSet.Create([visible, hidden]);
            var selected = await view.IntersectAsync(ids);
            Assert.Equal(visible, Assert.Single(selected));
            Assert.Equal(1, view.CountHidden(ids, default));
            Assert.Equal(new TimelineObjectListSource.Location(expected.Length - 1, visible),
                await view.LocateAsync(visible, ids));
            Assert.Equal(new TimelineObjectListSource.Location(-1, hidden, true), await view.LocateAsync(hidden, ids));
            var fallback = await view.LocateAsync(null, ids);
            Assert.Equal(hidden, fallback.Id);
            Assert.True(fallback.Filtered);
            Assert.Equal(fallback, await view.LocateAsync(new(99999), ids));
            Assert.Equal(TimelineObjectListSource.Location.Missing,
                await view.LocateAsync(null, CompressedMidoraIdSet.Create([new(99999)])));
        }
        var previous = source.View;
        source.ApplyFilter(new() { Tick = Times("99999") });
        await source.View.PrepareAsync(default);
        Assert.False(previous.Current);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => previous.ReadRowsAsync(0, 1));
        Assert.Empty(await source.View.ReadRowsAsync(0, 0));
        Assert.Equal(0, source.View.Count);
        source.ApplyFilter(null);
        Assert.Equal(count, source.View.Count);
        Assert.Equal(0, source.View.IndexBytes);
    }

    [Fact]
    public async Task FilteringMillionRowsSupportsDeepSeekSelectionAndCancellationWithBoundedIndex()
    {
        const int count = 1_000_000;
        using MidoraProject project = new(192);
        var input = new SyntheticSource(count, i => count - i);
        using var source = new TimelineObjectListSource(project, input);
        Assert.False(source.IsActivated);
        var watch = Stopwatch.StartNew();
        _ = await source.ReadRowsAsync(0, 32);
        double first = watch.Elapsed.TotalMilliseconds;
        await source.PrepareAsync();
        double sorted = watch.Elapsed.TotalMilliseconds;
        for (int i = 0; i < 8; i++)
        {
            source.ApplyFilter(new() { Tick = Times(i.ToString()) });
            var abandoned = source.View.PrepareAsync(default);
            source.ApplyFilter(null);
            try { await abandoned; } catch (OperationCanceledException) { }
        }
        double start = watch.Elapsed.TotalMilliseconds;
        source.ApplyFilter(new() { Tick = Times("250001..750000") });
        var view = source.View;
        await view.PrepareAsync(default);
        double ready = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(500_000, view.Count);
        Assert.InRange(view.IndexBytes, 125_000, 134_000);
        watch.Restart();
        Assert.Equal(500_001, (await view.ReadRowsAsync(250000, 40))[0].Tick);
        Assert.Equal(750000, (await view.ReadRowsAsync(499960, 40))[^1].Tick);
        double pages = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var ids = CompressedMidoraIdSet.Create(await view.ReadSelectionAsync(0, 499999));
        Assert.Equal(500000, ids.Count);
        double select = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        Assert.Equal(249999, (await view.LocateAsync(new(500001), ids)).Index);
        double locate = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(0, source.RetainedScalarBytes);
        output.WriteLine($"Filtered million first_ms={first:F2}, sorted_ms={sorted:F2}, cancelled_eight_ms={start - sorted:F2}, filter_ms={ready - start:F2}, total_cold_ms={ready:F2}, two_deep_pages_ms={pages:F2}, select_ms={select:F2}, locate_ms={locate:F2}, filter_bytes={view.IndexBytes}, spill_bytes={source.DirectorySpillBytes}");
        source.Dispose();
        Assert.False(view.Current);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => view.ReadRowsAsync(0, 5));
    }
}
