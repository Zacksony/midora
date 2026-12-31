using Midora.Midi;

namespace Midora.Audio.Bass;

public sealed unsafe partial class BassMidiRenderer
{
    // Optional pre-master samples, never a mixed stem. Only needed to bridge
    // an untouched native Unit from the endpoint C to its decode cursor F.
    // At 48 kHz with 16 Units a 6 s rolling + 2 s device ring fits in 64 MiB.
    private const int MaximumContinuationBytes = 64 * 1024 * 1024;
    private float[]? _continuation;
    private int _continuationFrames;
    private bool _enteredRawFrame;
    private long _bridgedFrames;
    private long _privateFrames;
    private MonitoringTransition _directOutputTransition;

    internal void BeginDirectMonitoringTransition() => _directOutputTransition.Begin(_plan.SampleRate);
    // Fixed for the lifetime of the main plan, never inferred from the lack
    // of events in a cache-suppressed prefix. Missing evidence = may have notes.
    private readonly bool[] _noteFree;
    private readonly long[] _audibleSince;
    private readonly long[] _lastNote;
    private readonly long[] _beforeChange;
    private readonly bool[] _changedOwners;
    private long _lastChangeFrame = -1;
    private long _nextContinuationBoundary = long.MaxValue;

    internal long BridgedFrames => _bridgedFrames;
    internal long PrivateFrames => _privateFrames;
    internal ReadOnlySpan<bool> NoteFreeSources => _noteFree;
    internal int ContinuationBytes => (_continuation?.Length ?? 0) * sizeof(float);

    private bool[] FindNoteFreeSources()
    {
        bool[] result = new bool[_plan.SourceIds.Length];
        if (_eventStreamReader is not null)
            _eventStreamReader.ReadNoteFreeSources(result);
        else if (_plan.EventPageProvider is null)
            Array.Fill(result, true);
        foreach (var unit in _plan.Units)
            foreach (ref readonly var e in unit.Events)
                if (e.SourceIndex >= 0 && MidiRenderEventDemandSnapshot.IsNote(e.Message))
                    result[e.SourceIndex] = false;
        return result;
    }

    internal bool RequiresMonitoringReplacement(ReadOnlySpan<MidiMonitoringCommand> commands)
    {
        ValidateMonitoringCommands(commands);
        foreach (ref readonly var command in commands)
            if (command.RequiresReplacement(_noteFree))
                return true;
        return false;
    }

    internal void PrepareMonitoringContinuation(bool rolling, int renderAheadMilliseconds)
    {
        if (_positionFrames != 0 || _renderPositionFrames != 0 || _continuation is not null)
            throw new InvalidOperationException("Monitoring history must be prepared before the first Pull.");
        if (_units.Length == 0 || _audibleSince.Length == 0) return;
        int milliseconds = checked(renderAheadMilliseconds + 500 +
            (rolling ? RollingAudioPreparationPolicy.TargetHighWatermarkMilliseconds : 0));
        int desired = RollingAudioPreparationPolicy.MillisecondsToFrames(_plan.SampleRate, milliseconds);
        _continuationFrames = (int)Math.Min(_plan.TotalFrameCount,
            Math.Min(desired, MaximumContinuationBytes / (sizeof(float) * 2 * _units.Length)));
        if (_continuationFrames >= DeterministicNativeDecodeFrameCount)
            _continuation = GC.AllocateUninitializedArray<float>(_continuationFrames * 2 * _units.Length);
        else
            _continuationFrames = 0;
    }

    private void CopyContinuation(int unitIndex, float* scratch, int frameCount, bool save)
    {
        int start = (int)(_renderPositionFrames % _continuationFrames);
        int first = Math.Min(frameCount, _continuationFrames - start);
        var ring = _continuation.AsSpan(unitIndex * _continuationFrames * 2, _continuationFrames * 2);
        var pcm = new Span<float>(scratch, frameCount * 2);
        if (save)
        {
            pcm[..(first * 2)].CopyTo(ring[(start * 2)..]);
            pcm[(first * 2)..].CopyTo(ring);
            UnitState unit = _units[unitIndex];
            if (unit.SavedUntil != _renderPositionFrames) unit.SavedFrom = _renderPositionFrames;
            unit.SavedUntil = _renderPositionFrames + frameCount;
            unit.SavedFrom = Math.Max(unit.SavedFrom, unit.SavedUntil - _continuationFrames);
        }
        else
        {
            ring.Slice(start * 2, first * 2).CopyTo(pcm);
            ring[..((frameCount - first) * 2)].CopyTo(pcm[(first * 2)..]);
            _bridgedFrames += frameCount;
        }
    }

    // While output is stopped, several command batches can supersede each
    // other at C. An opposite switch before even one new frame was heard must
    // recover the original interval, not turn a continuing key into a new one.
    private void InstallMonitoringMask(long frontier, ReadOnlySpan<MidiMonitoringCommand> commands)
    {
        if (frontier != _lastChangeFrame)
        {
            _audibleSince.CopyTo(_beforeChange, 0);
            _lastChangeFrame = frontier;
        }
        Array.Clear(_changedOwners);
        foreach (ref readonly var command in commands)
        {
            if (command.Kind == MidiMonitoringCommandKind.SetSourceEnabled && !_noteFree[command.SourceIndex])
                _sourceEnabled[command.SourceIndex] = command.SourceEnabled;
        }
        for (int i = 0; i < _sourceEnabled.Length; i++)
        {
            long previous = _audibleSince[i];
            if (_sourceEnabled[i] == (previous >= 0)) continue;
            _audibleSince[i] = _sourceEnabled[i] ? (_beforeChange[i] < 0 ? frontier : _beforeChange[i]) : -1;
            foreach (int owner in _cacheOwnerIndicesBySource[i])
            {
                // A controller-only sibling has not contributed any note
                // state. Enabling, however, may change speculative future notes.
                if (_sourceEnabled[i] || _lastNote[i] >= 0) _changedOwners[owner] = true;
                if (_sourceCacheBypassed[owner]) continue;
                _sourceCacheBypassed[owner] = true;
                _cacheIo?.BypassReader(owner);
            }
        }
        UpdateOwnerAudibility();
    }

