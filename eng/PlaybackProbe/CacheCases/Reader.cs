using static Midora.Audio.AudioCachePackStore;
using System.Buffers.Binary;
using Midora.Audio;

namespace Midora.PlaybackChecks;

// Reproduction of the journal scanner, with only FileStream buffering and
// access hints selectable. The actual production adopter is timed separately.
internal static class Reader
{
    const int Version = AudioCachePackStore.Version;
    public static (int keys, long total, int blocks, JournalExtent[] extents) Run(string[] paths, string[] keys, int buf, FileOptions opt)
    {
        HashSet<string> k = new(keys, StringComparer.Ordinal);
        Dictionary<string, JournalEntryBuilder> all = new(StringComparer.Ordinal);
        for (int i = 0; i < paths.Length; i++) ScanJournal(paths[i], i, k, all, buf, opt);
        if (all.Count != keys.Length || all.Any(e => !e.Value.IsComplete)) throw new InvalidDataException();
        return (all.Count, all.Values.Sum(x => x.RecordLength), all.Values.Sum(x => x.Extents.Length), keys.SelectMany(x => all[x].Extents).ToArray());
    }
    private static void ScanJournal(
        string path,
        int fileIndex,
        HashSet<string> completedKeys,
        Dictionary<string, JournalEntryBuilder> builders, int buf, FileOptions opt)
    {
        using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: buf,
            opt);
        Span<byte> packHeader = stackalloc byte[PackHeaderSize];
        stream.ReadExactly(packHeader);
        if (BinaryPrimitives.ReadUInt32LittleEndian(packHeader) != PackMagic
            || BinaryPrimitives.ReadInt32LittleEndian(packHeader[4..]) != Version
            || BinaryPrimitives.ReadInt32LittleEndian(packHeader[8..]) != 0
            || BinaryPrimitives.ReadInt32LittleEndian(packHeader[12..]) != 0)
        {
            throw new InvalidDataException("A reusable audio Pack journal header is invalid.");
        }

        byte[] entryHeaderBuffer = new byte[EntryHeaderSize];
        while (stream.Position != stream.Length)
        {
            long recordOffset = stream.Position;
            if (stream.Length - recordOffset < EntryHeaderSize)
            {
                throw new InvalidDataException("A reusable audio Pack journal record is truncated.");
            }
            Span<byte> header = entryHeaderBuffer;
            stream.ReadExactly(header);
            int blockIndex = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
            int blockCount = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            long payloadLength = BinaryPrimitives.ReadInt64LittleEndian(header[16..]);
            int blockPayloadLength = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != EntryMagic
                || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != Version
                || BinaryPrimitives.ReadInt32LittleEndian(header[28..]) != 0
                || payloadLength <= 0
                || blockCount != ComputeBlockCount(payloadLength)
                || blockIndex < 0
                || blockIndex >= blockCount
                || blockPayloadLength != ComputeExpectedBlockPayloadLength(
                    payloadLength,
                    blockIndex)
                || blockPayloadLength > stream.Length - stream.Position)
            {
                throw new InvalidDataException("A reusable audio Pack journal record header is invalid.");
            }
            string key = Convert.ToHexStringLower(header[32..64]);
            if (completedKeys.Contains(key))
            {
                if (!builders.TryGetValue(key, out JournalEntryBuilder? builder))
                {
                    builder = new(key, payloadLength, blockCount);
                    builders.Add(key, builder);
                }
                builder.Add(
                    blockIndex,
                    payloadLength,
                    blockCount,
                    new(
                        fileIndex,
                        recordOffset,
                        blockPayloadLength,
                        checked(EntryHeaderSize + blockPayloadLength)));
            }
            stream.Position = checked(stream.Position + blockPayloadLength);
        }
    }

    private static int ComputeExpectedBlockPayloadLength(long payloadLength, int blockIndex)
    {
        if (blockIndex == 0)
        {
            return checked((int)Math.Min(AudioPcmCachePayload.HeaderByteCount, payloadLength));
        }
        long pcmOffset = checked((long)(blockIndex - 1) * BlockPayloadBytes);
        long remaining = checked(
            payloadLength - AudioPcmCachePayload.HeaderByteCount - pcmOffset);
        return remaining <= 0
            ? -1
            : checked((int)Math.Min(BlockPayloadBytes, remaining));
    }

    private sealed class JournalEntryBuilder
    {
        private long _recordLength;

        public JournalEntryBuilder(string key, long payloadLength, int blockCount)
        {
            Key = key;
            PayloadLength = payloadLength;
            Extents = new JournalExtent[blockCount];
        }

        public string Key { get; }
        public long PayloadLength { get; }
        public JournalExtent[] Extents { get; }
        public long RecordLength => _recordLength;
        public bool IsComplete => Extents.All(static value => value.RecordLength != 0);

        public void Add(
            int blockIndex,
            long payloadLength,
            int blockCount,
            JournalExtent extent)
        {
            if (payloadLength != PayloadLength
                || blockCount != Extents.Length
                || Extents[blockIndex].RecordLength != 0)
            {
                throw new InvalidDataException(
                    "A reusable audio Pack journal entry has inconsistent or duplicate blocks.");
            }
            Extents[blockIndex] = extent;
            _recordLength = checked(_recordLength + extent.RecordLength);
        }
    }

    internal readonly record struct JournalExtent(
        int FileIndex,
        long RecordOffset,
        int PayloadLength,
        long RecordLength);
}
