using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Common.Coordination;
using static Midora.Audio.AudioCacheJournalDirectory;

namespace Midora.Audio;

internal sealed partial class AudioCachePackStore
{
    internal sealed record JournalVolume(string Path, StorageIdentity Id, long Length);
    internal sealed record JournalEntry(string Key, long Length, long Bytes, Extent[] Blocks);
    internal sealed record PreparedJournal(
        string DirectoryPath, StorageIdentity Id, JournalVolume[] Volumes,
        JournalEntry[] Entries, long DirectoryBytes, long PackBytes);

    // Do not allocate from a count supplied by the journal. Non-candidates
    // (e.g. a muted owner) need a cursor, not an extent table.
    private sealed class Cursor(string? key)
    {
        internal readonly string? Key = key;
        internal long Length;
        internal int Next;
        internal readonly List<Extent>? Blocks = key is null ? null : [];
    }

    internal static PreparedJournal PrepareJournal(string directory, StorageIdentity id,
        IReadOnlyCollection<string> completedKeys, IReadOnlyDictionary<string, long>? expectedLengths)
    {
        if (Identity(directory) != id) throw InvalidJournal();
        Guid generation = Generation(directory);
        var cursors = new Dictionary<AudioBlockDigest, Cursor>();
        foreach (string key in completedKeys)
        {
            ValidateKey(key);
            if (!cursors.TryAdd(AudioBlockDigest.From(Convert.FromHexString(key)), new(key)))
                throw InvalidJournal();
        }
        int candidates = cursors.Count;
        string path = Path.Combine(directory, Name);
        CheckFile(path);
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1, FileOptions.SequentialScan);
        _ = WindowsStorageIdentity.ReadPrivateFile(input.SafeFileHandle);
        long size = input.Length;
        if (size < 3 * RecordSize || size % RecordSize != 0) throw InvalidJournal();

