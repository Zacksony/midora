using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Midora.Common.Coordination;

namespace Midora.Application.MusicClipboard;

[SupportedOSPlatform("windows")]
internal sealed class MusicStorageBudget(MusicSlotFiles files, long quota, bool fixture)
{
    private const int MaxFiles = 256;
    private const int TicketBytes = 128;

    // One reservation covers a partial file OR the placed generation, never both.
    private readonly record struct Reservation(long Bytes, StorageIdentity Identity);

    internal void Register(Guid id, long bytes, FileStream body)
    {
        var reservation = new Reservation(bytes, WindowsStorageIdentity.Read(body.SafeFileHandle));
        // A partial ticket is not a reservation and must never poison the next admission.
        string draft = Path.Combine(files.Work, $"{id:N}.register");
        using (var file = files.Create(draft))
        {
            file.Write(Ticket(id, reservation));
            file.Flush(true);
        }
        File.Move(draft, files.Ticket(id));
    }

    private byte[] Ticket(Guid id, Reservation reservation)
    {
        byte[] data = new byte[TicketBytes];
        Span<byte> p = data;
        "MIDORAR1"u8.CopyTo(p);
        files.Scope.CopyTo(p[8..40]);
        id.TryWriteBytes(p[40..]);
        BinaryPrimitives.WriteInt64LittleEndian(p[56..], reservation.Bytes);
        BinaryPrimitives.WriteUInt64LittleEndian(p[64..], reservation.Identity.Volume);
        BinaryPrimitives.WriteUInt64LittleEndian(p[72..], reservation.Identity.Low);
        BinaryPrimitives.WriteUInt64LittleEndian(p[80..], reservation.Identity.High);
        SHA256.HashData(p[..96], p[96..]);
        return data;
    }

    private Reservation ReadTicket(Guid id, FileStream file)
    {
        Span<byte> p = stackalloc byte[TicketBytes];
        if (file.Length != TicketBytes) throw InvalidTicket();
        file.ReadExactly(p);
        Reservation value = new(BinaryPrimitives.ReadInt64LittleEndian(p[56..]),
            new(BinaryPrimitives.ReadUInt64LittleEndian(p[64..]),
                BinaryPrimitives.ReadUInt64LittleEndian(p[72..]),
                BinaryPrimitives.ReadUInt64LittleEndian(p[80..])));
        if (value.Bytes is < MusicLimits.Header or > MusicLimits.Snapshot || !p.SequenceEqual(Ticket(id, value)))
            throw InvalidTicket();
        return value;
    }

    private static IOException InvalidTicket() => new("Invalid music clipboard reservation.");

    private static bool Recognized(string path, string suffix, out Guid id)
    {
        id = default;
        string leaf = Path.GetFileName(path);
        return leaf.Length == 32 + suffix.Length && leaf.EndsWith(suffix, StringComparison.Ordinal)
            && Guid.TryParseExact(leaf.AsSpan(0, 32), "N", out id) && id != Guid.Empty
            && leaf == id.ToString("N") + suffix;
    }

    internal void RequireRecoverySpace(bool newEvidence)
    {
        // Leave room for another known generation, including its index and ticket.
        RequireRoomForCopy(newEvidence ? 1 : 0);
        Check((newEvidence ? MusicCodec.IndexBytes : 0) + MusicCodec.SingleTimelineItemBytes);
    }

    internal void RequireRoomForCopy(int evidence = 0)
    {
        // Another writer can finish outside the gate. Reserve a Data slot for
        // every pending body and a Work slot for its not-yet-created proposal.
        var work = Entries(files.Work).ToHashSet(StringComparer.Ordinal);
        var data = Entries(files.Data).ToArray();
        int prepared = 0, proposals = 0;
        foreach (string entry in work)
        {
            if (!Recognized(entry, ".part", out Guid id)) continue;
            prepared++;
            if (!work.Contains(files.Proposal(id))) proposals++;
        }
        int pointer = data.Contains(files.Index, StringComparer.Ordinal) ? 0 : 1;
        if (work.Count + proposals + 3 > MaxFiles ||
            data.Length + prepared + pointer + evidence + 1 > MaxFiles)
            throw new IOException("Not enough space for music clipboard entries. Preserve and move old evidence offline.");
    }

