using Midora.Midi;

namespace Midora.Audio;

public readonly record struct ScheduledPortMidiMessage
{
    public ScheduledPortMidiMessage(
        byte zeroBasedPortNumber,
        ScheduledMidiMessage scheduled)
    {
        if (zeroBasedPortNumber >= 16)
            throw new ArgumentOutOfRangeException(nameof(zeroBasedPortNumber));
        ZeroBasedPortNumber = zeroBasedPortNumber;
        Scheduled = scheduled;
    }

    public byte ZeroBasedPortNumber { get; }
    public ScheduledMidiMessage Scheduled { get; }
    public bool IsTerminal { get; init; }
}

internal interface IMidiNoteFreeRenderSources
{
    void MarkNoteFreeTracks(Span<bool> result);
}

public interface IMidiRenderEventPageProvider
{
    IEnumerable<ScheduledPortMidiMessage> Query(
        long startFrame,
        long endFrame,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional provider contract used by the rolling playback stream. Providers
/// implementing this interface can avoid touching source pages whose audio is
/// already supplied by an exact PCM-cache generation.
/// </summary>
public interface IMidiRenderEventDemandAwarePageProvider : IMidiRenderEventPageProvider
{
    IEnumerable<ScheduledPortMidiMessage> Query(
        long startFrame,
        long endFrame,
        MidiRenderEventDemandSnapshot demand,
        CancellationToken cancellationToken = default);
}

/// <summary>Not another half-open page. Emits the in-range suffix at F(end)
/// followed by canonical releases, without advancing the sample clock.</summary>
public interface IMidiRenderTerminalEventProvider
{
    IEnumerable<ScheduledPortMidiMessage> QueryTerminal(
        MidiRenderEventDemandSnapshot? demand = null, CancellationToken cancellationToken = default);
}

// Optional producer-private cursor. Public Query remains independent (exports,
// inspection, legacy providers); implementations never share a read position.
internal interface IRollingMidiEventSource
{
    IRollingMidiEventReader OpenReader(long maximumWindowFrames);
}

internal interface IRollingMidiEventReader
{
    RollingMidiReadStatistics Statistics { get; }
    void Reset();
    IEnumerable<ScheduledPortMidiMessage> Query(
        long startFrame, long endFrame, MidiRenderEventDemandSnapshot demand,
        int demandedSources, CancellationToken cancellationToken);
}

internal readonly record struct RollingMidiReadStatistics(
    long QueryWindows, long DemandPages, long EndpointLookups, long DecodedPageRequests,
    long ReusedSlices, long MultiPageFallbacks, long CapacityFallbacks, long EmptyWindows,
    int PeakPositions, long Invalidations, int ColdPages, long ColdBytes, int ColdLanes);

public sealed class MidiRenderEventDemandSnapshot
{
    private readonly bool[] _sourceEnabled;
    private readonly bool[] _cacheOwnerBypassed;
    private readonly int[][] _cacheOwnersBySource;
    private readonly MidiRenderSourceCacheInterval[][] _cacheIntervalsByOwner;
    private readonly HashSet<(long Track, long Segment)> _hits;
    private readonly long[][] _uncachedEnds;
    private readonly long[]? _historyStarts;

    internal MidiRenderEventDemandSnapshot(
        bool[] sourceEnabled,
        bool[] cacheOwnerBypassed,
        int[][] cacheOwnersBySource,
        MidiRenderSourceCacheInterval[][] cacheIntervalsByOwner,
        HashSet<(long Track, long Segment)> hits, long[][] uncachedEnds, long[]? historyStarts = null)
    {
        _sourceEnabled = sourceEnabled;
        _cacheOwnerBypassed = cacheOwnerBypassed;
        _cacheOwnersBySource = cacheOwnersBySource;
        _cacheIntervalsByOwner = cacheIntervalsByOwner;
        _hits = hits;
        _uncachedEnds = uncachedEnds;
        _historyStarts = historyStarts;
    }

    public int SourceCount => _sourceEnabled.Length;

    // Coverage belongs to the whole execution domain. Only note messages
    // are gated by the individual Track (including NoteOn with velocity 0).
    internal bool IsNoteSourceEnabled(int sourceIndex) => _sourceEnabled[sourceIndex];

    internal static bool IsNote(MidiMessage message) =>
        message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff;

    internal bool AcceptsMessage(int sourceIndex, MidiMessage message) =>
        sourceIndex == -1 || (uint)sourceIndex < (uint)_sourceEnabled.Length
            && (_sourceEnabled[sourceIndex] || !IsNote(message));

    public bool IsSourceDemanded(int sourceIndex, long sampleFrame)
    {
        if ((uint)sourceIndex >= (uint)_sourceEnabled.Length || sampleFrame < 0)
        {
            return false;
        }
        int[] owners = _cacheOwnersBySource[sourceIndex];
        if (owners.Length == 0)
        {
            return true;
        }
        foreach (int owner in owners)
        {
            if (_historyStarts is not null && _historyStarts[owner] > sampleFrame) continue;
            if (_cacheOwnerBypassed[owner]
                || OwnerRequiresSynthesis(owner, sampleFrame, sampleFrame))
            {
                return true;
            }
        }
        return false;
    }

    public bool IsClosingEventDemanded(int sourceIndex, MidiUnitFragmentRenderPlan fragment) =>
        (sourceIndex == -1 || (uint)sourceIndex < (uint)_sourceEnabled.Length)
        && (_historyStarts is null || _historyStarts[fragment.SourceIndex] <= fragment.EndFrame)
        && (_cacheOwnerBypassed[fragment.SourceIndex] || !_hits.Contains((fragment.TrackId, fragment.SegmentId)));

    // The producer's suppression counters and the page provider must use the
    // same half-open window. PCM may be entirely hot while the preceding cold
    // fragment still owns releases on the first frame of this page.
    public bool MayDemandSource(int sourceIndex, long startFrame, long endFrame)
    {
        if ((uint)sourceIndex >= (uint)_sourceEnabled.Length
            || startFrame < 0
            || endFrame <= startFrame)
        {
            return false;
        }

        int[] owners = _cacheOwnersBySource[sourceIndex];
        if (owners.Length == 0)
        {
            return true;
        }
        foreach (int owner in owners)
        {
            if (_historyStarts is not null && _historyStarts[owner] >= endFrame) continue;
            if (_cacheOwnerBypassed[owner]
                || OwnerRequiresSynthesis(owner, startFrame, endFrame - 1)
                || HasUncachedEnd(owner, startFrame, endFrame - 1))
            {
                return true;
            }
        }
        return false;
    }

    public int CountDemandedSources(long startFrame, long endFrame)
    {
        int count = 0;
        for (int sourceIndex = 0; sourceIndex < _sourceEnabled.Length; sourceIndex++)
        {
            if (MayDemandSource(sourceIndex, startFrame, endFrame))
            {
                count++;
            }
        }
        return count;
    }

    public bool MayDemandClosingSource(int sourceIndex, long firstFrame, long lastFrame)
    {
        if ((uint)sourceIndex >= (uint)_sourceEnabled.Length) return false;
        var owners = _cacheOwnersBySource[sourceIndex];
        if (owners.Length == 0) return true;
        foreach (var owner in owners)
        {
            if (_cacheOwnerBypassed[owner] || HasUncachedEnd(owner, firstFrame, lastFrame)) return true;
        }
        return false;
    }

    // Only consult the immutable plan tables, not the event source. A cold
    // end is its own one-frame demand even if the next interval is all hot.
    internal long NextBoundary(long frame, long limit)
    {
        for (int owner = 0; owner < _cacheIntervalsByOwner.Length && limit > frame; owner++)
        {
            if (_historyStarts is not null && _historyStarts[owner] > frame)
            {
                limit = Math.Min(limit, _historyStarts[owner]);
                continue;
            }
            if (_cacheOwnerBypassed[owner]) continue;
            var intervals = _cacheIntervalsByOwner[owner];
            int i = FirstEndingAfter(intervals, frame);
            if (i < intervals.Length)
            {
                var item = intervals[i];
                limit = Math.Min(limit, item.StartFrame > frame ? item.StartFrame : item.EndFrame);
            }
            long[] ends = _uncachedEnds[owner];
            if (ends.Length == 0 || ends[^1] < frame || ends[0] >= limit) continue;
            int index = Array.BinarySearch(ends, frame);
            limit = index >= 0 ? frame + 1 : Math.Min(limit, ends[~index]);
        }
        return limit;
    }

    private bool HasUncachedEnd(int owner, long firstFrame, long lastFrame)
    {
        long[] ends = _uncachedEnds[owner];
        if (ends.Length == 0 || ends[0] > lastFrame || ends[^1] < firstFrame) return false;
        int index = Array.BinarySearch(ends, firstFrame);
        return index >= 0 || ends[~index] <= lastFrame;
    }

    private static int FirstEndingAfter(MidiRenderSourceCacheInterval[] intervals, long firstFrame)
    {
        int low = 0;
        int high = intervals.Length;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (intervals[middle].EndFrame <= firstFrame)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }

    private bool OwnerRequiresSynthesis(int owner, long firstFrame, long lastFrame)
    {
        var intervals = _cacheIntervalsByOwner[owner];
        if (intervals.Length == 0) return true;
        for (int index = FirstEndingAfter(intervals, firstFrame);
            index < intervals.Length && intervals[index].StartFrame <= lastFrame;
            index++)
        {
            if (!intervals[index].IsExactPcmHit)
            {
                return true;
            }
        }
        return false;
    }
}

internal readonly record struct MidiRenderSourceCacheInterval(
    long StartFrame,
    long EndFrame,
    bool IsExactPcmHit);

internal sealed class MidiRenderEventDemandState
{
    private readonly object _sync = new();
    private readonly bool[] _sourceEnabled;
    private readonly bool[] _cacheOwnerBypassed;
    private readonly int[][] _cacheOwnersBySource;
    private readonly MidiRenderSourceCacheInterval[][] _cacheIntervalsByOwner;
    private readonly HashSet<(long Track, long Segment)> _hits = [];
    private readonly long[][] _uncachedEnds;
    private MidiRenderEventDemandSnapshot? _snapshot;
    private readonly MidiRenderPlan _plan;

    public MidiRenderEventDemandState(MidiRenderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plan = plan;
        int sourceCount = plan.SourceIds.Length;
        _sourceEnabled = new bool[sourceCount];
        Array.Fill(_sourceEnabled, true);
        _cacheOwnerBypassed = new bool[sourceCount];
        _cacheOwnersBySource = CreateCacheOwnerMap(plan, sourceCount);
        _cacheIntervalsByOwner = CreateIntervals(plan, sourceCount);
        foreach (var segment in plan.Segments)
            if (segment.PcmCacheHit) _hits.Add((segment.TrackId, segment.SegmentId));
        // Event-only lifetimes need their own point index. Inserting zero-width
        // entries into a half-open PCM interval table would change hit semantics.
        var ends = new List<long>?[sourceCount];
        foreach (var f in plan.UnitFragments)
        {
            if (!_hits.Contains((f.TrackId, f.SegmentId)))
                (ends[f.SourceIndex] ??= []).Add(f.EndFrame);
        }
        _uncachedEnds = new long[sourceCount][];
        for (int i = 0; i < sourceCount; i++)
        {
            ends[i]?.Sort();
            _uncachedEnds[i] = ends[i]?.ToArray() ?? [];
        }
        foreach (int sourceIndex in plan.InitiallyDisabledSourceIndices)
        {
            _sourceEnabled[sourceIndex] = false;
            foreach (int owner in _cacheOwnersBySource[sourceIndex])
            {
                _cacheOwnerBypassed[owner] = true;
            }
        }
    }

    public MidiRenderEventDemandSnapshot Capture()
    {
        lock (_sync)
        {
            return _snapshot ??= new(
                (bool[])_sourceEnabled.Clone(),
                (bool[])_cacheOwnerBypassed.Clone(),
                _cacheOwnersBySource,
                _cacheIntervalsByOwner,
                _hits, _uncachedEnds);
        }
    }

    internal MidiRenderEventDemandSnapshot? Install(MonitoringEventRequest request)
    {
        lock (_sync)
        {
            for (int i = 0; i < _sourceEnabled.Length; i++)
            {
                if (_cacheOwnerBypassed[i] && request.Bypassed[i] == 0)
                    throw new InvalidDataException("Monitoring cannot reactivate a bypassed PCM entry.");
                if (request.AudibleSince[i] != 0)
                    foreach (int owner in _cacheOwnersBySource[i])
                        if (request.Bypassed[owner] == 0)
                            throw new InvalidDataException("A filtered source cannot use its original PCM.");
            }
            _snapshot = null;
            for (int i = 0; i < _sourceEnabled.Length; i++)
            {
                _sourceEnabled[i] = request.AudibleSince[i] >= 0;
                _cacheOwnerBypassed[i] = request.Bypassed[i] != 0;
            }
            if (request.FirstFrame == request.Frontier) return null;

            // Only open the demanded execution domains in the private window.
            // A Track newly enabled at C contributes controls, never old notes.
            long[] starts = new long[_sourceEnabled.Length];
            Array.Fill(starts, _plan.UnitFragments.IsEmpty ? request.FirstFrame : request.Frontier);
            foreach (var f in _plan.UnitFragments)
            {
                long first = request.UnitStarts[f.CanonicalUnitNumber];
                if (first < request.Frontier && f.StartFrame < request.Frontier && f.EndFrame > first)
                    starts[f.SourceIndex] = Math.Min(starts[f.SourceIndex], first);
            }
            bool[] enabled = new bool[_sourceEnabled.Length];
            for (int i = 0; i < enabled.Length; i++)
                enabled[i] = _sourceEnabled[i] && request.AudibleSince[i] < request.Frontier;
            return new(enabled, (bool[])_cacheOwnerBypassed.Clone(), _cacheOwnersBySource,
                _cacheIntervalsByOwner, _hits, _uncachedEnds, starts);
        }
    }

    internal void ValidateMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands)
    {
        // Validate the entire batch before changing even the first owner.
        // Bypass is monotonic for the generation and cannot be undone.
        foreach (MidiMonitoringCommand command in commands)
        {
            if (command.Kind == MidiMonitoringCommandKind.SetSourceEnabled
                && (uint)command.SourceIndex >= (uint)_sourceEnabled.Length)
            {
                throw new ArgumentException(
                    "A monitoring command references an invalid event-demand source.",
                    nameof(commands));
            }
        }
    }

    public bool ApplyMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands)
    {
        ValidateMonitoringCommands(commands);
        bool changed = false;
        lock (_sync)
        {
            foreach (MidiMonitoringCommand command in commands)
            {
                if (command.Kind != MidiMonitoringCommandKind.SetSourceEnabled)
                {
                    continue;
                }
                int sourceIndex = command.SourceIndex;
                if (_sourceEnabled[sourceIndex] == command.SourceEnabled)
                {
                    continue;
                }
                changed = true;
                _snapshot = null;
                _sourceEnabled[sourceIndex] = command.SourceEnabled;
                foreach (int owner in _cacheOwnersBySource[sourceIndex])
                {
                    // The renderer follows the same monotonic rule: once live
                    // monitoring changes a cached stem, that owner remains on
                    // synthesis for the rest of this playback generation.
                    _cacheOwnerBypassed[owner] = true;
                }
            }
        }
        return changed;
    }

