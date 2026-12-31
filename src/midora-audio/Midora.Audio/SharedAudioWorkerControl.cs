using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Midora.Midi;

namespace Midora.Audio;

public enum AudioWorkerState : int
{
    Created,
    Preparing,
    Prepared,
    Playing,
    Buffering,
    Completed,
    Stopping,
    Stopped,
    Faulted,
    Rendering,
    Cancelling,
    Finalizing,
    Cancelled,
    OutputDeviceUnavailable,
    HeldPreviewPaused,
    MonitoringRebuild
}

public enum AudioWorkerControlCommandKind : byte
{
    Stop,
    Monitoring,
    HeldPreviewPause,
    HeldPreviewApplyPlan,
    HeldPreviewResume,
    BufferingRecoveryPrepare,
    PersistentProbe,
    PersistentStartPlayback,
    PitchAuditionNoteOn,
    PitchAuditionNoteOff,
    PersistentShutdown,
    PitchAuditionUpdate,
    PitchAuditionEnd,
    PersistentReleaseOutput
}

public readonly record struct AudioWorkerControlCommand(
    AudioWorkerControlCommandKind Kind,
    MidiMonitoringCommand MonitoringCommand,
    long Payload = 0,
    long RecoveryUnderrunCount = 0)
{
    // Only exchange records carry a monotonically increasing request number.
    // Other payloads are e.g. an underrun count, pitch, or preview generation.
    internal bool IsRetiredExchange(long accepted) =>
        Payload > 0 && Payload <= accepted &&
        Kind is AudioWorkerControlCommandKind.PersistentProbe
            or AudioWorkerControlCommandKind.PersistentReleaseOutput
            or AudioWorkerControlCommandKind.PersistentStartPlayback
            or AudioWorkerControlCommandKind.PitchAuditionNoteOn
            or AudioWorkerControlCommandKind.PitchAuditionNoteOff
            or AudioWorkerControlCommandKind.PersistentShutdown;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly record struct AudioWorkerStatus(
    AudioWorkerState State,
    int ActualSampleRate,
    int ActualDeviceBufferFrameCount,
    long PositionFrame,
    long RenderPositionFrame,
    long UnderrunCount,
    long CallbackAllocatedBytes,
    long RenderingAllocatedBytes,
    int FaultCode,
    long HeldPreviewPlanGeneration,
    long PersistentPlaybackAcceptedGeneration,
    long PersistentResponseGeneration);

/// <summary>
/// Fixed-version, bounded, allocation-free runtime IPC between the UI process and the audio worker.
/// The mapping contains status scalars and a single-producer/single-consumer command ring; it never
/// carries PCM frames or serialized object graphs.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class SharedAudioWorkerControl : IDisposable
{
    public const int ProtocolVersion = 11;
    public const int CommandCapacity = 1_024;

    private const int Magic = 0x4357414d;
    private const int HeaderByteCount = 128;
    private const int CommandByteCount = 24;
    private const int MagicOffset = 0;
    private const int VersionOffset = 4;
    private const int CapacityOffset = 8;
    private const int PublicationOffset = 16;
    private const int StatusSequenceOffset = 68;
    private const int CommandReadPositionOffset = 72;
    private const int CommandWritePositionOffset = 80;

    // Publication = [admissions mod 2^56 | slot:8]. Adding a reader can never
    // change the slot, even when the admissions counter wraps.
    private const long ReaderUnit = 1L << 8;
    private const long SlotMask = ReaderUnit - 1;
    private const int SlotCount = 64 + 2; // pinned history + current + staging
    private const int SlotByteCount = 128;
    private const int SlotsOffset = HeaderByteCount + (CommandCapacity * CommandByteCount);
    private const int TotalByteCount = SlotsOffset + (SlotCount * SlotByteCount);

    [StructLayout(LayoutKind.Explicit, Size = SlotByteCount)]
    private struct StatusSlot
    {
        [FieldOffset(0)] public long Completed;
        [FieldOffset(8)] public long RetiredAdmissions;
        [FieldOffset(16)] public AudioWorkerStatus Value;
    }

    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly SafeMemoryMappedViewHandle _viewHandle;
    private readonly byte* _basePointer;
    private int _disposed;

    private SharedAudioWorkerControl(
        string name,
        MemoryMappedFile mapping,
        MemoryMappedViewAccessor view)
    {
        Name = name;
        _mapping = mapping;
        _view = view;
        _viewHandle = view.SafeMemoryMappedViewHandle;
        // The view is private until Create/Open returns. After that every
        // pointer-backed operation holds a ViewLease through its last use.
        _basePointer = (byte*)_viewHandle.DangerousGetHandle() + view.PointerOffset;
    }

    public string Name { get; }

    public static SharedAudioWorkerControl Create(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        MemoryMappedFile mapping = MemoryMappedFile.CreateNew(
            name,
            TotalByteCount,
            MemoryMappedFileAccess.ReadWrite);
        MemoryMappedViewAccessor? view = null;
        SharedAudioWorkerControl? result = null;
        try
        {
            view = mapping.CreateViewAccessor(
                0,
                TotalByteCount,
                MemoryMappedFileAccess.ReadWrite);
            result = new(name, mapping, view);
            NativeMemory.Clear(result._basePointer, (nuint)TotalByteCount);
            result.Int32At(MagicOffset) = Magic;
            result.Int32At(VersionOffset) = ProtocolVersion;
            result.Int32At(CapacityOffset) = CommandCapacity;
            result.SlotAt(0).Value = default(AudioWorkerStatus) with { PersistentResponseGeneration = -1 };
            return result;
        }
        catch
        {
            if (result is not null)
            {
                result.Dispose();
            }
            else
            {
                view?.Dispose();
                mapping.Dispose();
            }
            throw;
        }
    }

    public static SharedAudioWorkerControl Open(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(
            name,
            MemoryMappedFileRights.ReadWrite);
        MemoryMappedViewAccessor? view = null;
        SharedAudioWorkerControl? result = null;
        try
        {
            view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            if (view.Capacity < TotalByteCount)
            {
                throw new InvalidDataException("The audio worker shared-memory ABI is incompatible.");
            }
            result = new(name, mapping, view);
            if (result.Int32At(MagicOffset) != Magic
                || result.Int32At(VersionOffset) != ProtocolVersion
                || result.Int32At(CapacityOffset) != CommandCapacity
                || !result.IsZeroedRange(12, PublicationOffset)
                || !result.IsZeroedRange(24, StatusSequenceOffset)
                || !result.IsZeroedRange(88, HeaderByteCount))
            {
                throw new InvalidDataException("The audio worker shared-memory ABI is incompatible.");
            }
            return result;
        }
        catch
        {
            if (result is not null)
            {
                result.Dispose();
            }
            else
            {
                view?.Dispose();
                mapping.Dispose();
            }
            throw;
        }
    }

    public AudioWorkerStatus ReadStatus()
    {
        using ViewLease lease = new(this);
        return ReadCommittedStatus();
    }

    private AudioWorkerStatus ReadCommittedStatus()
    {
        // Pin and select in ONE cross-process operation, not a load followed
        // by a refcount increment (which could accidentally pin a reused slot).
        long ticket = Interlocked.Add(ref Int64At(PublicationOffset), ReaderUnit);
        ref StatusSlot slot = ref SlotAt(PublishedIndex(ticket));
        try
        {
            AudioWorkerStatus snapshot = slot.Value;
            if (!IsValidStatus(snapshot))
            {
                throw new InvalidDataException("The audio worker shared-memory status is invalid.");
            }
            return snapshot;
        }
        finally
        {
            // Release this slot, never the possibly different current slot.
            Interlocked.Add(ref slot.Completed, ReaderUnit);
        }
    }

    // Only for a process whose exit has been observed. A live writer can be
    // preempted inside a publication; a dead writer cannot finish it.
    internal AudioWorkerStatus ReadFinalStatus()
    {
        using ViewLease lease = new(this);
        if ((Volatile.Read(ref Int32At(StatusSequenceOffset)) & 1) != 0)
        {
            throw new InvalidDataException("The audio worker exited during status publication.");
        }
        return ReadCommittedStatus();
    }

    public void PublishPrepared(int actualSampleRate, int actualDeviceBufferFrameCount)
    {
        using ViewLease lease = new(this);
        if (actualSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actualSampleRate));
        }
        if (actualDeviceBufferFrameCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actualDeviceBufferFrameCount));
        }
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with
        {
            ActualSampleRate = actualSampleRate,
            ActualDeviceBufferFrameCount = actualDeviceBufferFrameCount,
            State = AudioWorkerState.Prepared
        });
    }

    public void PublishState(AudioWorkerState state)
    {
        using ViewLease lease = new(this);
        ValidateState(state);
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with { State = state });
    }

    public void PublishRuntimeStatus(
        AudioWorkerState state,
        long positionFrame,
        long renderPositionFrame,
        long underrunCount,
        long callbackAllocatedBytes,
        long renderingAllocatedBytes)
    {
        using ViewLease lease = new(this);
        ValidateState(state);
        if (positionFrame < 0
            || renderPositionFrame < 0
            || underrunCount < 0
            || callbackAllocatedBytes < 0
            || renderingAllocatedBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(positionFrame));
        }
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with
        {
            PositionFrame = positionFrame,
            RenderPositionFrame = renderPositionFrame,
            UnderrunCount = underrunCount,
            CallbackAllocatedBytes = callbackAllocatedBytes,
            RenderingAllocatedBytes = renderingAllocatedBytes,
            State = state
        });
    }

    /// <summary>
    /// Publishes deterministic Buffering-recovery progress without changing the
    /// shared-memory ABI. PositionFrame remains the frozen consumer frontier and
    /// RenderPositionFrame becomes the absolute prepared recovery frontier until
    /// normal runtime status publication resumes.
    /// </summary>
    public void PublishBufferingRecoveryProgress(
        long positionFrame,
        long preparedThroughFrame)
    {
        using ViewLease lease = new(this);
        if (positionFrame < 0 || preparedThroughFrame < positionFrame)
        {
            throw new ArgumentOutOfRangeException(nameof(preparedThroughFrame));
        }
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with
        {
            PositionFrame = positionFrame,
            RenderPositionFrame = preparedThroughFrame,
            State = AudioWorkerState.Buffering
        });
    }

    public void PublishPersistentPlaybackAcceptance(long generation)
    {
        using ViewLease lease = new(this);
        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with
        {
            PersistentPlaybackAcceptedGeneration = generation,
            FaultCode = 0,
            State = AudioWorkerState.Preparing
        });
    }

    public void PublishPersistentResponse(long generation)
    {
        using ViewLease lease = new(this);
        if (generation < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }
        using StatusPublication publication = new(this);
        AudioWorkerStatus current = publication.Current;
        if (generation <= current.PersistentResponseGeneration)
        {
            throw new InvalidOperationException(
                "Persistent audio worker response generations must increase monotonically.");
        }
        publication.Commit(current with { PersistentResponseGeneration = generation });
    }

    public void PublishHeldPreviewStatus(
        AudioWorkerState state,
        long positionFrame,
        long producerFrontierFrame,
        long underrunCount,
        long callbackAllocatedBytes,
        long renderingAllocatedBytes,
        long planGeneration)
    {
        using ViewLease lease = new(this);
        if (state is not AudioWorkerState.HeldPreviewPaused
            and not AudioWorkerState.Playing
            and not AudioWorkerState.Buffering)
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }
        if (positionFrame < 0
            || producerFrontierFrame < 0
            || underrunCount < 0
            || callbackAllocatedBytes < 0
            || renderingAllocatedBytes < 0
            || planGeneration < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(producerFrontierFrame));
        }
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with
        {
            PositionFrame = positionFrame,
            RenderPositionFrame = producerFrontierFrame,
            UnderrunCount = underrunCount,
            CallbackAllocatedBytes = callbackAllocatedBytes,
            RenderingAllocatedBytes = renderingAllocatedBytes,
            HeldPreviewPlanGeneration = planGeneration,
            State = state
        });
    }

    public void PublishFault(int faultCode)
    {
        using ViewLease lease = new(this);
        if (faultCode <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(faultCode));
        }
        using StatusPublication publication = new(this);
        publication.Commit(publication.Current with
        {
            FaultCode = faultCode,
            State = AudioWorkerState.Faulted
        });
    }

    public bool TryEnqueueStop(bool flush = true)
    {
        MidiMonitoringCommand payload = new(default, 0, 0, default, flush);
        AudioWorkerControlCommand command = new(AudioWorkerControlCommandKind.Stop, payload);
        return TryEnqueue(command);
    }

    public bool TryEnqueueHeldPreviewPause() => TryEnqueue(
        new(AudioWorkerControlCommandKind.HeldPreviewPause, default));

    public bool TryEnqueueHeldPreviewApplyPlan(long planGeneration)
    {
        if (planGeneration <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(planGeneration));
        }
        return TryEnqueue(new(
            AudioWorkerControlCommandKind.HeldPreviewApplyPlan,
            default,
            planGeneration));
    }

    public bool TryEnqueueHeldPreviewResume() => TryEnqueue(
        new(AudioWorkerControlCommandKind.HeldPreviewResume, default));

    public bool TryEnqueueBufferingRecovery(long recoveryEndFrame, long underrunCount)
    {
        if (recoveryEndFrame <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(recoveryEndFrame));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(underrunCount);
        return TryEnqueue(new(
            AudioWorkerControlCommandKind.BufferingRecoveryPrepare,
            default,
            recoveryEndFrame,
            underrunCount));
    }

    public bool TryEnqueuePersistentProbe(long generation) =>
        TryEnqueuePersistentCommand(AudioWorkerControlCommandKind.PersistentProbe, generation);

    public bool TryEnqueuePersistentReleaseOutput(long generation) =>
        TryEnqueuePersistentCommand(AudioWorkerControlCommandKind.PersistentReleaseOutput, generation);

    public bool TryEnqueuePersistentStartPlayback(long generation) =>
        TryEnqueuePersistentCommand(AudioWorkerControlCommandKind.PersistentStartPlayback, generation);

    public bool TryEnqueuePitchAuditionNoteOn(long generation) =>
        TryEnqueuePersistentCommand(AudioWorkerControlCommandKind.PitchAuditionNoteOn, generation);

    public bool TryEnqueuePitchAuditionNoteOff(long generation) =>
        TryEnqueuePersistentCommand(AudioWorkerControlCommandKind.PitchAuditionNoteOff, generation);

    public bool TryEnqueuePitchAuditionUpdate(int pitch, int velocity)
    {
        if (pitch is < 0 or > 127 || velocity is < 1 or > 127)
        {
            throw new ArgumentOutOfRangeException(nameof(pitch));
        }
        long payload = (long)(uint)pitch | ((long)(uint)velocity << 8);
        return TryEnqueue(new(AudioWorkerControlCommandKind.PitchAuditionUpdate, default, payload));
    }

    public bool TryEnqueuePitchAuditionEnd() =>
        TryEnqueue(new(AudioWorkerControlCommandKind.PitchAuditionEnd, default));

    public bool TryEnqueuePersistentShutdown(long generation) =>
        TryEnqueuePersistentCommand(AudioWorkerControlCommandKind.PersistentShutdown, generation);

    private bool TryEnqueuePersistentCommand(
        AudioWorkerControlCommandKind kind,
        long generation)
    {
        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }
        return TryEnqueue(new(kind, default, generation));
    }

    public bool TryEnqueueMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands) =>
        TryEnqueueMonitoringCommands(commands, producer: null, rewindFrame: 0);

    // A real Worker requests event demand only after measuring the endpoint.
    // No command publication (or queue rejection) may retire a live Reader.
    internal bool TryEnqueueRealtimeMonitoringCommands(
        ReadOnlySpan<MidiMonitoringCommand> commands,
        MidiRenderEventStreamProducer? producer)
    {
        producer?.ValidateMonitoringCommands(commands);
        return TryEnqueueMonitoringCommands(commands);
    }

    // Synchronous in-process transports with an already known frontier.
    internal bool TryEnqueueMonitoringCommands(
        ReadOnlySpan<MidiMonitoringCommand> commands,
        MidiRenderEventStreamProducer? producer,
        long rewindFrame)
    {
        using ViewLease lease = new(this);
        if (commands.IsEmpty)
        {
            return true;
        }

        long write = Int64At(CommandWritePositionOffset);
        long read = Volatile.Read(ref Int64At(CommandReadPositionOffset));
        ValidateCommandRingPositions(read, write);
        if (commands.Length > CommandCapacity - (write - read))
        {
            return false;
        }
        if (write > long.MaxValue - commands.Length)
        {
            throw new InvalidDataException("The audio worker command ring position overflowed.");
        }

        for (int i = 0; i < commands.Length; i++)
        {
            ValidateMonitoringCommandForWrite(commands[i]);
        }
        for (int i = 0; i < commands.Length; i++)
        {
            WriteCommand(write + i, new(AudioWorkerControlCommandKind.Monitoring, commands[i]));
        }
        producer?.ApplyMonitoringCommands(commands, rewindFrame);
        Volatile.Write(ref Int64At(CommandWritePositionOffset), write + commands.Length);
        return true;
    }

    public bool TryDequeue(out AudioWorkerControlCommand command) =>
        TryDequeueCore(default, out command, out _);

    // A playback reader must never release just the head of a monitoring
    // batch. A writer could immediately reuse that slot for another batch.
    internal bool TryDequeuePlaybackCommand(
        Span<MidiMonitoringCommand> monitoring,
        out AudioWorkerControlCommand command,
        out int monitoringCount)
    {
        if (monitoring.Length < CommandCapacity)
            throw new ArgumentException("Playback requires space for a full command ring.", nameof(monitoring));
        return TryDequeueCore(monitoring, out command, out monitoringCount);
    }

    private bool TryDequeueCore(
        Span<MidiMonitoringCommand> monitoring,
        out AudioWorkerControlCommand command,
        out int monitoringCount)
    {
        using ViewLease lease = new(this);
        monitoringCount = 0;
        long read = Int64At(CommandReadPositionOffset);
        long write = Volatile.Read(ref Int64At(CommandWritePositionOffset));
        ValidateCommandRingPositions(read, write);
        if (read == write)
        {
            command = default;
            return false;
        }

        command = ReadCommand(read);
        if (!monitoring.IsEmpty && command.Kind == AudioWorkerControlCommandKind.Monitoring)
            return ReadMonitoringPrefix(read, write, monitoring, out monitoringCount, out _, 0);
        Volatile.Write(ref Int64At(CommandReadPositionOffset), read + 1);
        return true;
    }

    /// <summary>
    /// Gives Stop priority over commands that were queued before it. Stop ends the
    /// active session, so older monitoring/recovery commands no longer have an
    /// observable result and must not delay shutdown.
    /// </summary>
    public bool TryDequeuePendingStop(out bool flush)
    {
        using ViewLease lease = new(this);
        long read = Int64At(CommandReadPositionOffset);
        long write = Volatile.Read(ref Int64At(CommandWritePositionOffset));
        ValidateCommandRingPositions(read, write);
        for (long position = read; position < write; position++)
        {
            AudioWorkerControlCommand command = ReadCommand(position);
            if (command.Kind != AudioWorkerControlCommandKind.Stop)
            {
                continue;
            }

            flush = command.MonitoringCommand.SourceEnabled;
            Volatile.Write(ref Int64At(CommandReadPositionOffset), position + 1);
            return true;
        }

        flush = true;
        return false;
    }

    internal bool HasQueuedCommands()
    {
        using ViewLease lease = new(this);
        long read = Int64At(CommandReadPositionOffset);
        long write = Volatile.Read(ref Int64At(CommandWritePositionOffset));
        ValidateCommandRingPositions(read, write);
        return read != write;
    }

    public bool HasPendingStopCommand()
    {
        using ViewLease lease = new(this);
        return HasPendingCommand(AudioWorkerControlCommandKind.Stop);
    }

    /// <summary>
    /// Observes a queued monitoring replacement without consuming it. Buffering
    /// recovery uses this to yield its obsolete renderer generation so the
    /// normal monitoring cold-start path can take ownership of the audible
    /// frontier.
    /// </summary>
    public bool HasPendingMonitoringCommand()
        => HasPendingMonitoringCommand(default);

    internal bool HasPendingMonitoringCommand(ReadOnlySpan<bool> noteFreeSources)
    {
        using ViewLease lease = new(this);
        return HasPendingCommand(AudioWorkerControlCommandKind.Monitoring, noteFreeSources);
    }

    /// <summary>
    /// Dequeues contiguous monitoring commands without consuming the following
    /// non-monitoring command. A snapshot may contain one or more atomically
    /// published monitoring changes; their original order is preserved so they
    /// can share one renderer cold start. Only after the callback is stopped
    /// and its ring reset may a cold start retire replies to obsolete latches.
    /// If the entire observed prefix does not fit, nothing is dequeued.
    /// </summary>
    public bool TryDequeueMonitoringCommands(
        Span<MidiMonitoringCommand> destination,
        out int commandCount,
        long discardRecoveriesThrough = 0)
    {
        if (destination.IsEmpty)
            throw new ArgumentException("A monitoring dequeue destination must not be empty.", nameof(destination));
        return TryDequeueMonitoringCommands(destination, out commandCount, out _, discardRecoveriesThrough);
    }

    internal bool TryDequeueMonitoringCommands(
        Span<MidiMonitoringCommand> destination,
        out int commandCount,
        out bool deferred,
        long discardRecoveriesThrough = 0)
    {
        using ViewLease lease = new(this);
        ArgumentOutOfRangeException.ThrowIfNegative(discardRecoveriesThrough);

        long read = Int64At(CommandReadPositionOffset);
        long write = Volatile.Read(ref Int64At(CommandWritePositionOffset));
        ValidateCommandRingPositions(read, write);
        return ReadMonitoringPrefix(read, write, destination, out commandCount, out deferred, discardRecoveriesThrough);
    }

    private bool ReadMonitoringPrefix(
        long read, long write, Span<MidiMonitoringCommand> destination,
        out int commandCount, out bool deferred, long discardRecoveriesThrough)
    {
        commandCount = 0;
        deferred = false;
        // There are no individual batch lengths in v11. Only a published
        // write position or a non-monitoring boundary can end a batch.
        if (write - read > destination.Length)
        {
            int required = 0;
            for (long i = read; i < write; i++)
            {
                AudioWorkerControlCommand next = ReadCommand(i);
                if (next.Kind == AudioWorkerControlCommandKind.BufferingRecoveryPrepare
                    && next.RecoveryUnderrunCount <= discardRecoveriesThrough)
                    continue;
                if (next.Kind != AudioWorkerControlCommandKind.Monitoring) break;
                if (++required > destination.Length)
                {
                    deferred = true;
                    return false;
                }
            }
        }
        long cursor = read;
        while (cursor < write)
        {
            AudioWorkerControlCommand command = ReadCommand(cursor);
            if (command.Kind == AudioWorkerControlCommandKind.BufferingRecoveryPrepare
                && command.RecoveryUnderrunCount <= discardRecoveriesThrough)
            {
                cursor++;
                continue;
            }
            if (command.Kind != AudioWorkerControlCommandKind.Monitoring)
            {
                break;
            }
            destination[commandCount++] = command.MonitoringCommand;
            cursor++;
        }
        if (cursor != read)
        {
            Volatile.Write(ref Int64At(CommandReadPositionOffset), cursor);
        }
        return commandCount != 0;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _view.Dispose();
            _mapping.Dispose();
        }
    }

    // A concurrent Close must not unmap the page between pinning a status
    // slot and releasing it (or during a command-ring operation). SafeHandle
    // keeps the native view alive, including across a process shutdown race.
    private readonly ref struct ViewLease
    {
        private readonly SafeMemoryMappedViewHandle _handle;

        public ViewLease(SharedAudioWorkerControl owner)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref owner._disposed) != 0, owner);
            _handle = owner._viewHandle;
            bool acquired = false;
            _handle.DangerousAddRef(ref acquired);
        }

        public void Dispose() => _handle.DangerousRelease();
    }

    private bool TryEnqueue(AudioWorkerControlCommand command)
    {
        using ViewLease lease = new(this);
        long write = Int64At(CommandWritePositionOffset);
        long read = Volatile.Read(ref Int64At(CommandReadPositionOffset));
        ValidateCommandRingPositions(read, write);
        if (write - read >= CommandCapacity)
        {
            return false;
        }
        if (write == long.MaxValue)
        {
            throw new InvalidDataException("The audio worker command ring position overflowed.");
        }

        WriteCommand(write, command);
        Volatile.Write(ref Int64At(CommandWritePositionOffset), write + 1);
        return true;
    }

    private bool HasPendingCommand(AudioWorkerControlCommandKind kind, ReadOnlySpan<bool> noteFreeSources = default)
    {
        long read = Int64At(CommandReadPositionOffset);
        long write = Volatile.Read(ref Int64At(CommandWritePositionOffset));
        ValidateCommandRingPositions(read, write);
        for (long position = read; position < write; position++)
        {
            var command = ReadCommand(position);
            if (command.Kind == kind && (kind != AudioWorkerControlCommandKind.Monitoring
                || command.MonitoringCommand.RequiresReplacement(noteFreeSources)))
            {
                return true;
            }
        }
        return false;
    }

    private void WriteCommand(long position, AudioWorkerControlCommand command)
    {
        byte* target = CommandPointer(position);
        NativeMemory.Clear(target, CommandByteCount);
        target[0] = (byte)command.Kind;
        if (command.Kind == AudioWorkerControlCommandKind.BufferingRecoveryPrepare)
        {
            *(long*)(target + 16) = command.RecoveryUnderrunCount;
        }
        if (command.Kind is AudioWorkerControlCommandKind.HeldPreviewPause
            or AudioWorkerControlCommandKind.HeldPreviewApplyPlan
            or AudioWorkerControlCommandKind.HeldPreviewResume
            or AudioWorkerControlCommandKind.BufferingRecoveryPrepare
            or AudioWorkerControlCommandKind.PersistentProbe
            or AudioWorkerControlCommandKind.PersistentReleaseOutput
            or AudioWorkerControlCommandKind.PersistentStartPlayback
            or AudioWorkerControlCommandKind.PitchAuditionNoteOn
            or AudioWorkerControlCommandKind.PitchAuditionNoteOff
            or AudioWorkerControlCommandKind.PersistentShutdown
            or AudioWorkerControlCommandKind.PitchAuditionUpdate
            or AudioWorkerControlCommandKind.PitchAuditionEnd)
        {
            *(long*)(target + 4) = command.Payload;
            return;
        }
        MidiMonitoringCommand monitoring = command.MonitoringCommand;
        target[1] = (byte)monitoring.Kind;
        target[2] = monitoring.ZeroBasedPortNumber;
        target[3] = monitoring.SourceEnabled ? (byte)1 : (byte)0;
        *(int*)(target + 4) = monitoring.SourceIndex;
        *(uint*)(target + 8) = monitoring.Message.PackedValue;
    }

    private AudioWorkerControlCommand ReadCommand(long position)
    {
        byte* source = CommandPointer(position);
        AudioWorkerControlCommandKind kind = (AudioWorkerControlCommandKind)source[0];
        MidiMonitoringCommandKind monitoringKind = (MidiMonitoringCommandKind)source[1];
        byte zeroBasedPortNumber = source[2];
        byte sourceEnabled = source[3];
        int sourceIndex = *(int*)(source + 4);
        uint packedMessage = *(uint*)(source + 8);
        uint reserved = *(uint*)(source + 12);
        long underrunCount = *(long*)(source + 16);
        if (reserved != 0 || sourceEnabled > 1
            || (kind == AudioWorkerControlCommandKind.BufferingRecoveryPrepare
                ? underrunCount <= 0
                : underrunCount != 0))
        {
            throw new InvalidDataException("The audio worker command payload or reserved field is invalid.");
        }

        if (kind is AudioWorkerControlCommandKind.HeldPreviewPause
            or AudioWorkerControlCommandKind.HeldPreviewApplyPlan
            or AudioWorkerControlCommandKind.HeldPreviewResume)
        {
            long generation = *(long*)(source + 4);
            if (monitoringKind != 0
                || zeroBasedPortNumber != 0
                || sourceEnabled != 0
                || kind == AudioWorkerControlCommandKind.HeldPreviewApplyPlan && generation <= 0
                || kind != AudioWorkerControlCommandKind.HeldPreviewApplyPlan && generation != 0)
            {
                throw new InvalidDataException(
                    "The audio worker held-preview command payload is invalid.");
            }
            return new(kind, default, generation);
        }

        if (kind == AudioWorkerControlCommandKind.BufferingRecoveryPrepare)
        {
            long recoveryEndFrame = *(long*)(source + 4);
            if (monitoringKind != 0
                || zeroBasedPortNumber != 0
                || sourceEnabled != 0
                || recoveryEndFrame <= 0)
            {
                throw new InvalidDataException(
                    "The audio worker Buffering recovery command payload is invalid.");
            }
            return new(kind, default, recoveryEndFrame, underrunCount);
        }

        if (kind is AudioWorkerControlCommandKind.PersistentProbe
            or AudioWorkerControlCommandKind.PersistentReleaseOutput
            or AudioWorkerControlCommandKind.PersistentStartPlayback
            or AudioWorkerControlCommandKind.PitchAuditionNoteOn
            or AudioWorkerControlCommandKind.PitchAuditionNoteOff
            or AudioWorkerControlCommandKind.PersistentShutdown)
        {
            long generation = *(long*)(source + 4);
            if (monitoringKind != 0
                || zeroBasedPortNumber != 0
                || sourceEnabled != 0
                || generation <= 0)
            {
                throw new InvalidDataException(
                    "The persistent audio worker command payload is invalid.");
            }
            return new(kind, default, generation);
        }

        if (kind == AudioWorkerControlCommandKind.PitchAuditionUpdate)
        {
            long payload = *(long*)(source + 4);
            int pitch = (int)(payload & 0xff);
            int velocity = (int)((payload >> 8) & 0xff);
            if (monitoringKind != 0
                || zeroBasedPortNumber != 0
                || sourceEnabled != 0
                || pitch is < 0 or > 127
                || velocity is < 1 or > 127
                || (payload >> 16) != 0)
            {
                throw new InvalidDataException(
                    "The pitch audition update command payload is invalid.");
            }
            return new(kind, default, payload);
        }

        if (kind == AudioWorkerControlCommandKind.PitchAuditionEnd)
        {
            long payload = *(long*)(source + 4);
            if (monitoringKind != 0
                || zeroBasedPortNumber != 0
                || sourceEnabled != 0
                || payload != 0)
            {
                throw new InvalidDataException(
                    "The pitch audition end command payload is invalid.");
            }
            return new(kind, default);
        }

        if (kind == AudioWorkerControlCommandKind.Stop)
        {
            if (monitoringKind != MidiMonitoringCommandKind.SetSourceEnabled
                || zeroBasedPortNumber != 0
                || sourceIndex != 0
                || packedMessage != 0)
            {
                throw new InvalidDataException("The audio worker Stop command payload is invalid.");
            }
            return new(kind, new(default, 0, 0, default, sourceEnabled != 0));
        }
        if (kind != AudioWorkerControlCommandKind.Monitoring)
        {
            throw new InvalidDataException("The audio worker command kind is invalid.");
        }

        MidiMessage message = default;
        if (monitoringKind == MidiMonitoringCommandKind.SetSourceEnabled)
        {
            if (sourceIndex < 0 || zeroBasedPortNumber != 0 || packedMessage != 0)
            {
                throw new InvalidDataException("The audio worker source command payload is invalid.");
            }
        }
        else if (monitoringKind == MidiMonitoringCommandKind.SendMessage)
        {
            if (sourceIndex != -1 || zeroBasedPortNumber >= 16 || sourceEnabled != 0)
            {
                throw new InvalidDataException("The audio worker MIDI command payload is invalid.");
            }
            try
            {
                message = MidiMessage.FromPackedValue(packedMessage);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException("The audio worker MIDI command is malformed.", exception);
            }
            if (message.MessageType == MidiMessageType.ControlChange && message.Byte1 is 91 or 93)
            {
                throw new InvalidDataException("CC91 and CC93 are forbidden in audio worker commands.");
            }
        }
        else
        {
            throw new InvalidDataException("The audio worker monitoring command kind is invalid.");
        }

        MidiMonitoringCommand monitoring = new(
            monitoringKind,
            sourceIndex,
            zeroBasedPortNumber,
            message,
            sourceEnabled != 0);
        return new(kind, monitoring);
    }

    private byte* CommandPointer(long position) =>
        _basePointer + HeaderByteCount + ((position % CommandCapacity) * CommandByteCount);

    private ref int Int32At(int offset) => ref *(int*)(_basePointer + offset);

    private ref long Int64At(int offset) => ref *(long*)(_basePointer + offset);

    private ref StatusSlot SlotAt(int index) =>
        ref *(StatusSlot*)(_basePointer + SlotsOffset + (index * SlotByteCount));

    private static int PublishedIndex(long publication)
    {
        int index = (int)(publication & SlotMask);
        if (index >= SlotCount)
        {
            throw new InvalidDataException("The audio worker published an invalid status slot.");
        }
        return index;
    }

    // Only the writer uses this guard. Readers never wait for it, even if
    // the writer is suspended halfway through copying the next snapshot.
    private readonly ref struct StatusPublication
    {
        private readonly SharedAudioWorkerControl _control;
        private readonly int _oddSequence;
        private readonly int _current;

        public StatusPublication(SharedAudioWorkerControl control)
        {
            _control = control;
            ref int sequence = ref control.Int32At(StatusSequenceOffset);
            int even = Volatile.Read(ref sequence);
            int odd = unchecked(even + 1);
            if ((even & 1) != 0 || Interlocked.CompareExchange(ref sequence, odd, even) != even)
            {
                throw new InvalidOperationException(
                    "The audio worker status has a concurrent or interrupted writer.");
            }

            _oddSequence = odd;
            try
            {
                _current = PublishedIndex(Volatile.Read(ref control.Int64At(PublicationOffset)));
            }
            catch
            {
                Volatile.Write(ref sequence, unchecked(odd + 1));
                throw;
            }
        }

        public AudioWorkerStatus Current => _control.SlotAt(_current).Value;

        public void Commit(in AudioWorkerStatus value)
        {
            int next = _current;
            for (int distance = 1; distance < SlotCount; distance++)
            {
                next = next + 1 == SlotCount ? 0 : next + 1;
                ref StatusSlot slot = ref _control.SlotAt(next);
                if (Volatile.Read(ref slot.Completed) != slot.RetiredAdmissions)
                {
                    continue;
                }

                // No reader can enter a retired slot. Once all admissions
                // have completed, it stays exclusively ours until exchange.
                slot.Completed = 0;
                slot.RetiredAdmissions = 0;
                slot.Value = value;
                long previous = Interlocked.Exchange(ref _control.Int64At(PublicationOffset), next);
                // The exchange closes admissions to the previous slot and
                // returns their exact total, including any still copying.
                _control.SlotAt(_current).RetiredAdmissions = previous & ~SlotMask;
                return;
            }

            throw new InvalidOperationException("All audio worker status snapshots are still in use.");
        }

        public void Dispose() =>
            Volatile.Write(ref _control.Int32At(StatusSequenceOffset), unchecked(_oddSequence + 1));
    }

    private static void ValidateCommandRingPositions(long read, long write)
    {
        if (read < 0 || write < read || write - read > CommandCapacity)
        {
            throw new InvalidDataException("The audio worker command ring positions are invalid.");
        }
    }

    private static void ValidateMonitoringCommandForWrite(MidiMonitoringCommand command)
    {
        if (command.Kind == MidiMonitoringCommandKind.SetSourceEnabled)
        {
            if (command.SourceIndex < 0
                || command.ZeroBasedPortNumber != 0
                || command.Message.PackedValue != 0)
            {
                throw new ArgumentException("The audio worker source command payload is invalid.", nameof(command));
            }
            return;
        }

        MidiMessage message = command.Message;
        if (command.Kind != MidiMonitoringCommandKind.SendMessage
            || command.SourceIndex != -1
            || command.ZeroBasedPortNumber >= 16
            || command.SourceEnabled
            || !message.IsChannelVoiceMessage
            || message.Length is < 2 or > 3
            || message.Byte1 > 127
            || message.Byte2 > 127
            || message.MessageType == MidiMessageType.ControlChange && message.Byte1 is 91 or 93)
        {
            throw new ArgumentException("The audio worker MIDI command payload is invalid.", nameof(command));
        }
    }

    private static bool IsValidStatus(AudioWorkerStatus status) =>
        (uint)status.State <= (uint)AudioWorkerState.MonitoringRebuild
        && status.ActualSampleRate >= 0
        && status.ActualDeviceBufferFrameCount >= 0
        && status.PositionFrame >= 0
        && status.RenderPositionFrame >= 0
        && status.UnderrunCount >= 0
        && status.CallbackAllocatedBytes >= 0
        && status.RenderingAllocatedBytes >= 0
        && status.FaultCode >= 0
        && status.HeldPreviewPlanGeneration >= 0
        && status.PersistentPlaybackAcceptedGeneration >= 0
        && status.PersistentResponseGeneration >= -1;

    private static void ValidateState(AudioWorkerState state)
    {
        if ((uint)state > (uint)AudioWorkerState.MonitoringRebuild)
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }
    }

    private bool IsZeroedRange(int startOffset, int endOffset)
    {
        for (int offset = startOffset; offset < endOffset; offset++)
        {
            if (_basePointer[offset] != 0)
            {
                return false;
            }
        }
        return true;
    }
}
