using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Midora.Application;

public static partial class MidiProjectImportService
{
    // At most two small resident blocks per active (MTrk, port, channel, key).
    // Completed blocks between them share one source-private file, never a
    // per-note or per-key file. Small in-memory inputs already have a fixed cap.
    private sealed class PendingNoteQueue(PendingNoteFile? spool)
    {
        private Queue<PendingNoteOn> _head = new();
        private Queue<PendingNoteOn>? _tail;
        private Queue<PendingNoteFile.Block>? _middle;

        public void Enqueue(PendingNoteOn note)
        {
            if (spool is null || (_tail is null && _head.Count < PendingNoteFile.Capacity))
            {
                _head.Enqueue(note);
                return;
            }
            _tail ??= new();
            if (_tail.Count == PendingNoteFile.Capacity)
                (_middle ??= new()).Enqueue(spool.Write(_tail));
            _tail.Enqueue(note);
        }

        public bool TryPeek(out PendingNoteOn first) => _head.TryPeek(out first);

        public bool TryDequeue(out PendingNoteOn note)
        {
            if (!_head.TryDequeue(out note)) return false;
            if (_head.Count == 0 && _tail is not null)
            {
                if (_middle is not null && _middle.TryDequeue(out var block))
                    spool!.Read(block, _head);
                else
                {
                    _head = _tail;
                    _tail = null;
                }
            }
            return true;
        }
    }

    private sealed class PendingNoteFile(string directory) : IDisposable
    {
        public const int Capacity = 128;
        public readonly record struct Block(long Offset, byte[] Checksum);

        private readonly Stack<long> _free = [];
        private FileStream? _file;

        public Block Write(Queue<PendingNoteOn> notes)
        {
            _file ??= new(Path.Combine(directory, "active-notes.tmp"), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.RandomAccess | FileOptions.DeleteOnClose);
            Span<PendingNoteOn> data = stackalloc PendingNoteOn[Capacity];
            data.Clear();
            for (int i = 0; i < data.Length; i++) data[i] = notes.Dequeue();
            var bytes = MemoryMarshal.AsBytes(data);
            long offset = _free.TryPop(out long slot) ? slot : _file.Length;
            _file.Position = offset;
            _file.Write(bytes);
            return new(offset, SHA256.HashData(bytes));
        }

        public void Read(Block block, Queue<PendingNoteOn> notes)
        {
            Span<PendingNoteOn> data = stackalloc PendingNoteOn[Capacity];
            var bytes = MemoryMarshal.AsBytes(data);
            _file!.Position = block.Offset;
            _file.ReadExactly(bytes);
            Span<byte> checksum = stackalloc byte[32];
            SHA256.HashData(bytes, checksum);
            if (!checksum.SequenceEqual(block.Checksum))
                throw new InvalidDataException("A pending MIDI note block failed its integrity check.");
            foreach (var note in data) notes.Enqueue(note);
            _free.Push(block.Offset);
        }

        public void Dispose() => _file?.Dispose();
    }
}
