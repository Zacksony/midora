using System.Runtime.CompilerServices;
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
internal readonly record struct MusicCurrent(Guid Change, bool Empty, long Bytes, MusicDescriptor? Timeline = null,
    MusicObjectDescriptor? Objects = null)
{
    private static readonly ConditionalWeakTable<object, Receipt> Publications = new();
    private sealed record Receipt(Guid Change, Guid Generation, string Digest);
    private Receipt? Proof { get; init; }

    private static Receipt Stamp(MusicVersion version) =>
        new(version.Change, version.Generation, Convert.ToHexString(version.Digest));

    internal static MusicCurrent From(MusicVersion version) =>
        new(version.Change, version.Empty, version.Length, version.Timeline, version.Objects)
        { Proof = version.Empty ? null : Stamp(version) };

    // The key object is unique to a live document, never a path or an on-disk GUID.
    // Remember only the latest verified publication, without retaining a project.
    internal static void Remember(ProjectDocumentSession source, MusicVersion version) =>
        Publications.AddOrUpdate(source.ClipboardSessionIdentity, Stamp(version));

    internal bool IsLocal(ProjectDocumentSession document) =>
        Proof is { } proof && proof.Change == Change && (Timeline?.Session ?? Objects?.Session) == document.MusicSessionId
        && Publications.TryGetValue(document.ClipboardSessionIdentity, out var issued) && issued == proof
        && document.IsMusicRevision(document.PublicationRevision);
}

