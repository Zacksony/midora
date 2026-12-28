using Microsoft.Win32.SafeHandles;
using Midora.AudioDevice;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace Midora.Audio.Bass;

// Test-compatibility adapter for the retired Unit-fragment cache bridge. Formal
// playback no longer constructs this type; it keeps the former low-level I/O
// tests useful while their coverage is migrated to Segment schedules.
internal sealed unsafe class UnitPcmCacheIoBridge : IDisposable
{
    private readonly SegmentPcmCacheIoBridge _inner;
    private readonly MidiSegmentRenderPlan[] _segmentsByPayloadOffset;

    public UnitPcmCacheIoBridge(string path, MidiRenderPlan plan)
    {
        MidiSegmentRenderPlan[] segments = plan.UnitFragments.ToArray()
            .Select(value => new MidiSegmentRenderPlan(
                value.TrackId,
                value.InstanceGroupId,
                value.SourceIndex,
                value.StartFrame,
                value.EndFrame,
                value.SemanticFingerprint,
                value.PcmCacheKey,
                value.PcmCachePayloadOffset,
                value.PcmCacheHit))
            .OrderBy(value => value.SourceIndex)
            .ThenBy(value => value.StartFrame)
            .ToArray();
        _segmentsByPayloadOffset = segments
            .OrderBy(value => value.PcmCachePayloadOffset)
            .ToArray();
        MidiRenderPlan compatibility = new(
            plan.SampleRate,
            plan.TotalFrameCount,
            plan.Ports,
            plan.SourceIds,
            plan.InitiallyDisabledSourceIndices,
            unitFragments: [],
            segments);
        _inner = new(path, readManifestPath: null, compatibility);
    }

    public bool ReadFaulted => _inner.ReadFaulted;
    public bool WriteFaulted => _inner.WriteFaulted;

    public bool TryReadFrames(
        MidiUnitFragmentRenderPlan fragment,
        long globalStartFrame,
        float* destination,
        int frameCount) => _inner.TryReadFrames(
            Resolve(fragment), globalStartFrame, destination, frameCount);

    public bool IsReadReady(
        MidiUnitFragmentRenderPlan fragment,
        long globalStartFrame,
        int frameCount) => _inner.IsReadReady(
            Resolve(fragment), globalStartFrame, frameCount);

    public bool CanWriteFrames(
        MidiUnitFragmentRenderPlan fragment,
        long globalStartFrame,
        int frameCount) => _inner.CanWriteFrames(
            Resolve(fragment), globalStartFrame, frameCount);

    public bool TryQueueWrite(
        MidiUnitFragmentRenderPlan fragment,
        long globalStartFrame,
        float* source,
        int frameCount) => _inner.TryQueueWrite(
            Resolve(fragment), globalStartFrame, source, frameCount);

    public void CompleteWritesAndWait() => _inner.CompleteWritesAndWait();

    public void Dispose() => _inner.Dispose();

    private MidiSegmentRenderPlan Resolve(MidiUnitFragmentRenderPlan fragment)
    {
        long payloadOffset = fragment.PcmCachePayloadOffset;
        int low = 0;
        int high = _segmentsByPayloadOffset.Length - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            MidiSegmentRenderPlan candidate = _segmentsByPayloadOffset[middle];
            if (candidate.PcmCachePayloadOffset < payloadOffset)
            {
                low = middle + 1;
            }
            else if (candidate.PcmCachePayloadOffset > payloadOffset)
            {
                high = middle - 1;
            }
            else
            {
                return candidate;
            }
        }
        throw new InvalidOperationException(
            "The compatibility Unit-fragment has no Segment cache schedule.");
    }
}

internal sealed unsafe class SegmentPcmCacheIoBridge : IDisposable
{
    private const int ReaderCapacityFrames = RollingAudioPreparationPolicy.SegmentBlockFrameCount;
    private const int MinimumWriterCapacityFrames = 16_384;
    private const int WriterFlushThresholdFrames = 16_384;
    private readonly FileStream _file;
    private readonly SafeFileHandle _handle;
    private readonly ReusableAudioPackReader? _directReader;
    private readonly AudioCachePackJournalWriter? _journalWriter;
    private readonly ReaderSlot?[] _readers;
    private readonly WriterSlot?[] _writers;
    private readonly AudioFormat _format;
    private readonly Thread _thread;
    private int _completionRequested;
    private bool _discardJournal;
    private int _threadFinished;
    private Exception? _readFault;
    private Exception? _writeFault;
    private bool _disposed;

