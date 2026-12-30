using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Direct = Midora.Domain.DirectMidiChannelEventKind;
using Template = Midora.Domain.TemplateEventKind;

namespace Midora.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed partial class MusicTimelineTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, $"timeline-{Guid.NewGuid():N}");
    private readonly MidoraProgramDataPaths _paths;
    private readonly MusicSlot _slot;
    private static readonly byte[] Scope = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
    private static readonly Guid Generation = new("00112233-4455-6677-8899-aabbccddeeff");

    public MusicTimelineTests()
    {
        Directory.CreateDirectory(_root);
        _paths = MidoraProgramData.Resolve(_root);
        MidoraProgramData.EnsureReadyAndProbe(_paths);
        _slot = new(_paths);
    }
    public void Dispose() => Directory.Delete(_root, true);

    private sealed class Song : IDisposable
    {
        internal readonly MidoraProject Project;
        internal readonly MidiSegment Midi;
        internal readonly Segment Segment;
        internal readonly EventInstrument Instrument, Other;
        internal SubVoice Voice => Instrument.SubVoices[0];
        internal MusicEndpoint DirectNotes => new(Kind.DirectMidiNotes, Midi.Id);
        internal MusicEndpoint LogicalNotes => new(Kind.LogicalNotes, Segment.Id);
        internal MusicEndpoint Events => new(Kind.DirectMidiEvents, Midi.Id);
        internal MusicEndpoint TemplateEvents => new(Kind.SubVoiceTimelineEvents, Voice.Id, Instrument.Id);
        internal MusicEndpoint OtherEvents => new(Kind.SubVoiceTimelineEvents, Other.SubVoices[0].Id, Other.Id);
        private ProjectDocumentSession? _doc;
        private ProjectCompilationSession? _session;
        internal ProjectDocumentSession Doc => _doc ??= new(_session = new(Project));

        internal Song(int tpqn = 480)
        {
            Project = new(tpqn);
            Instrument = EventInstrumentLibrary.Create(Project, "First");
            Other = EventInstrumentLibrary.Create(Project, "Second");
            var track = new LogicalTrack(Project) { Name = "Track" };
            ProjectGraphConstruction.AddIndependentLogicalTrack(Project, track, Instrument.Id);
            track.Segments.Add(Segment = new(Project) { LengthTicks = 96 });
            var midi = new PureMidiTrack(Project) { Name = "MIDI" };
            ProjectGraphConstruction.AddPureMidiTrack(Project, new(Project) { Name = "Root" }, midi, addRoot: true);
            midi.Segments.Add(Midi = new(Project) { LengthTicks = 96 });
        }

        internal MidoraId Note(long tick = 41, int key = 60, int velocity = 89, long order = 10)
        {
            var n = new DirectMidiNote(Project) { StartTick = tick, LengthTicks = 21, Key = key,
                NoteOnVelocity = velocity, NoteOffVelocity = 97, NoteOnOrder = order, NoteOffOrder = order + 500 };
            Midi.Notes.Add(n);
            return n.Id;
        }

        internal MidoraId Event(Direct kind, int a, int b, long tick = 42, long order = 0)
        {
            var value = new DirectMidiChannelEvent(Project) { Tick = tick, Kind = kind, Data1 = a, Data2 = b, Order = order };
            Midi.ChannelEvents.Add(value);
            return value.Id;
        }

        internal void Edit() => Doc.Execute(ProjectDomainEditCommands.RenameLogicalTrack(Project.Tracks[0].Id, "Changed"));
        public void Dispose()
        {
            _doc?.Dispose();
            _session?.Dispose();
            Project.Dispose();
        }
    }

    private MusicCurrent Send(Song song, MusicEndpoint source, params MidoraId[] ids)
    {
        using var value = FrozenMusic.Capture(song.Doc, source, ids);
        var result = _slot.Publish(value, song.Doc);
        Assert.Equal(MusicOutcome.Copied, result.Outcome);
        MusicCurrent current = _slot.Query();
        Assert.Equal(result.Change, current.Change);
        Assert.Equal(value.Layout.Timeline, current.Timeline);
        Assert.True(MusicTimelinePolicy.Read(current).Allowed);
        Assert.False(song.Doc.CanUndo);
        return current;
    }

    private MusicTimelineStaging Receive(Song song, MusicEndpoint target, long tick = 0)
    {
        using var read = _slot.Acquire(_slot.Query().Change);
        return read.Stage(song.Doc, target, tick);
    }

    [Fact]
    public void PolicyDeniesUnresolvedUnsupportedForeignOrStaleContexts()
    {
        using Song a = new(), b = new(), wrong = new(192);
        var id = a.Note();
        Assert.False(MusicTimelinePolicy.Read(_slot.Query()).Allowed);
        foreach (var kind in Enum.GetValues<Kind>().Where(x => MusicCapability.Query(x).Adapter == MusicAdapter.Pending))
            Assert.False(MusicTimelinePolicy.Copy(a.Doc, new(kind, a.Midi.Id), 1).Allowed);
        Assert.False(MusicTimelinePolicy.Copy(a.Doc, new((Kind)999, a.Midi.Id), 1).Allowed);
        Assert.False(MusicTimelinePolicy.Copy(a.Doc, a.DirectNotes, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Copy(a.Doc, a.DirectNotes, 100_000_001).Allowed);
        Assert.True(MusicTimelinePolicy.Copy(a.Doc, a.DirectNotes, 1, playing: true).Allowed);
        Assert.False(MusicTimelinePolicy.Copy(a.Doc, a.DirectNotes, 1, cutting: true, playing: true).Allowed);
        Assert.Throws<ArgumentException>(() => FrozenMusic.Capture(a.Doc, a.DirectNotes, [id, id]));
        Assert.Throws<ArgumentException>(() => FrozenMusic.Capture(a.Doc, a.DirectNotes, [id, a.Segment.Id]));
        var current = Send(a, a.DirectNotes, id);
        Assert.False(MusicTimelinePolicy.Paste(a.Doc, a.DirectNotes, current, 0, playing: true).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, new(Kind.LogicalNotes, b.Midi.Id), current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.TemplateEvents, current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.Events, current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.LogicalNotes, current, long.MaxValue - 20).Allowed);
        Assert.True(MusicTimelinePolicy.Paste(b.Doc, b.LogicalNotes, current, long.MaxValue - 21).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.DirectNotes, current, -1).Allowed);
        Assert.Contains("TPQN", Assert.Throws<InvalidOperationException>(() => Receive(wrong, wrong.DirectNotes)).Message);
        Assert.False(wrong.Doc.CanUndo);
    }

    [Theory]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    public void DirectPageBoundaryPreservesLocalOrderAndNoteCollisionWinners(int count)
    {
        using Song a = new(), b = new();
        MidoraId[] ids = Enumerable.Range(0, count).Select(i => a.Note(12, i % 128, 1 + i % 127, 5000 - i)).Reverse().ToArray();
        b.Note(3, 0, 101);
        b.Note(4, 1, 78);
        b.Note(4, 1, 79);
        var current = Send(a, a.DirectNotes, ids);
        Assert.Equal(1024L + 80 * ((count + 4095) / 4096) + 48 * count, current.Bytes);
        using var local = ProjectObjectClipboard.CopyDirectMidiNotes(a.Doc, a.Midi.Id, ids);
        using var direct = Receive(b, b.DirectNotes, 3);
        Assert.Equal(Assert.IsType<DirectMidiNoteClipboardData>(local.Data).Notes, direct.DirectNotes);
        using var common = Receive(b, b.LogicalNotes);
        Assert.Equal(count, common.NonzeroReleaseVelocitiesLost);
        Assert.Equal(0, direct.NonzeroReleaseVelocitiesLost);
        Assert.Equal(direct.DirectNotes.Select(n => new LogicalNoteClipboardSnapshot(n.StartOffset,
            n.LengthTicks, n.Key, n.NoteOnVelocity)), common.LogicalNotes);
        Assert.False(b.Doc.CanUndo);
        long before = b.Project.NextStableId;
        b.Doc.Execute(ProjectDomainEditCommands.PasteDirectMidiNoteClipboard(direct.DirectNotes, b.Midi.Id, 3));
        var notes = b.Project.PureMidiTracks.Single().Segments.Single().Notes.ToArray();
        Assert.Equal(130, notes.Length);
        Assert.Equal(101, notes.Single(n => n.Key == 0).NoteOnVelocity);
        Assert.Equal(2, notes.Count(n => n.StartTick == 4 && n.Key == 1));
        var winner = notes.Single(n => n.StartTick == 3 && n.Key == 1);
        Assert.Equal((2, 97, 4999L, 5499L), (winner.NoteOnVelocity, winner.NoteOffVelocity, winner.NoteOnOrder, winner.NoteOffOrder));
        Assert.True(winner.Id.Value >= before);
        Assert.False(direct.IsCurrent(b.Doc));
        b.Doc.Undo();
        Assert.Equal(3, b.Project.PureMidiTracks.Single().Segments.Single().Notes.Count);
    }

    [Fact]
    public void LogicalProjectionPreservesEarliestAnchorAndUsesDestinationOrders()
    {
        using Song source = new(), target = new();
        LogicalNote a = new(source.Project) { StartTick = 250, LengthTicks = 22, Note = 127, Velocity = 1 };
        LogicalNote b = new(source.Project) { StartTick = 10, LengthTicks = 1, Note = 0, Velocity = 127 };
        source.Segment.Notes.Add(a);
        source.Segment.Notes.Add(b);
        var current = Send(source, source.LogicalNotes, a.Id, b.Id);
        Assert.Equal(10, current.Timeline!.Value.Anchor);
        Assert.Equal(262, current.Timeline!.Value.Span);
        using var local = ProjectObjectClipboard.CopyLogicalNotes(source.Doc, source.Segment.Id, [a.Id, b.Id]);
        using var logical = Receive(source, source.LogicalNotes);
        Assert.Equal(Assert.IsType<LogicalNoteClipboardData>(local.Data).Notes.OrderBy(x => x.StartOffset), logical.LogicalNotes);
        using var staged = Receive(target, target.DirectNotes, 13);
        Assert.Equal(new DirectMidiNoteClipboardSnapshot(0, 1, 0, 127, 0, 0, 0, false), staged.DirectNotes[0]);
        Assert.Equal(new DirectMidiNoteClipboardSnapshot(240, 22, 127, 1, 0, 0, 0, false), staged.DirectNotes[1]);
        target.Doc.Execute(ProjectDomainEditCommands.PasteDirectMidiNoteClipboard(staged.DirectNotes, target.Midi.Id, 13));
        var note = target.Project.PureMidiTracks.Single().Segments.Single().Notes.Single(n => n.Key == 127);
        Assert.Equal((253L, 0, note.Id.Value * 2, note.Id.Value * 2 + 1),
            (note.StartTick, note.NoteOffVelocity, note.NoteOnOrder, note.NoteOffOrder));
    }

    [Fact]
    public void DirectRawMixedTargetsMatchLocalAndNeverRewriteControllersOrKeys()
    {
        using Song a = new(), b = new();
        MidoraId[] ids = [
            a.Event(Direct.ControlChange, 11, 127, 45, 3), a.Event(Direct.PolyphonicKeyPressure, 0, 127),
            a.Event(Direct.ChannelPressure, 109, 0), a.Event(Direct.ProgramChange, 80, 0),
            a.Event(Direct.PitchBend, 0, 0), a.Event(Direct.PitchBend, 127, 127, 50),
            a.Event(Direct.ControlChange, 91, 72), a.Event(Direct.ControlChange, 93, 42),
            a.Event(Direct.ControlChange, 127, 0)];
        b.Event(Direct.ControlChange, 7, 2);
        Send(a, a.Events, ids);
        using var local = ProjectObjectClipboard.CopyDirectMidiEvents(a.Doc, a.Midi.Id, ids);
        using var all = Receive(b, b.Events);
        Assert.Equal(new MusicLane(MusicShape.Multiple), all.Descriptor.Lane);
        Assert.Equal(Assert.IsType<DirectMidiEventClipboardData>(local.Data).Events.OrderBy(x => x.Tick), all.DirectEvents);
        MusicEndpoint Lane(MusicShape s, int n) => b.Events with { Lane = new(s, n) };
        Assert.Throws<InvalidOperationException>(() => Receive(b, Lane(MusicShape.Controller, 11)));
        Send(a, a.Events, ids[0]);
        using var match = Receive(b, Lane(MusicShape.Controller, 11));
        Assert.Equal(11, match.DirectEvents.Single().Data1);
        Assert.Throws<InvalidOperationException>(() => Receive(b, Lane(MusicShape.Controller, 7)));
        Assert.Throws<InvalidOperationException>(() => Receive(b, Lane(MusicShape.PolyPressure, 11)));
        Send(a, a.Events, ids[1]);
        Assert.Throws<InvalidOperationException>(() => Receive(b, Lane(MusicShape.PolyPressure, 1)));
        using var key = Receive(b, Lane(MusicShape.PolyPressure, 0));
        Assert.Equal(0, key.DirectEvents.Single().Data1);
    }

    [Fact]
    public void TemplateUsesLocalFieldsAndIndependentDestinationWithoutTransferringInstrument()
    {
        using Song a = new(), b = new();
        var p = a.Project;
        var note = TemplateEvent.Note(p, 5, 475, 0, 1);
        note.FollowPitchDelta = false;
        a.Voice.Events.Add(note);
        TemplateEvent[] events = [
            TemplateEvent.ControlChange(p, 5, 119, 127), TemplateEvent.Bank(p, 6, 0, null),
            TemplateEvent.Bank(p, 9, null, 127), TemplateEvent.Bank(p, 10, 12, 95),
            TemplateEvent.Program(p, 10, 0), new(p) { Tick = 2, Kind = Template.PitchBend, Value = -8192 },
            new(p) { Tick = 3, Kind = Template.PitchBend, Value = 8191 },
            new(p) { Tick = 11, Kind = Template.RegisteredParameter, Number = 16382, Value = 16383 },
            new(p) { Tick = 12, Kind = Template.NonRegisteredParameter, Number = 300, Value = 10005 },
            new(p) { Tick = 13, Kind = Template.PitchBendRange, Value = 127, SecondaryValue = 99 }];
        foreach (var e in events) a.Voice.Events.Add(e);
        var ids = events.Reverse().Select(e => e.Id).ToArray();
        Send(a, a.TemplateEvents, ids);
        using var local = ProjectObjectClipboard.CopySubVoiceTimelineEvents(a.Doc, a.Instrument.Id, a.Voice.Id, ids);
        using var result = Receive(b, b.OtherEvents, 468);
        Assert.Equal(Assert.IsType<SubVoiceTimelineEventsClipboardData>(local.Data).Events, result.TemplateEvents);
        Assert.Throws<InvalidOperationException>(() => Receive(a, a.OtherEvents));
        Assert.Throws<InvalidOperationException>(() => Receive(b, b.DirectNotes));
        Assert.Throws<InvalidOperationException>(() => Receive(b, b.Events));
        Assert.Throws<InvalidDataException>(() => FrozenMusic.Capture(a.Doc, a.TemplateEvents, [note.Id, ids[0]]));
        Send(a, a.TemplateEvents, note.Id);
        Assert.Equal(a.Instrument.Id, b.Instrument.Id);
        using var same = Receive(a, a.TemplateEvents);
        using var other = Receive(b, b.OtherEvents, 5);
        Assert.False(other.TemplateEvents.Single().FollowPitchDelta);
        Assert.Equal(475, other.TemplateEvents.Single().LengthTicks);
        Assert.Throws<InvalidOperationException>(() => Receive(b, b.OtherEvents, 6));
        Assert.Throws<InvalidOperationException>(() => Receive(b, b.OtherEvents with { Instrument = b.Instrument.Id }));
        Assert.Throws<InvalidOperationException>(() => Receive(b, b.TemplateEvents with { Lane = new(MusicShape.TemplateProgram) }));
        Assert.Equal(480, b.Other.TemplateLengthTicks);
        Assert.False(b.Doc.CanUndo);
    }

    private static MidoraId WrapMidi(Song song)
    {
        var bank = song.Event(Direct.ControlChange, 0, 1);
        var lsb = song.Event(Direct.ControlChange, 32, 3, order: 1);
        var program = song.Event(Direct.ProgramChange, 6, 0, order: 2);
        song.Midi.InstrumentChanges = InstrumentChangeSet.Empty.Add(new(song.Project.AllocateStableId(), bank, lsb, program), true);
        return program;
    }

    [Fact]
    public void RejectPartialWrapperSourceButPreserveLocalRawCollisionRulesAtDestination()
    {
        using Song a = new(), b = new();
        var member = WrapMidi(a);
        var other = WrapMidi(b);
        var bank = TemplateEvent.Bank(a.Project, 3, 1, 2);
        var program = TemplateEvent.Program(a.Project, 3, 6);
        a.Voice.Events.Add(bank);
        a.Voice.Events.Add(program);
        a.Voice.InstrumentChanges = InstrumentChangeSet.Empty.Add(new(a.Project.AllocateStableId(), bank.Id, null, program.Id), false);
        var ids = Enumerable.Range(0, 4097).Select(i => a.Event(Direct.ProgramChange, i == 4096 ? 77 : 11, 0, 8, 8192 - i)).ToArray();
        var current = Send(a, a.Events, ids.Reverse().ToArray());
        Assert.Throws<InvalidOperationException>(() => FrozenMusic.Capture(a.Doc, a.Events, [ids[0], member]));
        Assert.Throws<InvalidOperationException>(() => FrozenMusic.Capture(a.Doc, a.TemplateEvents, [bank.Id, program.Id]));
        Assert.Equal(current, _slot.Query());
        using var raw = Receive(b, b.Events, 42);
        b.Doc.Execute(ProjectDomainEditCommands.PasteDirectMidiEventClipboard(raw.DirectEvents, b.Midi.Id, raw.Tick));
        var destination = b.Project.PureMidiTracks.Single().Segments.Single();
        Assert.Equal(77, destination.ChannelEvents.Single(e => e.Kind == Direct.ProgramChange).Data1);
        Assert.Equal(0, destination.InstrumentChanges.Count);
        b.Doc.Undo();
        Assert.True(b.Project.PureMidiTracks.Single().Segments.Single().InstrumentChanges.TryGetByMember(other, out _));
    }

    private static (byte[] Bytes, MusicVersion Version) Encode(int count = 1)
    {
        using Song song = new();
        var ids = Enumerable.Range(0, count).Select(i => song.Note(order: 10 + i)).ToArray();
        using var frozen = FrozenMusic.Capture(song.Doc, song.DirectNotes, ids);
        using MemoryStream file = new();
        var version = MusicCodec.Write(file, Scope, Generation, frozen, default);
        var bytes = file.ToArray();
        // Normalize only the intentionally random session token for the fixed vector.
        new Guid("00000001-0203-0405-0607-08090a0b0c0d").TryWriteBytes(bytes.AsSpan(72));
        return (bytes, Resign(bytes, version));
    }

    private static MusicVersion Resign(byte[] bytes, MusicVersion version)
    {
        Span<byte> header = bytes.AsSpan(0, MusicLimits.Header);
        SHA256.HashData(header[..^32], header[^32..]);
        return version with { Digest = SHA256.HashData(header) };
    }

    [Fact]
    public void FormalBytesAreStableAndNotFixtureBytes()
    {
        var (bytes, version) = Encode();
        using var stream = new MemoryStream(bytes);
        var value = MusicCodec.Read(stream, Scope, version, null, default);
        Assert.Equal(new MusicLane(MusicShape.Direct), value.Timeline!.Value.Lane);
        Assert.Throws<NotSupportedException>(() => MusicCodec.Read(stream, Scope, version, null, default, fixture: true));
        Assert.Equal("000000000000000015000000000000000A00000000000000FE01000000000000" +
            "0000000002013C005900610000000000", Convert.ToHexString(bytes.AsSpan(1104)));
        Assert.Equal("324E754C2C237C79E69F4B103CEC3496F5F46E3FA1D0911580ED55A102D62ACA", Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Fact]
    public void ResignedHeaderCannotRelaxContractsOrRedirectReaders()
    {
        var (good, original) = Encode();
        (int Offset, int Value)[] cases = [(8, 1), (12, 3), (16, 7), (20, 0x1001), (24, 5), (56, 2),
            (88, 32768), (92, 0x10002), (100, -1), (108, int.MaxValue), (116, -1), (120, 524289),
            (124, int.MaxValue), (128, -1), (136, 1), (140, 0), (144, 40), (148, 7), (152, 1),
            (160, 480), (264, 999), (304, 12), (308, 0x5c3a4444)];
        foreach (var (offset, number) in cases)
        {
            byte[] bad = (byte[])good.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(offset), number);
            var version = Resign(bad, original);
            using var file = new MemoryStream(bad);
            var ex = Record.Exception(() => MusicCodec.Read(file, Scope, version, null, default));
            Assert.True(ex is InvalidDataException or NotSupportedException, $"Accepted header offset {offset}: {ex}");
        }
    }

    [Fact]
    public void LastPageInvalidEvenWithAllDigestsRecomputed()
    {
        var (good, original) = Encode(4097);
        const int second = 1104 + 4096 * 48;
        foreach (int offset in new[] { 0, 8, 23, 31, 32, 36, 38, 40, 42, 43, 44 })
        {
            byte[] bytes = (byte[])good.Clone();
            bytes[second + 80 + offset] = 255;
            SHA256.HashData(bytes.AsSpan(second + 80), bytes.AsSpan(second + 48, 32));
            SHA256.HashData([.. bytes.AsSpan(1024, 80), .. bytes.AsSpan(second, 80)], bytes.AsSpan(272, 32));
            using var stream = new MemoryStream(bytes);
            var version = Resign(bytes, original);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(stream, Scope, version, null, default));
        }
        foreach (int delta in new[] { -128, -1, 1 })
        {
            using var file = new MemoryStream();
            file.Write(good);
            file.SetLength(good.Length + delta);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(file, Scope, original, null, default));
        }
    }

    [Fact]
    public void RejectUnsupportedOrInvalidRowsWithoutChangingCurrent()
    {
        using Song a = new();
        var first = a.Note();
        MidoraId[] bad = [
            a.Event(Direct.NoteOn, 0, 120), a.Event(Direct.NoteOff, 0, 1),
            a.Event(Direct.ControlChange, 128, 0), a.Event(Direct.ProgramChange, 6, 1),
            a.Event(Direct.ChannelPressure, 129, 0), a.Event(Direct.PitchBend, 0, -1),
            a.Event(Direct.PolyphonicKeyPressure, 0, 128), a.Event(Direct.PitchBend, 0, 0, order: -1)];
        TemplateEvent[] badTemplate = [
            TemplateEvent.ControlChange(a.Project, 4, 91, 9), TemplateEvent.ControlChange(a.Project, 9, 93, 99),
            TemplateEvent.ControlChange(a.Project, 20, 120, 3), TemplateEvent.Bank(a.Project, 8, null, null),
            new(a.Project) { Kind = Template.PitchBend, Value = 8192 },
            new(a.Project) { Kind = Template.RegisteredParameter, Number = -1 },
            new(a.Project) { Kind = Template.RegisteredParameter, Number = 16383, Value = 16383 },
            new(a.Project) { Kind = Template.RegisteredParameter, Number = 0, Value = 1636 },
            new(a.Project) { Kind = Template.NonRegisteredParameter, Value = 16384 },
            new(a.Project) { Kind = Template.PitchBendRange, SecondaryValue = 100 },
            TemplateEvent.Note(a.Project, 3, 478, 12, 77)];
        foreach (var value in badTemplate) a.Voice.Events.Add(value);
        var current = Send(a, a.DirectNotes, first);
        foreach (var id in bad)
            Assert.Throws<InvalidDataException>(() => FrozenMusic.Capture(a.Doc, a.Events, [id]));
        foreach (var value in badTemplate)
            Assert.Throws<InvalidDataException>(() => FrozenMusic.Capture(a.Doc, a.TemplateEvents, [value.Id]));
        Assert.Equal(current, _slot.Query());
    }

    [Fact]
    public void RecheckRevisionAndChangeOnBothSidesAndDetachFromRetiredGeneration()
    {
        using Song source = new(), destination = new();
        var first = source.Note();
        var next = source.Note(78);
        var old = Send(source, source.DirectNotes, first);
        var peer = new MusicSlot(_paths);
        using var lease = peer.Acquire(old.Change);
        var current = Send(source, source.DirectNotes, next);
        Assert.Throws<InvalidOperationException>(() => _slot.Acquire(old.Change));
        using var detached = lease.Stage(destination.Doc, destination.DirectNotes, 93);
        lease.Dispose();
        Assert.Equal(41, detached.Descriptor.Anchor);
        Assert.True(detached.IsCurrent(destination.Doc));
        Assert.False(detached.IsCurrent(source.Doc));
        Assert.Single(detached.DirectNotes);
        using var frozen = FrozenMusic.Capture(source.Doc, source.DirectNotes, [first]);
        Assert.Throws<InvalidOperationException>(() => peer.Publish(frozen, destination.Doc));
        var stale = new MusicSlot(_paths) { Checkpoint = s => { if (s == MusicStage.BeforeSwitch) source.Edit(); } };
        Assert.Throws<InvalidOperationException>(() => stale.Publish(frozen, source.Doc));
        Assert.Equal(current, _slot.Query());
        destination.Edit();
        Assert.False(detached.IsCurrent(destination.Doc));
        destination.Doc.Undo();
        Assert.False(detached.IsCurrent(destination.Doc));
    }

    [Fact]
    public void CancelOrCorruptLatePageReleasesSpillAndDoesNotCommit()
    {
        using Song a = new(), b = new();
        var ids = Enumerable.Range(0, 4097).Select(i => a.Note(order: i)).ToArray();
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var current = Send(a, a.DirectNotes, ids);
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        using (var staged = Receive(b, b.DirectNotes)) Assert.Equal(4097, staged.DirectNotes.Count);
        Assert.Equal(0, resources.SpillBytes);
        using var cancelled = new CancellationTokenSource();
        var other = new MusicSlot(_paths) { Checkpoint = s => { if (s == MusicStage.FirstPage) cancelled.Cancel(); } };
        using (var frozen = FrozenMusic.Capture(a.Doc, a.DirectNotes, ids))
            Assert.ThrowsAny<OperationCanceledException>(() => other.Publish(frozen, a.Doc, cancelled.Token));
        Assert.Equal(current, _slot.Query());
        using var files = new MusicSlotFiles(_paths);
        string path = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        using (var stream = File.Open(path, FileMode.Open))
        {
            stream.Position = stream.Length - 1;
            stream.WriteByte(1);
        }
        Assert.Equal(current, _slot.Query()); // the menu never opens page bodies
        Assert.Throws<InvalidDataException>(() => Receive(b, b.DirectNotes));
        var paste = new MusicPasteRequest(b.Doc, b.DirectNotes, current, 0);
        long nextId = b.Project.NextStableId;
        Assert.Throws<InvalidDataException>(() => paste.Prepare(_slot));
        Assert.Equal(nextId, b.Project.NextStableId);
        Assert.Empty(CurrentMidi(b).Notes);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.False(b.Doc.CanUndo);
        Assert.True(File.Exists(path));
    }

    private sealed class Fixture : MusicSource
    {
        internal Fixture() : base(new(Guid.NewGuid(), 480, 0, 0, 1, 1)) { }
        internal override MusicNote NoteAt(int index) => new(0, 1, 60, 100, 0, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitFixtureAndFormalSlotsCannotReplaceOneAnother(bool writeFixture)
    {
        using Song a = new();
        var id = a.Note();
        var trial = new MusicSlot(_paths, fixture: true);
        using var formal = FrozenMusic.Capture(a.Doc, a.DirectNotes, [id]);
        if (writeFixture) trial.Publish(new Fixture(), () => true);
        else _slot.Publish(formal, a.Doc);
        var owner = writeFixture ? trial : _slot;
        var wrong = writeFixture ? _slot : trial;
        var original = owner.Query();
        Assert.Throws<NotSupportedException>(() => wrong.Query());
        Assert.Throws<NotSupportedException>(() => wrong.Clear(original.Change));
        Assert.Throws<NotSupportedException>(() => wrong.Collect());
        if (writeFixture) Assert.Throws<NotSupportedException>(() => _slot.Publish(formal, a.Doc));
        else Assert.Throws<NotSupportedException>(() => trial.Publish(new Fixture(), () => true));
        Assert.Equal(original, owner.Query());
    }

    [Fact]
    public async Task BusySourceDuringFinalCheckCannotBlockOrPublish()
    {
        using Song a = new();
        var id = a.Note();
        var previous = Send(a, a.DirectNotes, id);
        using var frozen = FrozenMusic.Capture(a.Doc, a.DirectNotes, [id]);
        using ManualResetEventSlim start = new(), active = new(), finish = new();
        var slot = new MusicSlot(_paths)
        {
            Checkpoint = stage =>
            {
                if (stage != MusicStage.BeforeSwitch) return;
                start.Set();
                Assert.True(active.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        // Publication blocks at the barrier; the simulated editor must be able
        // to take the document lock even when parallel tests fill the pool.
        var task = Task.Factory.StartNew(() =>
        {
            Assert.True(start.Wait(TimeSpan.FromSeconds(10)));
            a.Doc.Execute(new ProjectPropertyEditCommand<string>("Rename", p => p.Tracks[0].Name, (p, value) =>
            {
                p.Tracks[0].Name = value;
                active.Set();
                if (!finish.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Publication waited on the document.");
            }, "New", ProjectChangeSet.Everything));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { Assert.Throws<InvalidOperationException>(() => slot.Publish(frozen, a.Doc)); }
        finally { finish.Set(); await task; }
        Assert.Equal(previous, _slot.Query());
    }

    [Fact]
    public void CompoundLaneMatchesOnlyPresentComponentsAndRetainsEntirePoint()
    {
        using Song s = new();
        var both = TemplateEvent.Bank(s.Project, 8, 120, 8);
        var low = TemplateEvent.Bank(s.Project, 10, null, 45);
        var range = new TemplateEvent(s.Project) { Kind = Template.PitchBendRange, Tick = 13, Value = 12, SecondaryValue = 74 };
        s.Voice.Events.Add(both);
        s.Voice.Events.Add(low);
        s.Voice.Events.Add(range);
        MusicEndpoint Lane(MidiValueTarget key) => s.TemplateEvents with { Lane = MusicLane.From(key) };
        var lsb = Lane(MidiValueTarget.BankLsb);
        var msb = Lane(MidiValueTarget.BankMsb);
        Send(s, lsb, both.Id);
        using var bank = Receive(s, msb);
        Assert.True(bank.TemplateEvents.Single() is { HasBankMsb: true, HasBankLsb: true, Value: 120, SecondaryValue: 8 });
        Send(s, lsb, both.Id, low.Id);
        Assert.Throws<InvalidOperationException>(() => Receive(s, msb));
        Assert.Throws<InvalidOperationException>(() => FrozenMusic.Capture(s.Doc, msb, [both.Id, low.Id]));
        using var compound = Receive(s, lsb);
        Assert.Equal(2, compound.TemplateEvents.Count);
        Assert.False(compound.TemplateEvents[1].HasBankMsb);
        Send(s, Lane(MidiValueTarget.PitchBendRangeCents), range.Id);
        using var received = Receive(s, Lane(MidiValueTarget.PitchBendRangeSemitones));
        Assert.True(received.TemplateEvents.Single() is { Value: 12, SecondaryValue: 74 });
        Assert.Throws<InvalidOperationException>(() => Receive(s, Lane(MidiValueTarget.Rpn(0))));
        Assert.False(MusicTimelinePolicy.Copy(s.Doc, Lane(MidiValueTarget.ControlChange(91)), 1).Allowed);
    }

    [Fact]
    public void TargetOrderAndIdBoundsCheckedBeforeStaging()
    {
        using Song a = new(), b = new(), c = new();
        var n = new LogicalNote(a.Project) { LengthTicks = 8, Note = 60, Velocity = 32 };
        a.Segment.Notes.Add(n);
        b.Project.AdvanceNextStableId(long.MaxValue / 2 + 1);
        c.Project.AdvanceNextStableId(long.MaxValue);
        var current = Send(a, a.LogicalNotes, n.Id);
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, b.DirectNotes, current, 0).Allowed);
        Assert.True(MusicTimelinePolicy.Paste(b.Doc, b.LogicalNotes, current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(c.Doc, c.LogicalNotes, current, 0).Allowed);
        Assert.Throws<InvalidOperationException>(() => Receive(c, c.LogicalNotes));
    }

    [Fact]
    public void CancelAtReadCompletionOrEditTargetAfterAcquireRejectsStaging()
    {
        using Song a = new(), b = new();
        var first = a.Note();
        var current = Send(a, a.DirectNotes, first);
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        using var cancel = new CancellationTokenSource();
        var reader = new MusicSlot(_paths) { Checkpoint = s => { if (s == MusicStage.ReadComplete) cancel.Cancel(); } };
        using (var lease = reader.Acquire(current.Change))
            Assert.ThrowsAny<OperationCanceledException>(() => lease.Stage(b.Doc, b.DirectNotes, 0, cancel.Token));
        Assert.False(b.Doc.CanUndo);
        var busy = new MusicSlot(_paths) { Checkpoint = s => { if (s == MusicStage.Reading) b.Edit(); } };
        using (var lease = busy.Acquire(current.Change))
            Assert.Throws<InvalidOperationException>(() => lease.Stage(b.Doc, b.DirectNotes, 0));
        Assert.Equal(1, b.Doc.PublicationRevision);
        Assert.Empty(b.Midi.Notes);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(current, _slot.Query());
    }

    [Fact]
    public void ClonedFilesInDifferentProgramRootCannotBeReadReplacedOrCleared()
    {
        using Song source = new();
        var id = source.Note();
        var current = Send(source, source.DirectNotes, id);
        using var files = new MusicSlotFiles(_paths);
        var destination = MidoraProgramData.Resolve(Directory.CreateDirectory(Path.Combine(_root, "second")).FullName);
        MidoraProgramData.EnsureReadyAndProbe(destination);
        var peer = new MusicSlot(destination);
        using var copy = new MusicSlotFiles(destination);
        foreach (string path in Directory.GetFiles(files.Data))
        {
            using var output = copy.Create(Path.Combine(copy.Data, Path.GetFileName(path)));
            output.Write(File.ReadAllBytes(path));
        }
        Assert.Throws<InvalidDataException>(() => peer.Query());
        Assert.Throws<InvalidDataException>(() => peer.Acquire(current.Change));
        Assert.Throws<InvalidDataException>(() => peer.Clear(current.Change));
        using var frozen = FrozenMusic.Capture(source.Doc, source.DirectNotes, [id]);
        Assert.Throws<InvalidDataException>(() => peer.Publish(frozen, source.Doc));
        Assert.Equal(2, Directory.GetFiles(copy.Data).Length);
    }

    [Fact]
    public void DeterministicAcrossSpilledMergeAndDenseOrReversedSelection()
    {
        using Song a = new();
        const int count = 65_537;
        MidoraId[] ids = Enumerable.Range(0, count).Select(i => a.Note(i % 4, i % 128, 37, i)).ToArray();
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var context = BulkEditPreparationContext.Enter(resources: resources);
        byte[] Digest(IReadOnlyCollection<MidoraId> selection)
        {
            using var frozen = FrozenMusic.Capture(a.Doc, a.DirectNotes, selection);
            using var file = new MemoryStream();
            var version = MusicCodec.Write(file, Scope, Generation, frozen, default);
            Assert.Equal(count, MusicCodec.Read(file, Scope, version, null, default).Timeline!.Value.Count);
            return version.Digest;
        }
        var dense = Digest(ids.ToHashSet());
        Array.Reverse(ids);
        Assert.Equal(dense, Digest(ids));
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
    }
}