    internal static int[][] CreateCacheOwnerMap(MidiRenderPlan plan, int sourceCount)
    {
        var owners = new HashSet<int>?[sourceCount];
        foreach (var binding in plan.CacheSourceBindings)
            (owners[binding.SourceIndex] ??= []).Add(binding.CacheOwnerSourceIndex);
        foreach (var f in plan.UnitFragments)
        {
            (owners[f.SourceIndex] ??= []).Add(f.SourceIndex);
            foreach (var scheduled in f.Events)
                (owners[scheduled.SourceIndex] ??= []).Add(f.SourceIndex);
        }
        int[][] result = new int[sourceCount][];
        for (int i = 0; i < sourceCount; i++)
            result[i] = owners[i]?.Order().ToArray() ?? [];
        return result;
    }

    private static MidiRenderSourceCacheInterval[][] CreateIntervals(
        MidiRenderPlan plan,
        int sourceCount)
    {
        MidiRenderSourceCacheInterval[][] result =
            new MidiRenderSourceCacheInterval[sourceCount][];
        List<MidiRenderSourceCacheInterval>?[] intervals = new List<MidiRenderSourceCacheInterval>?[sourceCount];
        // MidiRenderPlan has already checked per-source monotonicity.
        foreach (var s in plan.Segments)
            (intervals[s.SourceIndex] ??= []).Add(new(s.StartFrame, s.EndFrame, s.PcmCacheHit));
        for (int i = 0; i < sourceCount; i++)
            result[i] = intervals[i]?.ToArray() ?? [];
        return result;
    }
}