// One service per application instance. All operations are synchronous on the task thread;
// revision callbacks do not dispatch or wait. A callback committing an edit must itself be atomic.
[SupportedOSPlatform("windows")]
internal sealed partial class MusicSlot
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

    private sealed record Maintenance(CancellationToken Lifetime);
    private Maintenance? _maintenance;

    internal Task MaintainAfterStartupAsync(CancellationToken cancel)
    {
        Volatile.Write(ref _maintenance, new Maintenance(cancel));
        return MaintainAsync(cancel);
    }

    private async Task MaintainAsync(CancellationToken cancel, bool firstPassDone = false)
    {
        try { await CollectInactiveAsync(cancel, firstPassDone).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (Recoverable(ex)) { } // Preserve unavailable data for explicit inspection.
    }

    private readonly MidoraProgramDataPaths _paths;
    private readonly long _quota;
    private readonly bool _fixture;
    private int _busy, _collecting;
    internal Action<MusicStage>? Checkpoint { get; init; }
    internal Action<int>? PageRead { get; init; }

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
            // A placed body with no pointer needs both a reservation and an unused
            // proposal. A crash after switching can leave a reservation by itself.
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
                version = version with { Timeline = layout.Timeline, Objects = layout.Objects };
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
        return MusicCurrent.From(value);
    }

    internal int Collect() => CollectOnce(out _);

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
    internal async Task<int> CollectInactiveAsync(CancellationToken cancel = default, bool firstPassDone = false)
    {
        if (Interlocked.Exchange(ref _collecting, 1) != 0) return 0;
        try
        {
            int removed = 0;
            int[] delays = [0, 25, 100, 400];
            foreach (int delay in delays)
            {
                if (firstPassDone && delay == 0) continue;
                await Task.Delay(delay, cancel).ConfigureAwait(false);
                try
                {
                    removed += CollectOnce(out bool retry);
                    if (!retry) break;
                }
                catch (IOException ex) when (IsSharingConflict(ex) && delay != delays[^1])
                {
                    // Even 'current' can still be exclusively open just after exit.
                    // Only the bounded background path retries the whole inspection.
                }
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
        if (!_fixture || frozen.Layout.Timeline != null || frozen.Layout.Objects != null) throw new NotSupportedException("Not a clipboard fixture.");
        return PublishCore(frozen, sourceCurrent, cancel, deleteSource);
    }

    internal MusicPublication Publish(FrozenMusicPayload frozen, ProjectDocumentSession source, CancellationToken cancel = default,
        Action? sealCancellation = null)
    {
        if (_fixture || (frozen.Layout.Timeline is null) == (frozen.Layout.Objects is null))
            throw new NotSupportedException("Music publication requires a formal slot and a single payload.");
        if (!frozen.IsCurrent(source)) throw new InvalidOperationException("The source project changed.");
        return PublishCore(frozen, () => frozen.IsCurrent(source), cancel, null, sealCancellation, source);
    }

    private MusicPublication PublishCore(MusicSource frozen, Func<bool> sourceCurrent,
        CancellationToken cancel, Action? deleteSource, Action? sealCancellation = null,
        ProjectDocumentSession? source = null)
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
                budget.RequireRoomForCopy();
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
                if (source != null) MusicCurrent.Remember(source, version);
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
        try
        {
            // The synchronous pass and every delayed pass are serialized by
            // files.Enter(), never by holding an in-process flag across a delay.
            CollectOnce(out bool retry);
            if (!retry) return;
        }
        catch (IOException ex) when (IsSharingConflict(ex)) { }
        catch (Exception ex) when (Recoverable(ex)) { return; } // Cleanup cannot undo a commit.
        if (Volatile.Read(ref _maintenance) is { Lifetime.IsCancellationRequested: false } run)
            _ = MaintainAsync(run.Lifetime, firstPassDone: true);
    }

    private static void WriteProposal(MusicSlotFiles files, Guid id, MusicVersion version)
    {
        using var proposal = files.Create(files.Proposal(id));
        try
        {
            proposal.Write(MusicCodec.Index(files.Scope, version));
            proposal.Flush(true);
        }
        catch
        {
            try { MusicSlotFiles.Unlink(proposal); }
            catch (IOException) { }
            throw;
        }
    }

    private static void VerifyProposal(MusicSlotFiles files, Guid id, MusicVersion expected)
    {
        using var proposal = files.Open(files.Proposal(id));
        MusicVersion actual = MusicCodec.ReadIndex(proposal, files.Scope);
        if (actual.Change != expected.Change || actual.Generation != expected.Generation
            || actual.Length != expected.Length || !actual.Digest.AsSpan().SequenceEqual(expected.Digest))
            throw new IOException("Music clipboard publication changed.");
    }

    internal bool Clear(MusicCurrent observed) => Clear(observed.Change, observed);
    internal bool Clear(Guid expectedChange) => Clear(expectedChange, null);

    private bool Clear(Guid expectedChange, MusicCurrent? observed)
    {
        using var transfer = Start();
        using var files = new MusicSlotFiles(_paths);
        var empty = MusicVersion.Cleared();
        try
        {
            using var writer = Writer(files, empty.Change);
            using var gate = files.Enter();
            MusicVersion current = Inspect(files);
            if (current.Empty || current.Change != expectedChange
                || observed.HasValue && observed.Value != MusicCurrent.From(current)) return false;
            WriteProposal(files, empty.Change, empty);
            VerifyProposal(files, empty.Change, empty);
            File.Move(files.Proposal(empty.Change), files.Index, overwrite: true);
            return true;
        }
        finally { TryCollect(); }
    }

    internal MusicRead Acquire(MusicCurrent observed) => Acquire(observed.Change, observed);
    internal MusicRead Acquire(Guid? expectedChange = null) => Acquire(expectedChange, null);

    private MusicRead Acquire(Guid? expectedChange, MusicCurrent? observed)
    {
        var transfer = Start();
        try
        {
            using var files = new MusicSlotFiles(_paths);
            using var gate = files.Enter();
            var version = Inspect(files, verifySnapshot: !_fixture);
            if (version.Empty) throw new InvalidOperationException("The music clipboard is empty.");
            if ((expectedChange.HasValue && version.Change != expectedChange)
                || (observed.HasValue && observed.Value != MusicCurrent.From(version)))
                throw new InvalidOperationException("The music clipboard changed. Retry paste.");
            return new MusicRead(transfer, files.Open(files.Snapshot(version.Generation)),
                files.Scope, version, TryCollect, _fixture, Checkpoint, PageRead);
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
    MusicVersion version, Action release, bool fixture, Action<MusicStage>? checkpoint, Action<int>? pageRead) : IDisposable
{
    private int _disposed;
    internal MusicLayout Decode(MusicStaging? staging = null, CancellationToken cancel = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (!fixture) throw new NotSupportedException("Use typed timeline staging.");
        return MusicCodec.Read(lease, scope, version, staging, cancel, fixture: true);
    }

    internal MusicMarkerStaging StageMarkers(ProjectDocumentSession document, MusicEndpoint target, long tick,
        CancellationToken cancel = default, bool playing = false, MusicTimingMode? mode = null) =>
        StageCore(document, target, tick, cancel, playing, mode, (resources, _) => new MusicMarkerStaging(resources,
            version.Objects is { Type: MusicType.Marker } markers ? markers
                : throw new InvalidOperationException("Expected ordinary markers.")));

    internal MusicStructureStaging StageStructure(ProjectDocumentSession document, MusicEndpoint target, long tick,
        CancellationToken cancel, MusicTimingMode? mode = null) =>
        StageCore(document, target, tick, cancel, false, mode, (resources, _) =>
            version.Objects is { IsStructure: true } objects ? new MusicStructureStaging(resources, objects)
                : throw new InvalidOperationException("Expected an instrument structure."));

    internal MusicEventStaging StageEvents(ProjectDocumentSession document, MusicEndpoint target, long tick,
        CancellationToken cancel = default, bool playing = false, MusicTimingMode? mode = null) =>
        StageCore(document, target, tick, cancel, playing, mode, (resources, _) =>
            version.Objects is { IsStructure: false, Type: not MusicType.Marker } objects ? new MusicEventStaging(resources, objects)
                : throw new InvalidOperationException("Expected shared event content."));

    internal MusicTimelineStaging Stage(ProjectDocumentSession document, MusicEndpoint target, long tick,
        CancellationToken cancel = default, bool playing = false, MusicTimingMode? mode = null) =>
        StageCore(document, target, tick, cancel, playing, mode, (resources, revision) =>
            version.Timeline.HasValue ? new MusicTimelineStaging(resources, target, tick, document.MusicSessionId, revision)
                : throw new InvalidOperationException("Expected a timeline selection."));

    private T StageCore<T>(ProjectDocumentSession document, MusicEndpoint target, long tick,
        CancellationToken cancel, bool playing, MusicTimingMode? mode, Func<BoundedEditResources, long, T> create) where T : MusicStaging
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        cancel.ThrowIfCancellationRequested();
        long revision = document.PublicationRevision;
        MusicTimelinePolicy.Paste(document, target, MusicCurrent.From(version), tick, playing, mode).Require();
        using var context = BulkEditPreparationContext.Enter(cancel, project: document.Project);
        int source = version.Objects?.Tpqn ?? version.Timeline!.Value.Tpqn;
        int destination = document.Project.TicksPerQuarterNote;
        var result = create(context.Resources, revision);
        result.ProjectPoints = target.PointDestination;
        try
        {
            if (source != destination)
            {
                var host = target.Instrument != default ? target.Resolve(document.Project) : default;
                result.Timing = new(new(source, destination, mode!.Value),
                    version.Objects is { IsStructure: true, IsArrangement: false, Type: not MusicType.ValueCurveContent }
                        or { Type: MusicType.PureMidiTrack or MusicType.LogicalTrack or MusicType.MixedTracks } ? 0 : tick, host.TemplateLength);
            }
            checkpoint?.Invoke(MusicStage.Reading);
            MusicCodec.Read(lease, scope, version, result, context.Token, pageRead: pageRead);
            result.Seal(context.Token);
            checkpoint?.Invoke(MusicStage.ReadComplete);
            if (!document.IsMusicRevision(revision)) throw new InvalidOperationException("The destination project changed.");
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
