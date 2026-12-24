using System.ComponentModel;
using System.Text;

namespace Midora.Common.Coordination;

internal enum WorkArea { Temporary, Content, AudioCache }

/// <summary>One lifetime protocol for the existing three v1 on-disk formats.
/// The name claim protects the transitions; the owner and any independent workers
/// keep OS handles in the intervening time. No root-wide lock across scans or I/O.</summary>
internal sealed class OwnedWorkDirectory : IDisposable
{
    private readonly WorkArea _area;
    private readonly StorageIdentity _identity;
    private FileStream? _active;

    internal string DirectoryPath { get; }

    private OwnedWorkDirectory(string path, WorkArea area, StorageIdentity identity, FileStream active)
    {
        DirectoryPath = path;
        _area = area;
        _identity = identity;
        _active = active;
    }

    private static string Manifest(WorkArea area) =>
        area == WorkArea.Temporary ? "midora-temp.manifest" : "session.manifest";

    private static string Active(WorkArea area) =>
        area == WorkArea.Temporary ? "midora-temp.active.lock" : "session.active.lock";

    private static byte[]? Expected(WorkArea area, string name)
    {
        int cut = name.Length - 33;
        if (cut is < 1 or > 48 || name[cut] != '-' || !Guid.TryParseExact(name.AsSpan(cut + 1), "N", out _))
            return null;
        string purpose = name[..cut];
        if (area == WorkArea.Temporary)
        {
            if (!purpose.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return null;
            return Encoding.UTF8.GetBytes($"MIDORA_OWNED_TEMPORARY_V1\n{name}\n{purpose}\n");
        }
        if (purpose != "session") return null;
        string magic = area == WorkArea.Content ? "MIDORA_SESSION_CONTENT_V1" : "MIDORA_AUDIO_CACHE_SESSION_V1";
        return Encoding.UTF8.GetBytes($"{magic}\n{name}\n");
    }

    private static CoordinationLease Claim(string root, string name)
    {
        var result = CoordinationLease.TryAcquire(ResourceGate.Key(root, "child:" + name.ToUpperInvariant()));
        return result.Lease ?? throw new IOException("Working directory is busy or inaccessible.", result.Error);
    }

    internal static OwnedWorkDirectory Create(string root, WorkArea area, string purpose = "session",
        Action<string>? afterManifest = null)
    {
        Directory.CreateDirectory(root);
        string name = purpose + "-" + Guid.NewGuid().ToString("N");
        byte[] bytes = Expected(area, name) ?? throw new ArgumentException("Invalid temporary purpose.", nameof(purpose));
        string path = Path.Combine(root, name);
        using var claim = Claim(root, name);
        StorageIdentity identity = WindowsStorageIdentity.CreateStagingDirectory(path);
        FileStream? active = null;
        try
        {
            active = new(Path.Combine(path, Active(area)), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1);
            using (var manifest = new FileStream(Path.Combine(path, Manifest(area)), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                manifest.Write(bytes);
                manifest.Flush(true);
            }
            afterManifest?.Invoke(path);
            return new(path, area, identity, active);
        }
        catch
        {
            active?.Dispose();
            try
            {
                if (PhysicalId(path) == identity)
                {
                    File.Delete(Path.Combine(path, Manifest(area)));
                    File.Delete(Path.Combine(path, Active(area)));
                    Directory.Delete(path);
                }
            }
            catch (Exception ex) when (Recoverable(ex)) { }
            throw;
        }
    }

    internal static StorageIdentity PhysicalId(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Working directory is a link.");
        return WindowsStorageIdentity.DirectoryId(path);
    }

    private static bool Recoverable(Exception ex) => ex is IOException or InvalidDataException
        or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException;

    internal static int Clear(string root, WorkArea area, string? exclude = null)
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(root)) return 0;
            var originalRoot = PhysicalId(root);
            foreach (string path in Directory.EnumerateDirectories(root))
            {
                if (string.Equals(path, exclude, StringComparison.OrdinalIgnoreCase)) continue;
                if (TryRemove(root, path, area, originalRoot)) removed++;
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { }
        return removed;
    }

    private static FileStream OpenManifest(string path, WorkArea area, byte[] expected, FileShare share)
    {
        string file = Path.Combine(path, Manifest(area));
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Manifest is a link.");
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, share);
        try
        {
            Span<byte> bytes = stackalloc byte[expected.Length];
            if (stream.Length != bytes.Length) throw new InvalidDataException("Unknown working directory.");
            stream.ReadExactly(bytes);
            if (!bytes.SequenceEqual(expected)) throw new InvalidDataException("Unknown owner.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    // Readers are independent of the lifetime of the parent process. The exclusive
    // manifest open by a collector cannot succeed while a reader is alive (and vice versa).
    internal static IDisposable? ProtectReader(string? directory, WorkArea area)
    {
        if (directory is null || Expected(area, Path.GetFileName(directory)) is not { } bytes) return null;
        _ = PhysicalId(directory);
        return OpenManifest(directory, area, bytes, FileShare.Read);
    }

    private static bool TryRemove(string root, string path, WorkArea area, StorageIdentity originalRoot,
        StorageIdentity? ownedId = null)
    {
        try
        {
            string name = Path.GetFileName(path);
            if (Expected(area, name) is not { } expected ||
                !string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase)) return false;
            var observed = ownedId ?? PhysicalId(path);
            using var claim = Claim(root, name);
            if (originalRoot != PhysicalId(root) || observed != PhysicalId(path)) return false;
            string active = Path.Combine(path, Active(area));
            string manifest = Path.Combine(path, Manifest(area));
            // Try the active handle first: scanning an active session must never
            // temporarily block a worker which is attaching to its manifest.
            if (File.Exists(active) && (File.GetAttributes(active) & FileAttributes.ReparsePoint) != 0)
                return false;
            using (var exclusive = File.Exists(active)
                ? new FileStream(active, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1) : null)
            using (var proof = OpenManifest(path, area, expected, FileShare.None))
            {
                if (exclusive is { Length: not 0 } || !RecognizedTree(path, area, 0)) return false;
                if (observed != PhysicalId(path) || originalRoot != PhysicalId(root)) return false;
                // Leave both proofs for the next cleanup if any ordinary payload is still open.
                foreach (string entry in Directory.EnumerateFileSystemEntries(path))
                {
                    if (entry == active || entry == manifest || area == WorkArea.AudioCache && Path.GetFileName(entry) == "quota.v1") continue;
                    if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                    else File.Delete(entry);
                }
                // Keep an interrupted owner's quota charge until its packs are gone.
                if (area == WorkArea.AudioCache) File.Delete(Path.Combine(path, "quota.v1"));
            }
            if (observed != PhysicalId(path)) return false;
            File.Delete(active);
            File.Delete(manifest);
            Directory.Delete(path);
            return true;
        }
        catch (Exception ex) when (Recoverable(ex)) { return false; }
    }

    private static bool RecognizedTree(string path, WorkArea area, int depth)
    {
        foreach (string file in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
            string name = Path.GetFileName(file);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (area != WorkArea.AudioCache || depth >= 2 ||
                    !(depth == 0 ? name is "reusable" or "transient" :
                        Unique(name, ".compact-", "") || Unique(name, "recovery-", ".spool.journal"))
                    || !RecognizedTree(file, area, depth + 1)) return false;
                continue;
            }
            if (depth == 0 && (name == Active(area) || name == Manifest(area))) continue;
            bool known = area switch
            {
                WorkArea.Content => Numbered(name, "mt_", ".mpk"),
                WorkArea.AudioCache => depth == 0 ? name == "quota.v1" :
                    depth == 2 && Unique(Path.GetFileName(path), "recovery-", ".spool.journal")
                        && name is "directory.mcjd" or "directory.mcjd.part" ||
                    name is "pack-index.mcix" or "pack-index.mcix.tmp" ||
                    Numbered(name, "pack-", ".mcap") || Numbered(name, "journal-", ".mcap") ||
                    Unique(name, "recovery-", ".spool") || Unique(name, "recovery-", ".spool.invalidated") ||
                    Unique(name, "cache-benchmark-", ".tmp") ||
                    name.Length == 69 && name.EndsWith(".mcac", StringComparison.Ordinal)
                        && name.AsSpan(0, 64).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0,
                _ => name is "records.pages" or "detached-edit.pages" or "incomplete-pages.bin" or
                    "smf-channel.runs" or "midi-render.runs" or "compiled-audio-plan.mdap" or
                    "segment-cache-read.marm" or "segment-cache-read.marm.corrupt" or "soundfonts.masf" ||
                    Numbered(name, "values-", ".pages") || Numbered(name, "run-", ".ids") ||
                    Numbered(name, "smf-channel-pass-", ".runs") || Numbered(name, "opaque-pass-", ".runs") ||
                    Numbered(name, "midi-render-pass-", ".runs") || Numbered(name, "held-preview-plan-", ".mdap") ||
                    Numbered(name, "request-", ".mawr") || Numbered(name, "request-", ".mawr.tmp") ||
                    Numbered(name, "response-", ".maws") || Numbered(name, "response-", ".maws.tmp") ||
                    Unique(name, "midi-events-", ".mres")
            };
            if (!known) return false;
        }
        return true;
    }

    private static bool Unique(string name, string prefix, string suffix) =>
        name.Length == prefix.Length + 32 + suffix.Length && name.StartsWith(prefix, StringComparison.Ordinal)
        && name.EndsWith(suffix, StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _);

    private static bool Numbered(string name, string prefix, string suffix) =>
        name.Length > prefix.Length + suffix.Length && name.StartsWith(prefix, StringComparison.Ordinal)
        && name.EndsWith(suffix, StringComparison.Ordinal)
        && name.AsSpan(prefix.Length, name.Length - prefix.Length - suffix.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _active, null) is not { } active) return;
        active.Dispose();
        string root = Path.GetDirectoryName(DirectoryPath)!;
        try { TryRemove(root, DirectoryPath, _area, PhysicalId(root), _identity); }
        catch (Exception ex) when (Recoverable(ex)) { }
    }
}
