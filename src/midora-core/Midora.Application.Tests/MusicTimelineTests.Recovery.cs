using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Common.Coordination;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(112)] // Evidence exceeds MAX_PATH even where the payload fits.
    [InlineData(222)] // The per-user storage directory itself is long.
    public void LongPortableRootCanPublishReadAndPreserveDamagedMusic(int rootLength)
    {
        string root = Directory.CreateDirectory(Path.Combine(_root,
            "长目录-" + new string('x', Math.Max(1, rootLength - _root.Length - 5)))).FullName;
        var paths = MidoraProgramData.Resolve(root);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        var slot = new MusicSlot(paths);
        slot.EnsureStorageReady();
        using Song song = new();
        var id = song.Note();
        using var value = FrozenMusic.Capture(song.Doc, song.DirectNotes, [id]);
        Assert.Equal(MusicOutcome.Copied, slot.Publish(value, song.Doc).Outcome);
        Assert.False(slot.Query().Empty);
        using var files = new MusicSlotFiles(paths);
        var body = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        using (var stream = File.OpenWrite(body)) stream.SetLength(stream.Length - 1);
        var damaged = File.ReadAllBytes(body);
        var original = File.ReadAllBytes(files.Index);
        var damage = slot.InspectDamage();
        Assert.True(files.Evidence(damage.IndexHash).Length >= 260);
        slot.ResetDamage(damage);
        Assert.True(new MusicSlot(paths).Query().Empty);
        Assert.Equal(original, File.ReadAllBytes(files.Evidence(damage.IndexHash)));
        Assert.Equal(damaged, File.ReadAllBytes(files.Isolated(damage.Generation)));
        Assert.Empty(Directory.GetFiles(files.Work));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("index")]
    [InlineData("manifest")]
    [InlineData("length")]
    public void RecoveryIsExplicitRecheckedAndKeepsExactEvidenceAcrossMaintenance(string problem)
    {
        using Song song = new();
        var id = song.Note();
        var seen = Send(song, song.DirectNotes, id);
        using MusicSlotFiles files = new(_paths);
        string body = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        if (problem == "missing") File.Delete(body);
        else if (problem == "length")
        {
            using var stream = File.OpenWrite(body);
            stream.SetLength(stream.Length - 1);
        }
        else Flip(problem == "index" ? files.Index : body, problem == "index" ? 191 : 1023);

        var index = File.ReadAllBytes(files.Index);
        var snapshot = File.Exists(body) ? File.ReadAllBytes(body) : null;
        var damage = _slot.InspectDamage();
        Assert.Equal(index, File.ReadAllBytes(files.Index));
        Assert.Empty(Directory.GetFiles(files.Data, "*.damaged-*"));
        Assert.True(Record.Exception(() => _slot.Clear(seen)) is FileNotFoundException or InvalidDataException);
        Assert.Throws<IOException>(() => new MusicSlot(_paths, (snapshot?.Length ?? 0) + 191).ResetDamage(damage));
        Assert.Equal(index, File.ReadAllBytes(files.Index));
        Assert.Empty(Directory.GetFiles(files.Work));
        _slot.ResetDamage(damage);
        var restarted = new MusicSlot(_paths);
        Assert.True(restarted.Query().Empty);
        Assert.NotEqual(seen.Change, restarted.Query().Change);
        restarted.Collect();
        Assert.Equal(index, File.ReadAllBytes(files.Evidence(damage.IndexHash)));
        Assert.False(File.Exists(body));
        if (snapshot != null) Assert.Equal(snapshot, File.ReadAllBytes(files.Isolated(damage.Generation)));
        Assert.Equal(((snapshot?.LongLength ?? 0) + index.Length, 0L),
            new MusicStorageBudget(files, MusicLimits.Quota, false).Check(0));
        var next = Send(song, song.DirectNotes, id);
        Assert.Throws<InvalidOperationException>(() => restarted.ResetDamage(damage));
        Assert.Equal(next, restarted.Query());
        Assert.False(song.Doc.CanUndo);
    }

    [Theory]
    [InlineData("Preserved")]
    [InlineData("Isolated")]
    [InlineData("Switched")]
    public void RecoverySurvivesInterruptionAndDoesNotReapplyStaleConsent(string stage)
    {
        using Song song = new();
        Send(song, song.DirectNotes, song.Note());
        using MusicSlotFiles files = new(_paths);
        Flip(files.Index, 191);
        var evidence = File.ReadAllBytes(files.Index);
        var first = _slot.InspectDamage();
        var original = File.ReadAllBytes(files.Snapshot(first.Generation));
        var interrupted = new MusicSlot(_paths)
        {
            RecoveryCheckpoint = s => { if (s.ToString() == stage) throw new IOException("Interrupted"); }
        };
        Assert.Throws<IOException>(() => interrupted.ResetDamage(first));
        Assert.Equal(evidence, File.ReadAllBytes(files.Evidence(first.IndexHash)));
        if (stage != "Switched")
        {
            Assert.Equal(evidence, File.ReadAllBytes(files.Index));
            Assert.Throws<InvalidDataException>(() => _slot.Query());
            _slot.ResetDamage(_slot.InspectDamage());
        }
        Assert.True(_slot.Query().Empty);
        Assert.Equal(original, File.ReadAllBytes(files.Isolated(first.Generation)));
        Assert.Single(Directory.GetFiles(files.Data, "*.damaged-index"));
        Assert.Empty(Directory.GetFiles(files.Work));
    }

    private static void Flip(string path, int offset)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[offset] ^= 1;
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void RecoveryRejectsConflictingBackupBusyAndChangedEvidence()
    {
        using Song song = new();
        Send(song, song.DirectNotes, song.Note());
        using MusicSlotFiles files = new(_paths);
        Flip(files.Index, 191);
        var seen = _slot.InspectDamage();
        using (var lease = CoordinationLease.TryAcquire(files.Claim(seen.Generation)).Lease)
        {
            Assert.NotNull(lease);
            Assert.Throws<IOException>(() => _slot.ResetDamage(seen));
        }
        string body = files.Snapshot(seen.Generation);
        using (files.Open(body)) Assert.Throws<IOException>(() => _slot.ResetDamage(seen));
        Flip(files.Index, 190);
        Assert.Throws<InvalidOperationException>(() => _slot.ResetDamage(seen));
        Flip(files.Index, 190);
        using (var existing = files.Create(files.Evidence(seen.IndexHash))) existing.WriteByte(1);
        Assert.Throws<InvalidDataException>(() => _slot.ResetDamage(seen));
        Assert.Equal(seen, _slot.InspectDamage());
        Assert.Empty(Directory.GetFiles(files.Work));
    }

    [Theory]
    [InlineData("absent-index")]
    [InlineData("index-version")]
    [InlineData("index-field")]
    [InlineData("index-scope")]
    [InlineData("index-short")]
    [InlineData("fixture")]
    [InlineData("protocol")]
    [InlineData("numeric")]
    [InlineData("capability")]
    [InlineData("new-root")]
    [InlineData("section-version")]
    [InlineData("header-scope")]
    [InlineData("huge")]
    [InlineData("extension")]
    public void RecoveryNeverGuessesOwnershipOrOverwritesUnknownData(string fault)
    {
        using Song song = new();
        var id = song.Note();
        var seen = Send(song, song.DirectNotes, id);
        using MusicSlotFiles files = new(_paths);
        string path = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        if (fault == "absent-index") File.Delete(files.Index);
        else if (fault == "index-short") File.WriteAllBytes(files.Index, [1, 2]);
        else if (fault.StartsWith("index-", StringComparison.Ordinal))
            Change(files.Index, fault switch { "index-scope" => 16, "index-version" => 8, _ => 120 }, 7);
        else Change(path, fault switch
        {
            "protocol" or "fixture" => 8, "numeric" => 12, "capability" => 16, "new-root" => 20,
            "header-scope" => 24, "huge" => 120, "section-version" => 140, _ => 500
        }, fault == "fixture" ? 1 : int.MaxValue);
        var before = Files();
        foreach (var action in new Action[] {
            () => _slot.Query(), () => _slot.InspectDamage(), () => _slot.Acquire(seen).Dispose(),
            () => _slot.Clear(seen), () => _slot.Collect(),
            () => Send(song, song.DirectNotes, id),
            () => CutRequest(song, song.DirectNotes, id).Publish(_slot).Dispose()
        })
        {
            Exception? error = Record.Exception(action);
            Assert.True(error is InvalidDataException or NotSupportedException or FileNotFoundException or OverflowException, error?.ToString());
            Assert.Equal(before, Files());
            Assert.Single(song.Midi.Notes);
            Assert.Empty(song.Doc.History);
        }

        string[] Files() => Directory.GetFiles(files.Data).Concat(Directory.GetFiles(files.Work))
            .Order().Select(f => Path.GetFileName(f) + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).ToArray();
        static void Change(string file, int offset, int value)
        {
            byte[] bytes = File.ReadAllBytes(file);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            int length = Math.Min(bytes.Length, MusicLimits.Header);
            SHA256.HashData(bytes.AsSpan(0, length - 32), bytes.AsSpan(length - 32, 32));
            File.WriteAllBytes(file, bytes);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RecoveryCancellationAndLostRepliesAtEveryWriterBarrier(bool instrument, bool cancel)
    {
        using Song source = new();
        using Song prior = new();
        var seen = Send(prior, prior.DirectNotes, prior.Note());
        var endpoint = instrument ? new MusicEndpoint(Kind.EventInstrument, default) : source.DirectNotes;
        var id = instrument ? source.Other.Id : source.Note(key: 71);
        foreach (var barrier in Enum.GetValues<MusicStage>().Where(stage => stage <= MusicStage.Switched))
        {
            using var stop = new CancellationTokenSource();
            var writer = new MusicSlot(_paths)
            {
                Checkpoint = stage =>
                {
                    if (stage != barrier) return;
                    if (cancel) stop.Cancel();
                    else throw new IOException("Lost reply");
                }
            };
            var request = new MusicCopyRequest(source.Doc, endpoint, new[] { id }.ToFrozenSet(),
                cut: true, deletionConfirmed: true);
            if (barrier == MusicStage.Switched)
            {
                using var receipt = request.Publish(writer, stop.Token);
                Assert.Equal(cancel ? MusicOutcome.CopiedNotCut : MusicOutcome.PublicationUncertain,
                    receipt.Complete(source.Doc).Outcome);
                Assert.NotEqual(seen.Change, _slot.Query().Change);
                Assert.Equal(instrument, _slot.Query().Objects?.IsStructure == true);
                using Song target = new();
                using var paste = new MusicPasteRequest(target.Doc, instrument ? endpoint : target.DirectNotes,
                    _slot.Query(), 0).Prepare(_slot, confirmStructure: _ => true);
                Assert.True(paste.Commit(target.Doc).Changed);
                Assert.Single(target.Doc.History);
            }
            else
            {
                if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => request.Publish(writer, stop.Token));
                else Assert.Throws<IOException>(() => request.Publish(writer, stop.Token));
                Assert.Equal(seen, _slot.Query());
            }
            Assert.Empty(source.Doc.History);
            Assert.Equal(2, source.Project.EventInstruments.Count);
            Assert.Equal(instrument ? 0 : 1, source.Midi.Notes.Count);
            using MusicSlotFiles files = new(_paths);
            Assert.Empty(Directory.GetFiles(files.Work));
            Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        }
    }

    [Theory]
    [InlineData("index")]
    [InlineData("owner")]
    [InlineData("body")]
    public async Task RecoveryMaintenanceRetriesAfterObservedBlockerCloses(string blocker)
    {
        using Song song = new();
        var id = song.Note();
        Send(song, song.DirectNotes, id);
        using MusicSlotFiles files = new(_paths);
        string body = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        Guid generation = Guid.ParseExact(Path.GetFileNameWithoutExtension(body), "N");
        Task<int> maintenance;
        using (var reader = files.Open(body))
        {
            Send(song, song.DirectNotes, id);
            Assert.True(File.Exists(body));
            using var held = blocker switch
            {
                "index" => (IDisposable)files.Open(files.Index, reclaim: true),
                "owner" => CoordinationLease.TryAcquire(files.Claim(generation)).Lease,
                _ => reader
            };
            Assert.NotNull(held);
            if (blocker != "body") reader.Dispose();
            // First probe runs synchronously. Only an observed transient schedules another pass.
            maintenance = _slot.CollectInactiveAsync();
            Assert.False(maintenance.IsCompleted);
            Assert.True(File.Exists(body));
        }
        Assert.Equal(1, await maintenance.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(File.Exists(body));
        Assert.Single(Directory.GetFiles(files.Data, "*.music"));
    }

    [Fact]
    public void RecoveryMissingIndexAfterSwitchWithOutstandingTicketPreservesTheBody()
    {
        using Song source = new();
        using MusicSlotFiles files = new(_paths);
        using var value = FrozenMusic.Capture(source.Doc, source.DirectNotes, [source.Note()]);
        var writer = new MusicSlot(_paths)
        {
            Checkpoint = stage =>
            {
                if (stage == MusicStage.Switched) File.Delete(files.Index);
            }
        };
        writer.Publish(value, source.Doc);
        Assert.Single(Directory.GetFiles(files.Work, "*.hold"));
        Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        Assert.Throws<InvalidDataException>(() => _slot.Collect());
        Assert.Throws<FileNotFoundException>(() => _slot.InspectDamage());
        Assert.Throws<InvalidDataException>(() => _slot.Query());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecoveryAdmissionDoesNotStrandCurrentAtFileLimit(bool fullData)
    {
        using Song source = new();
        var id = source.Note();
        var seen = Send(source, source.DirectNotes, id);
        using MusicSlotFiles files = new(_paths);
        string path = fullData ? files.Data : files.Work;
        foreach (int i in Enumerable.Range(0, 254))
            using (files.Create(Path.Combine(path, $"unrecognized-{i}"))) { }
        Assert.Throws<IOException>(() => Send(source, source.DirectNotes, id));
        Assert.Equal(seen, _slot.Query());
        Flip(files.Index, 191);
        var damage = _slot.InspectDamage();
        Assert.Throws<IOException>(() => _slot.ResetDamage(damage));
        Assert.Equal(damage, _slot.InspectDamage());
        Assert.Empty(Directory.GetFiles(files.Data, "*.damaged-*"));
        Assert.Equal(254, Directory.GetFiles(path, "unrecognized-*").Length);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint attributes);

    [Fact]
    public void RecoveryRejectsMultiLinkedBodiesBeforeBackupOrMutation()
    {
        using Song source = new();
        var id = source.Note();
        var observed = Send(source, source.DirectNotes, id);
        using MusicSlotFiles files = new(_paths);
        var body = Assert.Single(Directory.GetFiles(files.Data, "*.music"));
        Flip(body, 1023);
        string other = Path.Combine(_root, "outside-slot");
        Assert.True(CreateHardLinkW(other, body, 0));
        var original = File.ReadAllBytes(other);
        Assert.Throws<IOException>(() => _slot.InspectDamage());
        Assert.Throws<IOException>(() => _slot.Collect());
        Assert.Throws<IOException>(() => _slot.Clear(observed));
        Assert.Throws<IOException>(() => CutRequest(source, source.DirectNotes, id).Publish(_slot));
        Assert.Equal(original, File.ReadAllBytes(other));
        Assert.Equal(original, File.ReadAllBytes(body));
        Assert.Single(source.Midi.Notes);
        Assert.Empty(source.Doc.History);
        Assert.Empty(Directory.GetFiles(files.Data, "*.damaged-*"));
    }

    [Fact]
    public void RecoveryRecreatedProgramRootCannotClaimAnOlderPhysicalRootsCopies()
    {
        string path = Directory.CreateDirectory(Path.Combine(_root, "install")).FullName;
        var paths = MidoraProgramData.Resolve(path);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        var slot = new MusicSlot(paths);
        using Song source = new();
        using var value = FrozenMusic.Capture(source.Doc, source.DirectNotes, [source.Note()]);
        Assert.Equal(MusicOutcome.Copied, slot.Publish(value, source.Doc).Outcome);
        var old = slot.Query();
        string previous = Path.Combine(_root, "retired");
        Directory.Move(path, previous);
        Directory.CreateDirectory(path);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        Assert.True(slot.Query().Empty);
        using MusicSlotFiles prior = new(MidoraProgramData.Resolve(previous));
        using MusicSlotFiles current = new(paths);
        Assert.NotEqual(prior.Scope, current.Scope);
        foreach (string entry in Directory.GetFiles(prior.Data))
        {
            using var clone = current.Create(Path.Combine(current.Data, Path.GetFileName(entry)));
            clone.Write(File.ReadAllBytes(entry));
        }
        Assert.Throws<InvalidDataException>(() => slot.Query());
        Assert.Throws<InvalidDataException>(() => slot.InspectDamage());
        Assert.Throws<InvalidDataException>(() => slot.Clear(old));
        Assert.Throws<InvalidDataException>(() => slot.Collect());
        Assert.Equal(old, new MusicSlot(MidoraProgramData.Resolve(previous)).Query());
    }
}