    // Bound metadata work even if the tree contains unexpected entries.
    private static IEnumerable<string> Entries(string path)
    {
        int n = 0;
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            if (++n > MaxFiles) throw new IOException("Too many music clipboard entries. Retry after cleanup.");
            if ((File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Unexpected music clipboard entry.");
            yield return entry;
        }
    }

    internal (long Used, long Reserved) Check(long request)
    {
        var reservations = new Dictionary<Guid, long>();
        long used = 0, reserved = 0;
        foreach (string entry in Entries(files.Work))
        {
            if (!Recognized(entry, ".hold", out Guid id)) continue;
            using var ticket = files.Open(entry);
            long bytes = ReadTicket(id, ticket).Bytes;
            reserved = checked(reserved + bytes);
            reservations.Add(id, bytes);
        }
        foreach (string entry in Entries(files.Work).Concat(Entries(files.Data)))
        {
            if (entry == files.Index || Recognized(entry, ".hold", out _) && Path.GetDirectoryName(entry) == files.Work)
                continue;
            long actual = new FileInfo(entry).Length;
            if ((Recognized(entry, ".part", out var id) || Recognized(entry, ".music", out id))
                && reservations.Remove(id, out long limit))
            {
                if (actual > limit) throw InvalidTicket();
                reserved -= actual;
            }
            else if (Recognized(entry, ".index", out _) && actual <= MusicCodec.IndexBytes)
                continue; // Fixed control records covered by the filesystem margin.
            used = checked(used + actual);
        }
        long available = new DriveInfo(Path.GetPathRoot(files.Data)!).AvailableFreeSpace;
        if (request < 0 || request > quota - used - reserved
            || request > available - MusicLimits.Margin - reserved)
            throw new IOException("Not enough space to copy. The previous music clipboard is unchanged.");
        return (used, reserved);
    }

    internal void RequirePlaced(Guid id, FileStream file)
    {
        using var ticket = files.Open(files.Ticket(id));
        var hold = ReadTicket(id, ticket);
        if (file.Length != hold.Bytes || WindowsStorageIdentity.Read(file.SafeFileHandle) != hold.Identity)
            throw InvalidTicket();
    }

    internal void CheckFreshSlot()
    {
        foreach (string path in Entries(files.Data))
        {
            if (!Recognized(path, ".music", out var id)) continue;
            using var placed = files.Open(path);
            try
            {
                RequirePlaced(id, placed);
                // A killed writer can leave a ticket even *after* switching.
                // Only an unconsumed proposal proves that this was never current.
                using var proposal = files.Open(files.Proposal(id));
                var pending = MusicCodec.ReadIndex(proposal, files.Scope);
                if (pending.Generation != id || pending.Length != placed.Length) throw InvalidTicket();
            }
            catch (FileNotFoundException ex)
            {
                throw new InvalidDataException("Missing current music clipboard index. Preserved existing data.", ex);
            }
        }
    }

    // Caller holds the short gate and already validated current. An unrecognized file is never a candidate.
    internal bool NeedsRetry { get; private set; }
    internal bool Occupied { get; private set; }
    internal bool SharingConflict { get; private set; }
    internal bool Unverified { get; private set; }

    internal int Collect(Guid current)
    {
        NeedsRetry = Occupied = SharingConflict = Unverified = false;
        int removed = 0;
        foreach (string path in Entries(files.Data).Concat(Entries(files.Work)).ToArray())
        {
            bool work = Path.GetDirectoryName(path) == files.Work;
            bool ticket = work && (Recognized(path, ".hold", out _) || Recognized(path, ".register", out _));
            bool proposal = work && Recognized(path, ".index", out _);
            if (!ticket && !proposal && (work || !Recognized(path, ".music", out _))) continue;
            Guid id = Guid.ParseExact(Path.GetFileNameWithoutExtension(path), "N");
            if (!work && id == current) continue;
            var result = CoordinationLease.TryAcquire(files.Claim(id));
            using var claim = result.Lease;
            if (claim is null)
            {
                // A killed writer may have exited before the last observer handle
                // closes. Retry only in bounded maintenance; never steal a lease.
                if (result.Status == ClaimStatus.Occupied) Occupied = NeedsRetry = true;
                else Unverified = true;
                continue;
            }
            try
            {
                using var owner = files.Open(path, reclaim: true);
                if (ticket)
                {
                    Reservation hold = ReadTicket(id, owner);
                    // A failed first publication needs the reservation to prove ownership
                    // until the orphan is actually unlinked. Retain it across sharing violations.
                    if (current == Guid.Empty && File.Exists(files.Snapshot(id))) continue;
                    try
                    {
                        using var partial = files.Open(files.Pending(id), reclaim: true);
                        if (WindowsStorageIdentity.Read(partial.SafeFileHandle) != hold.Identity
                            || partial.Length > hold.Bytes) continue;
                        MusicSlotFiles.Unlink(partial);
                    }
                    catch (FileNotFoundException) { } // Already moved into Data.
                }
                else if (proposal)
                {
                    MusicVersion version = MusicCodec.ReadIndex(owner, files.Scope);
                    if ((version.Empty ? version.Change : version.Generation) != id) continue;
                    if (current == Guid.Empty && File.Exists(files.Snapshot(id))) continue;
                }
                else
                {
                    MusicCodec.ReadManifest(owner, files.Scope, id, out _, out _, fixture);
                }
                MusicSlotFiles.Unlink(owner);
                removed++;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                // Sharing violations can briefly outlive a dead reader. Unknown formats are not transient.
                if (IsSharingConflict(ex))
                    SharingConflict = NeedsRetry = true;
                else Unverified = true;
            }
        }
        return removed;
    }

    internal static bool IsSharingConflict(Exception ex) =>
        ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 32 or 33 } ||
        ex is IOException && (ex.HResult & 0xffff) is 32 or 33;

    internal static bool Recoverable(Exception ex) =>
        ex is IOException or InvalidDataException or NotSupportedException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception;
}
