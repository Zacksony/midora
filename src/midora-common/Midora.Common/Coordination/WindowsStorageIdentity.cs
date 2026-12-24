using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Midora.Common.Coordination;

// The physical object, its directory entry and its revision are three different things.
// FILE_ID_INFO is 24 bytes on Windows (including the full 128-bit ReFS file ID).
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct StorageIdentity(ulong Volume, ulong Low, ulong High)
{
    internal string Token => $"{Volume:X16}{Low:X16}{High:X16}";
}

internal readonly record struct CoordinationKey
{
    private CoordinationKey(string digest) => Digest = digest;

    internal string Digest { get; }

    // A change of software version or portable root must not partition the project keys.
    private static CoordinationKey For(string domain, string identity) =>
        new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"Midora.Coordination\0{domain}\0{identity}"))));

    internal static CoordinationKey File(StorageIdentity file) => For("object", file.Token);

    internal static CoordinationKey Name(StorageIdentity parent, string leaf) =>
        For("name", parent.Token + "\0" + leaf.ToUpperInvariant());

    internal static CoordinationKey Resource(StorageIdentity root, string resource) =>
        For("root", root.Token + "\0" + resource);

    [SupportedOSPlatform("windows")]
    internal static CoordinationKey MusicSlot(StorageIdentity root) =>
        For("slot", root.Token + "\0" + CurrentSid());

    [SupportedOSPlatform("windows")]
    internal string LocatorName(int sessionId) =>
        "Midora.Locate." + For("locate", $"{Digest}\0{CurrentSid()}\0{sessionId:X8}").Digest;

    [SupportedOSPlatform("windows")]
    private static string CurrentSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new UnauthorizedAccessException("Cannot determine the current user.");
    }
}

internal readonly record struct ProjectCoordinates(CoordinationKey Name, StorageIdentity? File)
{
    internal CoordinationKey[] Keys => File is { } file
        ? [Name, CoordinationKey.File(file)]
        : [Name];
}

internal static class WindowsStorageIdentity
{
    private const int FileIdInfo = 18;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const int FileNotFound = 2;

    // System.IO handles long paths, but direct Win32 calls otherwise depend
    // on the process manifest and machine policy. Only qualify absolute local
    // drive paths, never external identifiers, relative paths or device names.
    internal static string NativePath(string path) =>
        path.Length >= 248 && char.IsAsciiLetter(path[0]) && path[1] == ':' && Path.IsPathFullyQualified(path)
            ? @"\\?\" + Path.GetFullPath(path)
            : path;

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,
        int infoClass, out StorageIdentity identity, uint size);

    // FILE_STANDARD_INFO: AllocationSize, EndOfFile, NumberOfLinks, DeletePending,
    // Directory, padding. Never rewrite a staging header through a hard link.
    [StructLayout(LayoutKind.Sequential, Size = 24)]
    private struct FileStandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,
        int infoClass, out FileStandardInfo info, uint size);

    internal static StorageIdentity ReadPrivateFileAt(string path)
    {
        const uint openReparsePoint = 0x00200000;
        using var handle = CreateFileW(NativePath(path), 0, FileShare.ReadWrite | FileShare.Delete,
            0, OpenExisting, openReparsePoint, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return ReadPrivateFile(handle);
    }

    internal static StorageIdentity ReadPrivateFile(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 1 /* FileStandardInfo */, out FileStandardInfo info, 24))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (info.Directory != 0 || info.DeletePending != 0 || info.NumberOfLinks != 1)
            throw new IOException("A private staging file is shared or pending deletion.");
        return Read(handle);
    }

    internal static StorageIdentity Read(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, FileIdInfo, out StorageIdentity identity, 24))
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        if ((identity.Low | identity.High) == 0)
            throw new IOException("The file system did not provide a usable object identity.");
        return identity;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string name, nint attributes);

    internal static StorageIdentity CreateStagingDirectory(string path)
    {
        if (!CreateDirectoryW(NativePath(path), 0))
            throw new IOException("Could not create a private staging directory.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        return DirectoryId(path);
    }

    internal static StorageIdentity DirectoryId(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("An absolute directory is required.", nameof(path));
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) == 0)
                throw new ArgumentException("An absolute directory is required.", nameof(path));
        }
        catch (FileNotFoundException ex)
        {
            // Only the final project component may be absent, never the parent.
            throw new DirectoryNotFoundException("The coordination directory does not exist.", ex);
        }
        return Query(path, allowMissing: false)!.Value;
    }

    // This is a point observation. Re-read after claiming the keys, and compare the actual
    // open package handle before activation. Do not treat an access failure as a new file.
    internal static ProjectCoordinates Observe(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows project file coordination is required.");
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || path[1] != ':'
            || !char.IsAsciiLetter(path[0]))
            throw new ArgumentException("Expected an absolute local path.", nameof(path));

        // Win32 normalization can silently strip the trailing period or space.
        if (path[^1] is '.' or ' ' or '/' or '\\')
            throw new ArgumentException("Ambiguous file name.", nameof(path));

        string full = Path.GetFullPath(path);
        if (new DriveInfo(full[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Cannot establish a local volume identity.");
        string leaf = Path.GetFileName(full);
        if (leaf.Length == 0 || leaf[^1] is '.' or ' ' || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Ambiguous file name.", nameof(path));

        StorageIdentity parent = DirectoryId(Path.GetDirectoryName(full)!);
        StorageIdentity? file = Query(full, allowMissing: true);
        if (file.HasValue && (File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Not a regular project file.");
        return new(CoordinationKey.Name(parent, leaf), file);
    }

    private static StorageIdentity? Query(string path, bool allowMissing)
    {
        const uint openReparsePoint = 0x00200000;
        using SafeFileHandle handle = CreateFileW(NativePath(path), 0, FileShare.ReadWrite | FileShare.Delete,
            0, OpenExisting, allowMissing ? BackupSemantics | openReparsePoint : BackupSemantics, 0);
        if (!handle.IsInvalid)
            return Read(handle);
        int error = Marshal.GetLastPInvokeError();
        if (allowMissing && error == FileNotFound)
            return null;
        throw new Win32Exception(error);
    }
}
