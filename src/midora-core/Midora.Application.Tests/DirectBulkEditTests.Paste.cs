using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectBulkEditTests
{
    [Fact]
    public void AppendUsesTheFormalTargetNotTheRawDataBytesAndRespectsTheLastTickBoundary()
    {
        using var f = new Fixture();
        long last = long.MaxValue - 1;
        var owner = f.Current.Id;
        DirectMidiEventClipboardSnapshot[] data =
        [
            new(0, Kind.ControlChange, 7, 10, 0),
            new(0, Kind.ControlChange, 11, 20, 1),
            new(0, Kind.PolyphonicKeyPressure, 7, 30, 2),
            new(0, Kind.PolyphonicKeyPressure, 8, 40, 3),
            new(0, Kind.PitchBend, 7, 50, 4),
            new(0, Kind.ChannelPressure, 60, 0, 5),
            new(0, Kind.ProgramChange, 70, 0, 6),
            new(0, Kind.PitchBend, 5, 80, 1),
            new(0, Kind.ChannelPressure, 90, 0, 0),
            new(0, Kind.ProgramChange, 100, 0, 1)
        ];
        long first = f.Project.NextStableId;
        f.Document.Execute(PasteDirectMidiEventClipboard(data, owner, last));
        var live = f.Current;
        Assert.Equal(new[] { 0, 1, 2, 3, 7, 8, 9 }.Select(i => new MidoraId(first + i)), f.Ids(true));
        var history = f.Document.History.Count;
        var next = f.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() =>
            f.Document.PrepareEdit(PasteDirectMidiEventClipboard(data, owner, long.MaxValue)));
        Assert.Same(live, f.Current);
        Assert.Equal(history, f.Document.History.Count);
        Assert.Equal(next, f.Project.NextStableId);
    }

    [Fact]
    public void RepeatedEventPasteAcrossPagedAndEditedRootsPreservesOtherLanesAndTombstones()
    {
        using var files = new TestPack();
        using var f = new Fixture();
        var owner = f.Current.Id;
        const int n = 4101;
        using var writer = new PureMidiContentPackWriter(files.Path);
        for (int i = 0; i < n; ++i)
        {
            writer.AddChannelEvent(owner, new(f.Project.AllocateStableId(), i, Kind.ControlChange, 11, 3, 3L * i));
            writer.AddChannelEvent(owner, new(f.Project.AllocateStableId(), i, Kind.ControlChange, 11, 5, 3L * i + 1));
            writer.AddChannelEvent(owner, new(f.Project.AllocateStableId(), i, Kind.ControlChange, 7, 7, 3L * i + 2));
        }
        var pack = writer.Complete();
        f.Project.RegisterRuntimeResource(pack);
        f.Current.AttachPagedContent(pack.GetSegmentSource(owner));
        using var ctx = BulkEditPreparationContext.Enter(project: f.Project,
            resources: new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        // A batch straddles original rows and a previous append. Repetition
        // keeps hitting the same keys despite physical deletion gaps.
        foreach (int step in new[] { 2, 1, 1 })
        {
            var data = Enumerable.Range(0, n).Where(i => i % step == 0)
                .Select(i => new DirectMidiEventClipboardSnapshot(i, Kind.ControlChange, 11, i % 128, n - i)).Reverse().ToArray();
            long first = f.Project.NextStableId;
            CheckReceipt(f, true, PasteDirectMidiEventClipboard(data, owner, 0));
            Assert.Equal(3 * n - data.Length, f.Current.ChannelEvents.Count);
            var values = f.Current.ChannelEvents.CreateObjectSource();
            for (int i = 0; i < data.Length; i++)
            {
                var value = values.GetByOrdinal(values.Count - data.Length + i);
                Assert.Equal(first + i, value.Id.Value);
                Assert.Equal(data[i].Tick, value.Tick);
                Assert.Equal(data[i].Data2, value.Data2);
            }
            Assert.Equal(n, f.Current.ChannelEvents.Count(v => v.Data1 == 7));
        }
    }

    [Fact]
    public void AppendChecksTheCombinedCandidateLimitBeforePublishing()
    {
        using var f = new Fixture();
        var before = f.Current;
        for (int i = 0; i < 200; i++) f.Add(true, i, i);
        long first = f.Project.NextStableId;
        var data = Enumerable.Range(0, 200)
            .Select(i => new DirectMidiEventClipboardSnapshot(i, Kind.ControlChange, 11, 42, i)).ToArray();
        var resources = new BoundedEditResources(new PagedEditResourceBudget(
            maximumRecordCount: 399, maximumResidentBytes: 0, pageRecordCount: 64));
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var error = Assert.Throws<InvalidOperationException>(() => f.Document.PrepareEdit(
            PasteDirectMidiEventClipboard(data, before.Id, 0)));
        Assert.Contains("candidate-record limit", error.Message);
        Assert.Same(before, f.Current);
        Assert.Equal(first, f.Project.NextStableId);
        Assert.Empty(f.Document.History);
        Assert.Equal(0, resources.SpillBytes + resources.WorkingBytes + resources.ResidentBytes);
    }

    [Fact]
    public void AppendInvalidatesOnlyOverwrittenInstrumentBindingsAndKeepsPreservedRawNotes()
    {
        using var f = new Fixture();
        var owner = f.Current.Id;
        f.Document.Execute(SetMidiInstrumentChange(owner, 10, new(1, 2, 3)));
        f.Document.Execute(SetMidiInstrumentChange(owner, 20, new(4, 5, 6)));
        var before = f.Current;
        Assert.Equal(2, before.InstrumentChanges.Count);
        var remaining = before.InstrumentChanges.Values.Single(g =>
            InstrumentChangeResolver.TryRead(before, g, out var item) && item.Tick == 20);
        var input = new DirectMidiEventClipboardSnapshot[]
        {
            new(10, Kind.ControlChange, 0, 10, 1),
            new(10, Kind.NoteOn, 60, 44, 2),
            new(10, Kind.NoteOn, 60, 45, 3),
            new(10, Kind.ControlChange, 0, 11, 4)
        };
        using var ready = f.Document.PrepareEdit(PasteDirectMidiEventClipboard(input, owner, 0, preserveRawNotes: true));
        Assert.Equal(3, ready.PreparedSelection!.ResultSelectionIds.Count);
        f.Document.ExecutePrepared(ready);
        Assert.Equal(remaining.Id, Assert.Single(f.Current.InstrumentChanges.Values).Id);
        Assert.True(InstrumentChangeResolver.TryRead(f.Current, remaining, out _));
        Assert.Equal(2, f.Current.ChannelEvents.Count(e => e.Kind == Kind.NoteOn));
        Assert.Equal(11, f.Current.ChannelEvents.Single(e =>
            e.Kind == Kind.ControlChange && e.Tick == 10 && e.Data1 == 0).Data2);
        f.Document.Undo();
        Assert.Same(before, f.Current);
        Assert.Equal(2, before.InstrumentChanges.Count);
        f.Document.Redo();
        Assert.Equal(remaining.Id, Assert.Single(f.Current.InstrumentChanges.Values).Id);
    }

    private sealed class TestPack : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory,
            $".tmp/direct-event-{Guid.NewGuid():N}.mpk");
        internal TestPack() => Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        public void Dispose() => File.Delete(Path);
    }
}