    public SegmentPcmCacheIoBridge(
        string path,
        string? readManifestPath,
        MidiRenderPlan plan,
        ReadOnlySpan<bool> initiallyBypassed = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(plan);
        if (!initiallyBypassed.IsEmpty && initiallyBypassed.Length != plan.SourceIds.Length)
            throw new ArgumentException("The cache bypass map does not match the source count.", nameof(initiallyBypassed));
        string fullPath = Path.GetFullPath(path);
        _format = new(plan.SampleRate, 2, AudioSampleFormat.Float32);
        _readers = new ReaderSlot?[plan.SourceIds.Length];
        _writers = new WriterSlot?[plan.SourceIds.Length];
        FileStream? file = null;
        ReusableAudioPackReader? directReader = null;
        AudioCachePackJournalWriter? journalWriter = null;
        try
        {
            string journalDirectory = AudioCachePackJournal.GetDirectoryPath(fullPath);
            bool usePackJournal = Directory.Exists(journalDirectory);
            UsesJournal = usePackJournal;
            IReadOnlyDictionary<string, ReusableAudioReadEntry>? directEntries =
                string.IsNullOrWhiteSpace(readManifestPath)
                    ? null
                    : ReusableAudioReadManifest.Read(readManifestPath);
            List<MidiSegmentRenderPlan>?[] hitFragments =
                new List<MidiSegmentRenderPlan>?[plan.SourceIds.Length];
            List<MidiSegmentRenderPlan>?[] missFragments =
                new List<MidiSegmentRenderPlan>?[plan.SourceIds.Length];
            int packStreams = 0;
            bool[]? hasPack = directEntries is null ? null : new bool[plan.SourceIds.Length];
            foreach (MidiSegmentRenderPlan fragment in plan.Segments)
            {
                if (fragment.PcmCacheKey is null)
                {
                    continue;
                }
                if (fragment.PcmCacheHit && !initiallyBypassed.IsEmpty && initiallyBypassed[fragment.SourceIndex])
                {
                    continue;
                }
                if (fragment.PcmCacheHit && fragment.PcmCachePayloadOffset < 0)
                {
                    if (directEntries is null
                        || !directEntries.TryGetValue(fragment.PcmCacheKey, out var entry)
                        || entry.PayloadLength != fragment.PcmPayloadByteCount)
                        throw new InvalidDataException("A direct PCM binding does not match its read manifest.");
                    if (!hasPack![fragment.SourceIndex] && entry.Extents[0].Kind == ReusableAudioReadExtentKind.PackBlock)
                    {
                        hasPack[fragment.SourceIndex] = true;
                        packStreams++;
                    }
                }
                List<MidiSegmentRenderPlan>?[] destination = fragment.PcmCacheHit
                    ? hitFragments
                    : missFragments;
                destination[fragment.SourceIndex] ??= [];
                destination[fragment.SourceIndex]!.Add(fragment);
            }
            if (directEntries is not null)
            {
                directReader = new ReusableAudioPackReader(directEntries, readManifestPath!, _format, packStreams);
                _directReader = directReader;
            }
            int writerCount = missFragments.Count(value => value is { Count: > 0 });
            long poolBytes =
                RollingAudioPreparationPolicy.ComputeRamBlockPoolBytesForCurrentMachine();
            int writerCapacityFrames = writerCount == 0
                ? MinimumWriterCapacityFrames
                : checked((int)Math.Min(
                    int.MaxValue,
                    Math.Max(
                        MinimumWriterCapacityFrames,
                        poolBytes / writerCount / _format.BytesPerFrame
                            / RollingAudioPreparationPolicy.SegmentBlockFrameCount
                            * RollingAudioPreparationPolicy.SegmentBlockFrameCount)));
            for (int sourceIndex = 0; sourceIndex < hitFragments.Length; sourceIndex++)
            {
                if (hitFragments[sourceIndex] is { Count: > 0 } hits)
                {
                    _readers[sourceIndex] = new ReaderSlot(
                        checked((nuint)ReaderCapacityFrames * (nuint)_format.BytesPerFrame),
                        CreateCacheFragments(hits));
                }
                if (missFragments[sourceIndex] is { Count: > 0 } misses)
                {
                    _writers[sourceIndex] = new WriterSlot(
                        checked((nuint)writerCapacityFrames * (nuint)_format.BytesPerFrame),
                        writerCapacityFrames,
                        CreateCacheFragments(misses),
                        usePackJournal);
                }
            }
            if (usePackJournal)
            {
                try
                {
                    journalWriter = new AudioCachePackJournalWriter(journalDirectory);
                    Span<byte> pcmHeader = stackalloc byte[AudioPcmCachePayload.HeaderByteCount];
                    HashSet<string> initializedKeys = new(StringComparer.Ordinal);
                    foreach (MidiSegmentRenderPlan fragment in plan.Segments)
                    {
                        if (fragment.PcmCacheKey is null
                            || fragment.PcmCacheHit
                            || !initializedKeys.Add(fragment.PcmCacheKey))
                        {
                            continue;
                        }
                        pcmHeader.Clear();
                        AudioPcmCachePayload.WriteHeader(
                            pcmHeader,
                            _format,
                            fragment.FrameCount);
                        journalWriter.WriteBlock(
                            fragment.PcmCacheKey!,
                            blockIndex: 0,
                            checked((int)AudioCachePackStore.ComputeBlockCount(
                                fragment.PcmPayloadByteCount)),
                            fragment.PcmPayloadByteCount,
                            pcmHeader);
                    }
                    _journalWriter = journalWriter;
                }
                catch (Exception ex) when (AudioCacheJournalDirectory.IsFailure(ex))
                {
                    // Read leases and live rendering remain usable even when
                    // the optional write side fails before the thread starts.
                    _writeFault = ex;
                    DisposeJournal(journalWriter);
                    journalWriter = null;
                }
            }
            _file = file = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite,
                bufferSize: 1,
                FileOptions.RandomAccess);
            _handle = _file.SafeFileHandle;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "Midora Segment PCM Cache I/O",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }
        catch
        {
            file?.Dispose();
            directReader?.Dispose();
            DisposeJournal(journalWriter);
            DisposeBuffers();
            throw;
        }
    }

    public bool ReadFaulted => Volatile.Read(ref _readFault) is not null;

    internal Exception? ReadFault => _readFault;

    internal string? ReadFaultText => _readFault?.ToString();

    public bool WriteFaulted => Volatile.Read(ref _writeFault) is not null;
    internal bool UsesJournal { get; }

    // I/O-thread counters. Read only after CompleteWritesAndWait or Dispose.
    internal PackReadCounts CompletedReads => Volatile.Read(ref _threadFinished) != 0
        ? _directReader?.Counts ?? default
        : throw new InvalidOperationException("The cache reader is still active.");

    internal readonly record struct PackReadCounts(
        int SlotCount, int Held, int PeakHeld, long Blocks, long PayloadBytes,
        long Direct, long Reused, long Fallback);

    // Monitoring bypass is monotonic within a playback generation. Only the
    // I/O thread touches the rented block, even when a seek/read is in flight.
    internal void BypassReader(int sourceIndex)
    {
        if (_readers[sourceIndex] is { } slot)
            Volatile.Write(ref slot.Bypassed, true);
    }

    public bool TryReadFrames(
        MidiSegmentRenderPlan fragment,
        long globalStartFrame,
        float* destination,
        int frameCount)
    {
        if (!IsReadReady(fragment, globalStartFrame, frameCount))
        {
            return false;
        }
        ReaderSlot slot = _readers[fragment.SourceIndex]!;
        long relativeStart = globalStartFrame - fragment.StartFrame;
        if (!TryResolveStreamPosition(
            slot.FragmentsByPayloadOffset,
            fragment,
            relativeStart,
            out long streamStart))
        {
            return false;
        }
        CopyFromReaderRing(slot, destination, streamStart, frameCount);
        Volatile.Write(ref slot.ConsumerPosition, streamStart + frameCount);
        return true;
    }

    public bool IsReadReady(
        MidiSegmentRenderPlan fragment,
        long globalStartFrame,
        int frameCount)
    {
        ReaderSlot slot = _readers[fragment.SourceIndex]
            ?? throw new InvalidOperationException("A cache-hit Segment has no read-ahead slot.");
        long relativeStart = globalStartFrame - fragment.StartFrame;
        if (!TryResolveStreamPosition(
            slot.FragmentsByPayloadOffset,
            fragment,
            relativeStart,
            out long streamStart))
        {
            return false;
        }
        // SPSC. While seeking, both cursors belong to the I/O thread. A
        // pending seek must never race a successful multi-source readiness
        // check or rewind one input after another has already been consumed.
        if (Volatile.Read(ref slot.Bypassed) || Volatile.Read(ref slot.RequestedStreamPosition) >= 0) return false;
        if (Volatile.Read(ref slot.ConsumerPosition) != streamStart)
        {
            Volatile.Write(ref slot.RequestedStreamPosition, streamStart);
            return false;
        }
        // Empty is normal backpressure. FillOneReader keeps appending; a
        // sequential read must never submit a seek just to wake the producer.
        return Volatile.Read(ref slot.ProducerPosition) - streamStart >= frameCount;
    }

    public bool CanWriteFrames(
        MidiSegmentRenderPlan fragment,
        long globalStartFrame,
        int frameCount)
    {
        if (WriteFaulted)
        {
            return true;
        }
        WriterSlot slot = _writers[fragment.SourceIndex]
            ?? throw new InvalidOperationException("A cache-miss Segment has no writer slot.");
        long relativeStart = globalStartFrame - fragment.StartFrame;
        if (!TryResolveStreamPosition(
            slot.FragmentsByPayloadOffset,
            fragment,
            relativeStart,
            out long streamStart))
        {
            return false;
        }
        if (Volatile.Read(ref slot.ProducerPosition) != streamStart)
        {
            return false;
        }
        long consumed = Volatile.Read(ref slot.ConsumerPosition);
        return frameCount <= slot.CapacityFrames - (streamStart - consumed);
    }

    public bool TryQueueWrite(
        MidiSegmentRenderPlan fragment,
        long globalStartFrame,
        float* source,
        int frameCount)
    {
        if (WriteFaulted)
        {
            return true;
        }
        if (source == null || frameCount < 0
            || !CanWriteFrames(fragment, globalStartFrame, frameCount))
        {
            return false;
        }
        WriterSlot slot = _writers[fragment.SourceIndex]!;
        long relativeStart = globalStartFrame - fragment.StartFrame;
        if (!TryResolveStreamPosition(
            slot.FragmentsByPayloadOffset,
            fragment,
            relativeStart,
            out long streamStart))
        {
            return false;
        }
        long produced = Volatile.Read(ref slot.ProducerPosition);
        CopyIntoWriterRing(slot, source, produced, frameCount);
        Volatile.Write(ref slot.ProducerPosition, produced + frameCount);
        return true;
    }

    public void CompleteWritesAndWait(bool discardJournal = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _discardJournal = discardJournal;
        Volatile.Write(ref _completionRequested, 1);
        if (Volatile.Read(ref _threadFinished) == 0)
        {
            _thread.Join();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        // Disposal without explicit successful finalization is cancellation.
        _discardJournal = true;
        Volatile.Write(ref _completionRequested, 1);
        if (Volatile.Read(ref _threadFinished) == 0)
        {
            _thread.Join();
        }
        _file.Dispose();
        _directReader?.Dispose();
        DisposeJournal(_journalWriter);
        DisposeBuffers();
    }

    private void DisposeJournal(AudioCachePackJournalWriter? writer)
    {
        try { writer?.Dispose(); }
        catch (Exception ex) when (AudioCacheJournalDirectory.IsFailure(ex))
        {
            Volatile.Write(ref _writeFault, ex);
        }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                bool progressed = false;
                for (int i = 0; i < _readers.Length; i++)
                {
                    progressed |= FillOneReader(_readers[i]);
                }
                for (int i = 0; i < _writers.Length; i++)
                {
                    progressed |= DrainOneWriter(_writers[i]);
                }
                if (Volatile.Read(ref _completionRequested) != 0
                    && WritersAreDrained())
                {
                    break;
                }
                if (!progressed)
                {
                    Thread.Sleep(1);
                }
            }
            if (!WriteFaulted)
            {
                if (_journalWriter is not null)
                {
                    if (!_discardJournal && !ReadFaulted) _journalWriter.Complete();
                }
                else
                {
                    _file.Flush(flushToDisk: true);
                }
            }
        }
        catch (Exception exception)
        {
            if (Volatile.Read(ref _readFault) is null)
            {
                Volatile.Write(ref _writeFault, exception);
            }
        }
        finally
        {
            if (_directReader is not null)
            {
                foreach (var slot in _readers)
                    if (slot is not null) _directReader.ReturnBlock(ref slot.Partial);
            }
            Volatile.Write(ref _threadFinished, 1);
        }
    }

    private bool DrainOneWriter(WriterSlot? slot)
    {
        if (slot is null)
        {
            return false;
        }
        if (WriteFaulted)
        {
            Volatile.Write(ref slot.ConsumerPosition, Volatile.Read(ref slot.ProducerPosition));
            return false;
        }
        return WriteAvailableFrames(
            slot,
            force: Volatile.Read(ref _completionRequested) != 0);
    }

    private bool WriteAvailableFrames(WriterSlot slot, bool force)
    {
        long consumed = slot.ConsumerPosition;
        long produced = Volatile.Read(ref slot.ProducerPosition);
        long available = produced - consumed;
        if (available == 0)
        {
            return false;
        }
        if (!TryFindCacheFragment(slot.Fragments, consumed, out CacheFragment fragment))
        {
            Volatile.Write(ref _writeFault,
                new InvalidDataException("A Segment PCM writer position is outside its cache schedule."));
            return false;
        }
        if (_journalWriter is not null)
        {
            return WriteAvailableFramesToJournal(
                slot,
                fragment,
                consumed,
                available);
        }
        if (!force && available < WriterFlushThresholdFrames
            && produced < fragment.StreamEndFrame)
        {
            return false;
        }
        int index = (int)(consumed % slot.CapacityFrames);
        int frames = (int)Math.Min(
            Math.Min(available, slot.CapacityFrames - index),
            fragment.StreamEndFrame - consumed);
        try
        {
            RandomAccess.Write(
                _handle,
                new ReadOnlySpan<byte>(
                    slot.Buffer + (index * _format.BytesPerFrame),
                    checked(frames * _format.BytesPerFrame)),
                checked(fragment.PayloadOffset
                    + AudioPcmCachePayload.HeaderByteCount
                    + ((consumed - fragment.StreamStartFrame) * _format.BytesPerFrame)));
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _writeFault, exception);
        }
        Volatile.Write(ref slot.ConsumerPosition, consumed + frames);
        return true;
    }

    private bool FillOneReader(ReaderSlot? slot)
    {
        if (slot is null || ReadFaulted)
        {
            return false;
        }
        if (Volatile.Read(ref slot.Bypassed))
        {
            _directReader?.ReturnBlock(ref slot.Partial);
            return false;
        }
        long requestedPosition = Volatile.Read(ref slot.RequestedStreamPosition);
        if (requestedPosition >= 0)
        {
            _directReader?.ReturnBlock(ref slot.Partial);
            slot.ConsumerPosition = requestedPosition;
            slot.ProducerPosition = requestedPosition;
            Volatile.Write(ref slot.RequestedStreamPosition, -1);
        }

        long consumed = Volatile.Read(ref slot.ConsumerPosition);
        long produced = slot.ProducerPosition;
        int free = checked((int)(ReaderCapacityFrames - (produced - consumed)));
        if (free == 0 || produced == slot.TotalStreamFrameCount)
        {
            return false;
        }
        if (!TryFindCacheFragment(slot.Fragments, produced, out CacheFragment fragment))
        {
            Volatile.Write(ref _readFault,
                new InvalidDataException("A Segment PCM reader position is outside its cache schedule."));
            return false;
        }
        int index = (int)(produced % ReaderCapacityFrames);
        int frames = (int)Math.Min(
            Math.Min(Math.Min(free, ReaderCapacityFrames - index),
                fragment.StreamEndFrame - produced),
            slot.TotalStreamFrameCount - produced);
        try
        {
            Span<byte> destination = new(
                slot.Buffer + (index * _format.BytesPerFrame),
                checked(frames * _format.BytesPerFrame));
            long payloadRelativeOffset = checked(
                AudioPcmCachePayload.HeaderByteCount
                + ((produced - fragment.StreamStartFrame) * _format.BytesPerFrame));
            if (fragment.PayloadOffset < 0)
            {
                _directReader!.ReadExactly(
                    fragment.CacheKey!,
                    payloadRelativeOffset,
                    destination,
                    ref slot.Partial);
            }
            else
            {
                ReadExactly(
                    destination,
                    checked(fragment.PayloadOffset + payloadRelativeOffset));
            }
            if (Volatile.Read(ref slot.Bypassed))
            {
                _directReader?.ReturnBlock(ref slot.Partial);
                return false;
            }
            Volatile.Write(ref slot.ProducerPosition, produced + frames);
            return true;
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _readFault, exception);
            return false;
        }
    }

    private void ReadExactly(Span<byte> destination, long fileOffset)
    {
        int completed = 0;
        while (completed < destination.Length)
        {
            int read = RandomAccess.Read(
                _handle,
                destination[completed..],
                checked(fileOffset + completed));
            if (read == 0)
            {
                throw new EndOfStreamException("A staged Segment PCM cache payload ended early.");
            }
            completed += read;
        }
    }

    private void CopyFromReaderRing(
        ReaderSlot slot,
        float* destination,
        long position,
        int frameCount)
    {
        int index = (int)(position % ReaderCapacityFrames);
        int first = Math.Min(frameCount, ReaderCapacityFrames - index);
        NativeMemory.Copy(
            slot.Buffer + (index * _format.BytesPerFrame),
            destination,
            checked((nuint)first * (nuint)_format.BytesPerFrame));
        int remaining = frameCount - first;
        if (remaining != 0)
        {
            NativeMemory.Copy(
                slot.Buffer,
                destination + (first * _format.ChannelCount),
                checked((nuint)remaining * (nuint)_format.BytesPerFrame));
        }
    }

    private void CopyIntoWriterRing(
        WriterSlot slot,
        float* source,
        long position,
        int frameCount)
    {
        int index = (int)(position % slot.CapacityFrames);
        int first = Math.Min(frameCount, slot.CapacityFrames - index);
        NativeMemory.Copy(
            source,
            slot.Buffer + (index * _format.BytesPerFrame),
            checked((nuint)first * (nuint)_format.BytesPerFrame));
        int remaining = frameCount - first;
        if (remaining != 0)
        {
            NativeMemory.Copy(
                source + (first * _format.ChannelCount),
                slot.Buffer,
                checked((nuint)remaining * (nuint)_format.BytesPerFrame));
        }
    }

    private bool WritersAreDrained()
    {
        for (int i = 0; i < _writers.Length; i++)
        {
            WriterSlot? slot = _writers[i];
            if (slot is not null
                && Volatile.Read(ref slot.ConsumerPosition)
                    != Volatile.Read(ref slot.ProducerPosition))
            {
                return false;
            }
        }
        return true;
    }

    private bool WriteAvailableFramesToJournal(
        WriterSlot slot,
        CacheFragment fragment,
        long consumed,
        long available)
    {
        if (fragment.CacheKey is null || slot.JournalBlockBuffer is null)
        {
            Volatile.Write(ref _writeFault,
                new InvalidDataException("A journaled Segment PCM writer has no cache identity."));
            return false;
        }
        if (!string.Equals(
            slot.ActiveJournalKey,
            fragment.CacheKey,
            StringComparison.Ordinal))
        {
            if (slot.JournalBufferedBytes != 0)
            {
                Volatile.Write(ref _writeFault,
                    new InvalidDataException("A Segment PCM journal changed entries with a partial block."));
                return false;
            }
            slot.ActiveJournalKey = fragment.CacheKey;
            slot.NextJournalBlockIndex = 1;
        }

        int ringIndex = (int)(consumed % slot.CapacityFrames);
        int availableBlockFrames =
            (AudioCachePackStore.BlockPayloadBytes - slot.JournalBufferedBytes)
                / _format.BytesPerFrame;
        int frames = checked((int)Math.Min(
            Math.Min(
                Math.Min(available, slot.CapacityFrames - ringIndex),
                fragment.StreamEndFrame - consumed),
            availableBlockFrames));
        if (frames <= 0)
        {
            Volatile.Write(ref _writeFault,
                new InvalidDataException("A Segment PCM journal block made no forward progress."));
            return false;
        }
        try
        {
            int byteCount = checked(frames * _format.BytesPerFrame);
            new ReadOnlySpan<byte>(
                    slot.Buffer + (ringIndex * _format.BytesPerFrame),
                    byteCount)
                .CopyTo(slot.JournalBlockBuffer.AsSpan(slot.JournalBufferedBytes));
            slot.JournalBufferedBytes += byteCount;
            long nextConsumed = consumed + frames;
            bool fragmentCompleted = nextConsumed == fragment.StreamEndFrame;
            if (slot.JournalBufferedBytes == AudioCachePackStore.BlockPayloadBytes
                || fragmentCompleted)
            {
                long payloadLength = checked(
                    AudioPcmCachePayload.HeaderByteCount
                    + (fragment.FrameCount * _format.BytesPerFrame));
                int blockCount = checked((int)AudioCachePackStore.ComputeBlockCount(payloadLength));
                _journalWriter!.WriteBlock(
                    fragment.CacheKey,
                    slot.NextJournalBlockIndex++,
                    blockCount,
                    payloadLength,
                    slot.JournalBlockBuffer.AsSpan(0, slot.JournalBufferedBytes));
                slot.JournalBufferedBytes = 0;
                if (fragmentCompleted)
                {
                    if (slot.NextJournalBlockIndex != blockCount)
                    {
                        throw new InvalidDataException(
                            "A completed Segment PCM journal has an unexpected block count.");
                    }
                    slot.ActiveJournalKey = null;
                    slot.NextJournalBlockIndex = 0;
                }
            }
            Volatile.Write(ref slot.ConsumerPosition, nextConsumed);
            return true;
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _writeFault, exception);
            Volatile.Write(ref slot.ConsumerPosition, consumed + frames);
            return true;
        }
    }

    private static CacheFragment[] CreateCacheFragments(
        IEnumerable<MidiSegmentRenderPlan> fragments)
    {
        long streamStart = 0;
        List<CacheFragment> result = [];
        foreach (MidiSegmentRenderPlan fragment in fragments
            .OrderBy(value => value.StartFrame)
            .ThenBy(value => value.SegmentId))
        {
            long frameCount = fragment.EndFrame - fragment.StartFrame;
            result.Add(new(
                fragment.PcmCachePayloadOffset,
                fragment.PcmCacheKey,
                streamStart,
                frameCount));
            streamStart = checked(streamStart + frameCount);
        }
        return result.ToArray();
    }

    private static bool TryResolveStreamPosition(
        CacheFragment[] fragmentsByPayloadOffset,
        MidiSegmentRenderPlan fragment,
        long relativeStart,
        out long streamPosition)
    {
        if (fragment.PcmCacheKey is not null
            && fragment.PcmCacheHit
            && fragment.PcmCachePayloadOffset < 0)
        {
            foreach (CacheFragment candidate in fragmentsByPayloadOffset)
            {
                if (string.Equals(candidate.CacheKey, fragment.PcmCacheKey, StringComparison.Ordinal)
                    && relativeStart >= 0
                    && relativeStart <= candidate.FrameCount)
                {
                    streamPosition = checked(candidate.StreamStartFrame + relativeStart);
                    return true;
                }
            }
            streamPosition = 0;
            return false;
        }
        int low = 0;
        int high = fragmentsByPayloadOffset.Length - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            CacheFragment candidate = fragmentsByPayloadOffset[middle];
            if (candidate.PayloadOffset < fragment.PcmCachePayloadOffset)
            {
                low = middle + 1;
                continue;
            }
            if (candidate.PayloadOffset > fragment.PcmCachePayloadOffset)
            {
                high = middle - 1;
                continue;
            }
            if (relativeStart >= 0 && relativeStart <= candidate.FrameCount)
            {
                streamPosition = checked(candidate.StreamStartFrame + relativeStart);
                return true;
            }
            break;
        }
        streamPosition = 0;
        return false;
    }

    private static CacheFragment[] SortByPayloadOffset(CacheFragment[] fragments)
    {
        CacheFragment[] sorted = (CacheFragment[])fragments.Clone();
        Array.Sort(
            sorted,
            static (left, right) => left.PayloadOffset.CompareTo(right.PayloadOffset));
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i - 1].PayloadOffset == sorted[i].PayloadOffset
                && sorted[i].PayloadOffset >= 0)
            {
                throw new InvalidDataException(
                    "A Segment PCM cache schedule contains duplicate payload offsets.");
            }
        }
        return sorted;
    }

    private static bool TryFindCacheFragment(
        CacheFragment[] fragments,
        long streamPosition,
        out CacheFragment fragment)
    {
        int low = 0;
        int high = fragments.Length;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (fragments[middle].StreamEndFrame <= streamPosition)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        if (low < fragments.Length
            && streamPosition >= fragments[low].StreamStartFrame)
        {
            fragment = fragments[low];
            return true;
        }
        fragment = default;
        return false;
    }

    private void DisposeBuffers()
    {
        for (int i = 0; i < _readers.Length; i++)
        {
            _readers[i]?.Dispose();
            _readers[i] = null;
            _writers[i]?.Dispose();
            _writers[i] = null;
        }
    }

    private readonly record struct CacheFragment(
        long PayloadOffset,
        string? CacheKey,
        long StreamStartFrame,
        long FrameCount)
    {
        public long StreamEndFrame => checked(StreamStartFrame + FrameCount);
    }

    internal sealed class ReusableAudioPackReader : IDisposable
    {
        internal const int MaximumBlockSlots = 256;
        private const int EntryHeaderSize = AudioCachePackStore.EntryHeaderSize;
        private const int MaximumBlockPayloadBytes = AudioCachePackStore.BlockPayloadBytes;
        private readonly IReadOnlyDictionary<string, ReusableAudioReadEntry> _entries;
        private readonly Dictionary<string, SafeFileHandle> _handles =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Stack<VerifiedBlock> _free;
        private byte[]? _fallback;
        private readonly byte[] _headerBuffer = new byte[EntryHeaderSize];
        private readonly byte[] _digestBuffer = new byte[32];
        private readonly string _manifestPath;
        private bool _disposed;
        private readonly int _slotCount;
        private int _held, _peakHeld;
        private long _blocks, _payloadBytes, _direct, _reused, _fallbackReads;

        internal PackReadCounts Counts => new(_slotCount, _held, _peakHeld, _blocks,
            _payloadBytes, _direct, _reused, _fallbackReads);

        // Owned exclusively by one reader, which has a frozen manifest and one
        // handle per file for the lifetime of the lease. Never pooled across tasks.
        internal sealed class VerifiedBlock(ReusableAudioPackReader owner)
        {
            internal readonly ReusableAudioPackReader Owner = owner;
            public readonly byte[] Bytes = GC.AllocateUninitializedArray<byte>(MaximumBlockPayloadBytes);
            public ReusableAudioReadEntry? Entry;
            public ReusableAudioReadExtent Extent;
        }

        public ReusableAudioPackReader(
            IReadOnlyDictionary<string, ReusableAudioReadEntry> entries, string manifestPath,
            AudioFormat format, int packStreams)
        {
            _entries = entries;
            _manifestPath = manifestPath;
            ArgumentOutOfRangeException.ThrowIfNegative(packStreams);
            _slotCount = Math.Min(packStreams, MaximumBlockSlots);
            int count = packStreams > MaximumBlockSlots ? MaximumBlockSlots - 1 : packStreams;
            _free = new(count);
            for (int i = 0; i < count; ++i)
                _free.Push(new(this));
            // With >256 concurrent streams reserve the last buffer for the
            // serial fallback. The sum including scratch stays <= 32 MiB.
            if (packStreams > MaximumBlockSlots)
                _fallback = GC.AllocateUninitializedArray<byte>(MaximumBlockPayloadBytes);
            byte[] pcmHeader = new byte[AudioPcmCachePayload.HeaderByteCount];
            string? checking = null;
            try
            {
                foreach (ReusableAudioReadEntry entry in entries.Values)
                {
                    checking = entry.Key;
                    ReusableAudioReadExtentKind kind = entry.Extents[0].Kind;
                    foreach (ReusableAudioReadExtent extent in entry.Extents)
                    {
                        if (extent.Kind != kind || (kind == ReusableAudioReadExtentKind.PackBlock
                            && extent.PayloadLength != AudioCachePackStore.ComputeExpectedBlockPayloadLength(
                                entry.PayloadLength, extent.BlockIndex)))
                            throw new InvalidDataException("A reusable PCM entry has an invalid Pack block layout.");
                        if (_handles.ContainsKey(extent.Path))
                        {
                            continue;
                        }
                        _handles.Add(
                            extent.Path,
                            File.OpenHandle(
                                Path.GetFullPath(extent.Path),
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete,
                                FileOptions.RandomAccess));
                    }
                    Span<byte> header = pcmHeader;
                    VerifiedBlock? unused = null;
                    ReadExactly(entry.Key, 0, header, ref unused);
                    long frameCount = AudioPcmCachePayload.ValidateHeader(header, format);
                    long pcmBytes = entry.PayloadLength - AudioPcmCachePayload.HeaderByteCount;
                    if (pcmBytes % format.BytesPerFrame != 0 || pcmBytes / format.BytesPerFrame != frameCount)
                    {
                        throw new InvalidDataException(
                            "A reusable Segment PCM payload length does not match its header.");
                    }
                }
            }
            catch (Exception ex)
            {
                if (checking is not null && ex is FileNotFoundException or InvalidDataException or EndOfStreamException)
                    ReportCorruption(checking);
                Dispose();
                throw;
            }
        }

        // Only called while preparing, or on the cache reader thread after
        // rejection. Report a key, never a path or an instruction to the host.
        private void ReportCorruption(string key)
        {
            try
            {
                using var marker = new FileStream(_manifestPath + ReusableAudioReadManifest.CorruptionSuffix,
                    FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                marker.Write(Convert.FromHexString(key));
            }
            catch (Exception ex) when (AudioCacheJournalDirectory.IsFailure(ex)) { }
        }

        public void ReturnBlock(ref VerifiedBlock? block)
        {
            if (block is null) return;
            if (!ReferenceEquals(block.Owner, this))
                throw new InvalidOperationException("A verified block cannot change read leases.");
            block.Entry = null;
            block.Extent = default;
            _free.Push(block);
            _held--;
            block = null;
        }

        public void ReadExactly(string key, long payloadOffset, Span<byte> destination, ref VerifiedBlock? block)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (block is not null && !ReferenceEquals(block.Owner, this))
                throw new InvalidOperationException("A verified block cannot change read leases.");
            if (!_entries.TryGetValue(key, out ReusableAudioReadEntry? entry)
                || payloadOffset < 0
                || payloadOffset > entry.PayloadLength - destination.Length)
            {
                throw new InvalidDataException(
                    "A reusable-audio direct read is outside its manifest entry.");
            }

            int completed = 0;
            long position = payloadOffset;
            while (completed < destination.Length)
            {
                ReusableAudioReadExtent extent = FindExtent(entry.Extents, position);
                long relative = position - extent.LogicalOffset;
                int copied = Math.Min(
                    destination.Length - completed,
                    (int)Math.Min(int.MaxValue, extent.PayloadLength - relative));
                if (extent.Kind == ReusableAudioReadExtentKind.RawPayload)
                {
                    ReturnBlock(ref block);
                    SafeFileHandle rawHandle = _handles[extent.Path];
                    ReadExactly(
                        rawHandle,
                        destination.Slice(completed, copied),
                        checked(extent.FileOffset + relative));
                }
                else
                {
                    try
                    {
                        ReadSlice(entry, extent, checked((int)relative),
                            destination.Slice(completed, copied), ref block);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
                    {
                        ReportCorruption(key);
                        throw;
                    }
                }
                completed += copied;
                position += copied;
            }
        }

        private void ReadSlice(ReusableAudioReadEntry entry, ReusableAudioReadExtent extent,
            int offset, Span<byte> destination, ref VerifiedBlock? block)
        {
            // Only the uncommitted part of the ring is writable. Its producer
            // cursor is advanced by the caller after all pieces validate.
            if (extent.PayloadLength > MaximumBlockPayloadBytes)
                throw new InvalidDataException("A reusable-audio Pack block exceeds the block limit.");
            int length = (int)extent.PayloadLength;
            if (block is not null
                && (!ReferenceEquals(block.Entry, entry) || block.Extent != extent))
                ReturnBlock(ref block);

            if (block is null)
            {
                if (destination.Length == length)
                {
                    ReadAndValidatePackExtent(entry.Key, entry.PayloadLength, extent, destination);
                    _direct++;
                    return;
                }
                if (!_free.TryPop(out var rented))
                {
                    if (_fallback is null)
                        throw new InvalidOperationException("The planned PCM stream count was exceeded.");
                    Span<byte> scratch = _fallback.AsSpan(0, length);
                    ReadAndValidatePackExtent(entry.Key, entry.PayloadLength, extent, scratch);
                    _fallbackReads++;
                    scratch.Slice(offset, destination.Length).CopyTo(destination);
                    return;
                }
                try
                {
                    ReadAndValidatePackExtent(entry.Key, entry.PayloadLength, extent, rented.Bytes.AsSpan(0, length));
                }
                catch
                {
                    _free.Push(rented);
                    throw;
                }
                rented.Entry = entry;
                rented.Extent = extent;
                block = rented;
                _peakHeld = Math.Max(_peakHeld, ++_held);
            }
            else _reused++;

            block.Bytes.AsSpan(offset, destination.Length).CopyTo(destination);
            if (offset + destination.Length == length)
                ReturnBlock(ref block);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _free.Clear();
            _fallback = null;
            foreach (SafeFileHandle handle in _handles.Values)
            {
                handle.Dispose();
            }
            _handles.Clear();
        }

        private void ReadAndValidatePackExtent(
            string key,
            long totalPayloadLength,
            ReusableAudioReadExtent extent,
            Span<byte> payload)
        {
            SafeFileHandle handle = _handles[extent.Path];
            Span<byte> header = _headerBuffer;
            ReadExactly(handle, header, extent.FileOffset);
            Span<byte> keyBytes = stackalloc byte[32];
            if (Convert.FromHexString(key, keyBytes, out _, out int written) != System.Buffers.OperationStatus.Done
                || written != keyBytes.Length
                || BinaryPrimitives.ReadUInt32LittleEndian(header) != AudioCachePackStore.EntryMagic
                || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != AudioCachePackStore.Version
                || BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != extent.BlockIndex
                || BinaryPrimitives.ReadInt32LittleEndian(header[12..]) != extent.BlockCount
                || BinaryPrimitives.ReadInt64LittleEndian(header[16..]) != totalPayloadLength
                || BinaryPrimitives.ReadInt32LittleEndian(header[24..]) != payload.Length
                || BinaryPrimitives.ReadInt32LittleEndian(header[28..]) != 0
                || !CryptographicOperations.FixedTimeEquals(header[32..64], keyBytes)
                || AudioBlockDigest.From(header[64..96]) != extent.Checksum)
            {
                throw new InvalidDataException(
                    "A reusable-audio Pack block header is invalid.");
            }
            ReadExactly(handle, payload, checked(extent.FileOffset + EntryHeaderSize));
            SHA256.HashData(payload, _digestBuffer);
            if (!CryptographicOperations.FixedTimeEquals(_digestBuffer, header[64..96]))
            {
                throw new InvalidDataException(
                    "A reusable-audio Pack block checksum is invalid.");
            }
            _blocks++;
            _payloadBytes += payload.Length;
        }

        private static ReusableAudioReadExtent FindExtent(
            IReadOnlyList<ReusableAudioReadExtent> extents,
            long position)
        {
            int low = 0;
            int high = extents.Count;
            while (low < high)
            {
                int middle = low + ((high - low) >> 1);
                ReusableAudioReadExtent candidate = extents[middle];
                if (candidate.LogicalOffset + candidate.PayloadLength <= position)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            if (low >= extents.Count || position < extents[low].LogicalOffset)
            {
                throw new InvalidDataException(
                    "A reusable-audio manifest has a payload gap.");
            }
            return extents[low];
        }

        private static void ReadExactly(
            SafeFileHandle handle,
            Span<byte> destination,
            long fileOffset)
        {
            int completed = 0;
            while (completed < destination.Length)
            {
                int read = RandomAccess.Read(
                    handle,
                    destination[completed..],
                    checked(fileOffset + completed));
                if (read == 0)
                {
                    throw new EndOfStreamException(
                        "A reusable-audio read extent ended early.");
                }
                completed += read;
            }
        }
    }

    private sealed unsafe class ReaderSlot : IDisposable
    {
        public ReaderSlot(nuint byteCount, CacheFragment[] fragments)
        {
            Fragments = fragments;
            FragmentsByPayloadOffset = SortByPayloadOffset(fragments);
            TotalStreamFrameCount = fragments[^1].StreamEndFrame;
            Buffer = (byte*)NativeMemory.Alloc(byteCount);
            if (Buffer is null)
            {
                throw new OutOfMemoryException("A Segment PCM read-ahead hot-set could not be allocated.");
            }
        }

        public byte* Buffer;
        public CacheFragment[] Fragments { get; }
        public CacheFragment[] FragmentsByPayloadOffset { get; }
        public long TotalStreamFrameCount { get; }
        public long RequestedStreamPosition = -1;
        public bool Bypassed;
        public ReusableAudioPackReader.VerifiedBlock? Partial;
        public long ConsumerPosition;
        public long ProducerPosition;

        public void Dispose()
        {
            if (Buffer != null)
            {
                NativeMemory.Free(Buffer);
                Buffer = null;
            }
        }
    }

    private sealed unsafe class WriterSlot : IDisposable
    {
        public WriterSlot(
            nuint byteCount,
            int capacityFrames,
            CacheFragment[] fragments,
            bool usePackJournal)
        {
            CapacityFrames = capacityFrames;
            Fragments = fragments;
            FragmentsByPayloadOffset = SortByPayloadOffset(fragments);
            JournalBlockBuffer = usePackJournal
                ? new byte[AudioCachePackStore.BlockPayloadBytes]
                : null;
            Buffer = (byte*)NativeMemory.Alloc(byteCount);
            if (Buffer is null)
            {
                throw new OutOfMemoryException("A Segment PCM writer hot-set could not be allocated.");
            }
        }

        public byte* Buffer;
        public int CapacityFrames { get; }
        public CacheFragment[] Fragments { get; }
        public CacheFragment[] FragmentsByPayloadOffset { get; }
        public byte[]? JournalBlockBuffer { get; }
        public string? ActiveJournalKey { get; set; }
        public int JournalBufferedBytes { get; set; }
        public int NextJournalBlockIndex { get; set; }
        public long ConsumerPosition;
        public long ProducerPosition;

        public void Dispose()
        {
            if (Buffer != null)
            {
                NativeMemory.Free(Buffer);
                Buffer = null;
            }
        }
    }
}
