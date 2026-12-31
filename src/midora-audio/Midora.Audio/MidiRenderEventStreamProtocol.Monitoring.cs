namespace Midora.Audio;

// One writer in the paused Worker, one reader on the event producer. Separate
// sequence from the producer's forward committed-prefix publication. Send a
// complete state, never deltas: a newer seek can overtake one still in flight.
internal sealed partial class MidiRenderEventStreamControl
{
    private const long SourceCountOffset = 72;
    private const long RequestSequenceOffset = 128;
    private const long RequestGenerationOffset = 136;
    private const long FrontierOffset = 144;
    private const long UnitStartsOffset = 160;
    internal const int UnitCount = 16 * 16;
    private const long SourceOffset = UnitStartsOffset + UnitCount * sizeof(long);
    private const int SourceStride = sizeof(long) + 2; // audible since, bypass, immutable note-free proof

    private static long MappingSize(int sourceCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceCount);
        return Math.Max(Capacity, SourceOffset + (long)sourceCount * SourceStride);
    }

    internal int MonitoringSourceCount => _view.ReadInt32(SourceCountOffset);
    internal long MonitoringSequence => _view.ReadInt64(RequestSequenceOffset);

    private long NoteFreeOffset => SourceOffset + (long)MonitoringSourceCount * (sizeof(long) + 1);

    internal void PublishNoteFreeSources(IMidiNoteFreeRenderSources provider)
    {
        var flags = new bool[MonitoringSourceCount];
        provider.MarkNoteFreeTracks(flags);
        long offset = NoteFreeOffset;
        for (int i = 0; i < flags.Length; i++)
            if (flags[i]) _view.Write(offset + i, (byte)1);
    }

    internal void ReadNoteFreeSources(Span<bool> destination)
    {
        if (destination.Length != MonitoringSourceCount)
            throw new InvalidDataException("MIDI monitoring source count does not match the plan.");
        long offset = NoteFreeOffset;
        for (int i = 0; i < destination.Length; i++)
            destination[i] = _view.ReadByte(offset + i) switch
            {
                0 => false, 1 => true,
                _ => throw new InvalidDataException("Invalid MIDI source flags.")
            };
    }

    internal void RequestMonitoringGeneration(long generation, long frontier,
        ReadOnlySpan<long> unitStarts, ReadOnlySpan<long> audibleSince, ReadOnlySpan<bool> bypass)
    {
        int count = _view.ReadInt32(SourceCountOffset);
        if (generation <= 0 || frontier < 0 || unitStarts.Length != UnitCount
            || audibleSince.Length != count || bypass.Length != count)
            throw new InvalidDataException("Invalid monitoring request dimensions.");
        long next = checked(MonitoringSequence + 2);
        _view.Write(RequestSequenceOffset, next - 1);
        Thread.MemoryBarrier();
        _view.Write(RequestGenerationOffset, generation);
        _view.Write(FrontierOffset, frontier);
        for (int i = 0; i < unitStarts.Length; i++)
            _view.Write(UnitStartsOffset + i * sizeof(long), unitStarts[i]);
        long flags = SourceOffset + (long)count * sizeof(long);
        for (int i = 0; i < count; i++)
        {
            _view.Write(SourceOffset + (long)i * sizeof(long), audibleSince[i]);
            _view.Write(flags + i, bypass[i] ? (byte)1 : (byte)0);
        }
        Thread.MemoryBarrier();
        _view.Write(RequestSequenceOffset, next);
    }

    internal bool TryReadMonitoringRequest(long sequence, MonitoringEventRequest destination)
    {
        if ((sequence & 1) != 0) return false;
        int sourceCount = destination.AudibleSince.Length;
        Thread.MemoryBarrier();
        if (sourceCount != _view.ReadInt32(SourceCountOffset))
            throw new InvalidDataException("The monitoring source table was replaced.");
        long generation = _view.ReadInt64(RequestGenerationOffset);
        long frontier = _view.ReadInt64(FrontierOffset);
        long[] starts = destination.UnitStarts;
        long[] since = destination.AudibleSince;
        byte[] bypass = destination.Bypassed;
        _view.ReadArray(UnitStartsOffset, starts, 0, UnitCount);
        if (sourceCount != 0)
        {
            _view.ReadArray(SourceOffset, since, 0, sourceCount);
            _view.ReadArray(SourceOffset + (long)sourceCount * sizeof(long), bypass, 0, sourceCount);
        }
        Thread.MemoryBarrier();
        if (MonitoringSequence != sequence) return false;
        if (generation <= 0 || frontier < 0)
            throw new InvalidDataException("Invalid monitoring generation or frontier.");
        long first = frontier;
        foreach (long frame in starts)
        {
            if (frame < 0 || frame > frontier)
                throw new InvalidDataException("Invalid monitoring recovery interval.");
            first = Math.Min(first, frame);
        }
        for (int i = 0; i < sourceCount; i++)
            if (since[i] < -1 || since[i] > frontier || bypass[i] > 1)
                throw new InvalidDataException("Invalid monitoring source interval.");
        destination.Generation = generation;
        destination.Frontier = frontier;
        destination.FirstFrame = first;
        return true;
    }
}

