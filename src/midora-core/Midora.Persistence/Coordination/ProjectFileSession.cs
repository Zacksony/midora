using System.Runtime.CompilerServices;
using Midora.Common.Coordination;
using Midora.Domain;

namespace Midora.Persistence;

// A reservation consists of independent handles: the name survives Replace, the object does not.
// Never block while holding an earlier key. A failed acquisition rolls back only this request.
internal sealed class ProjectClaims : IDisposable
{
    private readonly Dictionary<CoordinationKey, CoordinationLease> _leases = [];

    internal void Acquire(string path, IEnumerable<CoordinationKey> keys, ProjectClaims? alreadyOwned = null)
    {
        foreach (var key in keys.OrderBy(k => k.Digest, StringComparer.Ordinal))
        {
            if (_leases.ContainsKey(key) || alreadyOwned?._leases.ContainsKey(key) == true) continue;
            var result = CoordinationLease.TryAcquire(key);
            if (result.Status == ClaimStatus.Occupied)
                throw new ProjectClaimException(key, path);
            if (result.Lease is null)
                throw new MidoraPackageExceptionV1(MidoraPackageStageV1.Preflight,
                    "Could not establish exclusive project ownership. No write was authorized.", path,
                    innerException: result.Error);
            _leases.Add(key, result.Lease);
        }
    }

    internal void TransferTo(ProjectClaims destination)
    {
        foreach (var pair in _leases) destination._leases.Add(pair.Key, pair.Value);
        _leases.Clear();
    }

    internal void KeepOnly(ProjectCoordinates coordinates)
    {
        var retained = coordinates.Keys;
        foreach (var key in _leases.Keys.ToArray())
            if (!retained.Contains(key) && _leases.Remove(key, out var lease)) lease.Dispose();
    }

    public void Dispose()
    {
        foreach (var lease in _leases.Values.Reverse()) lease.Dispose();
        _leases.Clear();
    }
}

// Runtime-only. Both candidate-to-document handoffs use the exact same owner; no close/reopen gap.
internal sealed class ProjectFileSession : IDisposable
{
    private static readonly ConditionalWeakTable<MidoraProject, ProjectFileSession> Sessions = new();
    private readonly object _gate = new();
    private bool _closing;
    private bool _saving;
    private bool _uncertain;
    private ProjectSaveTarget? _baseline;
    private string? _importPath;
    private StorageIdentity? _importFile;
    private Action<ProjectCoordinates?>? _notify;

    internal ProjectClaims Claims { get; } = new();

    private readonly ProjectClaims _unverifiedCopies = new();

    internal static ProjectFileSession For(MidoraProject project)
    {
        lock (Sessions)
        {
            if (Sessions.TryGetValue(project, out var existing)) return existing;
            var owner = new ProjectFileSession();
            project.RegisterRuntimeResource(owner);
            Sessions.Add(project, owner);
            return owner;
        }
    }

    internal ProjectSaveTarget? Baseline { get { lock (_gate) return _baseline; } }

    // A read-only import is not a working file. Remember its name and, where supported,
    // the actual source handle's identity without acquiring a claim or retaining the handle.
    internal void ProtectMidiSource(FileStream source)
    {
        _importPath = source.Name;
        if (!OperatingSystem.IsWindows()) return;
        try { _importFile = WindowsStorageIdentity.Read(source.SafeFileHandle); }
        catch (System.ComponentModel.Win32Exception) { /* Identity unavailable on this volume. */ }
        catch (IOException) { /* The original path is still protected. */ }
    }

    internal void CheckMidiSourceDestination(string path)
    {
        if (_importPath is not null)
            CheckMidiSource(Path.GetFullPath(path), ProjectFileVersion.Observe(path).File);
    }

    internal void CheckMidiSource(string path, StorageIdentity? file)
    {
        if (_importPath is not null && (string.Equals(path, _importPath, StringComparison.OrdinalIgnoreCase)
            || (file.HasValue && file == _importFile)))
            throw new InvalidOperationException("A project cannot overwrite its source MIDI file. Choose another destination.");
    }

    internal void Register(Action<ProjectCoordinates?> notify)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            _notify?.Invoke(null);
            _notify = notify;
            notify(_baseline?.Coordinates);
        }
    }

    internal void Open(ProjectSaveTarget baseline, ProjectClaims acquired)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            acquired.TransferTo(Claims);
            _baseline = baseline;
        }
    }

    internal IDisposable BeginSave(bool copy)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            if (_saving) throw new InvalidOperationException("A project save is already in progress.");
            if (_uncertain && !copy)
                throw new IOException("A previous publication could not be verified. Save a separate copy and inspect the files before reopening.");
            _saving = true;
            return new SaveScope(this);
        }
    }

    internal void Commit(ProjectSaveTarget next, ProjectClaims pending)
    {
        lock (_gate)
        {
            pending.TransferTo(Claims);
            _baseline = next;
            _notify?.Invoke(next.Coordinates);
            Claims.KeepOnly(next.Coordinates);
        }
    }

    internal void Freeze(ProjectClaims pending, bool current)
    {
        lock (_gate)
        {
            if (!current)
            {
                pending.TransferTo(_unverifiedCopies);
                return;
            }
            pending.TransferTo(Claims);
            _uncertain = true;
            _notify?.Invoke(null);
        }
    }

    private sealed class SaveScope(ProjectFileSession session) : IDisposable
    {
        public void Dispose()
        {
            lock (session._gate)
            {
                session._saving = false;
                if (session._closing) session.Release();
            }
        }
    }

    private void Release()
    {
        _notify?.Invoke(null);
        _notify = null;
        Claims.Dispose();
        _unverifiedCopies.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing) return;
            _closing = true;
            if (!_saving) Release();
        }
    }
}
