using System.Buffers.Binary;
using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Direct = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Fact]
    public void SharedOpaqueRehashedBadLengthTypeOrPaddingCannotAuthorizePayloadAllocation()
    {
        using Song a = new();
        var id = ImportedEvent(a, 15, OpaqueMidiEventKind.Meta, [1, 255, 0], 0, 127);
        using var context = BulkEditPreparationContext.Enter(project: a.Project);
        var writer = new MusicEventWriter(a.Doc, a.Doc.PublicationRevision, context);
        using var source = writer.Opaque(a.Midi, new[] { id }.ToFrozenSet());
        using MemoryStream stream = new();
        var version = MusicCodec.Write(stream, Scope, Generation, source, default);
        byte[] good = stream.ToArray();
        Assert.Equal(1280, good.Length);
        foreach (var (offset, value) in new[] { (8, 0), (12, 111), (16, -1), (16, 0x0fff_ffff), (16, int.MaxValue),
            (20, 1), (28, -1), (36, 255) })
        {
            byte[] bytes = (byte[])good.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1216 + offset), value);
            var resigned = ResignMarkerPair(bytes, version);
            using var file = new MemoryStream(bytes);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(file, Scope, resigned, null, default));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedParentMemberReferencesMustBelongToOneTickAndOneOwner(bool template)
    {
        using Song a = new();
        var ids = AddGroup(a, template);
        if (template)
        {
            a.Voice.Events[0].Tick++;
            Assert.Throws<InvalidOperationException>(() =>
                InstrumentChangeCopies.Capture(a.Voice.InstrumentChanges, a.Voice.Events.CreateQuerySnapshot()).ToArray());
        }
        else
        {
            a.Midi.ChannelEvents[1].Data1 = 11;
            Assert.Throws<InvalidOperationException>(() =>
                InstrumentChangeCopies.Capture(a.Midi.InstrumentChanges, a.Midi.ChannelEvents.CreateObjectSource()).ToArray());
        }
        long first = ids.Min(x => x.Value);
        var row = new InstrumentChangeClipboardRecord(0, template ? -1 : 1, ids.Length - 1);
        InstrumentChangeSet Restore(params InstrumentChangeClipboardRecord[] rows) =>
            InstrumentChangeCopies.Restore(a.Project, rows, first, !template, _ => true);
        Assert.Throws<InvalidDataException>(() => Restore(row with { BankOrdinal = -1 }));
        Assert.Throws<InvalidDataException>(() => Restore(row with { ProgramOrdinal = int.MaxValue }));
        Assert.Throws<InvalidDataException>(() => Restore(row with { LsbOrdinal = template ? 1 : -1 }));
        Assert.Throws<ArgumentException>(() => Restore(row, row));
    }

    [Fact]
    public void SharedLegacyCandidateMayNotCutAGroupOrAnUnpairedMessage()
    {
        using Song a = new();
        var group = AddGroup(a, false);
        var single = a.Event(Direct.NoteOff, 64, 20);
        foreach (var ids in new[] { group, [single] })
        {
            var cut = new MusicCopyRequest(a.Doc, a.Events, ids.ToFrozenSet(), cut: true, timelineOnly: true);
            if (ids.Length == 1) Assert.Throws<InvalidDataException>(() => cut.Publish(_slot));
            else Assert.Throws<InvalidOperationException>(() => cut.Publish(_slot));
            Assert.True(_slot.Query().Empty);
            Assert.False(a.Doc.CanUndo);
        }
    }

    private sealed class CancelOnLastPage(CancellationTokenSource stop) : IProgress<TimelineEditPreparationProgress>
    {
        public void Report(TimelineEditPreparationProgress value)
        {
            if (value.Detail == "Receiving music clipboard" && value.Total > 4096 && value.Completed == value.Total)
                stop.Cancel();
        }
    }

    [Fact]
    public void SharedOpaqueLateCancelQuotaAndCorruptTailDoNotPublishOrRetainSpill()
    {
        using Song a = new(), b = new();
        var prev = SendMarkers(b, AddMarker(b));
        var id = ImportedEvent(a, 8, OpaqueMidiEventKind.SystemExclusive, new byte[4096 * 32 + 11], 0);
        var tiny = new MusicSlot(_paths, prev.Bytes);
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var context = BulkEditPreparationContext.Enter(resources: resources);
        Assert.Throws<IOException>(() => CutRequest(a, Imported(a), id).Publish(tiny));
        Assert.Equal(prev, _slot.Query());
        Assert.Single(CurrentMidi(a).OpaqueEvents);
        var current = Share(a, Imported(a), id);
        long first = b.Project.NextStableId;
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            new MusicPasteRequest(b.Doc, Imported(b), current, 4).Prepare(_slot, cancel.Token, new CancelOnLastPage(cancel)));
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        using var files = new MusicSlotFiles(_paths);
        _slot.Collect();
        using (var file = File.Open(Assert.Single(Directory.GetFiles(files.Data, "*.music")), FileMode.Open))
        {
            file.Position = file.Length - 1;
            file.WriteByte(255);
        }
        Assert.Throws<InvalidDataException>(() => new MusicPasteRequest(b.Doc, Imported(b), current, 4).Prepare(_slot));
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(first, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
        Assert.Empty(CurrentMidi(b).OpaqueEvents);
    }

    [Fact]
    public async Task SharedBothGroupFormatsReopenWithOneAssociationAndNoDuplicateMessages()
    {
        using Song source = new(), b = new();
        var ids = AddGroup(source, false);
        var original = source.Midi.InstrumentChanges.Values.Single();
        var unrelated = source.Event(Direct.ControlChange, 11, 8, 8);
        var seen = Share(source, Groups(source), ids);
        Assert.Throws<InvalidOperationException>(() => CutRequest(source, source.Events, [.. ids, unrelated]).Publish(_slot));
        Assert.Equal(seen, _slot.Query());
        Assert.False(source.Doc.CanUndo);
        var direct = Insert(b, Groups(b), 6);
        var template = Insert(b, Groups(b, true), 7);
        var package = new Persistence.MidoraProjectPackageV1("1.0.0-dev",
            instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
        string path = Path.Combine(_root, "roundtrip.midora");
        await package.SaveCopyAsync(b.Project, path);
        using var reopened = (await package.OpenAsync(path)).Project;
        using var compiler = new Compiler.MidoraCompiler();
        var compiled = compiler.CompileFull(reopened);
        Assert.True(compiled.IsConsumable, string.Join("\n", compiled.Diagnostics));
        var midi = reopened.PureMidiTracks.Single().Segments.Single();
        var voice = reopened.EventInstruments.Single(i => i.Id == b.Instrument.Id).SubVoices.Single();
        Assert.Equal(direct.Order(), midi.ChannelEvents.Select(e => e.Id).Order());
        Assert.Equal(template.Order(), voice.Events.Select(e => e.Id).Order());
        Assert.Equal(direct.Order(), Assert.Single(midi.InstrumentChanges.Values).MemberIds.Order());
        Assert.Equal(template.Order(), Assert.Single(voice.InstrumentChanges.Values).MemberIds.Order());
        Assert.Equal(original, Assert.Single(source.Midi.InstrumentChanges.Values));
    }

    [Fact]
    public void SharedWholeRawUnwrappedIsNotInferredAndBrokenWrapperCannotBeCut()
    {
        using Song a = new(), b = new();
        var ids = AddGroup(a, false);
        var group = a.Midi.InstrumentChanges;
        a.Midi.InstrumentChanges = InstrumentChangeSet.Empty;
        var seen = Share(a, a.Events, ids);
        Assert.Null(seen.Objects);
        Assert.Equal(3, Insert(b, b.Events, 12).Length);
        Assert.Equal(0, CurrentMidi(b).InstrumentChanges.Count);
        a.Midi.InstrumentChanges = group;
        a.Midi.ChannelEvents[1].Tick++;
        Assert.Throws<InvalidOperationException>(() => CutRequest(a, Groups(a), ids).Publish(_slot));
        Assert.Equal(seen, _slot.Query());
        Assert.False(a.Doc.CanUndo);
    }

    [Fact]
    public void SharedTemplateGroupMayExtendLocallyButNotRemotely()
    {
        using Song a = new(), b = new();
        var members = AddGroup(a, true);
        var seen = Share(a, Groups(a, true), members);
        long end = a.Instrument.TemplateLengthTicks;
        Assert.False(MusicTimelinePolicy.Paste(b.Doc, Groups(b, true), seen, end).Allowed);
        Assert.Equal(2, Insert(a, a.OtherEvents with { Family = Kind.InstrumentChanges }, 0).Length);
        a.Doc.Undo();
        Assert.Equal(2, Insert(a, Groups(a, true), end).Length);
        long Length() => a.Project.EventInstruments.Single(i => i.Id == a.Instrument.Id).TemplateLengthTicks;
        Assert.Equal(end + 1, Length());
        a.Doc.Undo();
        Assert.Equal(end, Length());
    }
}
