using System.Buffers.Binary;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Midora.Playback;
using Role = Midora.Application.MusicClipboard.MusicRole;
using Tag = Midora.Application.MusicClipboard.MusicType;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Fact]
    public void MusicGraphProvesOwnershipAndReservesMissingSymbolsWithoutPlaceholderObjects()
    {
        MusicRun[] runs =
        [
            new(1, 1, Tag.Definition, 0, Role.Root), new(2, 1, Tag.Definition, 0, Role.Root),
            new(3, 1, Tag.Step, 1, Role.Owned), new(4, 1, Tag.Step, 1, Role.Owned),
            new(5, 1, Tag.Function, 2, Role.Owned), new(6, 1, Tag.Function, 0, Role.Missing)
        ];
        MusicLink a = new(3, MusicField.Function, 6, Tag.Function), b = a with { From = 4 };
        var graph = MusicGraph.Validate(runs, [a, b]);
        Assert.Equal(new MusicGraph(2, 6, 1), graph);
        MusicAllocation map = graph.Plan(100);
        Assert.Equal(105, map.Resolve(a.To).Value);
        Assert.Equal(map.Resolve(a.To), map.Resolve(b.To));
        Assert.Equal(106, map.Next);
        Assert.Throws<InvalidDataException>(() => map.Resolve(0));
        Assert.Throws<InvalidDataException>(() => map.Resolve(7));
        Assert.Throws<InvalidOperationException>(() => graph.Plan(long.MaxValue - 5));
        Assert.Equal(long.MaxValue, graph.Plan(long.MaxValue - 6).Next);

        foreach (var invalid in new[] { a with { From = 2 }, a with { From = 999 }, a with { To = 0 },
            a with { To = 5 }, a with { To = 7 }, a with { Field = (MusicField)999 }, a with { Expected = Tag.Definition } })
            Assert.Throws<InvalidDataException>(() => MusicGraph.Validate(runs, [invalid, b]));
        Assert.Throws<InvalidDataException>(() => MusicGraph.Validate(runs, []));
        Assert.Throws<InvalidDataException>(() => MusicGraph.Validate(runs, [a, a]));
        Assert.Throws<InvalidDataException>(() => MusicGraph.Validate(runs, [b, a]));
        foreach (var invalid in new[] { runs[2] with { First = 2 }, runs[2] with { First = 5 },
            runs[2] with { Owner = 4 }, runs[2] with { Owner = 3 }, runs[2] with { Type = (Tag)42 } })
            Assert.Throws<InvalidDataException>(() => MusicGraph.Validate(
                [runs[0], runs[1], invalid, .. runs[3..]], [a, b]));
        var huge = MusicGraph.Validate([new(1, 100_000_000, Tag.Marker, 0, Role.Root)], []);
        Assert.Equal(100_000_000, huge.Plan(1).Resolve(100_000_000).Value);
    }

    [Fact]
    public void MusicSymbolsUseAllFourIdentityFieldsAndBoundedMergeInRequestOrder()
    {
        var session = Guid.NewGuid();
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        MusicIdentity first = new(session, Tag.Function, new(10), new(1));
        var second = first with { Owner = new(20) };
        var third = first with { Type = Tag.Step };
        MusicSymbol[] declarations = [new(second, 1), new(third, 3), new(first, 6, true)];
        using (var resolved = MusicIdentityIndex.Resolve(session, declarations, [first, third, second, first], resources))
            Assert.Equal([new MusicResolution(0, 6, true), new(1, 3, false), new(2, 1, false),
                new(3, 6, true)], resolved.ToArray());
        Assert.Throws<InvalidDataException>(() => MusicIdentityIndex.Resolve(session,
            [.. declarations, new(first, 7)], [], resources));
        Assert.Throws<InvalidDataException>(() => MusicIdentityIndex.Resolve(session, declarations,
            [first with { Session = Guid.NewGuid() }], resources));
        Assert.Throws<InvalidDataException>(() => MusicIdentityIndex.Resolve(session, declarations,
            [first with { Id = new(2) }], resources));
        Assert.Throws<InvalidDataException>(() => MusicIdentityIndex.Resolve(session, declarations,
            [first with { Owner = new(11) }], resources));
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
    }

    [Fact]
    public void RepeatedMusicReferencesSurviveExternalMergeAndReleaseTheRuns()
    {
        const int count = 65_537;
        var session = Guid.NewGuid();
        var resources = new BoundedEditResources(new(maximumResidentBytes: 0), _paths.CompilerRunsDirectory);
        var symbol = new MusicIdentity(session, Tag.Function, new(10), new(12));
        var other = symbol with { Owner = new(11) };
        var references = Enumerable.Range(0, count).Select(i => i % 2 == 0 ? other : symbol);
        using (var resolved = MusicIdentityIndex.Resolve(session,
            [new(symbol, 2), new(other, 3, true)], references, resources))
        {
            int index = 0;
            foreach (var reference in resolved.ReadValues(default))
            {
                bool missing = index % 2 == 0;
                Assert.Equal(new MusicResolution(index++, missing ? 3 : 2, missing), reference);
            }
            Assert.Equal(count, index);
        }
        Assert.True(resources.PeakSpillBytes > 0);
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.WorkingBytes);
    }

    [Fact]
    public async Task MusicOriginRequiresLiveReceiptEvenAfterSaveCopyAndReopen()
    {
        using Song source = new();
        var id = AddMarker(source);
        string file = Path.Combine(_root, "same.midora");
        var package = new Midora.Persistence.MidoraProjectPackageV1("1.0.0-dev",
            instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
        await package.SaveCopyAsync(source.Project, file);
        var issued = SendMarkers(source, id);
        Assert.True(new MusicSlot(_paths).Query().IsLocal(source.Doc));
        using var project = (await package.OpenAsync(file)).Project;
        using var compilation = new ProjectCompilationSession(project);
        using var reopened = new ProjectDocumentSession(compilation);
        Assert.Equal(id, project.Conductor.Markers[0].Id);
        Assert.False(issued.IsLocal(reopened));
        var untrusted = new MusicCurrent(issued.Change, false, issued.Bytes, Objects: issued.Objects);
        Assert.False(untrusted.IsLocal(source.Doc));

        // Rewrite the session, then recalculate *all* affected hashes. An index
        // signature is an integrity check, never proof of the publishing document.
        using var files = new MusicSlotFiles(_paths);
        MusicVersion version;
        using (var index = files.Open(files.Index))
            version = MusicCodec.ReadIndex(index, files.Scope);
        string path = files.Snapshot(version.Generation);
        var bytes = File.ReadAllBytes(path);
        reopened.MusicSessionId.TryWriteBytes(bytes.AsSpan(72));
        File.WriteAllBytes(files.Index, MusicCodec.Index(files.Scope, Resign(bytes, version)));
        File.WriteAllBytes(path, bytes);
        var stale = new MusicPasteRequest(reopened, Markers, issued, 10);
        Assert.Throws<InvalidOperationException>(() => stale.Prepare(_slot));
        Assert.False(_slot.Clear(issued));
        var spoof = _slot.Query();
        Assert.False(spoof.IsLocal(source.Doc));
        Assert.False(spoof.IsLocal(reopened));
        Assert.True(MusicTimelinePolicy.Paste(reopened, Markers, spoof, 100).Allowed);
        using var prepared = new MusicPasteRequest(reopened, Markers, spoof, 100).Prepare(_slot);
        Assert.NotEqual(id, Assert.Single(prepared.ResultIds));
        Assert.True(prepared.Commit(reopened).Changed);
        Assert.Equal(2, project.Conductor.Markers.Count);
    }

    [Fact]
    public void SameHeaderFieldsWithChangedContentsInvalidateTheObservedReceipt()
    {
        using Song source = new(), target = new();
        var issued = SendMarkers(source, AddMarker(source, "A"), AddMarker(source, "B"));
        using var files = new MusicSlotFiles(_paths);
        MusicVersion version;
        using (var index = files.Open(files.Index)) version = MusicCodec.ReadIndex(index, files.Scope);
        string path = files.Snapshot(version.Generation);
        byte[] bytes = File.ReadAllBytes(path);
        bytes[1216 + 20] = (byte)'X';
        File.WriteAllBytes(files.Index, MusicCodec.Index(files.Scope, ResignMarkerPair(bytes, version)));
        File.WriteAllBytes(path, bytes);
        var changed = _slot.Query();
        Assert.Equal(issued.Change, changed.Change);
        Assert.Equal(issued.Objects, changed.Objects);
        Assert.False(changed.IsLocal(source.Doc));
        Assert.False(_slot.Clear(issued));
        Assert.Throws<InvalidOperationException>(() => new MusicPasteRequest(target.Doc, Markers, issued, 0).Prepare(_slot));
        Assert.False(target.Doc.CanUndo);
        Insert(target, Markers, 0);
        Assert.Equal(["X", "B"], target.Project.Conductor.Markers.Select(x => x.Name));
    }

    [Fact]
    public void MusicUnknownGenerationIsNotReadClearedOverwrittenOrCollected()
    {
        using Song source = new();
        var marker = AddMarker(source);
        var seen = SendMarkers(source, marker);
        using var files = new MusicSlotFiles(_paths);
        MusicVersion version;
        using (var index = files.Open(files.Index)) version = MusicCodec.ReadIndex(index, files.Scope);
        string path = files.Snapshot(version.Generation);
        var original = File.ReadAllBytes(path);
        var unknown = (byte[])original.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(unknown.AsSpan(12), 999);
        var future = Resign(unknown, version);
        File.WriteAllBytes(files.Index, MusicCodec.Index(files.Scope, future));
        File.WriteAllBytes(path, unknown);
        Assert.Throws<NotSupportedException>(() => _slot.Query());
        Assert.Throws<NotSupportedException>(() => _slot.Acquire());
        Assert.Throws<NotSupportedException>(() => _slot.Collect());
        Assert.Throws<NotSupportedException>(() => _slot.Clear(seen.Change));
        Assert.Throws<NotSupportedException>(() => CutRequest(source, Markers, marker).Publish(_slot));
        Assert.Equal(unknown, File.ReadAllBytes(path));
        Assert.Single(source.Project.Conductor.Markers);
        Assert.False(source.Doc.CanUndo);
        File.WriteAllBytes(files.Index, MusicCodec.Index(files.Scope, version));
        File.WriteAllBytes(path, original);
        Guid other = Guid.NewGuid();
        string foreign = files.Snapshot(other);
        other.TryWriteBytes(unknown.AsSpan(56));
        Resign(unknown, version with { Generation = other });
        using (var unexpected = files.Create(foreign)) unexpected.Write(unknown);
        Assert.True(_slot.Clear(seen.Change));
        _slot.Collect();
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void MusicStructuralResultsDoNotRequireOrInventTimelineSelections()
    {
        using Song source = new();
        var id = source.Project.Tracks[0].Id;
        using var edit = source.Doc.PrepareEdit(ProjectDomainEditCommands.RenameLogicalTrack(id, "Other"));
        Assert.Null(edit.PreparedSelection);
        Assert.Throws<InvalidOperationException>(() => MusicPasteResult.Resolve(edit, MusicPasteEffect.Survivors));
        Assert.Throws<InvalidOperationException>(() => MusicPasteResult.Resolve(edit, MusicPasteEffect.NewRoots));
        Assert.Throws<InvalidOperationException>(() => MusicPasteResult.Resolve(edit, MusicPasteEffect.RetainOwner, [id, id]));
        Assert.Equal(id, Assert.Single(MusicPasteResult.Resolve(edit, MusicPasteEffect.RetainOwner, [id]).Ids));
        Assert.Equal(MusicPasteEffect.NewRoots, MusicPasteResult.Resolve(edit, MusicPasteEffect.NewRoots, [id]).Effect);
        using var noChange = source.Doc.PrepareEdit(ProjectDomainEditCommands.RenameLogicalTrack(id, "Track"));
        Assert.Equal(MusicPasteEffect.Unchanged, MusicPasteResult.Resolve(noChange, MusicPasteEffect.RetainOwner).Effect);
        Assert.False(source.Doc.CanUndo);
    }
}