// Single producer, preallocated in Preparing. The scratch ticket may only be
// read after a coherent snapshot and until the next generation is requested.
internal sealed class MonitoringEventRequest(int sourceCount)
{
    internal long Generation { get; set; }
    internal long Frontier { get; set; }
    internal long FirstFrame { get; set; }
    internal long[] UnitStarts { get; } = new long[MidiRenderEventStreamControl.UnitCount];
    internal long[] AudibleSince { get; } = new long[sourceCount];
    internal byte[] Bypassed { get; } = new byte[sourceCount];

    internal bool Includes(ScheduledPortMidiMessage value) => Includes(value, UnitStarts, AudibleSince);

    internal static bool Includes(ScheduledPortMidiMessage value, ReadOnlySpan<long> starts, ReadOnlySpan<long> since)
    {
        var item = value.Scheduled;
        int unit = value.ZeroBasedPortNumber * 16 + item.Message.ChannelNumber;
        return item.SampleFrame >= starts[unit]
            && (item.SourceIndex < 0 || !MidiRenderEventDemandSnapshot.IsNote(item.Message)
                || (since[item.SourceIndex] >= 0 && item.SampleFrame >= since[item.SourceIndex]));
    }
}

public sealed partial class MidiRenderEventStreamReader
{
    private long _pendingGeneration;
    internal void ReadNoteFreeSources(Span<bool> destination) => _control.ReadNoteFreeSources(destination);

    // The renderer is paused. Leave the old queue intact but inaccessible
    // until the feeder observes a complete publication for the new ticket.
    internal void SeekForMonitoring(long frontier, ReadOnlySpan<long> unitStarts,
        ReadOnlySpan<long> audibleSince, ReadOnlySpan<bool> bypass, bool reusePast = false)
    {
        lock (_feederGate)
        {
            // Only this Worker requests monitoring generations. If the
            // producer is publishing, request fresh data instead of waiting
            // for a snapshot to prove that the old prefix can be reused.
            bool stable = _control.TryReadPublishedState(out var published);
            if (stable && published.IsFaulted)
                throw new InvalidDataException("Cannot switch monitoring on a failed event stream.");
            long next = checked(Math.Max(_pendingGeneration,
                Math.Max(_activeGeneration, published.Generation)) + 1);
            long first = frontier;
            foreach (long start in unitStarts) first = Math.Min(first, start);
            if (stable) RememberElapsed(published, frontier);
            else
            {
                _pastCount = 0;
                _pastEnd = frontier;
            }
            _pastIndex = _pastCount;
            _pastOffset = -1;
            if (reusePast && first < frontier && _pastCount != 0 && first >= _pastRuns[0].Start)
            {
                // The renderer can only REMOVE notes from heard intervals:
                // newly opened sources always start at or after their last enable.
                _pastIndex = 0;
                while (_pastRuns[_pastIndex].End <= first) _pastIndex++;
                unitStarts.CopyTo(_historyStarts);
                audibleSince.CopyTo(_historySince);
                Span<long> future = stackalloc long[MidiRenderEventStreamControl.UnitCount];
                future.Fill(frontier);
                _control.RequestMonitoringGeneration(next, frontier, future, audibleSince, bypass);
            }
            else _control.RequestMonitoringGeneration(next, frontier, unitStarts, audibleSince, bypass);
            _minimumSampleFrame = first;
            Volatile.Write(ref _pendingGeneration, next);
            Volatile.Write(ref _completed, 0);
            Volatile.Write(ref _safeThroughFrame, 0);
        }
    }

    private void AcceptMonitoringGeneration(MidiRenderEventStreamPublishedState published)
    {
        _loadedCount = 0;
        _activeGeneration = published.Generation;
        _generationBaseRecordOffset = published.BaseRecordOffset;
        _fileOffset = checked(published.BaseRecordOffset * MidiRenderEventStreamControl.RecordByteCount);
        _lastLoadedFrame = -1;
        Volatile.Write(ref _readPosition, 0);
        Volatile.Write(ref _writePosition, 0);
        Volatile.Write(ref _pendingGeneration, 0);
    }
}
