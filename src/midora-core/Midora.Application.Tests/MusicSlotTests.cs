using System.Runtime.Versioning;
using Midora.Domain;
using Midora.Playback;
using Midora.Application.MusicClipboard;
using Midora.Common;

namespace Midora.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class MusicSlotTests : IDisposable
{
    private readonly string _fixture = Path.Combine(AppContext.BaseDirectory, $"music-{Guid.NewGuid():N}");
    private readonly MidoraProgramDataPaths _paths;
    private readonly MusicSlot _slot;

    public MusicSlotTests()
    {
        Directory.CreateDirectory(_fixture);
        _paths = MidoraProgramData.Resolve(_fixture);
        MidoraProgramData.EnsureReadyAndProbe(_paths);
        _slot = new(_paths, fixture: true);
    }

    public void Dispose() => Directory.Delete(_fixture, true);

    private sealed class Sequence(int count = 1, int seed = 0)
        : MusicSource(new(Guid.NewGuid(), 480, 0, 0, 100, count))
    {
        internal override MusicNote NoteAt(int i) => new(i % 99, 1, (byte)(seed + i % 50), 127, 28, 0);
    }

    private MusicPublication Copy(int seed = 0) => _slot.Publish(new Sequence(4097, seed), () => true);

    [Fact]
    public void PublishClearAndKeepExistingReaders()
    {
        Assert.True(_slot.Query().Empty);
        var first = Copy();
        Assert.Equal(MusicOutcome.Copied, first.Outcome);
        var peer = new MusicSlot(_paths, fixture: true);
        using var old = peer.Acquire();
        var second = Copy(2);
        Assert.False(_slot.Clear(first.Change));
        Assert.True(_slot.Clear(second.Change));
        Assert.False(_slot.Clear(second.Change));
        Assert.Throws<InvalidOperationException>(() => _slot.Acquire());
        Assert.Equal(4097, old.Decode().Notes);
        using var files = new MusicSlotFiles(_paths);
        Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        old.Dispose();
        Assert.Empty(Directory.GetFiles(files.Data, "*.music"));
        Assert.Empty(Directory.GetFiles(files.Work));
    }

    private sealed class Stage : MusicStaging
    {
        internal int Notes;
        internal bool Released;
        internal override void Note(MusicNote note) => Notes++;
        public override void Dispose() => Released = true;
    }

