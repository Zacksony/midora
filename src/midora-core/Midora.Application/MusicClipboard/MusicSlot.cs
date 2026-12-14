using System.Runtime.Versioning;
using Midora.Common;
using Midora.Common.Coordination;
using static Midora.Application.MusicClipboard.MusicStorageBudget;

namespace Midora.Application.MusicClipboard;

internal enum MusicStage
{
    Reserved, FirstPage, Flushed, Verified, Placed, BeforeSwitch, Switched, Reading, ReadComplete
}

internal enum MusicOutcome { Copied, Cut, CopiedNotCut, PublicationUncertain }
internal readonly record struct MusicPublication(MusicOutcome Outcome, Guid Change, Exception? Reason = null);
internal readonly record struct MusicCurrent(Guid Change, bool Empty, long Bytes, MusicDescriptor? Timeline = null);

// One service per application instance. All operations are synchronous on the task thread;
// revision callbacks do not dispatch or wait. A callback committing an edit must itself be atomic.
[SupportedOSPlatform("windows")]
internal sealed class MusicSlot
{
    internal static MusicSlot Current { get; } = new(MidoraProgramData.Current);

    internal void EnsureStorageReady()
    {
        // Only validate capabilities and private roots. Bad clipboard contents are not a startup failure.
        using var files = new MusicSlotFiles(_paths);
        using var gate = files.Enter();
        Guid id = Guid.NewGuid();
        using var writer = Writer(files, id);
        try
        {
            WriteProposal(files, id, new MusicVersion(id, Guid.Empty, 0, new byte[32]));
            using var check = files.Open(files.Proposal(id), reclaim: true);
            if (MusicCodec.ReadIndex(check, files.Scope).Change != id)
                throw new IOException("Cannot verify private clipboard storage.");
            MusicSlotFiles.Unlink(check);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            throw new IOException("Cannot initialize private music clipboard storage.", ex);
        }
    }

