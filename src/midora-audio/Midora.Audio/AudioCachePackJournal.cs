using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Midora.Audio;

/// <summary>
/// Writes reusable PCM cache records directly in the Pack wire format.  A journal
/// generation is complete only after the owner adopts it into the reusable Pack
/// index; records left behind by an interrupted render are therefore unreachable.
/// </summary>
internal sealed class AudioCachePackJournalWriter : IDisposable
{
    private readonly string _directory;
    private readonly AudioCacheJournalDirectory.Writer _index;
    private FileStream? _stream;
    private int _journalIndex;
    private bool _completed;
    private bool _failed;
    private bool _disposed;

    public AudioCachePackJournalWriter(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
        _index = new(_directory);
        try { _stream = CreateNextJournal(); }
        catch
        {
            _index.Dispose();
            throw;
        }
    }

    public void WriteBlock(
        string key,
        int blockIndex,
        int blockCount,
        long totalPayloadLength,
        ReadOnlySpan<byte> payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed || _failed)
            throw new InvalidOperationException("The Pack journal is no longer writable.");
        AudioCachePackStore.ValidateKey(key);
        if (blockIndex < 0 || blockIndex >= blockCount || blockCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        }
        if (totalPayloadLength < 0 || payload.Length == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalPayloadLength));
        }
        long recordLength = checked(AudioCachePackStore.EntryHeaderSize + payload.Length);

        Span<byte> header = stackalloc byte[AudioCachePackStore.EntryHeaderSize];
        AudioCachePackJournal.WriteEntryHeader(
            header,
            key,
            blockIndex,
            blockCount,
            totalPayloadLength,
            payload);
        _failed = true;
        if (_stream!.Position + recordLength > AudioCachePackStore.MaximumGenerationBytes)
        {
            CloseVolume();
            _stream = CreateNextJournal();
        }
        _stream.Write(header);
        _stream.Write(payload);
        _index.Append(header);
        _failed = false;
    }

    private void CloseVolume()
    {
        FileStream stream = _stream!;
        stream.Flush(flushToDisk: true);
        _index.CloseVolume(stream);
        stream.Dispose();
        _stream = null;
    }

    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed) return;
        if (_failed) throw new InvalidOperationException("Cannot seal a failed Pack journal.");
        _failed = true;
        CloseVolume();
        _index.Complete();
        _completed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stream?.Dispose(); }
        finally { _index.Dispose(); }
    }

    private FileStream CreateNextJournal()
    {
        string path = AudioCachePackJournal.GetJournalPath(
            _directory,
            _journalIndex++);
        return AudioCachePackStore.CreatePackFile(path, generation: 0);
    }
}

internal static class AudioCachePackJournal
{
    public const string JournalFilePattern = "journal-*.mcap";

    public static string GetDirectoryPath(string stagingPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingPath);
        return Path.GetFullPath(stagingPath) + ".journal";
    }

    public static string GetJournalPath(string directory, int index) =>
        Path.Combine(
            Path.GetFullPath(directory),
            $"journal-{index:D8}.mcap");

    public static void WriteEntryHeader(
        Span<byte> destination,
        string key,
        int blockIndex,
        int blockCount,
        long totalPayloadLength,
        ReadOnlySpan<byte> payload)
    {
        if (destination.Length < AudioCachePackStore.EntryHeaderSize)
        {
            throw new ArgumentException("The Pack entry header buffer is too small.", nameof(destination));
        }
        destination = destination[..AudioCachePackStore.EntryHeaderSize];
        destination.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(destination, AudioCachePackStore.EntryMagic);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], AudioCachePackStore.Version);
        BinaryPrimitives.WriteInt32LittleEndian(destination[8..], blockIndex);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..], blockCount);
        BinaryPrimitives.WriteInt64LittleEndian(destination[16..], totalPayloadLength);
        BinaryPrimitives.WriteInt32LittleEndian(destination[24..], payload.Length);
        if (Convert.FromHexString(key, destination[32..64], out _, out int written)
            != System.Buffers.OperationStatus.Done || written != 32)
            throw new InvalidDataException("Invalid audio cache key.");
        SHA256.HashData(payload, destination[64..96]);
    }
}