    [Fact]
    public void LastPageFailureDoesNotCommitOrBlockReuse()
    {
        Copy();
        using var files = new MusicSlotFiles(_paths);
        string path = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        using (var stream = File.Open(path, FileMode.Open))
        {
            stream.Position = stream.Length - 1;
            stream.WriteByte(99);
        }
        int commits = 0;
        Stage stage = new();
        Assert.Throws<InvalidDataException>(() => _slot.Paste(() => stage, () => true, _ => commits++));
        Assert.True(stage.Released);
        Assert.Equal(4096, stage.Notes);
        Assert.Equal(0, commits);
        Assert.False(_slot.Query().Empty);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void DetachedTargetRevisionAndIndependentHistory()
    {
        Copy();
        var history = new Stack<int>();
        Assert.Throws<InvalidOperationException>(() => _slot.Paste(() => new Stage(), () => false,
            stage => history.Push(stage.Notes)));
        Assert.Empty(history);
        _slot.Paste(() => new Stage(), () => true, stage => history.Push(stage.Notes));
        Assert.True(_slot.Clear(_slot.Query().Change));
        Assert.Equal(4097, history.Pop());
    }

    [Fact]
    public void FailureBeforeAndAfterCommitHaveDifferentCutOutcomes()
    {
        var start = Copy();
        int deleted = 0;
        var frozen = new Sequence();
        foreach (var fault in new[] { MusicStage.Reserved, MusicStage.FirstPage, MusicStage.Flushed,
            MusicStage.Verified, MusicStage.Placed, MusicStage.BeforeSwitch })
        {
            var test = new MusicSlot(_paths, fixture: true)
            {
                Checkpoint = stage => { if (stage == fault) throw new IOException("Injected failure"); }
            };
            Assert.Throws<IOException>(() => test.Publish(frozen, () => true, default, () => deleted++));
            Assert.Equal(start.Change, _slot.Query().Change);
            Assert.Equal(0, deleted);
        }
        Assert.Throws<InvalidOperationException>(() => _slot.Publish(frozen, () => false, default, () => deleted++));
        Assert.Equal(start.Change, _slot.Query().Change);
        var lost = new MusicSlot(_paths, fixture: true)
        {
            Checkpoint = stage => { if (stage == MusicStage.Switched) throw new IOException(); }
        };
        Assert.Equal(MusicOutcome.PublicationUncertain,
            lost.Publish(frozen, () => true, default, () => deleted++).Outcome);
        Assert.NotEqual(start.Change, _slot.Query().Change);
        Assert.Equal(0, deleted);
        int checks = 0;
        var stale = _slot.Publish(frozen, () => ++checks == 1, default, () => deleted++);
        Assert.Equal(MusicOutcome.CopiedNotCut, stale.Outcome);
        Assert.Equal(0, deleted);
        var result = _slot.Publish(frozen, () => true, default, () => throw new InvalidOperationException());
        Assert.Equal(MusicOutcome.CopiedNotCut, result.Outcome);
        Assert.Equal(result.Change, _slot.Query().Change);
        var success = _slot.Publish(frozen, () => true, default, () => deleted++);
        Assert.Equal(MusicOutcome.Cut, success.Outcome);
        Assert.Equal(1, deleted);
        using var files = new MusicSlotFiles(_paths);
        Assert.Empty(Directory.GetFiles(files.Work));
        Assert.Single(Directory.GetFiles(files.Data, "*.music"));
    }

    [Fact]
    public void CancelDuringWriteReadAndAtCommitBoundary()
    {
        var start = Copy();
        int commits = 0;
        foreach (var cancelAt in new[] { MusicStage.FirstPage, MusicStage.BeforeSwitch, MusicStage.ReadComplete })
        {
            using var cancel = new CancellationTokenSource();
            var slot = new MusicSlot(_paths, fixture: true) { Checkpoint = stage => { if (stage == cancelAt) cancel.Cancel(); } };
            if (cancelAt == MusicStage.ReadComplete)
                Assert.Throws<OperationCanceledException>(() => slot.Paste(() => new Stage(), () => true,
                    _ => commits++, cancel.Token));
            else
                Assert.Throws<OperationCanceledException>(() => slot.Publish(new Sequence(4097), () => true,
                    cancel.Token, () => commits++));
            Assert.Equal(start.Change, _slot.Query().Change);
            Assert.Equal(0, commits);
        }
    }

    [Fact]
    public void SlowReaderAndFailedReclaimCountAgainstQuota()
    {
        var sequence = new Sequence(4097);
        long bytes = MusicCodec.Size(sequence.Layout);
        var limited = new MusicSlot(_paths, 2 * bytes, fixture: true);
        var first = Copy();
        using var files = new MusicSlotFiles(_paths);
        using var held = _slot.Acquire();
        Assert.Throws<IOException>(() => _slot.Acquire());
        Assert.Throws<IOException>(() => new MusicSlot(_paths, 2 * bytes - 1, fixture: true).Publish(sequence, () => true));
        Assert.Equal(first.Change, _slot.Query().Change);
        var second = limited.Publish(sequence, () => true);
        Assert.Throws<IOException>(() => limited.Publish(sequence, () => true));
        Assert.Equal(second.Change, _slot.Query().Change);
        Assert.Equal(4097, held.Decode().Notes);
        held.Dispose();
        Assert.Equal(MusicOutcome.Copied, limited.Publish(sequence, () => true).Outcome);
        using var block = File.Open(Assert.Single(Directory.GetFiles(files.Data, "*.music")),
            FileMode.Open, FileAccess.Read, FileShare.Read);
        limited.Publish(sequence, () => true);
        Assert.Throws<IOException>(() => limited.Publish(sequence, () => true));
        block.Dispose();
        Assert.True(limited.Collect() > 0);
        Assert.Equal(0, limited.Collect());
    }

    [Fact]
    public void CannotTreatForeignTreeAsLocalOrCollectUnknownObjects()
    {
        var change = Copy();
        using var f = new MusicSlotFiles(_paths);
        string foreign = Path.Combine(_fixture, "other");
        Directory.CreateDirectory(foreign);
        var paths = MidoraProgramData.Resolve(foreign);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        var peer = new MusicSlot(paths, fixture: true);
        Assert.True(peer.Query().Empty);
        using var g = new MusicSlotFiles(paths);
        foreach (var original in Directory.GetFiles(f.Data))
        {
            using var file = g.Create(Path.Combine(g.Data, Path.GetFileName(original)));
            file.Write(File.ReadAllBytes(original));
        }
        Assert.Throws<InvalidDataException>(() => peer.Query());
        Assert.Throws<InvalidDataException>(() => peer.Clear(change.Change));
        Assert.Throws<InvalidDataException>(() => peer.Publish(new Sequence(), () => true));
        Assert.Throws<InvalidDataException>(() => peer.Collect());
        Assert.Equal(2, Directory.GetFiles(g.Data).Length);
        string unknown = f.Snapshot(Guid.NewGuid());
        using (var u = f.Create(unknown)) u.SetLength(MusicLimits.Header);
        Copy();
        Assert.True(File.Exists(unknown));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("version")]
    public void UnusableCurrentNeverFallsBackOrSweeps(string problem)
    {
        var old = Copy();
        using var f = new MusicSlotFiles(_paths);
        string file = Assert.Single(Directory.GetFiles(f.Data, "*.music"));
        if (problem == "missing") File.Delete(file);
        else
        {
            byte[] bytes = File.ReadAllBytes(f.Index);
            if (problem == "corrupt") bytes[^1]++;
            else bytes[8]++;
            File.WriteAllBytes(f.Index, bytes);
        }
        var before = File.ReadAllBytes(f.Index);
        foreach (var action in new Action[] { () => _slot.Acquire(), () => _slot.Clear(old.Change),
            () => _slot.Collect(), () => Copy() })
        {
            Exception? error = Record.Exception(action);
            Assert.True(error is InvalidDataException or FileNotFoundException or NotSupportedException);
            Assert.Equal(before, File.ReadAllBytes(f.Index));
            Assert.Equal(problem != "missing", File.Exists(file));
        }
    }

    [Fact]
    public void UnexpectedAclFailsClosed()
    {
        Copy();
        using var f = new MusicSlotFiles(_paths);
        var info = new DirectoryInfo(f.Data);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(false, true);
        info.SetAccessControl(security);
        Assert.Throws<UnauthorizedAccessException>(() => _slot.Query());
        Assert.Throws<UnauthorizedAccessException>(() => _slot.Collect());
        Assert.Throws<UnauthorizedAccessException>(() => Copy());
    }

    [Fact]
    public void MissingIndexCannotReclassifyACommittedGeneration()
    {
        Copy();
        using var f = new MusicSlotFiles(_paths);
        string file = Assert.Single(Directory.GetFiles(f.Data, "*.music"));
        File.Delete(f.Index);
        Assert.Throws<InvalidDataException>(() => _slot.Query());
        Assert.Throws<InvalidDataException>(() => _slot.Collect());
        Assert.Throws<InvalidDataException>(() => Copy());
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ProtectedBetweenVerificationAndPublication()
    {
        using var f = new MusicSlotFiles(_paths);
        bool guarded = false;
        var test = new MusicSlot(_paths, fixture: true)
        {
            Checkpoint = stage =>
            {
                if (stage != MusicStage.Placed) return;
                string file = Assert.Single(Directory.GetFiles(f.Data, "*.music"));
                Assert.Throws<IOException>(() =>
                {
                    using var writer = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    writer.WriteByte(0);
                });
                guarded = true;
            }
        };
        Assert.Equal(MusicOutcome.Copied, test.Publish(new Sequence(), () => true).Outcome);
        Assert.True(guarded);
        using var read = _slot.Acquire();
        Assert.Equal(1, read.Decode().Notes);
    }

    private sealed class BadData(string problem) : MusicSource(new(Guid.NewGuid(), 480, 0, 0, long.MaxValue,
        1, 1, 3, 2, 2))
    {
        internal override MusicNote NoteAt(int index) => problem switch
        {
            "overflow" => new(long.MaxValue - 2, 3, 0, 1, 127, 1),
            "key" => new(0, 1, 128, 127, 127, 1),
            "node" => new(0, 1, 0, 127, 0, 4),
            _ => new(0, 1, 0, 127, 127, 1)
        };
        internal override MusicPoint PointAt(int index) =>
            new(1, problem == "point" ? double.NaN : -0d, 0);
        internal override MusicEdge EdgeAt(int index) => problem switch
        {
            "cycle" => new(2, 2),
            "forward" => new(2, 3),
            "duplicate" => new(2, 1),
            _ => new(index + 2, 1)
        };
        internal override int ReadBlob(int offset, Span<byte> destination) => problem == "short" ? 1 : 2;
    }

    [Theory]
    [InlineData("overflow")]
    [InlineData("key")]
    [InlineData("node")]
    [InlineData("point")]
    [InlineData("cycle")]
    [InlineData("forward")]
    [InlineData("duplicate")]
    [InlineData("short")]
    public void MalformedTypedSourceNeverPublishes(string problem)
    {
        var first = Copy();
        Assert.Throws<InvalidDataException>(() => _slot.Publish(new BadData(problem), () => true));
        Assert.Equal(first.Change, _slot.Query().Change);
        using var files = new MusicSlotFiles(_paths);
        Assert.Empty(Directory.GetFiles(files.Work));
    }

    // Test-only adapter: use the product's real frozen transfer, command preparation and history.
    private sealed class FrozenNotes(IReadOnlyList<LogicalNoteClipboardSnapshot> notes)
        : MusicSource(new(Guid.NewGuid(), 192, 0, 0, 10000, notes.Count))
    {
        internal override MusicNote NoteAt(int i)
        {
            var row = notes[i];
            return new(row.StartOffset, row.LengthTicks, (byte)row.Note, (byte)row.Velocity, 0, 0);
        }
    }

    private sealed class NoteDraft : MusicStaging
    {
        internal readonly List<LogicalNoteClipboardSnapshot> Notes = [];
        internal override void Note(MusicNote note) =>
            Notes.Add(new(note.Tick, note.Gate, note.Key, note.Velocity));
    }

    [Fact]
    public void PreparedCutAndTargetHistoryDoNotRetainSharedFiles()
    {
        static ProjectDocumentSession Create(out ProjectCompilationSession compilation)
        {
            var project = new MidoraProject(192);
            var instrument = EventInstrumentLibrary.Create(project, "test");
            LogicalTrack track = new(project) { Name = "test" };
            ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
            track.Segments.Add(new Segment(project) { LengthTicks = 100_000 });
            compilation = new ProjectCompilationSession(project);
            return new ProjectDocumentSession(compilation);
        }

        using (var source = Create(out var sourceCompilation))
        using (sourceCompilation)
        {
            var segment = source.Project.Tracks[0].Segments[0];
            segment.Notes.AddRange(Enumerable.Range(0, 4097).Select(i => new LogicalNote(source.Project)
                { StartTick = i * 2, LengthTicks = 1, Note = i % 128, Velocity = 100 }));
            var ids = segment.Notes.Select(n => n.Id).ToArray();
            using var draft = ProjectObjectClipboard.PrepareTransfer(source,
                () => ProjectObjectClipboard.CopyLogicalNotes(source, segment.Id, ids),
                ProjectDomainEditCommands.DeleteLogicalNotes(segment.Id, ids));
            var frozen = new FrozenNotes(((LogicalNoteClipboardData)draft.Payload.Data).Notes);
            var result = _slot.Publish(frozen, () => { draft.ValidatePublication(source); return true; },
                deleteSource: () => source.ExecutePrepared(draft.Deletion!));
            Assert.Equal(MusicOutcome.Cut, result.Outcome);
            Assert.Empty(source.Project.Tracks[0].Segments[0].Notes);
            source.Undo();
            Assert.Equal(ids, source.Project.Tracks[0].Segments[0].Notes.Select(n => n.Id));
        }

        using var target = Create(out var targetCompilation);
        using (targetCompilation)
        {
            var revision = target.PublicationRevision;
            _slot.Paste(() => new NoteDraft(), () => revision == target.PublicationRevision, draft =>
            {
                using ProjectObjectClipboardPayload payload = new(target.ClipboardSessionIdentity,
                    ProjectObjectClipboardKind.LogicalNotes, draft.Notes.Count, "test", new LogicalNoteClipboardData(draft.Notes));
                using var prepared = target.PrepareEdit(ProjectObjectClipboard.CreatePasteLogicalNotesCommand(
                    target, payload, target.Project.Tracks[0].Segments[0].Id, 400));
                target.ExecutePrepared(prepared);
            });
            Assert.True(_slot.Clear(_slot.Query().Change));
            using var files = new MusicSlotFiles(_paths);
            Assert.Empty(Directory.GetFiles(files.Data, "*.music"));
            Assert.Single(target.History);
            target.Undo();
            Assert.Empty(target.Project.Tracks[0].Segments[0].Notes);
            target.Redo();
            var notes = target.Project.Tracks[0].Segments[0].Notes;
            Assert.Equal(4097, notes.Count);
            Assert.Equal(400, notes.Min(n => n.StartTick));
            Assert.Equal(8592, notes.Max(n => n.StartTick));
        }
    }

    [Fact]
    public async Task StartupProbeDoesNotRequireAnInterpretableCurrentOrEraseIt()
    {
        _slot.EnsureStorageReady();
        using var f = new MusicSlotFiles(_paths);
        Assert.Empty(Directory.GetFiles(f.Work));
        Copy();
        File.WriteAllBytes(f.Index, [1, 2, 3]);
        _slot.EnsureStorageReady();
        await _slot.MaintainAfterStartupAsync(default);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(f.Index));
        Assert.Single(Directory.GetFiles(f.Data, "*.music"));
        Assert.Empty(Directory.GetFiles(f.Work));
        Assert.Throws<InvalidDataException>(() => _slot.Query());
    }
}