    internal async Task MaintainAfterStartupAsync(CancellationToken cancel)
    {
        try { await CollectInactiveAsync(cancel).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (Recoverable(ex)) { } // Preserve unavailable data for explicit inspection.
    }

    private readonly MidoraProgramDataPaths _paths;
    private readonly long _quota;
    private readonly bool _fixture;
    private int _busy, _collecting;
    internal Action<MusicStage>? Checkpoint { get; init; }

    internal MusicSlot(MidoraProgramDataPaths paths, long quota = MusicLimits.Quota, bool fixture = false)
    {
        if (quota is < 0 or > MusicLimits.Quota) throw new ArgumentOutOfRangeException(nameof(quota));
        _paths = paths;
        _quota = quota;
        _fixture = fixture;
    }

    private sealed class Transfer(MusicSlot slot) : IDisposable
    {
        private MusicSlot? _owner = slot;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } owner) Volatile.Write(ref owner._busy, 0);
        }
    }

    private IDisposable Start()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            throw new IOException("A music clipboard transfer is already active. Please retry.");
        return new Transfer(this);
    }

    private MusicVersion Inspect(MusicSlotFiles files, bool verifySnapshot = true)
    {
        FileStream file;
        try { file = files.Open(files.Index); }
        catch (FileNotFoundException)
        {
            // A missing pointer is only a fresh slot if every placed file still has
            // its matching pre-publication reservation. Never guess the newest file.
            new MusicStorageBudget(files, MusicLimits.Quota, _fixture).CheckFreshSlot();
            return default;
        }
        using (file)
        {
            var version = MusicCodec.ReadIndex(file, files.Scope);
            if (!version.Empty && verifySnapshot)
            {
                using var snapshot = files.Open(files.Snapshot(version.Generation));
                var layout = MusicCodec.ReadManifest(snapshot, files.Scope, version.Generation, out _, out var hash, _fixture);
                version = version with { Timeline = layout.Timeline };
                if (snapshot.Length != version.Length || !hash.AsSpan().SequenceEqual(version.Digest))
                    throw new InvalidDataException("The music clipboard manifest is damaged.");
            }
            return version;
        }
    }

    internal MusicCurrent Query()
    {
        using var files = new MusicSlotFiles(_paths);
        using var gate = files.Enter();
        MusicVersion value = Inspect(files);
        return new(value.Change, value.Empty, value.Length, value.Timeline);
    }

    internal int Collect()
    {
        if (Interlocked.Exchange(ref _collecting, 1) != 0) return 0;
        try { return CollectOnce(out _); }
        finally { Volatile.Write(ref _collecting, 0); }
    }

    private int CollectOnce(out bool retry)
    {
        using var files = new MusicSlotFiles(_paths);
        using var gate = files.Enter();
        var budget = new MusicStorageBudget(files, _quota, _fixture);
        int removed = budget.Collect(Inspect(files).Generation);
        retry = budget.NeedsRetry;
        return removed;
    }

    // Background maintenance only. Reopen and revalidate on each pass. Never sleep under the gate
    // or delay Copy waiting for another instance's legitimate long-running transfer.
    internal async Task<int> CollectInactiveAsync(CancellationToken cancel = default)
    {
        if (Interlocked.Exchange(ref _collecting, 1) != 0) return 0;
        try
        {
            int removed = 0;
            foreach (int delay in new[] { 0, 25, 100, 400 })
            {
                await Task.Delay(delay, cancel).ConfigureAwait(false);
                removed += CollectOnce(out bool retry);
                if (!retry) break;
            }
            return removed;
        }
        finally { Volatile.Write(ref _collecting, 0); }
    }

    private static CoordinationLease Writer(MusicSlotFiles files, Guid id) =>
        CoordinationLease.TryAcquire(files.Claim(id)).Lease ?? throw new IOException("Music clipboard writer is busy.");

    internal MusicPublication Publish(MusicSource frozen, Func<bool> sourceCurrent,
        CancellationToken cancel = default, Action? deleteSource = null)
    {
        if (!_fixture || frozen.Layout.Timeline != null) throw new NotSupportedException("Not a clipboard fixture.");
        return PublishCore(frozen, sourceCurrent, cancel, deleteSource);
    }

    internal MusicPublication Publish(FrozenMusic frozen, ProjectDocumentSession source, CancellationToken cancel = default,
        Action? sealCancellation = null)
    {
        if (_fixture) throw new NotSupportedException("Timeline publication requires a formal slot.");
        if (!frozen.IsCurrent(source)) throw new InvalidOperationException("The source project changed.");
        return PublishCore(frozen, () => frozen.IsCurrent(source), cancel, null, sealCancellation);
    }

    private MusicPublication PublishCore(MusicSource frozen, Func<bool> sourceCurrent,
        CancellationToken cancel, Action? deleteSource, Action? sealCancellation = null)
    {
        using var transfer = Start();
        cancel.ThrowIfCancellationRequested();
        long size = MusicCodec.Size(frozen.Layout);
        using var files = new MusicSlotFiles(_paths);
        var budget = new MusicStorageBudget(files, _quota, _fixture);
        Guid id = Guid.NewGuid();
        MusicVersion version;
        bool switching = false;
        try
        {
            using var writer = Writer(files, id);
            FileStream body;
            using (files.Enter())
            {
                budget.Collect(Inspect(files).Generation);
                budget.Check(size);
                body = files.Create(files.Pending(id));
                try { budget.Register(id, size, body); }
                catch
                {
                    // This create-new handle, not just its path, proves we own the empty file.
                    try { MusicSlotFiles.Unlink(body); }
                    catch (IOException) { }
                    body.Dispose();
                    throw;
                }
            }
            using (body)
            {
                Checkpoint?.Invoke(MusicStage.Reserved);
                version = MusicCodec.Write(body, files.Scope, id, frozen, cancel,
                    () => Checkpoint?.Invoke(MusicStage.FirstPage));
                body.Flush(true);
                Checkpoint?.Invoke(MusicStage.Flushed);
            }
            // Retain the no-write handle through rename. Recheck the file ID after
            // placement as well: sharing DELETE permits rename, not content mutation.
            using var verified = files.Open(files.Pending(id), moving: true);
            MusicCodec.Read(verified, files.Scope, version, null, cancel, _fixture);
            var identity = WindowsStorageIdentity.Read(verified.SafeFileHandle);
            Checkpoint?.Invoke(MusicStage.Verified);
            cancel.ThrowIfCancellationRequested();
            WriteProposal(files, id, version);
            using (files.Enter())
            {
                File.Move(files.Pending(id), files.Snapshot(id));
            }
            Checkpoint?.Invoke(MusicStage.Placed);
            Checkpoint?.Invoke(MusicStage.BeforeSwitch);
            // The foreground task may need to marshal to the dispatcher here.
            // Never wait for it with the cross-process gate held.
            cancel.ThrowIfCancellationRequested();
            sealCancellation?.Invoke();
            using (files.Enter())
            {
                var prior = Inspect(files);
                using var placed = files.Open(files.Snapshot(id));
                if (WindowsStorageIdentity.Read(placed.SafeFileHandle) != identity)
                    throw new IOException("Verified music snapshot was replaced.");
                budget.RequirePlaced(id, placed);
                budget.Check(0);
                VerifyProposal(files, id, version);
                if (!sourceCurrent()) throw new InvalidOperationException("Source changed. Nothing was copied.");
                cancel.ThrowIfCancellationRequested();
                switching = true;
                File.Move(files.Proposal(id), files.Index, overwrite: prior.Change != Guid.Empty);
            }
            Checkpoint?.Invoke(MusicStage.Switched);
        }
        catch (Exception ex) when (switching)
        {
            // No publication acknowledgement: do not delete source, retry, or roll back current.
            return new(MusicOutcome.PublicationUncertain, Guid.Empty, ex);
        }
        finally { TryCollect(); }

        if (deleteSource is null) return new(MusicOutcome.Copied, version.Change);
        try
        {
            if (!sourceCurrent()) throw new InvalidOperationException("Source changed after copy.");
            deleteSource();
            return new(MusicOutcome.Cut, version.Change);
        }
        catch (Exception ex)
        {
            return new(MusicOutcome.CopiedNotCut, version.Change, ex);
        }
    }

    private void TryCollect()
    {
        try { Collect(); }
        catch (Exception ex) when (Recoverable(ex)) { } // Committed data never depends on cleanup.
    }

    private static void WriteProposal(MusicSlotFiles files, Guid id, MusicVersion version)
    {
        using var proposal = files.Create(files.Proposal(id));
        proposal.Write(MusicCodec.Index(files.Scope, version));
        proposal.Flush(true);
    }

    private static void VerifyProposal(MusicSlotFiles files, Guid id, MusicVersion expected)
    {
        using var proposal = files.Open(files.Proposal(id));
        MusicVersion actual = MusicCodec.ReadIndex(proposal, files.Scope);
        if (actual.Change != expected.Change || actual.Generation != expected.Generation
            || actual.Length != expected.Length || !actual.Digest.AsSpan().SequenceEqual(expected.Digest))
            throw new IOException("Music clipboard publication changed.");
    }

    internal bool Clear(Guid expectedChange)
    {
        using var transfer = Start();
        using var files = new MusicSlotFiles(_paths);
        var empty = MusicVersion.Cleared();
        try
        {
            using var writer = Writer(files, empty.Change);
            WriteProposal(files, empty.Change, empty);
            using var gate = files.Enter();
            MusicVersion current = Inspect(files);
            if (current.Empty || current.Change != expectedChange) return false;
            VerifyProposal(files, empty.Change, empty);
            File.Move(files.Proposal(empty.Change), files.Index, overwrite: true);
            return true;
        }
        finally { TryCollect(); }
    }

    internal MusicRead Acquire(Guid? expectedChange = null)
    {
        var transfer = Start();
        try
        {
            using var files = new MusicSlotFiles(_paths);
            using var gate = files.Enter();
            var version = Inspect(files, verifySnapshot: !_fixture);
            if (version.Empty) throw new InvalidOperationException("The music clipboard is empty.");
            if (expectedChange.HasValue && version.Change != expectedChange)
                throw new InvalidOperationException("The music clipboard changed. Retry paste.");
            return new MusicRead(transfer, files.Open(files.Snapshot(version.Generation)),
                files.Scope, version, TryCollect, _fixture, Checkpoint);
        }
        catch
        {
            transfer.Dispose();
            throw;
        }
    }

    internal void Paste<T>(Func<T> prepare, Func<bool> targetCurrent, Action<T> commit,
        CancellationToken cancel = default) where T : MusicStaging
    {
        if (!_fixture) throw new NotSupportedException("Use typed timeline staging.");
        cancel.ThrowIfCancellationRequested();
        using var read = Acquire();
        Checkpoint?.Invoke(MusicStage.Reading);
        using T detached = prepare();
        read.Decode(detached, cancel);
        Checkpoint?.Invoke(MusicStage.ReadComplete);
        if (!targetCurrent()) throw new InvalidOperationException("Target changed. Nothing was pasted.");
        cancel.ThrowIfCancellationRequested();
        commit(detached);
    }
}

