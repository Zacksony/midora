using Midora.Domain;
using Midora.Common;
using System.Collections.Concurrent;

namespace Midora.Compiler;

internal interface ICanonicalAudioWindowSource
{
    IEnumerable<CanonicalMidiEvent> QueryRootRestores(CancellationToken cancellationToken);

    IEnumerable<CanonicalMidiRenderEventPage> QueryAudioWindow(
        long startTick, long endTick, bool includeStateAtStart, bool includeTerminal,
        IReadOnlySet<MidoraId>? demandedSources, CancellationToken cancellationToken,
        PureMidiContentPack.EndpointReader? reader, IReadOnlySet<MidoraId>? controlsOnly);
}

public sealed partial class CanonicalCompiledResult
{
    public T GetOrCreateConsumerMetadata<T>(Func<T> create) where T : class, IRetainedStorageSource =>
        _consumerCacheIdentity.GetOrCreate(create);

    public IEnumerable<CanonicalMidiRenderEventPage> QueryPureMidiRenderEventPages(
        long startTick, long endTick, bool includeStateAtStart = false,
        CancellationToken cancellationToken = default)
    {
        if (startTick < StartTick || endTick > EndTick || endTick < startTick)
            throw new ArgumentOutOfRangeException(nameof(startTick));
        return _pagedRenderSource?.QueryRenderPages(startTick, endTick, includeStateAtStart, cancellationToken) ?? [];
    }

    // Requesting even one Tick of notes to inspect a checkpoint may
    // materialize millions of unrelated records.
    public IEnumerable<CanonicalMidiEvent> EnumerateRangeRestores(CancellationToken cancellationToken = default)
    {
        var resident = EnumerateResidentAndLogicalEvents(StartTick, StartTick, true, cancellationToken)
            .Where(value => value.Role == CanonicalEventRole.RangeRestore);
        return _pagedRenderSource is ICanonicalAudioWindowSource source
            ? Merge(resident, source.QueryRootRestores(cancellationToken), Compare)
            : resident;
    }

    public IEnumerable<CanonicalMidiEvent> EnumerateResidentAndLogicalEvents(
        CancellationToken cancellationToken = default) =>
        EnumerateResidentAndLogicalEvents(StartTick, EndTick, true, cancellationToken);

