using Midora.Compiler;
using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RawChordRetainsOriginalOffPriorityWhenDraggedAndRaised(bool paged, bool duplicate)
    {
        using var f = new Song();
        Pad(f, paged);
        var a = f.Event(768, Kind.NoteOn, 64, 41, 10);
        var b = f.Event(768, Kind.NoteOn, 65, 41, 0);
        f.Execute(AdjustDirectMidiEventPointValues(f.Segment.Id, [b, a], 96, 10, duplicate));
        Assert.Equal(duplicate ? 2 : 0, f.Segment.ChannelEvents.Count(p => p.Tick == 768));
        var moved = f.Segment.ChannelEvents.Where(e => e.Tick == 864).OrderBy(e => e.Order).ToArray();
        Assert.Equal([65, 64], moved.Select(e => e.Data1));
        Assert.True(moved[0].Order < moved[1].Order);
        Assert.Equal([10, 20], moved.Select(e => e.Data2));
        f.Check(duplicate
            ? ["768:64=0.0/0", "864:65=0.0/0", "864:64=0.0/0"]
            : ["864:65=0.0/0", "864:64=0.0/0"]);
        f.Document.Undo();
        f.Check("768:64=0.0/0");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RawNoteVelocityCrossingZeroDoesNotMoveItsExistingSlot(bool paged, bool wasOff)
    {
        using var f = new Song();
        Pad(f, paged);
        // The CC has the smaller ID. A zero-velocity raw NoteOn normally
        // wins a tie against it. A property change must preserve that
        // *original* order even if the tie would now break the other way.
        var cc = f.Event(768, Kind.ControlChange, 64, 41, 127);
        var raw = f.Event(768, Kind.NoteOn, 65, 41, wasOff ? 0 : 82);
        var expected = wasOff ? new[] { raw, cc } : [cc, raw];
        Check();
        f.Execute(SetDirectMidiEventValues(f.Segment.Id, [raw], data2: wasOff ? 82 : 0));
        Check();
        Assert.Equal(wasOff ? 82 : 0, f.Segment.ChannelEvents.Single(x => x.Id == raw).Data2);
        f.Document.Undo();
        Assert.All(f.Segment.ChannelEvents.Where(x => x.Tick == 768), e => Assert.Equal(41, e.Order));
        Check();
        f.Document.Redo();
        Check();

        void Check()
        {
            using var compiler = new MidoraCompiler();
            var full = compiler.CompileFull(f.Project);
            var events = full.QueryEventPages(768, 769).SelectMany(page => page.Items)
                .Where(e => e.Source.SourceEventId == raw || e.Source.SourceEventId == cc);
            Assert.Equal(expected, events.Select(e => e.Source.SourceEventId));
            Song.AssertCanonical(full, f.Compiler.LastAttempt);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EqualOrderRawPairsStayInSourceOrderAcrossSpilledPages(bool duplicate)
    {
        using var f = new Song();
        const int pairs = 2049;
        var ids = new List<MidoraId>();
        for (int i = 0; i < pairs; ++i)
        {
            ids.Add(f.Event(i, Kind.NoteOn, 70, 9, 15));
            ids.Add(f.Event(i, Kind.NoteOn, 71, 9, 0));
        }
        ids.Reverse();
        using var scope = BulkEditPreparationContext.Enter(resources:
            new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        f.Execute(AdjustDirectMidiEventPoints(f.Segment.Id, ids, 128, 0, 1, duplicate));
        Assert.True(scope.Resources.PeakSpillBytes > 0);
        Verify();
        f.Document.Undo();
        Assert.Equal(pairs * 2, f.Segment.ChannelEvents.Count);
        Assert.All(f.Segment.ChannelEvents, e => Assert.Equal(9, e.Order));
        f.Document.Redo();
        Verify();

        void Verify()
        {
            // The duplicate range intentionally overwrites most of the
            // old range. Displaced rows must not consume origin records.
            var values = f.Segment.ChannelEvents.Where(e => e.Tick >= 128)
                .OrderBy(e => e.Tick).ThenBy(e => e.Order).ToArray();
            Assert.Equal(pairs * 2, values.Length);
            for (int i = 0; i < pairs; ++i)
            {
                var first = values[2 * i];
                var next = values[2 * i + 1];
                Assert.Equal((128L + i, 71, 1), (first.Tick, first.Data1, first.Data2));
                Assert.Equal((128L + i, 70, 16), (next.Tick, next.Data1, next.Data2));
                Assert.True(first.Order < next.Order);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RawVelocityRetainsSafeTieWithSmallerIdAndNoOtherChanges(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        f.Event(768, Kind.NoteOn, 63, 41, 0);
        f.Event(768, Kind.ControlChange, 1, 41, 1);
        f.Draw(768, Kind.NoteOn, 63, 8);
        Assert.All(f.Segment.ChannelEvents.Where(p => p.Tick == 768), p => Assert.Equal(41, p.Order));
        f.Check("768:63=0.0/0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewRawCommandsAreAppendedAndOldParameterBytesAreNotSeparated(bool paged)
    {
        using var f = new Song();
        Pad(f, paged);
        // Neither an unfinished NRPN crossing ticks nor two parameter
        // selectors within one tick grant the editor permission to repair it.
        f.Event(767, Kind.ControlChange, 99, 60, 3);
        f.Event(768, Kind.ControlChange, 98, 3, 7);
        f.Event(768, Kind.ControlChange, 6, 4, 97);
        f.Event(768, Kind.ControlChange, 38, 5, 21);
        f.Event(768, Kind.ControlChange, 101, 6, 127);
        f.Event(768, Kind.ControlChange, 100, 7, 127);
        f.Note(768, 60, 8);
        f.Event(769, Kind.ControlChange, 96, 61, 0);
        var segment = f.Segment.Id;
        f.Draw(768, Kind.ProgramChange, 12);
        Assert.Equal(["cc98", "cc6", "cc38", "cc101", "cc100", "pc12", "on60"], Sequence(f.Segment));
        f.Check("768:60=0.0/12");

        foreach (int cc in new[] { 123, 120, 97, 96, 99, 127, 121 })
            f.Execute(CreateDirectMidiChannelEvent(segment, 768, Kind.ControlChange, cc));
        f.Execute(CreateDirectMidiChannelEvent(segment, 768, Kind.PolyphonicKeyPressure, 60, 56));
        f.Execute(CreateDirectMidiChannelEvent(segment, 768, Kind.NoteOn, 64, 0));
        f.Execute(CreateDirectMidiChannelEvent(segment, 768, Kind.NoteOff, 65, 5));
        Assert.Equal(["cc98", "cc6", "cc38", "cc101", "cc100", "pc12", "on60",
            "cc123", "cc120", "cc97", "cc96", "cc99", "cc127", "cc121",
            "PolyphonicKeyPressure", "NoteOn", "NoteOff"], Sequence(f.Segment));
        Assert.Equal(["cc99"], Sequence(f.Segment, 767));
        Assert.Equal(["cc96"], Sequence(f.Segment, 769));
        for (int i = 0; i < 11; i++) f.Document.Undo();
        Assert.Equal(["cc98", "cc6", "cc38", "cc101", "cc100", "on60"], Sequence(f.Segment));
        f.Check("768:60=0.0/0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpaqueArrivalKeepsBytesAndSourceOrderEvenAtTheOrderLimit(bool duplicate)
    {
        using var f = new Song();
        f.Note(768, 61, long.MaxValue);
        var meta = Add(8, OpaqueMidiEventKind.Meta, 0x7f, [0x80, 23, 1, 0xfe]);
        var device = Add(2, OpaqueMidiEventKind.SystemExclusive, 0, [0x41, 0x10, 0x42, 0x12, 0x40, 0x10, 0x15, 0, 0x1b, 0xf7]);
        var unknown = Add(5, OpaqueMidiEventKind.SystemExclusive, 0, [0x7d, 0x22, 0x01, 0xf7]);
        var original = new[] { device, unknown, meta };
        var id = f.Segment.Id;
        f.Execute(AdjustOpaqueMidiEvents(id, [meta.Id, unknown.Id, device.Id], 96, duplicate));
        var moved = Verify();
        f.Execute(DeleteOpaqueMidiEvents(id, moved));
        Assert.DoesNotContain(f.Segment.OpaqueEvents, x => x.Tick == 768);
        f.Document.Undo();
        Assert.Equal(moved, Verify());
        f.Document.Undo();
        Assert.Equal(long.MaxValue, f.Segment.Notes.Single().NoteOnOrder);
        Assert.Equal(original.Select(v => (v.Id, 672L, v.Order)),
            f.Segment.OpaqueEvents.OrderBy(e => e.Order).Select(e => (e.Id, e.Tick, e.Order)));
        f.Document.Redo();
        Assert.Equal(moved, Verify());

        MidoraId[] Verify()
        {
            var after = f.Segment.OpaqueEvents.Where(e => e.Tick == 768).OrderBy(e => e.Order).ToArray();
            Assert.Equal(3, after.Length);
            Assert.Equal(duplicate ? 6 : 3, f.Segment.OpaqueEvents.Count);
            long previous = f.Segment.Notes.Single().NoteOnOrder;
            for (int i = 0; i < after.Length; i++)
            {
                Assert.True(after[i].Order > previous);
                Assert.Equal(duplicate, after[i].Id != original[i].Id);
                Assert.Equal(original[i].Kind, after[i].Kind);
                Assert.Equal(original[i].MetaType, after[i].MetaType);
                Assert.Equal(original[i].Payload, after[i].Payload);
                previous = after[i].Order;
            }
            return after.Select(e => e.Id).ToArray();
        }

        OpaqueMidiEvent Add(long order, OpaqueMidiEventKind kind, byte type, byte[] payload)
        {
            var item = new OpaqueMidiEvent(f.Project)
                { Tick = 672, Order = order, Kind = kind, MetaType = type, Payload = payload };
            f.Segment.OpaqueEvents.Add(item);
            return item;
        }
    }
}
