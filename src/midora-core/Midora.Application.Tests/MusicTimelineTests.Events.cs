using System.Buffers.Binary;
using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Direct = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    private MusicCurrent Share(Song source, MusicEndpoint endpoint, params MidoraId[] ids)
    {
        using var receipt = CopyRequest(source, endpoint, ids).Publish(_slot);
        var result = receipt.Complete(source.Doc);
        Assert.True(result.Outcome == MusicOutcome.Copied, result.Reason?.ToString());
        return _slot.Query();
    }

    private static MusicEndpoint Imported(Song song) => new(Kind.OpaqueMidiEvents, song.Midi.Id);
    private static MusicEndpoint Groups(Song song, bool voice = false) =>
        (voice ? song.TemplateEvents : song.Events) with { Family = Kind.InstrumentChanges };

    private static MidoraId ImportedEvent(Song song, long tick, OpaqueMidiEventKind kind,
        byte[] payload, long order, byte meta = 0)
    {
        var item = new OpaqueMidiEvent(song.Project)
            { Tick = tick, Kind = kind, Payload = payload, MetaType = meta, Order = order };
        song.Midi.OpaqueEvents.Add(item);
        return item.Id;
    }

    [Fact]
    public void SharedConductorPreservesAllKindsAndRejectsCutOfMandatoryStartOrEnd()
    {
        using Song a = new(), b = new();
        var src = a.Project.Conductor;
        var dst = b.Project.Conductor;
        var tempo = new TempoChange(a.Project, 24, 123.45678901234567890123m);
        var meter = new TimeSignatureChange(a.Project, 24, 7, 8);
        var key = new KeySignatureChange(a.Project, 35, -4, true);
        src.Tempos.Add(tempo);
        src.TimeSignatures.Add(meter);
        src.KeySignatures.Add(key);
        src.EndMarker = new(a.Project, 120);
        var m1 = AddMarker(a, " 音楽 ", 24);
        var m2 = AddMarker(a, " 音楽 ", 24);
        var before = new TempoChange(b.Project, 4, 81);
        dst.Tempos.Add(before);
        var seen = Share(a, Markers, key.Id, m2, meter.Id, tempo.Id, m1);
        Assert.Equal(MusicType.Conductor, seen.Objects!.Value.Type);
        foreach (var required in new[] { src.Tempos[0].Id, src.TimeSignatures[0].Id, src.EndMarker.Id })
        {
            Assert.Throws<InvalidOperationException>(() => CutRequest(a, Markers, tempo.Id, required).Publish(_slot));
            Assert.Equal(seen, _slot.Query());
            Assert.False(a.Doc.CanUndo);
        }
        Assert.Throws<InvalidOperationException>(() => CopyRequest(a, Markers, key.Id, src.EndMarker.Id).Publish(_slot));
        var result = Insert(b, Markers, 4);
        Assert.Equal(5, result.Length);
        void Check()
        {
            var actual = b.Project.Conductor;
            Assert.Equal(tempo.BeatsPerMinute, actual.Tempos.Single(x => x.Tick == 4).BeatsPerMinute);
            Assert.Equal((4L, 7, 8), actual.TimeSignatures.Select(x => (x.Tick, x.Numerator, x.Denominator)).Last());
            Assert.Equal((15L, -4, true), actual.KeySignatures.Select(x => (x.Tick, x.SharpsFlats, x.IsMinor)).Last());
            Assert.Equal([" 音楽 ", " 音楽 "], actual.Markers.Select(x => x.Name));
        }
        Check();
        b.Doc.Undo();
        Assert.Equal(before.Id, b.Project.Conductor.Tempos.Last().Id);
        b.Doc.Redo();
        Check();
        using var cut = CutRequest(a, Markers, tempo.Id, key.Id).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Single(a.Project.Conductor.Tempos);
        a.Doc.Undo();
        Assert.Equal(2, a.Project.Conductor.Tempos.Count);
    }

    [Fact]
    public void SharedUnpairedNotesStayRawAlongWithPressureAndBendExtremes()
    {
        using Song a = new(), b = new();
        var on = a.Event(Direct.NoteOn, 0, 127, 40, 3);
        var off = a.Event(Direct.NoteOff, 127, 11, 40, 1);
        var low = a.Event(Direct.PitchBend, 0, 0, 41, 7);
        var high = a.Event(Direct.PitchBend, 127, 127, 42, 8);
        var pressure = a.Event(Direct.PolyphonicKeyPressure, 127, 106, 41, 5);
        var pc = a.Event(Direct.ProgramChange, 64, 0, 41, 6);
        var observed = Share(a, a.Events, pc, off, pressure, high, on, low);
        Assert.Equal(MusicType.RawChannel, observed.Objects!.Value.Type);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.DirectNotes, observed, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.Events with { Lane = new(MusicShape.Bend) }, observed, 0).Allowed);
        Assert.Equal(6, Insert(b, b.Events, 6).Length);
        Assert.Empty(CurrentMidi(b).Notes);
        Assert.Equal(a.Midi.ChannelEvents.OrderBy(x => x.Order).Select(x => (x.Kind, x.Tick - 34, x.Order, x.Data1, x.Data2)),
            CurrentMidi(b).ChannelEvents.OrderBy(x => x.Order).Select(x => (x.Kind, x.Tick, x.Order, x.Data1, x.Data2)));
        b.Doc.Undo();
        Assert.Empty(CurrentMidi(b).ChannelEvents);
        b.Doc.Redo();
        Assert.Equal(6, CurrentMidi(b).ChannelEvents.Count);
        using var cut = CutRequest(a, a.Events, on, off).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Equal(4, a.Project.PureMidiTracks[0].Segments[0].ChannelEvents.Count);
        a.Doc.Undo();
        Assert.Equal(6, CurrentMidi(a).ChannelEvents.Count);
    }

    [Fact]
    public void SharedOpaqueCrossesPagesPreservingZeroBytesEmptyMessagesAndUnrelatedGroups()
    {
        using Song a = new(), b = new();
        byte[] payload = new byte[4096 * 32 * 3 + 17];
        new Random(43).NextBytes(payload);
        payload[4096 * 32 - 1] = 0;
        var end = ImportedEvent(a, 50, OpaqueMidiEventKind.SystemExclusiveContinuation, [], 77);
        var start = ImportedEvent(a, 4, OpaqueMidiEventKind.SystemExclusive, payload, 9);
        var text = ImportedEvent(a, 4, OpaqueMidiEventKind.Meta, [0, 7, 0, 255], 2, 0x7f);
        var program = WrapMidi(b);
        var observed = Share(a, Imported(a), end, text, start);
        Assert.Equal(MusicType.Opaque, observed.Objects!.Value.Type);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.Events, observed, 1).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, Imported(b), observed, long.MaxValue - 45).Allowed);
        Assert.Equal(3, Insert(b, Imported(b), 5).Length);
        void Check()
        {
            var midi = CurrentMidi(b);
            Assert.True(midi.InstrumentChanges.TryGetByMember(program, out _));
            var values = midi.OpaqueEvents.OrderBy(x => x.Order).ToArray();
            Assert.Equal([2L, 9, 77], values.Select(x => x.Order));
            Assert.Equal([5L, 5, 51], values.Select(x => x.Tick));
            Assert.Equal([OpaqueMidiEventKind.Meta, OpaqueMidiEventKind.SystemExclusive,
                OpaqueMidiEventKind.SystemExclusiveContinuation], values.Select(x => x.Kind));
            Assert.Equal(0x7f, values[0].MetaType);
            Assert.Equal(new byte[] { 0, 7, 0, 255 }, values[0].Payload);
            Assert.Equal(payload, values[1].Payload);
            Assert.Empty(values[2].Payload);
        }
        Check();
        Assert.True(_slot.Clear(observed.Change));
        b.Doc.Undo();
        Assert.Empty(CurrentMidi(b).OpaqueEvents);
        b.Doc.Redo();
        Check();
        using var cut = CutRequest(a, Imported(a), text, end).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Single(CurrentMidi(a).OpaqueEvents);
        a.Doc.Undo();
        Assert.Equal(3, CurrentMidi(a).OpaqueEvents.Count);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void SharedInstrumentChangeKeepsExactlyOneWrapperAndRealMembers(bool fromTemplate, bool toTemplate)
    {
        using Song a = new(), b = new();
        var ids = AddGroup(a, fromTemplate);
        if (!toTemplate) b.Note(0, 60, 90, 0);
        var target = Groups(b, toTemplate);
        var observed = Share(a, fromTemplate ? a.TemplateEvents : a.Events, ids);
        Assert.Equal(MusicType.Instrument, observed.Objects!.Value.Type);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, toTemplate ? b.TemplateEvents : b.Events, observed, 0).Allowed);
        if (toTemplate) Assert.False(MusicTimelinePolicy.Paste(b.Doc, target, observed, b.Instrument.TemplateLengthTicks).Allowed);
        var result = Insert(b, target, 0);
        void Check()
        {
            var context = InstrumentChangeSelectionQuery.Capture(b.Project, target.GroupOwner);
            var wrapper = Assert.Single(context.Groups.Values);
            var value = context.Read(wrapper)!.Value;
            Assert.Equal((0L, 1, 3, 6), (value.Tick, value.BankMsb, value.BankLsb, value.Program));
            Assert.Equal(toTemplate ? 2 : 3, result.Length);
            Assert.Equal(result.Order(), wrapper.MemberIds.Order());
            if (toTemplate) Assert.Equal(2, b.Project.EventInstruments.Single(i => i.Id == target.Instrument)
                .SubVoices.Single(v => v.Id == target.Owner).Events.Count);
            else
            {
                var midi = CurrentMidi(b);
                Assert.Equal(3, midi.ChannelEvents.Count);
                Assert.All(midi.ChannelEvents, e => Assert.True(e.Order < midi.Notes[0].NoteOnOrder));
            }
        }
        Check();
        b.Doc.Undo();
        Assert.Equal(0, InstrumentChangeSelectionQuery.Capture(b.Project, target.GroupOwner).Groups.Count);
        b.Doc.Redo();
        Check();
        var next = Insert(b, target, 0);
        Assert.Empty(next.Intersect(result));
        result = next;
        Check();
        using var cut = CutRequest(a, Groups(a, fromTemplate), ids).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Equal(0, InstrumentChangeSelectionQuery.Capture(a.Project, Groups(a, fromTemplate).GroupOwner).Groups.Count);
        a.Doc.Undo();
        Assert.Equal(1, InstrumentChangeSelectionQuery.Capture(a.Project, Groups(a, fromTemplate).GroupOwner).Groups.Count);
    }

    private static MidoraId[] AddGroup(Song song, bool template)
    {
        if (!template)
        {
            WrapMidi(song);
            return song.Midi.ChannelEvents.Select(x => x.Id).ToArray();
        }
        var bank = TemplateEvent.Bank(song.Project, 3, 1, 3);
        var program = TemplateEvent.Program(song.Project, 3, 6);
        song.Voice.Events.Add(bank);
        song.Voice.Events.Add(program);
        song.Voice.InstrumentChanges = InstrumentChangeSet.Empty.Add(
            new(song.Project.AllocateStableId(), bank.Id, null, program.Id), false);
        return [program.Id, bank.Id];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialRawCutDissolvesOnlyAssociationAfterPublicationAndUndoRestoresIt(bool template)
    {
        using Song a = new(), b = new();
        var members = AddGroup(a, template);
        var origin = template ? a.TemplateEvents : a.Events;
        var destination = template ? b.TemplateEvents : b.Events;
        Assert.Throws<InvalidOperationException>(() => CopyRequest(a, Groups(a, template), members[0]).Publish(_slot));
        using var cut = CutRequest(a, origin, members[0]).Publish(_slot);
        int Count() => template ? a.Voice.InstrumentChanges.Count : CurrentMidi(a).InstrumentChanges.Count;
        Assert.Equal(1, Count());
        Assert.Equal(MusicOutcome.Cut, cut.Complete(a.Doc).Outcome);
        Assert.Equal(0, Count());
        Assert.Equal(members.Length - 1, template ? a.Voice.Events.Count : CurrentMidi(a).ChannelEvents.Count);
        Assert.Single(Insert(b, destination, 8));
        Assert.Equal(0, InstrumentChangeSelectionQuery.Capture(b.Project, destination.GroupOwner).Groups.Count);
        a.Doc.Undo();
        Assert.Equal(1, Count());
        a.Doc.Redo();
        Assert.Equal(0, Count());
    }
}
