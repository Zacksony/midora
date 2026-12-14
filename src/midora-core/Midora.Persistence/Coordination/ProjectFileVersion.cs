using System.Buffers;
using System.ComponentModel;
using System.Security.Cryptography;
using Midora.Common.Coordination;

namespace Midora.Persistence;

/// <summary>Evidence for exactly the path shown by the file picker. No open handles.</summary>
public sealed class ProjectSaveTarget
{
    internal ProjectSaveTarget(string path, ProjectCoordinates coordinates, ProjectFileVersion? version)
    {
        Path = path;
        Coordinates = coordinates;
        Version = version;
    }

    public string Path { get; }
    public bool Exists => Version is not null;
    public long? Length => Version?.Length;
    public DateTime? LastWriteTimeUtc => Version?.LastWriteTimeUtc;
    internal ProjectCoordinates Coordinates { get; }
    internal ProjectFileVersion? Version { get; }

    public static async Task<ProjectSaveTarget> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var coordinates = ProjectFileVersion.Observe(path);
        string full = System.IO.Path.GetFullPath(path);
        if (!coordinates.File.HasValue) return new(full, coordinates, null);
        await using var file = ProjectFileVersion.Open(full);
        var version = await ProjectFileVersion.ReadAsync(file, cancellationToken).ConfigureAwait(false);
        ProjectFileVersion.VerifyPath(full, coordinates, version.Id);
        return new(full, coordinates, version);
    }
}

public sealed class ProjectFileConflictException : MidoraPackageExceptionV1
{
    internal ProjectFileConflictException(string path, ProjectSaveTarget? disk, string? backup, Exception? inner = null)
        : base(MidoraPackageStageV1.Preflight,
            disk is null
                ? "The original file is missing or cannot be verified. It was not recreated. Save a copy or cancel."
                : "The file on disk has changed since it was opened or last saved. No changes were written.",
            targetPath: path, innerException: inner)
    {
        Disk = disk;
        PermanentBackupPath = backup;
    }

    public ProjectSaveTarget? Disk { get; }
    public string? PermanentBackupPath { get; }
}

internal sealed class ProjectClaimException(CoordinationKey key, string path)
    : MidoraPackageExceptionV1(MidoraPackageStageV1.Preflight,
        "Another project session is using this file or its destination. Choose a different file.", path)
{
    internal CoordinationKey Key { get; } = key;
}

internal sealed record ProjectFileVersion(StorageIdentity Id, long Length, DateTime LastWriteTimeUtc, string Sha256)
{
    internal static ProjectCoordinates Observe(string path)
    {
        try { return WindowsStorageIdentity.Observe(path); }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new MidoraPackageExceptionV1(MidoraPackageStageV1.Preflight,
                "Cannot verify the project file or its directory. Check the path and permissions.", path, innerException: ex);
        }
    }

    internal static FileStream Open(string path, FileShare share = FileShare.Read) =>
        new(path, FileMode.Open, FileAccess.Read, share, 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static StorageIdentity Identity(FileStream stream)
    {
        try { return WindowsStorageIdentity.Read(stream.SafeFileHandle); }
        catch (Win32Exception ex) { throw new IOException("Cannot verify the file identity.", ex); }
    }

    internal static async Task<ProjectFileVersion> ReadAsync(FileStream stream, CancellationToken token)
    {
        stream.Position = 0;
        var id = Identity(stream);
        long length = stream.Length;
        DateTime stamp = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        string digest = await DigestAsync(stream, length, token).ConfigureAwait(false);
        if (stream.Position != length || stream.Length != length ||
            File.GetLastWriteTimeUtc(stream.SafeFileHandle) != stamp)
            throw new IOException("The file changed during verification.");
        return new(id, length, stamp, digest);
    }

    // Drive I/O in bounded sequential blocks. CryptoStream-sized async reads
    // are disproportionately expensive for large, already cached MIDI packs.
    private static async Task<string> DigestAsync(FileStream stream, long length, CancellationToken token)
    {
        int blockSize = (int)Math.Clamp(length, 4096, 512 * 1024);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(blockSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (stream.Position < length)
            {
                token.ThrowIfCancellationRequested();
                int size = (int)Math.Min(length - stream.Position, blockSize);
                int read = await stream.ReadAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("Unexpected end of the project file.");
                hash.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static void VerifyPath(string path, ProjectCoordinates expected, StorageIdentity? actual)
    {
        if (expected.File != actual || Observe(path) != expected)
            throw Changed(path);
    }

    internal static MidoraPackageExceptionV1 Changed(string path) => new(
        MidoraPackageStageV1.Preflight, "The selected file or its directory changed. Review the destination again.", path);
}
