using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Common.Coordination;

namespace Midora.Audio;

internal readonly record struct ReusableBudget(long Live, long Reserved, long Limit)
{
    internal long Available => Limit <= Live || Limit - Live <= Reserved ? 0 : Limit - Live - Reserved;
}

/// <summary>One fixed, checksummed accounting record per session.
/// Immutable packs stay private. Only registration/admission/accounting take the short
/// root mutex, never the PCM copy, device callback, or synthesis.</summary>
internal sealed class ReusableAudioBudget : IDisposable
{
    private const string Name = "quota.v1";
    private const int Size = 64;
    private readonly string _root;
    private readonly string _session;
    private readonly long _limit;
    private readonly Func<long>? _currentLimit;
    private readonly FileStream? _record;
    private long _live;
    private long _reserved;
    private bool _closed;

    internal ReusableAudioBudget(string session, long limit, Func<long>? currentLimit)
    {
        _session = session;
        _root = Path.GetDirectoryName(session)!;
        _limit = limit;
        _currentLimit = currentLimit;
        try
        {
            using var gate = Enter(_root);
            _record = new(Path.Combine(session, Name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1);
            Write(0, 0);
        }
        catch (Exception ex) when (ResourceFailure(ex))
        {
            _record?.Dispose();
            _record = null;
            Error = ex.Message;
        }
    }

    internal string? Error { get; private set; }
    internal ReusableBudget Last { get; private set; }

    internal static ResourceGate Enter(string root) => ResourceGate.Enter(root, "reusable-v1");

    private static bool ResourceFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or NotSupportedException or OverflowException or ArgumentException
        or InvalidOperationException or System.ComponentModel.Win32Exception;

    internal bool Reserve(long bytes)
    {
        if (_record is null || _closed || Error is not null || bytes <= 0) return false;
        try
        {
            if (TryCharge()) return true;
            // Reclaim a crashed peer's reservation only after the normal collector
            // has proved it inactive and removed it. Never scan/delete under the gate.
            if (Last.Live == _live && Last.Reserved == _reserved) return false;
            return OwnedWorkDirectory.Clear(_root, WorkArea.AudioCache, _session) > 0 && TryCharge();

            bool TryCharge()
            {
                using var gate = Enter(_root);
                Last = ReadTotal();
                if (bytes > Last.Available) return false;
                Write(_live, checked(_reserved + bytes));
                Last = Last with { Reserved = Last.Reserved + bytes };
                return true;
            }
        }
        catch (Exception ex) when (ResourceFailure(ex))
        {
            Error = ex.Message;
            return false;
        }
    }

    // This operation can never increase the total. If coordination fails, the old
    // charge is conservative, and the owner stops admitting new data.
    internal void Settle(long live, long consumed)
    {
        if (_record is null || _closed || (live == _live && consumed == 0)) return;
        try
        {
            if (consumed < 0 || consumed > _reserved || live < 0 || live - _live > consumed)
                throw new InvalidDataException("Unbalanced reusable audio reservation.");
            using var gate = Enter(_root);
            Write(live, _reserved - consumed);
        }
        catch (Exception ex) when (ResourceFailure(ex)) { Error = ex.Message; }
    }

    internal ReusableBudget Inspect()
    {
        using var gate = Enter(_root);
        return Last = ReadTotal();
    }

    private ReusableBudget ReadTotal()
    {
        long limit = Math.Min(_limit, _currentLimit?.Invoke() ?? _limit);
        long live = 0, reserved = 0;
        bool found = false;
        Span<byte> bytes = stackalloc byte[Size];
        foreach (string session in Directory.EnumerateDirectories(_root, "session-*"))
        {
            string name = Path.GetFileName(session);
            if (!name.StartsWith("session-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.AsSpan(8), "N", out _)) continue;
            try
            {
                if ((File.GetAttributes(session) & FileAttributes.ReparsePoint) != 0) continue;
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { continue; }
            string file = Path.Combine(session, Name);
            if (session.Equals(_session, StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                if (RandomAccess.Read(_record!.SafeFileHandle, bytes, 0) != Size)
                    throw new InvalidDataException("Incomplete reusable cache record.");
            }
            else
            {
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Linked reusable cache record.");
                    using FileStream peer = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                    if (peer.Length != Size) throw new InvalidDataException("Invalid reusable cache record size.");
                    peer.ReadExactly(bytes);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // A creator which has not registered cannot reserve until we release the gate.
                    // Do not silently treat an unaccounted existing pack as free space.
                    string packs = Path.Combine(session, "reusable");
                    if (Directory.Exists(packs) && Directory.EnumerateFiles(packs, "*.mcap").Any())
                        throw new IOException("An unaccounted audio cache session still has packs.");
                    continue;
                }
            }
            if (!bytes[..8].SequenceEqual("MIDORAQ1"u8)
                || !ValidChecksum(bytes))
                throw new InvalidDataException("Damaged reusable cache accounting record.");
            long used = BinaryPrimitives.ReadInt64LittleEndian(bytes[8..]);
            long pending = BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]);
            long maximum = BinaryPrimitives.ReadInt64LittleEndian(bytes[24..]);
            if (used < 0 || pending < 0 || maximum < 0)
                throw new InvalidDataException("Negative reusable accounting value.");
            if (_currentLimit is null) limit = Math.Min(limit, maximum);
            live = checked(live + used);
            reserved = checked(reserved + pending);
        }
        if (!found || limit < 0) throw new IOException("Cannot verify the active reusable cache budget.");
        return new(live, reserved, limit);
    }

    private static bool ValidChecksum(ReadOnlySpan<byte> bytes)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes[..32], digest);
        return bytes[32..].SequenceEqual(digest);
    }

    private void Write(long live, long reserved)
    {
        Span<byte> bytes = stackalloc byte[Size];
        "MIDORAQ1"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[8..], live);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[16..], reserved);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[24..], _limit);
        SHA256.HashData(bytes[..32], bytes[32..]);
        RandomAccess.Write(_record!.SafeFileHandle, bytes, 0);
        _live = live;
        _reserved = reserved;
    }

    public void Dispose()
    {
        if (_closed) return;
        // Only close after the final read lease. Inactive files are not charged as live.
        Settle(0, _reserved);
        _closed = true;
        _record?.Dispose();
    }
}