public sealed record MidiRenderEventStreamDescriptor
{
    public MidiRenderEventStreamDescriptor(string controlMapName, string dataFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controlMapName);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFilePath);
        ControlMapName = controlMapName;
        DataFilePath = dataFilePath;
    }

    public string ControlMapName { get; }
    public string DataFilePath { get; }
}

public readonly record struct MidiRenderUnitDescriptor
{
    public MidiRenderUnitDescriptor(byte zeroBasedPortNumber, byte zeroBasedChannelNumber)
    {
        if (zeroBasedPortNumber >= 16)
            throw new ArgumentOutOfRangeException(nameof(zeroBasedPortNumber));
        if (zeroBasedChannelNumber >= 16)
            throw new ArgumentOutOfRangeException(nameof(zeroBasedChannelNumber));
        ZeroBasedPortNumber = zeroBasedPortNumber;
        ZeroBasedChannelNumber = zeroBasedChannelNumber;
    }

    public byte ZeroBasedPortNumber { get; }
    public byte ZeroBasedChannelNumber { get; }
    public int CanonicalUnitNumber => ZeroBasedPortNumber * 16 + ZeroBasedChannelNumber;
}

public readonly record struct MidiRenderCacheSourceBinding
{
    public MidiRenderCacheSourceBinding(int sourceIndex, int cacheOwnerSourceIndex)
    {
        if (sourceIndex < 0) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        if (cacheOwnerSourceIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(cacheOwnerSourceIndex));
        SourceIndex = sourceIndex;
        CacheOwnerSourceIndex = cacheOwnerSourceIndex;
    }

    public int SourceIndex { get; }
    public int CacheOwnerSourceIndex { get; }
}