    public IEnumerable<CanonicalMidiEvent> EnumerateResidentAndLogicalEvents(
        long startTick, long endTick, bool includeEnd,
        CancellationToken cancellationToken = default)
    {
        IEnumerable<CanonicalMidiEvent> memory = _events.Where(value => value.Tick >= startTick
            && (value.Tick < endTick || includeEnd && value.Tick == endTick));
        foreach (CanonicalMidiEvent value in Merge(memory,
            _logicalEventSource?.Enumerate(startTick, endTick, includeEnd, cancellationToken) ?? [], Compare))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return value;
        }
    }

    public IEnumerable<CanonicalMidiEvent> EnumerateLogicalEvents(
        long startTick, long endTick, bool includeEnd,
        CancellationToken cancellationToken = default) =>
        EnumerateResidentAndLogicalEvents(startTick, endTick, includeEnd, cancellationToken)
            .Where(value => value.Source.PureMidiTrackId == default && value.Source.MidiChannelRootId == default);

    public IEnumerable<CanonicalMidiEvent> EnumerateResidentAndLogicalUnitEvents(
        byte zeroBasedPort, byte zeroBasedChannel, CancellationToken cancellationToken = default) =>
        Merge(_events.Where(value => value.ZeroBasedPort == zeroBasedPort && value.ZeroBasedChannel == zeroBasedChannel),
            _logicalEventSource?.EnumerateUnit(zeroBasedPort, zeroBasedChannel, StartTick, EndTick,
                includeEnd: true, cancellationToken) ?? [], Compare);

    // Audio alone must distinguish an empty ordinary Tick window from the
    // explicit, potentially dense, endpoint. Existing MIDI/export queries keep
    // their inclusive end-of-task convention.
    public IEnumerable<CanonicalMidiRenderEventPage> QueryAudioEventPages(
        long startTick, long endTick, bool terminal, IReadOnlySet<MidoraId>? demandedSources,
        CancellationToken cancellationToken = default) =>
        QueryAudioEventPages(startTick, endTick, terminal, demandedSources, cancellationToken, null);

    internal IEnumerable<CanonicalMidiRenderEventPage> QueryAudioEventPages(
        long startTick, long endTick, bool terminal, IReadOnlySet<MidoraId>? demandedSources,
        CancellationToken cancellationToken, PureMidiContentPack.EndpointReader? reader,
        IReadOnlySet<MidoraId>? controlsOnly = null)
    {
        if (startTick < StartTick || endTick > EndTick || endTick < startTick
            || (terminal ? endTick != EndTick : startTick == endTick))
            throw new ArgumentOutOfRangeException(nameof(startTick));
        // The native Pure MIDI source already produces sorted, bounded pages.
        // Both ordinary and terminal requests can use the very same page if
        // there is no second (logical) cursor to merge.
        if (_logicalEventSource is null && _pagedRenderSource is ICanonicalAudioWindowSource window)
            return window.QueryAudioWindow(startTick, endTick, !terminal && startTick == StartTick,
                terminal, demandedSources, cancellationToken, reader, controlsOnly);
        return MergePagedRenderEvents(startTick, endTick, !terminal && startTick == StartTick,
            demandedSources, cancellationToken, terminal, reader, controlsOnly);
    }

    private IEnumerable<CanonicalMidiRenderEventPage> MergePagedRenderEvents(
        long startTick, long endTick, bool includeStateAtStart,
        IReadOnlySet<MidoraId>? demandedSources, CancellationToken cancellationToken, bool? audioTerminal = null,
        PureMidiContentPack.EndpointReader? reader = null, IReadOnlySet<MidoraId>? controlsOnly = null)
    {
        bool includeEnd = audioTerminal ?? endTick == EndTick;
        IEnumerable<CanonicalMidiRenderEventPage> pure = audioTerminal.HasValue && _pagedRenderSource is ICanonicalAudioWindowSource window
            ? window.QueryAudioWindow(startTick, endTick, includeStateAtStart, includeEnd, demandedSources, cancellationToken, reader, controlsOnly)
            : demandedSources is not null && _pagedRenderSource is ICanonicalDemandFilteredMidiRenderPageSource filtered
                ? filtered.QueryRenderPages(startTick, endTick, includeStateAtStart, demandedSources, cancellationToken)
                : _pagedRenderSource?.QueryRenderPages(startTick, endTick, includeStateAtStart, cancellationToken) ?? [];
        IEnumerable<CanonicalMidiEvent> records = _logicalEventSource is LogicalCanonicalEventSource indexed
            && demandedSources is not null
            ? indexed.EnumerateCandidatePages(startTick, endTick, includeEnd, demandedSources, cancellationToken)
            : _logicalEventSource?.Enumerate(startTick, endTick, includeEnd, cancellationToken) ?? [];
        IEnumerable<CanonicalMidiRenderEvent> logical = records
            .Where(value => demandedSources is null || audioTerminal.HasValue && value.Source.TrackId == default
                || demandedSources.Contains(value.Source.TrackId))
            .Select(value => new CanonicalMidiRenderEvent(value.Tick, value.ZeroBasedPort, value.Message,
                value.Source.TrackId, value.Source.TrackId, value.Role, value.StableOrder,
                value.SmfTrackOrder, value.SmfEventOrder, value.Source.DirectMidiObjectId));
        List<CanonicalMidiRenderEvent> page = CanonicalReadBuffer<CanonicalMidiRenderEvent>.Rent();
        try
        {
            foreach (CanonicalMidiRenderEvent value in Merge(logical, pure.SelectMany(p => p.Items), CompareRender))
            {
                cancellationToken.ThrowIfCancellationRequested();
                page.Add(value);
                if (page.Count != CanonicalMidiRenderEventPage.MaximumRecordCount) continue;
                yield return new(page.ToArray());
                page.Clear();
            }
            if (page.Count != 0) yield return new(page.ToArray());
        }
        finally
        {
            CanonicalReadBuffer<CanonicalMidiRenderEvent>.Return(page);
        }
    }

    private static int CompareRender(CanonicalMidiRenderEvent x, CanonicalMidiRenderEvent y)
    {
        int c = x.Tick.CompareTo(y.Tick); if (c != 0) return c;
        c = CanonicalMidiOrdering.CompareMessages(x.Role, x.Message, y.Role, y.Message, x.StableOrder, y.StableOrder); if (c != 0) return c;
        c = x.ZeroBasedPort.CompareTo(y.ZeroBasedPort); if (c != 0) return c;
        c = x.Message.ChannelNumber.CompareTo(y.Message.ChannelNumber); if (c != 0) return c;
        c = x.SmfTrackOrder.CompareTo(y.SmfTrackOrder); if (c != 0) return c;
        if (x.Role == CanonicalEventRole.DirectMidi && y.Role == CanonicalEventRole.DirectMidi)
        { c = x.SmfEventOrder.CompareTo(y.SmfEventOrder); if (c != 0) return c; }
        c = x.StableOrder.CompareTo(y.StableOrder); if (c != 0) return c;
        c = x.TrackId.CompareTo(y.TrackId); if (c != 0) return c;
        c = x.StableObjectId.CompareTo(y.StableObjectId); if (c != 0) return c;
        return x.Message.PackedValue.CompareTo(y.Message.PackedValue);
    }
}

internal sealed class CanonicalConsumerMetadataCache : IRetainedStorageSource
{
    private readonly ConcurrentDictionary<Type, Lazy<IRetainedStorageSource>> _values = new();

    public T GetOrCreate<T>(Func<T> create) where T : class, IRetainedStorageSource
    {
        Lazy<IRetainedStorageSource> value = _values.GetOrAdd(typeof(T),
            _ => new Lazy<IRetainedStorageSource>(() => create(), LazyThreadSafetyMode.ExecutionAndPublication));
        try { return (T)value.Value; }
        catch
        {
            _values.TryRemove(new KeyValuePair<Type, Lazy<IRetainedStorageSource>>(typeof(T), value));
            throw;
        }
    }

    public void CollectRetainedStorage(RetainedStorageCollector collector)
    {
        if (!collector.Add(this, 128 + _values.Count * 128L)) return;
        foreach (Lazy<IRetainedStorageSource> value in _values.Values)
            if (value.IsValueCreated) value.Value.CollectRetainedStorage(collector);
    }
}
