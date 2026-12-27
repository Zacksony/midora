using Midora.Domain;
using Midora.Midi;

namespace Midora.Application.Tests;

public sealed class MidiOverlayEndpointWindowTests
{
    [Fact]
    public void DraftEndpointsRetainTheirOriginalRulesWhenPublishingTheOverlayIndex()
    {
        using var project = new MidoraProject(960);
        var notes = new DirectMidiNoteCollection(project);
        notes.Add(new(project) { StartTick = 2, LengthTicks = 0 });
        notes.Add(new(project) { StartTick = 3, LengthTicks = -1 });
        notes.Add(new(project) { StartTick = 5, LengthTicks = 1, Key = 128 });
        var starts = notes.QueryStartValues(0, 9).ToArray();
        var ends = notes.QueryEndValues(0, 9).ToArray();
        Assert.Equal(3, starts.Length);
        Assert.Equal(5, Assert.Single(ends).StartTick);
        var snapshot = notes.CreateQuerySnapshot();
        Assert.Equal(starts, notes.QueryStartValues(0, 9));
        Assert.Equal(ends, notes.QueryEndValues(0, 9));
        Assert.Equal(starts.Take(2), snapshot.QueryEndpointValues(0, 9, true));
        Assert.Equal(starts.Take(2), snapshot.QueryEndpointValues(3, 5, false));
    }

    [Fact]
    public void SortedNarrowEndpointsMatchLinearOracleAfterEditingAndExclusion()
    {
        using var project = new MidoraProject(960);
        var notes = new DirectMidiNoteCollection(project);
        Random random = new(8053);
        for (int i = 0; i < 8000; i++)
        {
            notes.Add(new(project)
            {
                StartTick = i % 29 == 0 ? 0 : random.Next(3000),
                LengthTicks = i % 29 == 0 ? 2500 : random.Next(1, 600),
                Key = i % 128, NoteOnVelocity = 64, NoteOffVelocity = 50,
                NoteOnOrder = i % 7, NoteOffOrder = i % 5
            });
        }
        notes.Add(new(project) { StartTick = long.MaxValue - 3, LengthTicks = 2 });
        notes.Add(new(project) { StartTick = long.MaxValue - 1, LengthTicks = 1 });
        for (int pass = 0; pass < 2; pass++)
        {
            var expected = notes.EnumerateValues().ToArray();
            var frozen = notes.CreateQuerySnapshot();
            var excluded = expected.Where((_, i) => i % 5 == 4).Select(v => v.Id).ToHashSet();
            foreach (long from in new long[] { 0, 1, 210, 643, 755, 2499, 2500, 2501, 2999, 3500, long.MaxValue - 3 })
            foreach (int width in new[] { 1, 2, 36, 4000 })
            foreach (bool on in new[] { false, true })
            {
                long until = from + Math.Min(long.MaxValue - from, width);
                long Tick(DirectMidiNoteValue value) => on ? value.StartTick : checked(value.StartTick + value.LengthTicks);
                var selected = expected.Where(v => Tick(v) >= from && Tick(v) < until)
                    .OrderBy(Tick).ThenBy(v => on ? v.NoteOnOrder : v.NoteOffOrder).ThenBy(v => v.Id).ToArray();
                Assert.Equal(selected, frozen.QueryEndpointValues(from, until, on));
                Assert.Equal(selected.Where(v => !excluded.Contains(v.Id)),
                    frozen.QueryEndpointValues(from, until, on, excluded));
                Assert.Equal(selected, on ? notes.QueryStartValues(from, until) : notes.QueryEndValues(from, until));
            }
            notes.RemoveAt(6);
            notes[8].StartTick = 100;
            notes[8].LengthTicks = 2400;
        }
    }

    [Fact]
    public void EmptyEndpointWindowsAfterLongEditedHistoryDoNotMaterializeThatHistory()
    {
        using var project = new MidoraProject(960);
        var notes = new DirectMidiNoteCollection(project);
        for (int i = 0; i < 20000; i++)
            notes.Add(new(project) { StartTick = i, LengthTicks = 5 });
        var frozen = notes.CreateQuerySnapshot();
        Assert.Single(frozen.QueryEndValues(20004, 20005));
        static long Measure(DirectMidiNoteQuerySnapshot source)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
                if (source.QueryEndValues(20005 + i, 20006 + i).Any())
                    throw new InvalidOperationException("An earlier release leaked into an empty window.");
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Measure(frozen);
        long bytes = Measure(frozen);
        Assert.True(bytes < 128 * 1024, $"Allocated {bytes} B for 64 empty endpoint windows.");
    }
}
