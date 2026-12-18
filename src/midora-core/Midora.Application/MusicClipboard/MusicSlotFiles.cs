using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Midora.Common;
using Midora.Common.Coordination;

namespace Midora.Application.MusicClipboard;

// Pin the complete owned path for the transaction. A digest is a namespace, not an access check.
[SupportedOSPlatform("windows")]
internal sealed class MusicSlotFiles : IDisposable
{
    private readonly List<SafeFileHandle> _pins = [];
    private readonly SecurityIdentifier _user;
    private readonly StorageIdentity _root;
    internal byte[] Scope { get; }
    internal string Data { get; }
    internal string Work { get; }
    internal string Index => Path.Combine(Data, "current");
    internal string Snapshot(Guid id) => Path.Combine(Data, $"{id:N}.music");
    internal string Isolated(Guid id) => Path.Combine(Data, $"{id:N}.damaged-music");
    internal string Evidence(string digest) => Path.Combine(Data, $"{digest}.damaged-index");
    internal string Pending(Guid id) => Path.Combine(Work, $"{id:N}.part");
    internal string Ticket(Guid id) => Path.Combine(Work, $"{id:N}.hold");
    internal string Proposal(Guid id) => Path.Combine(Work, $"{id:N}.index");
    internal ResourceGate Enter() => ResourceGate.Enter(Data, "music");
    internal CoordinationKey Claim(Guid id) => CoordinationKey.Resource(_root,
        "music:" + Convert.ToHexString(Scope) + ":" + id.ToString("N"));

    internal MusicSlotFiles(MidoraProgramDataPaths paths)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        _user = identity.User ?? throw new UnauthorizedAccessException();
        if (paths != MidoraProgramData.Resolve(paths.ProgramRoot)
            || new DriveInfo(Path.GetPathRoot(paths.ProgramRoot)!).DriveType != DriveType.Fixed)
            throw new IOException("Invalid portable music storage.");
        try
        {
            _root = Pin(paths.ProgramRoot);
            string key = CoordinationKey.MusicSlot(_root).Digest;
            Scope = Convert.FromHexString(key);
            Data = PrivateRoot(paths.DataRoot, paths.SharedClipboardDirectory, key);
            Work = PrivateRoot(paths.TemporaryRoot, paths.SharedClipboardPreparation, key);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private string PrivateRoot(string parent, string directory, string key)
    {
        if (Pin(parent).Volume != _root.Volume || Pin(directory).Volume != _root.Volume)
            throw new IOException("The music clipboard requires one volume.");
        string path = Path.Combine(directory, key);
        DirectoryInfo info = new(path);
        if (!info.Exists)
        {
            DirectorySecurity access = new();
            access.SetOwner(_user);
            access.SetAccessRuleProtection(true, false);
            access.AddAccessRule(new(_user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            info.Create(access);
        }
        if (Pin(path).Volume != _root.Volume) throw new IOException("Invalid music directory.");
        CheckAcl(info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access), true);
        return path;
    }

    private StorageIdentity Pin(string path)
    {
        const uint backupSemantics = 0x02000000, noFollow = 0x00200000;
        var handle = CreateFileW(WindowsStorageIdentity.NativePath(path), 0, FileShare.ReadWrite, 0, 3, backupSemantics | noFollow, 0);
        if (handle.IsInvalid) throw Error();
        _pins.Add(handle);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("Music storage must be an ordinary directory.");
        return WindowsStorageIdentity.Read(handle);
    }

    private void CheckAcl(FileSystemSecurity security, bool directory)
    {
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        if (!_user.Equals(security.GetOwner(typeof(SecurityIdentifier)))
            || directory && !security.AreAccessRulesProtected || rules.Count != 1
            || rules[0] is not FileSystemAccessRule rule || !rule.IdentityReference.Equals(_user)
            || rule.AccessControlType != AccessControlType.Allow
            || rule.FileSystemRights != FileSystemRights.FullControl
            || directory && rule.InheritanceFlags != (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))
            throw new UnauthorizedAccessException("The music clipboard is not private to this Windows user.");
    }

    internal FileStream Create(string path)
    {
        var access = new FileSecurity();
        access.SetOwner(_user);
        access.SetAccessRuleProtection(true, false);
        access.AddAccessRule(new(_user, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.Read,
            65536, FileOptions.None, access);
    }

    internal FileStream Open(string path, bool reclaim = false, bool moving = false)
    {
        const uint genericRead = 0x80000000, delete = 0x10000, noFollow = 0x00200000;
        var handle = CreateFileW(WindowsStorageIdentity.NativePath(path), genericRead | (reclaim ? delete : 0),
            reclaim ? FileShare.None : moving ? FileShare.Read | FileShare.Delete : FileShare.Read, 0, 3, noFollow, 0);
        if (handle.IsInvalid) throw Error();
        FileStream? file = null;
        try
        {
            if (!GetFileInformationByHandle(handle, out var info)) throw Error();
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                || info.Links != 1 || WindowsStorageIdentity.Read(handle).Volume != _root.Volume)
                throw new IOException("Unsafe music clipboard object.");
            file = new FileStream(handle, FileAccess.Read, 4096);
            CheckAcl(file.GetAccessControl(), false);
            return file;
        }
        catch
        {
            file?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    // FILE_RENAME_INFO for win-x64: FALSE at 0, null RootDirectory at 8,
    // UTF-16 byte length at 16, FileName at 20. Rename the validated handle,
    // never a second lookup of an untrusted source name. No replacement.
    internal void Isolate(FileStream exclusive, Guid generation)
    {
        string path = WindowsStorageIdentity.NativePath(Isolated(generation));
        int length = checked(path.Length * sizeof(char));
        byte[] info = new byte[checked(24 + length)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(16), length);
        System.Text.Encoding.Unicode.GetBytes(path, info.AsSpan(20));
        if (!Rename(exclusive.SafeFileHandle, 3, info, (uint)info.Length)) throw Error();
    }

    internal static void Unlink(FileStream exclusive)
    {
        int delete = 1;
        if (!SetFileInformationByHandle(exclusive.SafeFileHandle, 4, ref delete, 4)) throw Error();
    }

    private static IOException Error()
    {
        int code = Marshal.GetLastPInvokeError();
        return code == 2 ? new FileNotFoundException("Missing music clipboard file.")
            : new IOException("Cannot access the music clipboard file.", new Win32Exception(code));
    }

    public void Dispose()
    {
        foreach (var pin in _pins) pin.Dispose();
        _pins.Clear();
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInfoNative
    {
        [FieldOffset(0)] internal FileAttributes Attributes;
        [FieldOffset(40)] internal uint Links;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    private static extern bool Rename(SafeFileHandle file, int infoClass, byte[] info, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref int info, uint size);
}
