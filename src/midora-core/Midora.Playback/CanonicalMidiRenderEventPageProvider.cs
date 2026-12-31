using Midora.Audio;
using Midora.Common;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Playback;

internal sealed partial class CanonicalMidiRenderEventPageProvider :
    IMidiRenderEventDemandAwarePageProvider, IMidiRenderTerminalEventProvider, IRetainedStorageSource, IRollingMidiEventSource,
    IMidiNoteFreeRenderSources
{
    private readonly CanonicalCompiledResult _compiled;
    private readonly TempoSampleMap _map;
    private readonly AudioEventBoundaryIndex _boundaries;
    private readonly int _sampleRate;
    private readonly long _totalFrames;
    private readonly CanonicalMidiRenderEvent[] _modes;
    private readonly IReadOnlyDictionary<MidoraId, int> _sourceIndices;
    private readonly IReadOnlySet<MidoraId>? _audibleTrackIds;

    void IMidiNoteFreeRenderSources.MarkNoteFreeTracks(Span<bool> result) =>
        _compiled.MarkNoteFreeTracks(_sourceIndices, result);

    public void CollectRetainedStorage(RetainedStorageCollector collector)
    {
        if (!collector.Add(this, 64)) return;
        _compiled.CollectRetainedStorage(collector);
        _map.CollectRetainedStorage(collector);
        _boundaries.CollectRetainedStorage(collector);
        collector.Array(_modes);
        collector.Dictionary(_sourceIndices);
        if (_audibleTrackIds is not null)
            collector.Add(_audibleTrackIds, 128L + 64L * _audibleTrackIds.Count);
    }

    public CanonicalMidiRenderEventPageProvider(
        CanonicalCompiledResult compiled,
        TempoSampleMap map,
        int sampleRate,
        IReadOnlyDictionary<MidoraId, int> sourceIndices,
        AudioEventBoundaryIndex boundaries,
        IReadOnlySet<MidoraId>? audibleTrackIds)
    {
        _compiled = compiled ?? throw new ArgumentNullException(nameof(compiled));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _sampleRate = sampleRate;
        _sourceIndices = sourceIndices ?? throw new ArgumentNullException(nameof(sourceIndices));
        _audibleTrackIds = audibleTrackIds;
        _boundaries = boundaries;
        _totalFrames = map.TickToSampleFrame(compiled.EndTick, compiled.StartTick, sampleRate);
        _modes = compiled.HasPagedPureMidiEvents
            ? compiled.ChannelModeSystemExclusiveEvents.ToArray().Select(ToRenderEvent)
                .OrderBy(value => value, RenderEventComparer.Instance).ToArray()
            : [];
    }

    public IEnumerable<ScheduledPortMidiMessage> Query(
        long startFrame,
        long endFrame,
        CancellationToken cancellationToken = default) =>
        QueryCore(startFrame, endFrame, demand: null, cancellationToken);

    public IEnumerable<ScheduledPortMidiMessage> Query(
        long startFrame,
        long endFrame,
        MidiRenderEventDemandSnapshot demand,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(demand);
        return QueryCore(startFrame, endFrame, demand, cancellationToken);
    }

    public IEnumerable<ScheduledPortMidiMessage> QueryTerminal(
        MidiRenderEventDemandSnapshot? demand = null, CancellationToken cancellationToken = default) =>
        QueryCore(_totalFrames, _totalFrames, demand, cancellationToken, terminal: true);

    private IEnumerable<ScheduledPortMidiMessage> QueryCore(
        long startFrame,
        long endFrame,
        MidiRenderEventDemandSnapshot? demand,
        CancellationToken cancellationToken,
        bool terminal = false,
        RollingReader? reader = null)
    {
        if (!terminal && (startFrame < 0 || endFrame <= startFrame))
            throw new ArgumentOutOfRangeException(nameof(startFrame));
        cancellationToken.ThrowIfCancellationRequested();
        if (_totalFrames == 0 || !terminal && startFrame >= _totalFrames) yield break;
        endFrame = Math.Min(endFrame, _totalFrames);
        long startTick = _map.LowerBoundTick(startFrame, _compiled.StartTick, _sampleRate, _compiled.EndTick);
        long endTick = terminal ? _compiled.EndTick :
            _map.LowerBoundTick(endFrame, _compiled.StartTick, _sampleRate, _compiled.EndTick);
        if (!terminal && startTick == endTick) yield break;

        IReadOnlySet<MidoraId>? demandedSourceIds = reader?.Selected;
        var controlsOnly = reader?.ControlsOnly;
        if (demandedSourceIds is null && demand is not null)
        {
            HashSet<MidoraId> selected = [];
            foreach ((MidoraId sourceId, int sourceIndex) in _sourceIndices)
            {
                if (terminal ? demand.MayDemandClosingSource(sourceIndex, startFrame, startFrame)
                    : demand.MayDemandSource(sourceIndex, startFrame, endFrame))
                {
                    selected.Add(sourceId);
                    if (!demand.IsNoteSourceEnabled(sourceIndex)) (controlsOnly ??= []).Add(sourceId);
                }
            }
            if (selected.Count == 0)
            {
                yield break;
            }
            demandedSourceIds = selected;
        }

        var pages = _compiled.QueryAudioEventPages(startTick, endTick, terminal,
            demandedSourceIds, cancellationToken, reader?.Endpoints, controlsOnly is { Count: > 0 } ? controlsOnly : null);
        foreach (CanonicalMidiRenderEvent value in Merge(Enumerate(pages), _modes,
            FirstModeAt(startTick), FirstModeAt(endTick)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value.ChannelModeSystemExclusive is null
                && MidiRenderPlanAdapter.IsIgnoredByNoFx(value.Message))
                continue;
            if (_audibleTrackIds is not null
                && value.TrackId != default
                && !_audibleTrackIds.Contains(value.TrackId))
            {
                continue;
            }
            long frame = _map.TickToSampleFrame(
                value.Tick,
                _compiled.StartTick,
                _sampleRate);
            if (frame < startFrame || (terminal ? frame != endFrame : frame >= endFrame)) continue;
            int sourceIndex = _sourceIndices.GetValueOrDefault(value.MonitoringSourceId, -1);
            if (demand is not null && !demand.AcceptsMessage(sourceIndex, value.Message)) continue;
            int ordinal = _boundaries.GetEndingOrdinal(value, frame, out var closing);
            if (demand is not null && !(closing is not null
                    ? demand.IsClosingEventDemanded(sourceIndex, closing)
                    : sourceIndex == -1 || demand.IsSourceDemanded(sourceIndex, frame)))
                continue;
            ScheduledMidiMessage scheduled = value.ChannelModeSystemExclusive is { } systemExclusive
                ? ScheduledMidiMessage.CreateChannelModeSystemExclusive(
                    frame,
                    value.Message.ChannelNumber,
                    systemExclusive,
                    sourceIndex)
                : new(frame, value.Message, sourceIndex);
            yield return new(value.ZeroBasedPort, scheduled with { EndingFragmentOrdinal = ordinal })
                { IsTerminal = terminal };
        }
    }

    private static CanonicalMidiRenderEvent ToRenderEvent(
        CanonicalMidiChannelModeSystemExclusiveEvent value) => new(
        value.Tick,
        value.ZeroBasedPort,
        MidiMessage.ProgramChange(value.ZeroBasedChannel, 0),
        value.Source.TrackId,
        value.Source.TrackId,
        value.Role,
        value.StableOrder,
        value.SmfTrackOrder,
        value.SmfEventOrder,
        value.Source.DirectMidiObjectId,
        value.Value with { TargetChannel = value.ZeroBasedChannel });

    private static IEnumerable<CanonicalMidiRenderEvent> Enumerate(
        IEnumerable<CanonicalMidiRenderEventPage> pages)
    {
        foreach (CanonicalMidiRenderEventPage page in pages)
            foreach (CanonicalMidiRenderEvent value in page.Items)
                yield return value;
    }

    private int FirstModeAt(long tick)
    {
        int lo = 0, hi = _modes.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_modes[mid].Tick < tick) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static IEnumerable<CanonicalMidiRenderEvent> Merge(
        IEnumerable<CanonicalMidiRenderEvent> direct,
        CanonicalMidiRenderEvent[] channelMode, int specialIndex, int specialEnd)
    {
        using IEnumerator<CanonicalMidiRenderEvent> enumerator = direct.GetEnumerator();
        bool hasDirect = enumerator.MoveNext();
        while (hasDirect || specialIndex < specialEnd)
        {
            if (!hasDirect)
            {
                yield return channelMode[specialIndex++];
                continue;
            }
            if (specialIndex >= specialEnd
                || RenderEventComparer.Instance.Compare(
                    enumerator.Current,
                    channelMode[specialIndex]) <= 0)
            {
                yield return enumerator.Current;
                hasDirect = enumerator.MoveNext();
            }
            else
            {
                yield return channelMode[specialIndex++];
            }
        }
    }

    internal sealed class RenderEventComparer : IComparer<CanonicalMidiRenderEvent>
    {
        public static RenderEventComparer Instance { get; } = new();

        public int Compare(CanonicalMidiRenderEvent x, CanonicalMidiRenderEvent y)
        {
            int value = x.Tick.CompareTo(y.Tick);
            if (value != 0) return value;
            value = CanonicalMidiOrdering.CompareMessages(x.Role, x.Message, y.Role, y.Message, x.StableOrder, y.StableOrder);
            if (value != 0) return value;
            value = x.ZeroBasedPort.CompareTo(y.ZeroBasedPort);
            if (value != 0) return value;
            value = x.Message.ChannelNumber.CompareTo(y.Message.ChannelNumber);
            if (value != 0) return value;
            value = x.SmfTrackOrder.CompareTo(y.SmfTrackOrder);
            if (value != 0) return value;
            if (x.Role == CanonicalEventRole.DirectMidi
                && y.Role == CanonicalEventRole.DirectMidi)
            {
                value = x.SmfEventOrder.CompareTo(y.SmfEventOrder);
                if (value != 0) return value;
            }
            value = x.StableOrder.CompareTo(y.StableOrder);
            if (value != 0) return value;
            value = x.TrackId.CompareTo(y.TrackId);
            if (value != 0) return value;
            value = x.StableObjectId.CompareTo(y.StableObjectId);
            if (value != 0) return value;
            bool xHas = x.ChannelModeSystemExclusive.HasValue;
            bool yHas = y.ChannelModeSystemExclusive.HasValue;
            if (xHas != yHas) return xHas ? 1 : -1;
            if (!xHas) return x.Message.PackedValue.CompareTo(y.Message.PackedValue);
            MidiChannelModeSystemExclusive xMode = x.ChannelModeSystemExclusive!.Value;
            MidiChannelModeSystemExclusive yMode = y.ChannelModeSystemExclusive!.Value;
            value = xMode.Kind.CompareTo(yMode.Kind);
            if (value != 0) return value;
            value = xMode.DeviceId.CompareTo(yMode.DeviceId);
            if (value != 0) return value;
            return xMode.ModeValue.CompareTo(yMode.ModeValue);
        }
    }
}
