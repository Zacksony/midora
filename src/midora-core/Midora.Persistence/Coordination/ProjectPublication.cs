using Midora.Common.Coordination;

namespace Midora.Persistence;

// A transaction borrows a session's existing keys. All other keys belong to this attempt
// until a verified handoff; Save Copy and low-level package writes never adopt the destination.
internal sealed class ProjectPublication(ProjectFileSession? owner, string path, bool current,
    ProjectSaveTarget? authorization, string? permanentPath, bool upgrading) : IDisposable
{
    private readonly ProjectClaims _pending = new();
    private readonly ProjectClaims _backup = new();
    private FileStream? _source;
    private FileStream? _protectedCopy;
    private FileStream? _prepared;
    private ProjectCoordinates _target;
    private ProjectFileVersion? _disk;
    private ProjectFileVersion? _output;
    private ProjectCoordinates _staged;
    private ProjectCoordinates? _permanent;
    private string? _preimage;
    internal bool Exists => _disk is not null;
    internal string? VerifiedPreimage { get; private set; }
    internal StorageIdentity? OriginalId => _disk?.Id;
    internal StorageIdentity? StagingId { get; private set; }
    internal StorageIdentity? BackupId { get; private set; }

    internal void RegisterTemporary(FileStream file)
    {
        StagingId = ProjectFileVersion.Identity(file);
        _pending.Acquire(file.Name, [CoordinationKey.File(StagingId.Value)]);
    }

    internal async Task BackupAsync(string backup, CancellationToken token)
    {
        if (_source is null || _disk is null) throw new InvalidOperationException("No source to back up.");
        var observed = ProjectFileVersion.Observe(backup);
        if (observed.File.HasValue) throw ProjectFileVersion.Changed(backup);
        _backup.Acquire(backup, observed.Keys);
        await using var output = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        BackupId = ProjectFileVersion.Identity(output);
        _backup.Acquire(backup, [CoordinationKey.File(BackupId.Value)]);
        _source.Position = 0;
        await _source.CopyToAsync(output, 512 * 1024, token).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
        ProjectFileVersion.VerifyPath(backup, new(observed.Name, BackupId), BackupId);
    }

    internal async Task BeginAsync(bool overwrite, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var baseline = current ? owner?.Baseline : null;
        if (baseline is not null && !SamePath(path, baseline.Path))
            throw new InvalidOperationException("Save cannot change the working file.");
        bool regular = baseline is not null && !upgrading && authorization is null;
        try
        {
            _target = ProjectFileVersion.Observe(path);
            owner?.CheckMidiSource(path, _target.File);
            if (baseline is not null && baseline.Coordinates.Name != _target.Name)
                throw ProjectFileVersion.Changed(path);
            if (authorization is not null &&
                (!SamePath(path, authorization.Path) || authorization.Coordinates != _target))
                throw ProjectFileVersion.Changed(path);
            if (!current && owner?.Baseline is { } source &&
                (source.Coordinates.Name == _target.Name || source.Coordinates.File == _target.File ||
                 (_target.File is not null && ProjectFileVersion.Observe(source.Path).File == _target.File)))
                throw new InvalidOperationException("Save Copy cannot overwrite the current file or one of its aliases.");

            _pending.Acquire(path, _target.Keys, current ? owner?.Claims : null);
            ProjectFileVersion.VerifyPath(path, _target, _target.File);
            if (_target.File.HasValue)
            {
                if (!overwrite)
                    throw new MidoraPackageExceptionV1(MidoraPackageStageV1.Preflight,
                        "The target exists but overwrite was not explicitly authorized.", path);
                _source = ProjectFileVersion.Open(path, FileShare.Read | FileShare.Delete);
                _disk = await ProjectFileVersion.ReadAsync(_source, token).ConfigureAwait(false);
                ProjectFileVersion.VerifyPath(path, _target, _disk.Id);
            }
            if (authorization is not null && authorization.Version != _disk)
                throw ProjectFileVersion.Changed(path);
            if (baseline is not null && baseline.Version != _disk)
            {
                if (upgrading) throw ProjectFileVersion.Changed(path);
                if (authorization is null)
                {
                    if (_disk is null) throw new ProjectFileConflictException(path, null, null);
                    string backup = MidoraProjectPackageV1.PlanExternalBackup(path);
                    throw new ProjectFileConflictException(path, new(path, _target, _disk), backup);
                }
                if (permanentPath is null || _disk is null) throw ProjectFileVersion.Changed(path);
            }
        }
        catch (Exception ex) when (regular && ex is not (ProjectClaimException or ProjectFileConflictException)
            && ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectFileConflictException(path, null, null, ex);
        }

        if (permanentPath is not null)
        {
            var backup = ProjectFileVersion.Observe(permanentPath);
            if (backup.Name == _target.Name || (backup.File is not null && backup.File == _target.File) ||
                (!upgrading && backup.File is not null))
                throw BackupConflict();
            _backup.Acquire(permanentPath, backup.Keys);
            _permanent = backup;
        }
    }

    private MidoraPackageExceptionV1 BackupConflict() => new(MidoraPackageStageV1.Backup,
        "The confirmed backup destination is no longer safe. Check the destination and confirm again.",
        path, backupPath: permanentPath);

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal async Task PrepareAsync(string temporary, CancellationToken token)
    {
        _prepared = ProjectFileVersion.Open(temporary, FileShare.Read | FileShare.Delete);
        _staged = ProjectFileVersion.Observe(temporary);
        if (StagingId is null || _staged.File != StagingId) throw ProjectFileVersion.Changed(temporary);
        _pending.Acquire(temporary, _staged.Keys);
        _output = await ProjectFileVersion.ReadAsync(_prepared, token).ConfigureAwait(false);
        ProjectFileVersion.VerifyPath(temporary, _staged, _output.Id);
        ProjectFileVersion.VerifyPath(path, _target, _disk?.Id);
    }

    internal async Task ProtectPermanentCopyAsync(CancellationToken token)
    {
        if (permanentPath is null || _permanent is not { } reserved) return;
        var actual = ProjectFileVersion.Observe(permanentPath);
        if (actual.Name != reserved.Name || actual.File is not { } id ||
            (reserved.File is not null && reserved.File != id) || id == _disk?.Id) throw BackupConflict();
        _backup.Acquire(permanentPath, [CoordinationKey.File(id)]);
        _protectedCopy = ProjectFileVersion.Open(permanentPath);
        var copy = await ProjectFileVersion.ReadAsync(_protectedCopy, token).ConfigureAwait(false);
        if (copy.Id != id || copy.Sha256 != _disk?.Sha256 || copy.Length != _disk.Length)
            throw BackupConflict();
        _permanent = actual;
    }

    internal async Task PublishAsync(string temporary, string previous, IMidoraPackageFaultInjectorV1 faults,
        CancellationToken token)
    {
        if (_output is null || _prepared is null) throw new InvalidOperationException("No verified package.");
        if (Exists)
        {
            _preimage = previous;
            var preimage = ProjectFileVersion.Observe(previous);
            if (preimage.File.HasValue) throw ProjectFileVersion.Changed(previous);
            _backup.Acquire(previous, preimage.Keys);
        }

        faults.ThrowIfRequested(MidoraPackageFaultPointV1.BeforePublish, path);
        if (_permanent is { } copy)
            ProjectFileVersion.VerifyPath(permanentPath!, copy, ProjectFileVersion.Identity(_protectedCopy!));
        if (_source is not null && (File.GetLastWriteTimeUtc(_source.SafeFileHandle) != _disk!.LastWriteTimeUtc
            || _source.Length != _disk.Length))
            throw ProjectFileVersion.Changed(path);
        ProjectFileVersion.VerifyPath(temporary, _staged, _output.Id);
        ProjectFileVersion.VerifyPath(path, _target, _disk?.Id);
        token.ThrowIfCancellationRequested();

        // ReplaceFile needs write access to the replacement. The staged file remains claimed;
        // verify both the published data and the actual displaced object, not a prior copy.
        _prepared.Dispose();
        _prepared = null;
        if (_preimage is not null && ProjectFileVersion.Observe(_preimage).File.HasValue)
            throw ProjectFileVersion.Changed(_preimage);
        try
        {
            faults.ThrowIfRequested(MidoraPackageFaultPointV1.BeforeAtomicReplace, path);
            if (Exists) File.Replace(temporary, path, _preimage);
            else File.Move(temporary, path, overwrite: false);
            faults.ThrowIfRequested(MidoraPackageFaultPointV1.AfterPublish, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or OperationCanceledException or InvalidOperationException)
        {
            if (StillOriginal(temporary)) throw;
            // A post-commit notification failure is not evidence that the disk write failed.
        }
        try
        {
            await using var published = ProjectFileVersion.Open(path);
            var actual = await ProjectFileVersion.ReadAsync(published, CancellationToken.None).ConfigureAwait(false);
            var next = new ProjectCoordinates(_target.Name, _output.Id);
            ProjectFileVersion.VerifyPath(path, next, actual.Id);
            if (actual.Length != _output.Length || actual.Sha256 != _output.Sha256)
                throw new IOException("The published bytes did not match the validated package.");
            if (_preimage is not null)
            {
                // The original read handle denies writes throughout replacement. A name swap
                // in the final OS call window is detectable from the actual displaced ID.
                if (ProjectFileVersion.Observe(_preimage).File != _disk!.Id ||
                    File.GetLastWriteTimeUtc(_source!.SafeFileHandle) != _disk.LastWriteTimeUtc)
                    throw new IOException("Another version was displaced during publication.");
            }
            if (current) owner?.Commit(new(path, next, actual), _pending);
            VerifiedPreimage = _preimage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            owner?.Freeze(_pending, current);
            throw new MidoraPackageExceptionV1(MidoraPackageStageV1.Publish,
                "The target may already have changed. Publication could not be verified. Do not retry in place. " +
                "Keep the recovery files and save a separate copy.\n" +
                (permanentPath is null ? "" : $"Permanent backup: {permanentPath}\n") +
                (_preimage is null ? "" : $"Displaced file: {_preimage}"), path, backupPath: permanentPath ?? _preimage,
                temporaryPath: temporary, innerException: ex);
        }
    }

    private bool StillOriginal(string temporary)
    {
        try
        {
            return ProjectFileVersion.Observe(temporary) == _staged &&
                (_preimage is null || !File.Exists(_preimage)) &&
                (_disk is null || ProjectFileVersion.Observe(path) == _target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        _prepared?.Dispose();
        _source?.Dispose();
        _protectedCopy?.Dispose();
        _backup.Dispose();
        _pending.Dispose();
    }
}
