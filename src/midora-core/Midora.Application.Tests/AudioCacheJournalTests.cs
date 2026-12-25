using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Audio;
using Midora.AudioDevice;
using Midora.Common.Coordination;
using static Midora.Audio.AudioCachePackStore;
using Spool = Midora.Audio.AudioCacheSessionStore.AudioRecoverySpool;

namespace Midora.Application.Tests;

public sealed class AudioCacheJournalTests : IDisposable
{
    private static readonly string A = new('a', 64), B = new('b', 64), C = new('c', 64);
    private static readonly byte[] Content = AudioPcmCachePayload.Encode(
        new AudioFormat(48_000, 2, AudioSampleFormat.Float32), [0.25f, 0.5f, 0.75f, -1]);
    private const int H = AudioPcmCachePayload.HeaderByteCount;
    private const int R = EntryHeaderSize;
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, ".tmp", $"journal-tests-{Guid.NewGuid():N}");

    private AudioCacheSessionStore Session(long limit = 16 << 20) => new(_root, limit);
    private static string Dir(Spool spool) => AudioCachePackJournal.GetDirectoryPath(spool.Path);
    private static string Index(Spool spool) => Path.Combine(Dir(spool), AudioCacheJournalDirectory.Name);
    private static string Pack(Spool spool) => AudioCachePackJournal.GetJournalPath(Dir(spool), 0);

    private static void Write(AudioCachePackJournalWriter writer, string key, int index) =>
        writer.WriteBlock(key, index, 2, Content.Length, index == 0 ? Content.AsSpan(0, H) : Content.AsSpan(H));

    private static Spool Complete(AudioCacheSessionStore store, params string[] keys)
    {
        var spool = store.CreateRecoverySpool(0);
        using var writer = new AudioCachePackJournalWriter(spool.CreateJournalDirectory());
        foreach (var key in keys) Write(writer, key, 0);
        foreach (var key in keys.Reverse()) Write(writer, key, 1);
        writer.Complete();
        writer.Complete();
        Assert.Throws<InvalidOperationException>(() => Write(writer, A, 0));
        return spool;
    }

    private static void Adopt(AudioCacheSessionStore store, Spool spool, params string[] keys) =>
        store.AdoptReusableAudioPackJournals(spool, Dir(spool), keys);

    private static void FailClosed(AudioCacheSessionStore store)
    {
        var snapshot = store.GetSnapshot();
        Assert.Equal(AudioCacheRetentionState.DisabledByWriteFailure, snapshot.RetentionState);
        Assert.Equal(0, snapshot.JournalPublishedEntryCount);
        Assert.Equal(0, snapshot.ReusableBytes);
        Assert.Equal(0, store.ReadSharedBudget().Reserved);
        Assert.False(store.TryReadReusable(A, out _));
        Assert.False(store.TryReadReusable(B, out _));
    }

    [Theory]
    [InlineData("bad-version")]
    [InlineData("wrong-generation")]
    [InlineData("wrong-dir")]
    [InlineData("truncated")]
    [InlineData("duplicate")]
    [InlineData("reversed")]
    [InlineData("impossible-count")]
    [InlineData("too-long")]
    [InlineData("bad-length")]
    [InlineData("bad-footer")]
    [InlineData("wrong-ordinal")]
    [InlineData("bad-id")]
    [InlineData("bad-seal")]
    [InlineData("extra-volume")]
    [InlineData("missing-volume")]
    [InlineData("moved-volume")]
    [InlineData("damaged-volume")]
    [InlineData("truncated-volume")]
    [InlineData("legacy")]
    [InlineData("wrong-staging-length")]
    public void CorruptGenerationIsNotPartiallyPublished(string fault)
    {
        using var store = Session();
        using var spool = Complete(store, A, B);
        byte[] records = File.ReadAllBytes(Index(spool));
        int trailer = records.Length - 2 * R;
        switch (fault)
        {
            case "bad-version": records[4]++; break;
            case "wrong-generation": records[8]++; break;
            case "wrong-dir": records[24]++; break;
            case "truncated": File.WriteAllBytes(Index(spool), records.AsSpan(0, records.Length - 1)); break;
            case "duplicate": records.AsSpan(R, R).CopyTo(records.AsSpan(2 * R)); break;
            case "reversed":
                byte[] original = records.AsSpan(R, R).ToArray();
                records.AsSpan(4 * R, R).CopyTo(records.AsSpan(R));
                original.CopyTo(records, 4 * R);
                break;
            case "impossible-count": BinaryPrimitives.WriteInt32LittleEndian(records.AsSpan(R + 12), int.MaxValue); break;
            case "too-long": BinaryPrimitives.WriteInt64LittleEndian(records.AsSpan(R + 16), long.MaxValue); break;
            case "bad-length": records[3 * R + 24]--; break;
            case "bad-footer": records[trailer + 32]++; break;
            case "wrong-ordinal": records[trailer + 8]++; break;
            case "bad-id": records[trailer + 48]++; break;
            case "bad-seal": records[^1]++; break;
            case "extra-volume": File.Copy(Pack(spool), AudioCachePackJournal.GetJournalPath(Dir(spool), 1)); break;
            case "missing-volume": File.Delete(Pack(spool)); break;
            case "moved-volume":
                File.Move(Pack(spool), spool.Path + ".old");
                File.Copy(spool.Path + ".old", Pack(spool));
                File.Delete(spool.Path + ".old");
                break;
            case "damaged-volume": using (var file = File.OpenWrite(Pack(spool))) file.WriteByte(0); break;
            case "truncated-volume": using (var file = File.OpenWrite(Pack(spool))) file.SetLength(file.Length - 1); break;
            case "legacy": File.Delete(Index(spool)); break;
            case "wrong-staging-length": spool.ExpectedLengths = new() { [A] = Content.Length, [B] = Content.Length + 8 }; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        if (fault is not ("truncated" or "legacy"))
        {
            if (fault != "bad-seal")
                SHA256.HashData(records.AsSpan(0, records.Length - 32), records.AsSpan(records.Length - 32));
            File.WriteAllBytes(Index(spool), records);
        }
        Adopt(store, spool, A, B);
        FailClosed(store);
        Assert.False(Directory.Exists(Dir(spool)));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("payload")]
    [InlineData("both")]
    [InlineData("directory")]
    public void PhysicalReadCannotSubstituteAnotherBlockEvenWithAConsistentLocalDigest(string fault)
    {
        using var store = Session();
        using var spool = Complete(store, A);
        if (fault == "directory")
        {
            byte[] index = File.ReadAllBytes(Index(spool));
            index[2 * R + 64]++;
            SHA256.HashData(index.AsSpan(0, index.Length - 32), index.AsSpan(index.Length - 32));
            File.WriteAllBytes(Index(spool), index);
        }
        else
        {
            byte[] bytes = File.ReadAllBytes(Pack(spool));
            int last = PackHeaderSize + R + H;
            if (fault == "header") bytes[last + 8]++;
            else bytes[^1]++;
            if (fault == "both") SHA256.HashData(bytes.AsSpan(last + R), bytes.AsSpan(last + 64, 32));
            File.WriteAllBytes(Pack(spool), bytes);
        }
        Adopt(store, spool, A);
        // Structural publication is NOT a second scan of the actual data.
        Assert.Equal(1, store.GetSnapshot().JournalPublishedEntryCount);
        using var result = new MemoryStream();
        Assert.False(store.TryCopyReusable(A, result, out long length));
        Assert.Equal(0, length);
        Assert.Equal(0, result.Length);
        Assert.Equal(AudioCacheWarningCode.AudioCacheCorruptAndRebuilt, store.GetSnapshot().Warning.Code);
        Assert.Equal(0, store.ReadSharedBudget().Live);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterleavedBypassAndPartialOwnersAreNotCompleted(bool claimIncomplete)
    {
        using var store = Session();
        using var spool = store.CreateRecoverySpool(0);
        using (var writer = new AudioCachePackJournalWriter(spool.CreateJournalDirectory()))
        {
            foreach (var key in new[] { A, B, C }) Write(writer, key, 0);
            Write(writer, C, 1);
            Write(writer, A, 1);
            writer.Complete();
        }
        var size = new FileInfo(Index(spool)).Length + new FileInfo(Pack(spool)).Length;
        Adopt(store, spool, claimIncomplete ? [A, B] : [A]);
        if (claimIncomplete) { FailClosed(store); return; }
        Assert.True(store.TryReadReusable(A, out var actual));
        Assert.Equal(Content, actual);
        Assert.False(store.TryReadReusable(B, out _));
        Assert.False(store.TryReadReusable(C, out _));
        Assert.Equal(size, store.GetSnapshot().PeakTransientBytes);
        Assert.Equal(ComputeRecordLength(Content.Length), store.ReadSharedBudget().Live);
        Assert.Equal(0, store.GetSnapshot().TransientBytes);
        Assert.Equal(AudioCacheRetentionState.Enabled, store.GetSnapshot().RetentionState);
    }

    [Fact]
    public void UnsealedWriterAndCancelledSpoolLeaveNoEligibleDirectory()
    {
        using var store = Session();
        using var spool = store.CreateRecoverySpool(0);
        using (var writer = new AudioCachePackJournalWriter(spool.CreateJournalDirectory()))
        {
            Write(writer, A, 0);
            Write(writer, A, 1);
        }
        Assert.False(File.Exists(Index(spool)));
        Assert.Throws<IOException>(() => new AudioCachePackJournalWriter(Dir(spool)));
        Assert.True(File.Exists(Pack(spool)));
        Adopt(store, spool, A);
        FailClosed(store);
        Assert.False(Directory.Exists(Dir(spool)));
        using var cancelled = Complete(store, B);
        cancelled.Dispose();
        Assert.False(Directory.Exists(Dir(cancelled)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingWinnerOrPendingOwnerIsNeverOverwritten(bool queue)
    {
        using var store = Session();
        using var spool = Complete(store, A, B);
        // Queue and adopt under the same reentrant monitor. Otherwise the writer
        // can turn this into a second "already packed" case before adoption.
        var gate = typeof(AudioCacheSessionStore).GetField("_sync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(store)!;
        ReusableAudioReadLease? lease = null;
        try
        {
            lock (gate)
            {
                if (queue)
                {
                    var pending = store.CreateRecoverySpool(1);
                    pending.Stream.WriteByte(42);
                    store.QueueReusableBatch(pending, [new(A, 0, 1)]);
                }
                else Assert.True(store.PublishReusable(A, [42]).Published);
                lease = Assert.IsType<ReusableAudioReadLease>(store.AcquireReusableReadLease([A]));
                Assert.Equal(queue ? ReusableAudioReadExtentKind.RawPayload : ReusableAudioReadExtentKind.PackBlock,
                    Assert.Single(lease.Entries[A].Extents).Kind);
                Adopt(store, spool, A, B);
                var snapshot = store.GetSnapshot();
                Assert.Equal(1, snapshot.JournalPublishedEntryCount);
                Assert.Equal(queue ? 1 : 0, snapshot.PendingPublishCount);
                long pendingCost = queue ? ComputeRecordLength(1) : 0;
                Assert.Equal(pendingCost, snapshot.WriterBacklogBytes);
                var budget = store.ReadSharedBudget();
                Assert.Equal(pendingCost, budget.Reserved);
                Assert.Equal(ComputeRecordLength(Content.Length) + (queue ? 0 : ComputeRecordLength(1)), budget.Live);
                // Streaming reads must work immediately, even before packing.
                using var immediate = new MemoryStream();
                Assert.True(store.TryCopyReusable(A, immediate, out long length));
                Assert.Equal(1, length);
                Assert.Equal(new byte[] { 42 }, immediate.ToArray());
                Assert.True(store.TryReadReusable(B, out var second));
                Assert.Equal(Content, second);
            }

            // TryReadReusable checks the Pack itself, not the pending spool.
            Assert.True(SpinWait.SpinUntil(() => store.GetSnapshot().PendingPublishCount == 0,
                TimeSpan.FromSeconds(5)));
            Assert.Equal(0, store.GetSnapshot().WriterBacklogBytes);
            Assert.Equal(0, store.ReadSharedBudget().Reserved);
            Assert.Equal(ComputeRecordLength(1) + ComputeRecordLength(Content.Length), store.ReadSharedBudget().Live);
            Assert.True(store.TryReadReusable(A, out var first));
            Assert.Equal(new byte[] { 42 }, first);
            Assert.True(store.TryReadReusable(B, out var packed));
            Assert.Equal(Content, packed);
            Assert.True(File.Exists(lease.Entries[A].Extents[0].Path));
        }
        finally { lease?.Dispose(); }
    }

    [Fact]
    public void StaleInvalidatedOrSupersededOwnersCannotBeResurrected()
    {
        using var store = Session();
        store.RegisterReusableGenerations([new("one", A), new("two", B)]);
        using var spool = Complete(store, A, B);
        store.RegisterReusableGeneration("one", C);
        store.InvalidateReusable(B);
        Adopt(store, spool, A, B);
        Assert.Equal(0, store.ReadSharedBudget().Live);
        Assert.False(store.TryReadReusable(A, out _));
        Assert.False(store.TryReadReusable(B, out _));
        Assert.Equal(AudioCacheRetentionState.Enabled, store.GetSnapshot().RetentionState);
    }

    [Fact]
    public void PrivateOwnershipAndEmptySetDoNotClaimForeignFilesOrQuota()
    {
        using var store = Session();
        using var other = Session();
        using var spool = Complete(store, A);
        string foreign = Path.Combine(Dir(spool), "keep.txt");
        File.WriteAllText(foreign, "unknown");
        Adopt(other, spool, A);
        Assert.True(File.Exists(Index(spool)));
        Assert.Equal(0, other.GetSnapshot().JournalPublishedEntryCount);
        Adopt(store, spool);
        Assert.True(File.Exists(foreign));
        Assert.False(File.Exists(Index(spool)));
        Assert.Equal(0, store.ReadSharedBudget().Live);
        Assert.Equal(AudioCacheRetentionState.Enabled, store.GetSnapshot().RetentionState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VolumeMoveOrIndexFailureRollsBackAllKeysAndReservation(bool failIndex)
    {
        using var store = Session();
        using var spool = Complete(store, A, B);
        string target = Path.Combine(store.SessionPath, "reusable",
            failIndex ? "pack-index.mcix.tmp" : "pack-00000002.mcap");
        Directory.CreateDirectory(target);
        try
        {
            Adopt(store, spool, A, B);
            FailClosed(store);
            Assert.True(Directory.Exists(target));
        }
        finally { Directory.Delete(target); }
    }

    [Theory]
    [InlineData("directory.mcjd")]
    [InlineData("directory.mcjd.part")]
    public void RecoveryRequiresADeadRecognizedSessionAndNoUnknownSiblings(string file)
    {
        using var store = Session();
        string session = "session-" + Guid.NewGuid().ToString("N");
        string root = Path.Combine(_root, session);
        string staging = Path.Combine(root, "transient", $"recovery-{Guid.NewGuid():N}.spool.journal");
        Directory.CreateDirectory(staging);
        string manifest = Path.Combine(root, "session.manifest");
        File.WriteAllText(manifest, $"MIDORA_AUDIO_CACHE_SESSION_V1\n{session}\n");
        File.WriteAllBytes(Path.Combine(staging, file), [7]);
        File.WriteAllBytes(AudioCachePackJournal.GetJournalPath(staging, 0), [8]);
        using (File.OpenRead(manifest)) Assert.Equal(0, store.ClearInactiveSessions());
        string keep = Path.Combine(staging, "keep.mcjd");
        File.WriteAllBytes(keep, [1]);
        Assert.Equal(0, store.ClearInactiveSessions());
        Assert.True(File.Exists(keep));
        File.Delete(keep);
        Assert.Equal(1, store.ClearInactiveSessions());
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(4, 1)]
    [InlineData(8, 1_000_000)]
    [InlineData(56, 16_000_000)]
    public void IncompatibleOrImplausibleManifestDoesNotDriveAllocation(int at, int fake)
    {
        using var store = Session();
        using var spool = Complete(store, A);
        Adopt(store, spool, A);
        using var lease = Assert.IsType<ReusableAudioReadLease>(store.AcquireReusableReadLease([A]));
        string path = Path.Combine(_root, "segment-cache-read.marm");
        ReusableAudioReadManifest.Write(path, lease.Entries.Values);
        Assert.Equal(lease.Entries[A].Extents.ToArray(), ReusableAudioReadManifest.Read(path)[A].Extents.ToArray());
        using (var file = File.OpenWrite(path))
        using (var writer = new BinaryWriter(file))
        {
            file.Position = at;
            writer.Write(fake);
        }
        Assert.Throws<InvalidDataException>(() => ReusableAudioReadManifest.Read(path));
    }

    [Fact]
    public void LeaseReportCannotRemoveAnotherKeyOrAnAlreadyRebuiltCopy()
    {
        using var store = Session();
        using var spool = Complete(store, A, B);
        Adopt(store, spool, A, B);
        using var lease = Assert.IsType<ReusableAudioReadLease>(store.AcquireReusableReadLease([A]));
        lease.IsolateCorruptPack(B);
        Assert.True(store.TryReadReusable(B, out _));
        lease.IsolateCorruptPack(A);
        Assert.False(store.TryReadReusable(A, out _));
        Assert.True(store.PublishReusable(A, Content).Published);
        lease.IsolateCorruptPack(A);
        Assert.True(store.TryReadReusable(A, out var rebuilt));
        Assert.Equal(Content, rebuilt);
        Assert.Equal(2 * ComputeRecordLength(Content.Length), store.ReadSharedBudget().Live);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(507)]
    [InlineData(508)]
    [InlineData(509)]
    [InlineData(510)]
    [InlineData(511)]
    [InlineData(1021)]
    public void SampleStagingWhileOpenAndCheckSealAcrossExactPageBoundary(int owners)
    {
        using var store = Session();
        using var spool = store.CreateRecoverySpool(0);
        string[] keys = Enumerable.Range(1, owners).Select(i => i.ToString("x64")).ToArray();
        using (var writer = new AudioCachePackJournalWriter(spool.CreateJournalDirectory()))
        {
            // One full owner and only headers for the other (unfinished) candidates.
            foreach (string key in keys) Write(writer, key, 0);
            Write(writer, keys[0], 1);
            Assert.False(File.Exists(Index(spool)));
            Assert.True(store.MeasureRootUsage().Complete);
            writer.Complete();
        }
        Assert.Equal((owners + 4) * R, new FileInfo(Index(spool)).Length);
        Adopt(store, spool, keys[0]);
        Assert.Equal(1, store.GetSnapshot().JournalPublishedEntryCount);
        Assert.True(store.TryReadReusable(keys[0], out var actual));
        Assert.Equal(Content, actual);
    }

    [Fact]
    public void DiscardAccountsForBothUnpublishedFilesAndDoesNotDisableRetention()
    {
        using var store = Session();
        using var staging = Complete(store, A);
        long bytes = new FileInfo(Index(staging)).Length + new FileInfo(Pack(staging)).Length;
        staging.Dispose();
        var snapshot = store.GetSnapshot();
        Assert.Equal(bytes, snapshot.PeakTransientBytes);
        Assert.Equal(0, snapshot.TransientBytes);
        Assert.Equal(AudioCacheRetentionState.Enabled, snapshot.RetentionState);
        Assert.False(store.TryReadReusable(A, out _));
    }

    [Fact]
    public async Task ConcurrentCommitReservesSharedQuotaExactlyOnce()
    {
        long bytes = ComputeRecordLength(Content.Length);
        using var a = Session(bytes);
        using var b = Session(bytes);
        using var x = Complete(a, A);
        using var y = Complete(b, B);
        await Task.WhenAll(Task.Run(() => Adopt(a, x, A)), Task.Run(() => Adopt(b, y, B)));
        Assert.NotEqual(a.TryReadReusable(A, out _), b.TryReadReusable(B, out _));
        Assert.Equal(new ReusableBudget(bytes, 0, bytes), a.ReadSharedBudget());
        Assert.Equal(1, a.GetSnapshot().JournalPublishedEntryCount + b.GetSnapshot().JournalPublishedEntryCount);
    }

    [Fact]
    public async Task SameKeyRaceAdoptsOneCopyAndDisposesBothStagings()
    {
        using var store = Session();
        using var a = Complete(store, A);
        using var b = Complete(store, A);
        await Task.WhenAll(Task.Run(() => Adopt(store, a, A)), Task.Run(() => Adopt(store, b, A)));
        Assert.Equal(ComputeRecordLength(Content.Length), store.ReadSharedBudget().Live);
        Assert.Equal(1, store.GetSnapshot().JournalPublishedEntryCount);
        Assert.False(Directory.Exists(Dir(a)));
        Assert.False(Directory.Exists(Dir(b)));
    }

    [Fact]
    public async Task ClosingSessionDuringPreparationCannotPublishOrReleaseSpoolTooEarly()
    {
        using var store = Session();
        using var spool = Complete(store, A);
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var late = Task.Run(() => store.AdoptReusableAudioPackJournals(spool, Dir(spool),
            new PausedRequest(entered, resume)));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            await Task.Run(store.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            spool.Dispose();
            Assert.True(File.Exists(Index(spool)));
        }
        finally { resume.Set(); }
        await late;
        Assert.False(Directory.Exists(store.SessionPath));
    }

    [Theory]
    [InlineData("new-owner")]
    [InlineData("invalidated")]
    [InlineData("winner")]
    [InlineData("quota")]
    [InlineData("detached")]
    [InlineData("replaced")]
    public async Task PreparedDirectoryCannotOverrideStateChangedBeforeCommit(string change)
    {
        long cost = ComputeRecordLength(Content.Length);
        using var store = Session(cost * 2);
        using var peer = Session(cost * 2);
        store.RegisterReusableGenerations([new("first", A), new("second", B)]);
        using var spool = Complete(store, A, B);
        using var ready = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        object projectGate = new();
        // Stop between decoding the directory and taking the Session lock.
        // No production hook and no dependence on how fast the disk is.
        var adoption = Task.Run(() => store.AdoptOwnedJournal(spool, Dir(spool), [A, B], projectGate, () =>
        {
            Assert.True(Monitor.IsEntered(projectGate));
            ready.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            return change != "detached";
        }));
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
            await Task.Run(() =>
            {
                // Neither a second claimant nor a caller Dispose may release
                // the transferred spool during the final authorization.
                Adopt(store, spool, A, B);
                spool.Dispose();
                Assert.True(File.Exists(Index(spool)));
                switch (change)
                {
                    case "new-owner": store.RegisterReusableGeneration("first", C); break;
                    case "invalidated": store.InvalidateReusable(A); break;
                    case "winner": Assert.True(store.PublishReusable(A, [42]).Published); break;
                    case "quota": Assert.True(peer.PublishReusable(C, Content).Published); break;
                    case "replaced":
                        string volume = Pack(spool);
                        string old = Path.Combine(_root, "old.mcap");
                        File.Move(volume, old);
                        File.Copy(old, volume);
                        break;
                }
            }).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { resume.Set(); }
        await adoption.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(Directory.Exists(Dir(spool)));
        var snapshot = store.GetSnapshot();
        Assert.Equal(0, snapshot.TransientBytes);
        Assert.Equal(0, store.ReadSharedBudget().Reserved);
        Assert.Equal(change == "winner", store.TryReadReusable(A, out var winner));
        if (change == "winner") Assert.Equal(new byte[] { 42 }, winner);
        bool keepSecond = change is "new-owner" or "invalidated" or "winner";
        Assert.Equal(keepSecond ? 1 : 0, snapshot.JournalPublishedEntryCount);
        Assert.Equal(keepSecond, store.TryReadReusable(B, out var second));
        if (keepSecond) Assert.Equal(Content, second);
        Assert.Equal(change switch
        {
            "quota" => AudioCacheRetentionState.DisabledByQuota,
            "replaced" => AudioCacheRetentionState.DisabledByWriteFailure,
            _ => AudioCacheRetentionState.Enabled
        }, snapshot.RetentionState);
        long expected = (keepSecond || change == "quota" ? cost : 0)
            + (change == "winner" ? ComputeRecordLength(1) : 0);
        Assert.Equal(expected, store.ReadSharedBudget().Live);
    }

    private sealed class PausedRequest(ManualResetEventSlim entered, ManualResetEventSlim resume)
        : IReadOnlyCollection<string>
    {
        public int Count => 1;
        public IEnumerator<string> GetEnumerator()
        {
            entered.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            yield return A;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
