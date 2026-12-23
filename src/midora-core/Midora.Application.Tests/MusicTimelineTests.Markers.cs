using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    private static MusicEndpoint Markers => MusicEndpoint.Markers;
    private static MidoraId AddMarker(Song song, string name = "A", long tick = 11)
    {
        var marker = new ProjectMarker(song.Project, tick, name);
        song.Project.Conductor.Markers.Add(marker);
        return marker.Id;
    }

    private MusicCurrent SendMarkers(Song song, params MidoraId[] ids)
    {
        using var receipt = CopyRequest(song, Markers, ids).Publish(_slot);
        Assert.Equal(MusicOutcome.Copied, receipt.Complete(song.Doc).Outcome);
        var current = _slot.Query();
        Assert.Null(current.Timeline);
        Assert.Equal(ids.Length, current.Objects!.Value.Count);
        Assert.True(MusicTimelinePolicy.Read(current).Allowed);
        return current;
    }

    [Fact]
    public void MarkerCapabilitiesAreNotBlanketPermissionForConductorEvents()
    {
        var kinds = Enum.GetValues<Kind>();
        Assert.Equal(24, kinds.Length);
        foreach (var kind in kinds)
        {
            var row = MusicCapability.Query(kind);
            Assert.False(string.IsNullOrWhiteSpace(row.CutRequires));
            Assert.False(string.IsNullOrWhiteSpace(row.Target));
            Assert.False(string.IsNullOrWhiteSpace(row.Rejection));
            Assert.NotEqual(MusicPasteEffect.Unchanged, row.Effect);
            Assert.Equal(kind is Kind.Segments or Kind.MidiSegments, row.Source == MusicOriginView.LegacyApi);
            Assert.Equal(kind is Kind.ConductorEvents or Kind.OpaqueMidiEvents or Kind.InstrumentChanges
                or Kind.LogicalParameterLane or Kind.LogicalParameterLaneContent
                or Kind.EventInstrument or Kind.SubVoice or Kind.LogicalParameterDefinition or Kind.LogicalParameterMapping
                or Kind.MappingChain or Kind.MappingStep or Kind.MappingFunction or Kind.ValueCurveContent or Kind.EnvelopePreset
                or Kind.Segments or Kind.MidiSegments or Kind.ArrangementSegments or Kind.LogicalTrack or Kind.PureMidiTrack or Kind.MixedTracks
                ? 3 : 2, row.Protocol);
        }
        using Song song = new(), prior = new();
        var original = Send(prior, prior.DirectNotes, prior.Note());
        var marker = AddMarker(song);
        song.Project.Conductor.EndMarker = new(song.Project, 12);
        Assert.False(MusicTimelinePolicy.Paste(song.Doc, Markers, original, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Copy(song.Doc, Markers with { Owner = song.Segment.Id }, 1).Allowed);
        Assert.False(MusicTimelinePolicy.Copy(song.Doc, Markers, 1, true, true).Allowed);
        Assert.Throws<InvalidOperationException>(() => CopyRequest(song, Markers));
        foreach (var other in new[] { song.Project.Conductor.EndMarker.Id, song.Project.Conductor.Tempos[0].Id, song.Midi.Id })
        {
            var cut = CutRequest(song, Markers, marker, other);
            Assert.Throws<InvalidOperationException>(() => cut.Publish(_slot));
            Assert.Equal(original, _slot.Query());
            Assert.False(song.Doc.CanUndo);
        }
        var current = SendMarkers(song, marker);
        Assert.False(MusicTimelinePolicy.Read(current with { Timeline = original.Timeline }).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(song.Doc, song.LogicalNotes, current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(song.Doc, Markers, current, 0, playing: true).Allowed);
        var replacement = Send(prior, prior.DirectNotes, prior.Midi.Notes[0].Id);
        Assert.NotEqual(current.Change, replacement.Change);
        Assert.False(_slot.Clear(current.Change));
        Assert.True(_slot.Clear(replacement.Change));
    }

    [Fact]
    public void MarkerPastePreservesSourceOrderUnicodeAndIndependentHistory()
    {
        using Song source = new(), target = new();
        var a = AddMarker(source, "  楽章  ");
        var b = AddMarker(source, "🎵");
        var c = AddMarker(source, "", 17);
        var d = AddMarker(source, "", 17);
        var existing = AddMarker(target, "old", 7);
        var observed = SendMarkers(source, d, b, c, a);
        Assert.True(observed.IsLocal(source.Doc));
        Assert.False(observed.IsLocal(target.Doc));
        long first = target.Project.NextStableId;
        var ids = Insert(target, Markers, 7);
        Assert.Equal(Enumerable.Range(0, 4).Select(i => new MidoraId(first + i)), ids);
        Assert.Equal(["old", "  楽章  ", "🎵", "", ""], target.Project.Conductor.Markers.Select(x => x.Name));
        Assert.Equal([7L, 7, 7, 13, 13], target.Project.Conductor.Markers.Select(x => x.Tick));
        var next = Insert(target, Markers, 7);
        Assert.Empty(ids.Intersect(next));
        Assert.True(_slot.Clear(observed.Change));
        target.Doc.Undo();
        target.Doc.Undo();
        Assert.Equal(existing, Assert.Single(target.Project.Conductor.Markers).Id);
        target.Doc.Redo();
        target.Doc.Redo();
        Assert.True(target.Project.Conductor.Markers.Select(x => x.Id).ToHashSet()
            .SetEquals(ids.Concat(next).Append(existing)));
    }

    [Fact]
    public void SparseMarkerSelectionUsesSourceOrderAndRejectsAnUnrelatedId()
    {
        using Song source = new(), target = new();
        var ids = Enumerable.Range(0, 512).Select(i => AddMarker(source, $"M{i}", i / 2)).ToArray();
        var seen = SendMarkers(source, ids[501], ids[4], ids[500]);
        Assert.Equal(3, Insert(target, Markers, 7).Length);
        Assert.Equal(["M4", "M500", "M501"], target.Project.Conductor.Markers.Select(x => x.Name));
        Assert.Equal([7L, 255, 255], target.Project.Conductor.Markers.Select(x => x.Tick));
        Assert.Throws<InvalidOperationException>(() => CutRequest(source, Markers, ids[501], source.Midi.Id).Publish(_slot));
        Assert.Equal(seen, _slot.Query());
        Assert.Equal(512, source.Project.Conductor.Markers.Count);
        Assert.False(source.Doc.CanUndo);
    }

    [Fact]
    public void MarkerExtremesArePointsNotOneTickDurations()
    {
        using Song source = new(), target = new(), almostFull = new(), wrong = new(240);
        var end = AddMarker(source, tick: long.MaxValue);
        var start = AddMarker(source, tick: 0);
        var current = SendMarkers(source, end);
        Assert.True(MusicTimelinePolicy.Paste(target.Doc, Markers, current, long.MaxValue).Allowed);
        Assert.Single(Insert(target, Markers, long.MaxValue));
        Assert.Equal(long.MaxValue, Assert.Single(target.Project.Conductor.Markers).Tick);
        current = SendMarkers(source, end, start);
        Assert.False(MusicTimelinePolicy.Paste(wrong.Doc, Markers, current, 0, mode: null).Allowed);
        Assert.True(MusicTimelinePolicy.Paste(wrong.Doc, Markers, current, 0).Allowed);
        Assert.False(MusicTimelinePolicy.Paste(target.Doc, Markers, current, 1).Allowed);
        Assert.True(MusicTimelinePolicy.Paste(target.Doc, Markers, current, 0).Allowed);
        almostFull.Project.AdvanceNextStableId(long.MaxValue - 1);
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(almostFull.Doc, Markers, current, 0));
        Assert.False(almostFull.Doc.CanUndo);
        Assert.Equal(long.MaxValue - 1, almostFull.Project.NextStableId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    public void PagedMarkerRoundTripWithNoResidentBudget(int count)
    {
        using Song source = new(), target = new();
        string max = string.Concat(Enumerable.Repeat("🎵", 256));
        string Name(int i) => i == count - 1 ? max : i == 4095 ? "0123456789🎵" : "";
        var ids = Enumerable.Range(0, count).Select(i => AddMarker(source, Name(i), i / 3)).ToArray();
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var seen = SendMarkers(source, ids);
        using (var read = _slot.Acquire(seen.Change))
        using (var data = read.StageMarkers(target.Doc, Markers, 7))
        {
            Assert.Equal(count, data.Count);
            int i = 0;
            foreach (var point in data)
            {
                Assert.Equal(Name(i), point.Text);
                Assert.Equal(i / 3, point.TickOffset);
                i++;
            }
            Assert.Equal(count, i);
        }
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.ResidentBytes);
    }

    [Fact]
    public void MarkerLeaseAndLateFailureAreAtomic()
    {
        using Song source = new(), target = new();
        var ids = Enumerable.Range(0, 4097).Select(i => AddMarker(source, "v", i)).ToArray();
        var first = SendMarkers(source, ids);
        var stale = new MusicPasteRequest(target.Doc, Markers, first, 1);
        var clearing = new MusicSlot(_paths) { Checkpoint = s =>
        {
            if (s == MusicStage.Reading) Assert.True(_slot.Clear(first.Change));
        } };
        using (var prepared = new MusicPasteRequest(target.Doc, Markers, first, 1).Prepare(clearing))
        {
            Assert.True(_slot.Query().Empty);
            Assert.Equal(4097, prepared.ResultIds.Count);
            Assert.Throws<InvalidOperationException>(() => stale.Prepare(clearing));
            Assert.Throws<InvalidOperationException>(() => prepared.Commit(source.Doc));
        }
        var seen = SendMarkers(source, ids);
        using var files = new MusicSlotFiles(_paths);
        var path = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        using (var file = File.Open(path, FileMode.Open))
        {
            file.Position = file.Length - 1;
            file.WriteByte(1);
        }
        Assert.Equal(seen, _slot.Query());
        long firstId = target.Project.NextStableId;
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var request = new MusicPasteRequest(target.Doc, Markers, seen, 1);
        Assert.Throws<InvalidDataException>(() => request.Prepare(_slot));
        Assert.Empty(target.Project.Conductor.Markers);
        Assert.False(target.Doc.CanUndo);
        Assert.Equal(firstId, target.Project.NextStableId);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.SpillBytes);
    }

    [Fact]
    public void MarkerCancellationAndQuotaNeverLoseTheSelectionOrPriorGeneration()
    {
        using Song source = new(), target = new();
        var id = AddMarker(source);
        var seen = SendMarkers(source, id);
        var tiny = new MusicSlot(_paths, seen.Bytes);
        Assert.Throws<IOException>(() => CutRequest(source, Markers, id).Publish(tiny));
        foreach (var stage in Enum.GetValues<MusicStage>())
        {
            using var stop = new CancellationTokenSource();
            var slot = new MusicSlot(_paths) { Checkpoint = point => { if (point == stage) stop.Cancel(); } };
            if (stage is MusicStage.Reading or MusicStage.ReadComplete)
            {
                var paste = new MusicPasteRequest(target.Doc, Markers, seen, 4);
                Assert.ThrowsAny<OperationCanceledException>(() => paste.Prepare(slot, stop.Token));
            }
            else if (stage == MusicStage.Switched)
            {
                using var receipt = CutRequest(source, Markers, id).Publish(slot, stop.Token);
                Assert.Equal(MusicOutcome.CopiedNotCut, receipt.Complete(source.Doc).Outcome);
                Assert.NotEqual(seen.Change, slot.Query().Change);
                seen = slot.Query();
            }
            else Assert.ThrowsAny<OperationCanceledException>(() => CutRequest(source, Markers, id)
                .Publish(slot, stop.Token));
            Assert.Equal(seen, _slot.Query());
            Assert.Single(source.Project.Conductor.Markers);
            Assert.False(source.Doc.CanUndo);
            Assert.False(target.Doc.CanUndo);
        }
    }

    private static (byte[] Bytes, MusicVersion Version) MarkerBytes()
    {
        using Song source = new();
        var a = AddMarker(source, "A");
        var b = AddMarker(source, "B");
        using var frozen = FrozenMarkers.Capture(source.Doc, new[] { b, a }.ToFrozenSet(), default, null);
        using MemoryStream file = new();
        MusicVersion version = MusicCodec.Write(file, Scope, Generation, frozen, default);
        byte[] bytes = file.ToArray();
        new Guid("00000001-0203-0405-0607-08090a0b0c0d").TryWriteBytes(bytes.AsSpan(72));
        return (bytes, Resign(bytes, version));
    }

    [Fact]
    public void MarkerGoldenAndVersionIsolation()
    {
        var (bytes, version) = MarkerBytes();
        using var file = new MemoryStream(bytes);
        var layout = MusicCodec.Read(file, Scope, version, null, default);
        Assert.Equal(2, layout.Objects!.Value.Count);
        Assert.Equal(1280, bytes.Length);
        Assert.Throws<NotSupportedException>(() => MusicCodec.Read(file, Scope, version, null, default, fixture: true));
        Assert.Equal("8ED79D0D3712B8DA67BE11F28CEE86313C61928D551F0145A9D6D4D7B414412D", Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Fact]
    public void MarkerHeaderAndResignedDirectoryOrDataCannotChangeMeaning()
    {
        var (good, original) = MarkerBytes();
        const int root = 1104, data = 1216;
        (int Offset, int Value)[] badFields =
        [
            (8, 2), (12, 1), (16, 7), (20, 0x3101), (88, -1), (92, 0), (104, -1),
            (120, 0), (124, 3), (128, int.MaxValue), (136, 8), (140, 2), (144, 2), (152, 0),
            (168, 6), (176, 1), (208, int.MaxValue), (232, 9), (264, 0),
            (root, 0), (root + 4, 3), (root + 8, 0x3101), (root + 12, 1), (root + 16, 4),
            (root + 20, 1), (data, 1), (data + 8, 2), (data + 12, 1), (data + 16, 1025),
            (data + 20, 0xff), (data + 20, 10), (data + 24, 1), (data + 32, 1),
            (data + 40, 1), (data + 44, 0), (data + 48, 13)
        ];
        foreach (var (offset, value) in badFields)
        {
            byte[] bytes = (byte[])good.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            var version = ResignMarkerPair(bytes, original);
            using var stream = new MemoryStream(bytes);
            var error = Record.Exception(() => MusicCodec.Read(stream, Scope, version, null, default));
            Assert.True(error is InvalidDataException or NotSupportedException, $"Offset {offset}: {error}");
        }
        using var shortFile = new MemoryStream(good[..^1]);
        Assert.Throws<InvalidDataException>(() => MusicCodec.Read(shortFile, Scope, original, null, default));
    }

    // Fixed fixture: single directory entry, no links, two one-cell markers.
    private static MusicVersion ResignMarkerPair(byte[] bytes, MusicVersion version)
    {
        Assert.Equal(1280, bytes.Length);
        SHA256.HashData(bytes.AsSpan(1104, 32), bytes.AsSpan(1072, 32));
        SHA256.HashData(bytes.AsSpan(1216, 64), bytes.AsSpan(1184, 32));
        SHA256.HashData([.. bytes.AsSpan(1024, 80), .. bytes.AsSpan(1136, 80)], bytes.AsSpan(272, 32));
        return Resign(bytes, version);
    }
}
