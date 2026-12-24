using System.Buffers.Binary;
using System.ComponentModel;
using System.Security.Cryptography;
using Midora.Common.Coordination;

namespace Midora.Audio;

// All records are exactly one Pack entry header. No paths or indices into
// untrusted buffers are read from disk. Covers every record, including those
// of a partially written / bypassed owner, in physical append order.
internal static class AudioCacheJournalDirectory
{
    internal const string Name = "directory.mcjd";
    internal const string Pending = Name + ".part";
    internal const int RecordSize = AudioCachePackStore.EntryHeaderSize;
    internal const int PageSize = 512 * RecordSize;
    internal const uint Magic = 0x444a434d; // MCJD
    internal const uint Volume = 0x564a434d; // MCJV
    internal const uint Seal = 0x534a434d; // MCJS
    internal const int Version = 1;

    internal static bool IsFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or NotSupportedException or Win32Exception or OverflowException
        or CryptographicException;

    internal static Guid Generation(string directory)
    {
        const string prefix = "recovery-", suffix = ".spool.journal";
        string name = Path.GetFileName(directory);
        if (name.Length != prefix.Length + 32 + suffix.Length
            || !name.StartsWith(prefix, StringComparison.Ordinal)
            || !name.EndsWith(suffix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out Guid id)
            || id == Guid.Empty)
            throw new InvalidDataException("The audio journal has no staging generation.");
        return id;
    }

    internal static StorageIdentity Identity(string directory)
    {
        _ = Generation(directory);
        _ = OwnedWorkDirectory.PhysicalId(Path.GetDirectoryName(directory)!);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Missing journal directory.");
        return OwnedWorkDirectory.PhysicalId(directory);
    }

    internal static void CheckFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("An audio journal entry is not an ordinary file.");
    }

    internal static void WriteId(Span<byte> destination, StorageIdentity identity)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination, identity.Volume);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], identity.Low);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[16..], identity.High);
    }

    internal static StorageIdentity ReadId(ReadOnlySpan<byte> source) => new(
        BinaryPrimitives.ReadUInt64LittleEndian(source),
        BinaryPrimitives.ReadUInt64LittleEndian(source[8..]),
        BinaryPrimitives.ReadUInt64LittleEndian(source[16..]));

    // Never recursively delete an unverified child. Unknown files prevent
    // deletion of the parent, just as in the dead-session sweeper.
    internal static long Clean(string directory, StorageIdentity? expected)
    {
        long released = 0;
        try
        {
            if (!Directory.Exists(directory) || Identity(directory) != expected) return 0;
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                string name = Path.GetFileName(path);
                if (name is not (Name or Pending) &&
                    !(name.Length == 21 && name.StartsWith("journal-", StringComparison.Ordinal)
                        && name.EndsWith(".mcap", StringComparison.Ordinal)
                        && name.AsSpan(8, 8).IndexOfAnyExceptInRange('0', '9') < 0)) continue;
                CheckFile(path);
                released = checked(released + new FileInfo(path).Length);
                File.Delete(path);
            }
            Directory.Delete(directory, recursive: false);
        }
        catch (Exception ex) when (IsFailure(ex) || ex is ArgumentException) { }
        return released;
    }

    internal sealed class Writer : IDisposable
    {
        private readonly string _directory;
        private readonly Guid _generation;
        private readonly StorageIdentity _identity;
        private readonly FileStream _file;
        private readonly IncrementalHash _digest;
        private readonly byte[] _page = new byte[PageSize];
        private int _offset;
        private long _count;
        private long _volumeStart;
        private int _volumes;
        private long _volumeBytes;

        internal Writer(string directory)
        {
            _directory = directory;
            _generation = Generation(directory);
            _identity = Identity(directory);
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                throw new IOException("The new audio journal directory is not empty.");
            _digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            try
            {
                _file = new FileStream(Path.Combine(directory, Pending), FileMode.CreateNew,
                    FileAccess.Write, FileShare.Read, 1, FileOptions.SequentialScan);
            }
            catch
            {
                _digest.Dispose();
                throw;
            }

            Span<byte> header = Next(Magic);
            _generation.TryWriteBytes(header[8..24]);
            WriteId(header[24..], _identity);
            BinaryPrimitives.WriteInt32LittleEndian(header[48..], RecordSize);
            BinaryPrimitives.WriteInt32LittleEndian(header[52..], AudioCachePackStore.Version);
            BinaryPrimitives.WriteInt64LittleEndian(header[56..], AudioCachePackStore.MaximumGenerationBytes);
        }

        internal void Append(ReadOnlySpan<byte> entry)
        {
            entry.CopyTo(Next(AudioCachePackStore.EntryMagic));
            _count = checked(_count + 1);
        }

        internal void CloseVolume(FileStream volume)
        {
            Span<byte> end = Next(Volume);
            BinaryPrimitives.WriteInt32LittleEndian(end[8..], _volumes);
            BinaryPrimitives.WriteInt32LittleEndian(end[12..], AudioCachePackStore.PackHeaderSize);
            BinaryPrimitives.WriteInt64LittleEndian(end[16..], _volumeStart);
            BinaryPrimitives.WriteInt64LittleEndian(end[24..], _count - _volumeStart);
            BinaryPrimitives.WriteInt64LittleEndian(end[32..], volume.Length);
            WriteId(end[40..], WindowsStorageIdentity.ReadPrivateFile(volume.SafeFileHandle));
            _generation.TryWriteBytes(end[64..80]);
            _volumeStart = _count;
            _volumeBytes = checked(_volumeBytes + volume.Length);
            _volumes = checked(_volumes + 1);
        }

        internal void Complete()
        {
            Span<byte> seal = Next(Seal);
            BinaryPrimitives.WriteInt64LittleEndian(seal[8..], _count);
            BinaryPrimitives.WriteInt32LittleEndian(seal[16..], _volumes);
            BinaryPrimitives.WriteInt64LittleEndian(seal[24..], _volumeBytes);
            _generation.TryWriteBytes(seal[32..48]);
            BinaryPrimitives.WriteInt64LittleEndian(seal[48..], checked(_file.Position + _offset));
            _digest.AppendData(_page.AsSpan(0, _offset - 32));
            _digest.GetHashAndReset(seal[64..96]);
            _file.Write(_page.AsSpan(0, _offset));
            _file.Flush(flushToDisk: true);
            _file.Dispose();
            if (Identity(_directory) != _identity)
                throw new IOException("The journal directory changed during sealing.");
            File.Move(Path.Combine(_directory, Pending), Path.Combine(_directory, Name));
        }

        private Span<byte> Next(uint tag)
        {
            if (_offset == PageSize)
            {
                _digest.AppendData(_page);
                _file.Write(_page);
                _offset = 0;
            }
            Span<byte> record = _page.AsSpan(_offset, RecordSize);
            _offset += RecordSize;
            if (tag != AudioCachePackStore.EntryMagic)
            {
                record.Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(record, tag);
                BinaryPrimitives.WriteInt32LittleEndian(record[4..], Version);
            }
            return record;
        }

        public void Dispose()
        {
            _digest.Dispose();
            _file.Dispose();
        }
    }
}
