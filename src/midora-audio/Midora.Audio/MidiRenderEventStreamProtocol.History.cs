using System.Buffers.Binary;

namespace Midora.Audio;

public sealed partial class MidiRenderEventStreamReader
{
    // The event file is append-only. Keep offsets, not events, and only the
    // audible prefix of each generation. Never depend on an old speculative
    // suffix, even if it was published in full before the switch.
    private readonly record struct PastRun(long Start, long End, long Base, long Count);
    private readonly PastRun[] _pastRuns = new PastRun[64];
    private readonly long[] _historyStarts = new long[MidiRenderEventStreamControl.UnitCount];
    private readonly long[] _historySince;
    private long _pastEnd;
    private int _pastCount;
    private int _pastIndex;
    private long _pastOffset;

    private void RememberElapsed(MidiRenderEventStreamPublishedState published, long frontier)
    {
        if (_pastEnd == frontier) return;
        if (frontier < _pastEnd || _pendingGeneration != 0
            || published.Generation != _activeGeneration || published.ThroughFrame < frontier)
        {
            _pastCount = 0;
        }
        else
        {
            if (_pastCount == _pastRuns.Length)
            {
                Array.Copy(_pastRuns, 1, _pastRuns, 0, --_pastCount);
            }
            _pastRuns[_pastCount++] = new(_pastEnd, frontier, published.BaseRecordOffset, published.RecordCount);
        }
        _pastEnd = frontier;
    }

    private long FindFirstRecord(long baseRecord, long count, long frame)
    {
        const int stride = MidiRenderEventStreamControl.RecordByteCount;
        Span<byte> key = stackalloc byte[sizeof(long)];
        long low = 0;
        while (low < count)
        {
            long mid = low + ((count - low) >> 1);
            long offset = checked((baseRecord + mid) * stride);
            int read = 0;
            while (read < key.Length)
            {
                int n = RandomAccess.Read(_data.SafeFileHandle, key[read..], offset + read);
                if (n == 0) throw new EndOfStreamException();
                read += n;
            }
            if (BinaryPrimitives.ReadInt64LittleEndian(key) < frame) low = mid + 1;
            else count = mid;
        }
        return low;
    }

    // Feeder only, one bounded chunk per lock acquisition. Use exactly the
    // same partial-frame frontier as the ordinary forward stream: expose
    // frame N only once every event before N has been enqueued or filtered.
    private int FeedPastEvents(byte[] buffer)
    {
        var run = _pastRuns[_pastIndex];
        if (_pastOffset < 0)
            _pastOffset = FindFirstRecord(run.Base, run.Count, Math.Max(run.Start, _minimumSampleFrame));
        const int stride = MidiRenderEventStreamControl.RecordByteCount;
        long write = Volatile.Read(ref _writePosition);
        int free = checked((int)(RingCapacity - (write - Volatile.Read(ref _readPosition))));
        int take = (int)Math.Min(Math.Min(free, ReadBatchRecordCount), run.Count - _pastOffset);
        if (take > 0)
        {
            _data.Position = checked((run.Base + _pastOffset) * stride);
            _data.ReadExactly(buffer.AsSpan(0, take * stride));
            for (int i = 0; i < take; i++)
            {
                var record = ReadRecord(buffer.AsSpan(i * stride, stride));
                long frame = record.Scheduled.SampleFrame;
                if (frame >= run.End)
                {
                    _pastOffset = run.Count;
                    break;
                }
                if (frame < run.Start || frame < _lastLoadedFrame || record.IsTerminal)
                    throw new InvalidDataException("Invalid committed monitoring prefix.");
                _lastLoadedFrame = frame;
                if (MonitoringEventRequest.Includes(record, _historyStarts, _historySince))
                    _ring[(int)(write++ % RingCapacity)] = record;
            }
            Volatile.Write(ref _writePosition, write);
        }
        if (run.Count - _pastOffset <= take)
        {
            _pastIndex++;
            _pastOffset = -1;
            Volatile.Write(ref _safeThroughFrame, run.End);
        }
        else
        {
            _pastOffset += take;
            if (_lastLoadedFrame > Volatile.Read(ref _safeThroughFrame))
                Volatile.Write(ref _safeThroughFrame, _lastLoadedFrame);
        }
        return free;
    }
}