    private static int FirstFragmentEndingAtOrAfter(UnitState unit, long frame)
    {
        int low = 0;
        int high = unit.Fragments.Length;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            if (unit.Fragments[mid].EndFrame < frame) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private void SeekForMonitoringColdStart(long frontier, ReadOnlySpan<MidiMonitoringCommand> commands)
    {
        if (Volatile.Read(ref _pullActive) != 0 || frontier < 0 || frontier > _plan.TotalFrameCount)
            throw new InvalidOperationException("Monitoring requires a paused renderer and a valid audible frontier.");

        InstallMonitoringMask(frontier, commands);
        _limiter.Reset();
        _cacheCaptureInvalidated |= _positionFrames != 0 || _renderPositionFrames != 0
            || !commands.IsEmpty;
        _stagedFrameOffset = _stagedFrameCount = _limiterInputFrameCount = 0;
        long first = frontier;
        Span<long> starts = stackalloc long[MidiRenderEventStreamControl.UnitCount];
        starts.Fill(frontier);
        _nextContinuationBoundary = long.MaxValue;
        bool reusePast = true;

        foreach (UnitState unit in _units)
        {
            int index = FirstFragmentEndingAtOrAfter(unit, frontier);
            var active = index < unit.Fragments.Length ? unit.Fragments[index] : null;
            bool bare = unit.Fragments.Length == 0;
            bool activeLifetime = bare || (active is not null && active.StartFrame < frontier
                && active.EndFrame > frontier && !IsCacheHit(unit, index));
            long nativeFrame = Math.Max(unit.ResumeAt, _renderPositionFrames);
            bool keep = activeLifetime && frontier < _plan.TotalFrameCount
                && !bare && !_changedOwners[active!.SourceIndex]
                && frontier >= unit.SavedFrom && nativeFrame == unit.SavedUntil
                && nativeFrame > frontier && active.EndFrame >= nativeFrame
                && !_enteredRawFrame && !_terminalComplete;

            long start = frontier;
            if (keep)
            {
                _nextContinuationBoundary = Math.Min(_nextContinuationBoundary, nativeFrame);
                unit.ResumeAt = nativeFrame;
            }
            else
            {
                if (activeLifetime && frontier < _plan.TotalFrameCount)
                    start = active?.StartFrame ?? 0;
                // A cache-covered fragment may have no events in the old stream.
                if (start < frontier && (bare || unit.CacheHits.Length > 0 && unit.CacheHits[index]))
                    reusePast = false;
                unit.ResumeAt = 0;
                unit.SavedFrom = unit.SavedUntil = 0;
                if (bare) EstablishCanonicalInitialState(unit.StreamHandle, false);
            }
            unit.DecodeFrom = start;
            unit.FragmentIndex = start == frontier ? index : FirstFragmentEndingAtOrAfter(unit, start);
            unit.FragmentInitialized = keep;
            unit.EventIndex = MidiRenderPlanSplicer.FindFirstEventAtOrAfter(unit.Plan.Events, start);
            starts[unit.Plan.CanonicalUnitNumber] = start;
            first = Math.Min(first, start);
        }
        _enteredRawFrame = _terminalComplete = false;
        _positionFrames = frontier;
        _renderPositionFrames = first;
        _mixOrderDirty = true;
        _eventStreamReader?.SeekForMonitoring(frontier, starts, _audibleSince, _sourceCacheBypassed, reusePast);
        Array.Clear(_segmentCursorBySource);
        Array.Fill(_activeSegmentIndexBySource, -1);
        UpdateActiveSegmentsAtCurrentFrame();
    }

    private FillOutputResult AdvancePrivateHistory()
    {
        // Give Stop and superseding generations a scheduling point even for
        // long fragments. Neither the external cursor nor the limiter sees
        // the discarded samples.
        long deadline = Environment.TickCount64 + 10;
        while (_renderPositionFrames < _positionFrames)
        {
            var status = RenderNextRawBlock(_outputStagingBuffer,
                (int)Math.Min(_positionFrames - _renderPositionFrames, DeterministicNativeDecodeFrameCount),
                out int frames);
            if (status != FillOutputResult.Success) return status;
            _privateFrames += frames;
            if (_renderPositionFrames < _positionFrames && Environment.TickCount64 >= deadline)
                return FillOutputResult.Buffering;
        }
        return FillOutputResult.Success;
    }

    private void UpdateContinuationBoundary()
    {
        _nextContinuationBoundary = long.MaxValue;
        foreach (UnitState unit in _units)
        {
            if (unit.ResumeAt > _renderPositionFrames)
                _nextContinuationBoundary = Math.Min(_nextContinuationBoundary, unit.ResumeAt);
            else unit.ResumeAt = 0;
        }
    }
}