        // Bound decoding by real, private files, not the advertised sizes.
        long onDisk = 0;
        int countOnDisk = 0;
        foreach (string item in Directory.EnumerateFileSystemEntries(directory))
        {
            if (item == path) continue;
            CheckFile(item);
            long length = new FileInfo(item).Length;
            if (length is < PackHeaderSize or > MaximumGenerationBytes) throw InvalidJournal();
            onDisk = checked(onDisk + length);
            countOnDisk = checked(countOnDisk + 1);
        }
        long records = size / RecordSize - countOnDisk - 2;
        if (countOnDisk == 0 || records < candidates || records > onDisk / (EntryHeaderSize + 1))
            throw InvalidJournal();

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] page = new byte[PageSize];
        List<JournalVolume> volumes = [];
        long position = PackHeaderSize, blocks = 0, first = 0, totalBytes = 0;
        bool endedVolume = false;
        for (long at = 0; at < size;)
        {
            int length = (int)Math.Min(page.Length, size - at);
            input.ReadExactly(page.AsSpan(0, length));
            hash.AppendData(page.AsSpan(0, at + length == size ? length - 32 : length));
            for (int offset = 0; offset < length; offset += RecordSize, at += RecordSize)
            {
                ReadOnlySpan<byte> row = page.AsSpan(offset, RecordSize);
                uint tag = BinaryPrimitives.ReadUInt32LittleEndian(row);
                int version = BinaryPrimitives.ReadInt32LittleEndian(row[4..]);
                if (at == 0)
                {
                    if (tag != Magic || version != AudioCacheJournalDirectory.Version
                        || new Guid(row[8..24]) != generation || ReadId(row[24..]) != id
                        || BinaryPrimitives.ReadInt32LittleEndian(row[48..]) != RecordSize
                        || BinaryPrimitives.ReadInt32LittleEndian(row[52..]) != Version
                        || BinaryPrimitives.ReadInt64LittleEndian(row[56..]) != MaximumGenerationBytes
                        || row[64..].ContainsAnyExcept((byte)0)) throw InvalidJournal();
                }
                else if (at == size - RecordSize)
                {
                    if (!endedVolume || tag != Seal || version != AudioCacheJournalDirectory.Version
                        || BinaryPrimitives.ReadInt64LittleEndian(row[8..]) != blocks
                        || BinaryPrimitives.ReadInt32LittleEndian(row[16..]) != volumes.Count
                        || BinaryPrimitives.ReadInt32LittleEndian(row[20..]) != 0
                        || BinaryPrimitives.ReadInt64LittleEndian(row[24..]) != totalBytes
                        || new Guid(row[32..48]) != generation
                        || BinaryPrimitives.ReadInt64LittleEndian(row[48..]) != size
                        || BinaryPrimitives.ReadInt64LittleEndian(row[56..]) != 0
                        || totalBytes != onDisk || blocks != records || volumes.Count != countOnDisk
                        || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), row[64..]))
                        throw InvalidJournal();
                }
                else if (tag == Volume)
                {
                    if (version != AudioCacheJournalDirectory.Version || first == blocks
                        || BinaryPrimitives.ReadInt32LittleEndian(row[8..]) != volumes.Count
                        || BinaryPrimitives.ReadInt32LittleEndian(row[12..]) != PackHeaderSize
                        || BinaryPrimitives.ReadInt64LittleEndian(row[16..]) != first
                        || BinaryPrimitives.ReadInt64LittleEndian(row[24..]) != blocks - first
                        || BinaryPrimitives.ReadInt64LittleEndian(row[32..]) != position
                        || new Guid(row[64..80]) != generation || row[80..].ContainsAnyExcept((byte)0))
                        throw InvalidJournal();

                    string file = AudioCachePackJournal.GetJournalPath(directory, volumes.Count);
                    var volume = new JournalVolume(file, ReadId(row[40..]), position);
                    using (OpenVolume(volume, FileAccess.Read)) { }
                    volumes.Add(volume);
                    endedVolume = true;
                    totalBytes = checked(totalBytes + position);
                    first = blocks;
                    position = PackHeaderSize;
                }
                else
                {
                    if (tag != EntryMagic || version != Version) throw InvalidJournal();
                    int index = BinaryPrimitives.ReadInt32LittleEndian(row[8..]);
                    int count = BinaryPrimitives.ReadInt32LittleEndian(row[12..]);
                    long payload = BinaryPrimitives.ReadInt64LittleEndian(row[16..]);
                    int bytes = BinaryPrimitives.ReadInt32LittleEndian(row[24..]);
                    if (payload <= 0 || count != ComputeBlockCount(payload)
                        || index < 0 || index >= count
                        || bytes != ComputeExpectedBlockPayloadLength(payload, index)
                        || BinaryPrimitives.ReadInt32LittleEndian(row[28..]) != 0
                        || position > MaximumGenerationBytes - EntryHeaderSize - bytes
                        || endedVolume && volumes[^1].Length <= MaximumGenerationBytes - EntryHeaderSize - bytes)
                        throw InvalidJournal();

                    AudioBlockDigest key = AudioBlockDigest.From(row[32..64]);
                    if (!cursors.TryGetValue(key, out Cursor? cursor))
                        cursors.Add(key, cursor = new(null));
                    if (cursor.Next != index || index != 0 && cursor.Length != payload)
                        throw InvalidJournal();
                    cursor.Length = payload;
                    cursor.Next++;
                    cursor.Blocks?.Add(new(volumes.Count, position, bytes, EntryHeaderSize + bytes,
                        AudioBlockDigest.From(row[64..])));
                    position += EntryHeaderSize + bytes;
                    blocks++;
                    endedVolume = false;
                }
            }
        }
        JournalEntry[] accepted = new JournalEntry[candidates];
        int written = 0;
        foreach (Cursor cursor in cursors.Values)
        {
            if (cursor.Key is not string key) continue;
            if (cursor.Next != ComputeBlockCount(cursor.Length)
                || expectedLengths is not null && (!expectedLengths.TryGetValue(key, out long expected)
                    || expected != cursor.Length))
                throw new InvalidDataException("A completed PCM journal entry has missing blocks or the wrong length.");
            accepted[written++] = new(key, cursor.Length, ComputeRecordLength(cursor.Length), cursor.Blocks!.ToArray());
        }
        return new(directory, id, volumes.ToArray(), accepted, size, totalBytes);
    }

    private static InvalidDataException InvalidJournal() =>
        new("The sealed audio journal directory or one of its volumes is invalid.");

    private static FileStream OpenVolume(JournalVolume volume, FileAccess access)
    {
        CheckFile(volume.Path);
        FileStream stream = new(volume.Path, FileMode.Open, access,
            access == FileAccess.Read ? FileShare.Read : FileShare.Delete, 1,
            access == FileAccess.Read ? FileOptions.None : FileOptions.WriteThrough);
        try
        {
            if (stream.Length != volume.Length
                || WindowsStorageIdentity.ReadPrivateFile(stream.SafeFileHandle) != volume.Id)
                throw InvalidJournal();
            Span<byte> header = stackalloc byte[PackHeaderSize];
            stream.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != PackMagic
                || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != Version
                || BinaryPrimitives.ReadInt64LittleEndian(header[8..]) != 0) throw InvalidJournal();
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // Called once for the prepared, private candidate. Existing packs and
    // leased paths are never rewritten or replaced by adoption.
    internal AudioCachePackJournalAdoptionResult AdoptJournal(PreparedJournal journal,
        Func<string, bool> pending, Func<long, bool> reserve)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            HashSet<string>? active = null;
            var accepted = new List<JournalEntry>();
            int[] generations = new int[journal.Volumes.Length];
            long live = 0;
            foreach (JournalEntry item in journal.Entries)
            {
                if (_entries.ContainsKey(item.Key) || pending(item.Key)) continue;
                if (_managedKeys.Contains(item.Key))
                {
                    active ??= new(_generationByOwner.Values, StringComparer.Ordinal);
                    if (!active.Contains(item.Key)) continue;
                }
                accepted.Add(item);
                live = checked(live + item.Bytes);
                foreach (Extent block in item.Blocks) generations[block.Generation] = -1;
            }
            if (accepted.Count == 0) return default;
            if (Identity(journal.DirectoryPath) != journal.Id
                || OwnedWorkDirectory.PhysicalId(_directory).Volume != journal.Id.Volume)
                throw InvalidJournal();
            if (live > _maximumLiveBytes - _liveBytes || !reserve(live)) return new(0, 0, true);

            // Advance the append cursor only *after* a successful move. A
            // later failure leaves accurately charged, unreachable dead bytes,
            // never an index entry or a missing current pack.
            Span<byte> value = stackalloc byte[4];
            for (int index = 0; index < generations.Length; index++)
            {
                if (generations[index] == 0) continue;
                JournalVolume volume = journal.Volumes[index];
                int next = checked(_currentGeneration + 1);
                long physical = checked(_physicalBytes + volume.Length);
                using FileStream source = OpenVolume(volume, FileAccess.ReadWrite);
                BinaryPrimitives.WriteInt32LittleEndian(value, next);
                source.Position = 8;
                source.Write(value);
                source.Flush(flushToDisk: true);
                string target = GetPackPath(next);
                File.Move(volume.Path, target);
                generations[index] = _currentGeneration = next;
                _physicalBytes = physical;
                if (WindowsStorageIdentity.ReadPrivateFileAt(target) != volume.Id)
                    throw InvalidJournal();
            }

            long previous = _liveBytes;
            try
            {
                foreach (JournalEntry item in accepted)
                {
                    foreach (ref Extent extent in item.Blocks.AsSpan())
                        extent = extent with { Generation = generations[extent.Generation] };
                    _entries.Add(item.Key, new(item.Length, item.Bytes, item.Blocks));
                    _liveKeys.Add(item.Key);
                }
                _liveBytes = checked(previous + live);
                WriteIndexCheckpoint();
            }
            catch
            {
                foreach (JournalEntry item in accepted)
                {
                    _entries.Remove(item.Key);
                    _liveKeys.Remove(item.Key);
                }
                _liveBytes = previous;
                throw;
            }
            return new(accepted.Count, live, false);
        }
    }
}