internal sealed class MusicRead(IDisposable transfer, FileStream lease, byte[] scope,
    MusicVersion version, Action release, bool fixture, Action<MusicStage>? checkpoint) : IDisposable
{
    private int _disposed;
    internal MusicLayout Decode(MusicStaging? staging = null, CancellationToken cancel = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (!fixture) throw new NotSupportedException("Use typed timeline staging.");
        return MusicCodec.Read(lease, scope, version, staging, cancel, fixture: true);
    }

    internal MusicTimelineStaging Stage(ProjectDocumentSession document, MusicEndpoint target, long tick,
        CancellationToken cancel = default, bool playing = false)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        cancel.ThrowIfCancellationRequested();
        var current = new MusicCurrent(version.Change, version.Empty, version.Length, version.Timeline);
        long revision = document.PublicationRevision;
        MusicTimelinePolicy.Paste(document, target, current, tick, playing).Require();
        using var context = BulkEditPreparationContext.Enter(cancel, project: document.Project);
        var result = new MusicTimelineStaging(context.Resources, target, tick, document.MusicSessionId, revision);
        try
        {
            checkpoint?.Invoke(MusicStage.Reading);
            MusicCodec.Read(lease, scope, version, result, context.Token);
            result.Seal();
            checkpoint?.Invoke(MusicStage.ReadComplete);
            if (!result.IsCurrent(document)) throw new InvalidOperationException("The destination project changed.");
            context.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            lease.Dispose();
            transfer.Dispose();
            release();
        }
    }
}
