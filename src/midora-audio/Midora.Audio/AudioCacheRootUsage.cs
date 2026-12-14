using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Midora.Common.Coordination;

namespace Midora.Audio;

/// <summary>
/// Diagnostic sample only. The charge is atomic, but the physical directory walk is
/// deliberately outside the gate. It must never participate in admission decisions.
/// </summary>
internal readonly record struct AudioCacheRootUsage(
    ReusableBudget Budget, long PackRecordBytes, long ReusableAllocation, long TransientAllocation, bool Complete)
{
    internal long DeadOrStagedBytes => Math.Max(0, PackRecordBytes - Budget.Live);
    internal long OverLimitBytes => Budget.Live >= Budget.Limit
        ? checked(Budget.Live - Budget.Limit + Budget.Reserved)
        : Math.Max(0, Budget.Reserved - (Budget.Limit - Budget.Live));

    internal static AudioCacheRootUsage Sample(string root, ReusableBudget budget)
    {
        long packs = 0, reusable = 0, transient = 0;
        bool complete = true;
        try
        {
            foreach (var path in Directory.EnumerateDirectories(root, "session-*"))
            {
                string name = Path.GetFileName(path);
                if (!name.StartsWith("session-", StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.AsSpan(8), "N", out _)) continue;
                try
                {
                    using var reader = OwnedWorkDirectory.ProtectReader(path, WorkArea.AudioCache);
                    if (reader is null) { complete = false; continue; }
                    Visit(Path.Combine(path, "reusable"), true, 0);
                    Visit(Path.Combine(path, "transient"), false, 0);
                }
                catch (Exception ex) when (Unavailable(ex)) { complete = false; }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { complete = false; }
        return new(budget, packs, reusable, transient, complete);

        void Visit(string path, bool reusableArea, int depth)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                complete = false;
                return;
            }
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) { complete = false; continue; }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (depth == 0) Visit(entry, reusableArea, depth + 1);
                    else complete = false;
                    continue;
                }
                using var handle = File.OpenHandle(entry, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!GetFileInformationByHandleEx(handle, 1, out var info, 24) || info.AllocationSize < 0 || info.EndOfFile < 0)
                {
                    complete = false;
                    continue;
                }
                if (!reusableArea) transient = checked(transient + info.AllocationSize);
                else
                {
                    reusable = checked(reusable + info.AllocationSize);
                    if (entry.EndsWith(".mcap", StringComparison.Ordinal))
                        packs = checked(packs + Math.Max(0, info.EndOfFile - AudioCachePackStore.PackHeaderSize));
                }
            }
        }
    }

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or OverflowException or System.ComponentModel.Win32Exception;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FileStandardInfo
    {
        [FieldOffset(0)] internal long AllocationSize;
        [FieldOffset(8)] internal long EndOfFile;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
        out FileStandardInfo result, uint size);
}
