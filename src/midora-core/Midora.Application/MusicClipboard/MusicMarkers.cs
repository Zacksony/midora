using System.Collections;
using System.Runtime.CompilerServices;
using Midora.Domain;

namespace Midora.Application.MusicClipboard;

internal readonly record struct MusicObjectDescriptor(Guid Session, long Revision, int Tpqn,
    long Anchor, long LastOffset, int Count, int Cells, MusicType Type = MusicType.Marker, long Source = 0,
    int Items = 0, int Omitted = 0, int Missing = 0)
{
    internal MusicLayout Layout => new(Session, Tpqn, Anchor, Anchor, checked(Anchor + LastOffset),
        0, Objects: this);
    internal int RootCount => Type == MusicType.ParameterLane ? 1 : Count;
    internal int DirectoryCount => RootCount < Count ? 2 : 1;
    internal MusicRun Roots => new(1, RootCount, Type, 0, MusicRole.Root);
    internal MusicRun Run(int index) => index == 0 ? Roots :
        new(2, Count - 1, MusicType.ParameterPoints, 1, MusicRole.Owned);
    internal static bool IsStandalone(MusicType type) => type is >= MusicType.Marker and <= MusicType.ParameterSeries
        || IsStructureType(type);
    internal static bool IsStructureType(MusicType type) => type is >= MusicType.EventInstrument and <= MusicType.EnvelopePreset
        or >= MusicType.Segments and <= MusicType.MixedTracks;
    internal bool IsArrangement => Type is >= MusicType.Segments and <= MusicType.MixedTracks;
    internal bool IsStructure => IsStructureType(Type);
    internal ProjectObjectClipboardKind Family => Type switch
    {
        MusicType.Segments or MusicType.SegmentsWithLanes => ProjectObjectClipboardKind.Segments,
        MusicType.MidiSegments => ProjectObjectClipboardKind.MidiSegments,
        MusicType.ArrangementSegments or MusicType.ArrangementSegmentsWithLanes => ProjectObjectClipboardKind.ArrangementSegments,
        MusicType.LogicalTrack => ProjectObjectClipboardKind.LogicalTrack,
        MusicType.MixedTracks => ProjectObjectClipboardKind.MixedTracks,
        MusicType.PureMidiTrack => ProjectObjectClipboardKind.PureMidiTrack,
        MusicType.Marker or MusicType.Conductor => ProjectObjectClipboardKind.ConductorEvents,
        MusicType.Opaque => ProjectObjectClipboardKind.OpaqueMidiEvents,
        MusicType.Instrument => ProjectObjectClipboardKind.InstrumentChanges,
        MusicType.RawChannel => ProjectObjectClipboardKind.DirectMidiEvents,
        MusicType.ParameterPoints or MusicType.ParameterSeries => ProjectObjectClipboardKind.LogicalParameterLaneContent,
        MusicType.ParameterLane => ProjectObjectClipboardKind.LogicalParameterLane,
        MusicType.EventInstrument => ProjectObjectClipboardKind.EventInstrument,
        MusicType.SubVoice => ProjectObjectClipboardKind.SubVoice,
        MusicType.LogicalParameterDefinition => ProjectObjectClipboardKind.LogicalParameterDefinition,
        MusicType.LogicalParameterMapping => ProjectObjectClipboardKind.LogicalParameterMapping,
        MusicType.MappingChain => ProjectObjectClipboardKind.MappingChain,
        MusicType.MappingStep => ProjectObjectClipboardKind.MappingStep,
        MusicType.MappingFunction => ProjectObjectClipboardKind.MappingFunction,
        MusicType.ValueCurveContent => ProjectObjectClipboardKind.ValueCurveContent,
        MusicType.EnvelopePreset => ProjectObjectClipboardKind.EnvelopePreset,
        _ => throw new InvalidDataException("Unknown shared object type.")
    };

    internal bool IsParameter => Type is MusicType.ParameterPoints or MusicType.ParameterLane;

    internal void Validate()
    {
        MusicLimits.Records(Count, Count);
        if (Session == Guid.Empty || Revision < 0 || Tpqn is < MidoraProject.MinimumTicksPerQuarterNote
            or > MidoraProject.MaximumTicksPerQuarterNote || Anchor < 0 || LastOffset < 0
            || LastOffset > long.MaxValue - Anchor || Count == 0 || Count == 1 && LastOffset != 0 && !IsArrangement && Type != MusicType.ValueCurveContent
            || !IsStandalone(Type) || (IsParameter || IsStructure || Type == MusicType.ParameterSeries ? Source <= 0 : Source != 0)
            || (IsStructure ? Count != 1 || Items is <= 0 or > 100_000_000 || Missing < 0 || Missing > Items
                || Omitted is < 0 or > 100_000_000 || Omitted != 0 && Type != MusicType.SubVoice
                || !IsArrangement && Type != MusicType.ValueCurveContent && Anchor != 0
                : Missing != 0 || Omitted != 0 || (Type == MusicType.ParameterSeries
                    ? Items is <= 0 or > 65536 || Items > Count || Cells < Count + 3L * Items ||
                      Cells > Count + 36L * Items || Anchor + LastOffset == long.MaxValue
                    : Items != 0))
            || Cells < Count || Cells > MusicLimits.Snapshot / MusicCell.Width
            || Type is MusicType.Marker or MusicType.Conductor && Cells > 33L * Count
            || Type is MusicType.RawChannel or MusicType.Instrument && Cells != Count
            || Type is MusicType.Instrument && Anchor + LastOffset == long.MaxValue
            || IsParameter && Cells > Count + 34L
            || Type == MusicType.ParameterLane && Count <= 2 && LastOffset != 0)
            throw new InvalidDataException("Invalid object clipboard summary.");
    }
}

[InlineArray(32)]
internal struct MusicCell
{
    internal const int Width = 32;
    private byte _first;
}

// Group cells so the record budget counts neither individual characters nor
// continuation fragments as additional musical objects.
internal sealed class MusicCells(BoundedEditResources resources) : IDisposable
{
    [InlineArray(8)]
    private struct Block { private MusicCell _first; }
    private readonly BoundedEditRecordStore<Block> _blocks = new(resources);
    private Block _pending;
    internal int Count { get; private set; }
    internal bool IsDisposed => _blocks.IsDisposed;

    internal void Add(MusicCell value, CancellationToken cancel)
    {
        if (Count >= MusicLimits.Snapshot / MusicCell.Width)
            throw new InvalidDataException("Music clipboard byte budget exceeded.");
        _pending[Count++ % 8] = value;
        if (Count % 8 == 0) _blocks.Add(_pending, cancel);
    }

    internal void Seal(CancellationToken cancel)
    {
        if (Count % 8 != 0) _blocks.Add(_pending, cancel);
        _blocks.Seal();
    }

    internal IEnumerable<MusicCell> Read(CancellationToken cancel)
    {
        int left = Count;
        foreach (var block in _blocks.ReadValues(cancel))
        {
            int take = Math.Min(left, 8);
            for (int i = 0; i < take; i++) yield return block[i];
            left -= take;
        }
    }

    public void Dispose() => _blocks.Dispose();
}

internal class FrozenObjects(MusicObjectDescriptor descriptor, MusicCells cells)
    : FrozenMusicPayload(descriptor.Layout)
{
    internal override bool IsCurrent(ProjectDocumentSession document) =>
        document.MusicSessionId == descriptor.Session && document.IsMusicRevision(descriptor.Revision)
        && !cells.IsDisposed;
    internal IEnumerable<MusicCell> Cells(CancellationToken cancel) => cells.Read(cancel);
    public override void Dispose() => cells.Dispose();
}

internal sealed class FrozenMarkers(MusicObjectDescriptor descriptor, MusicCells cells) : FrozenObjects(descriptor, cells)
{
    internal static FrozenMarkers Capture(ProjectDocumentSession document, IReadOnlySet<MidoraId> ids,
        CancellationToken cancel, IProgress<TimelineEditPreparationProgress>? progress)
    {
        using var context = BulkEditPreparationContext.Enter(cancel, progress, project: document.Project);
        cancel = context.Token;
        cancel.ThrowIfCancellationRequested();
        long revision = document.PublicationRevision;
        MusicTimelinePolicy.Copy(document, MusicEndpoint.Markers, ids.Count).Require();
        var source = document.Project.Conductor.CloneFrozen().Markers.CreateQuerySnapshot();
        // A dense source is already in (tick, ID) order. Do not attach an
        // O(source) ID index to the project's persistent root just to copy it.
        bool scan = ids.Count >= source.Count / 32;
        using var order = scan ? null : BoundedEditSort.Sort(Ordinals(), Comparer<int>.Default, context.Resources,
            cancel, context.ProgressInRange(0, .45));
        var cells = new MusicCells(context.Resources);
        try
        {
            long anchor = -1, last = -1;
            int key = 0, rank = 0, previous = -1;
            foreach (int ordinal in order?.ReadValues(cancel) ?? SelectedInOrder())
            {
                if (ordinal <= previous) throw new InvalidDataException("Duplicate marker identity.");
                previous = ordinal;
                var marker = source.GetByOrdinal(ordinal);
                if (marker.Tick < 0 || marker.Tick < last) throw new InvalidDataException("Invalid marker order.");
                if (anchor < 0) anchor = marker.Tick;
                rank = marker.Tick == last ? rank + 1 : 0;
                MusicCodec.AppendMarker(cells, marker.Tick - anchor, ++key, rank, marker.Name, cancel);
                last = marker.Tick;
                if ((key & 255) == 0)
                    context.Checkpoint(key, ids.Count, TimelineEditPreparationPhase.BuildingResult, scan ? 0 : .45, scan ? 1 : .55);
            }
            if (key != ids.Count || !document.IsMusicRevision(revision))
                throw new InvalidOperationException("The document changed or the selection contains non-marker events. Project End cannot be copied.");
            cells.Seal(cancel);
            var summary = new MusicObjectDescriptor(document.MusicSessionId, revision,
                document.Project.TicksPerQuarterNote, anchor, last - anchor, key, cells.Count);
            MusicCodec.Size(summary.Layout);
            cancel.ThrowIfCancellationRequested();
            return new(summary, cells);
        }
        catch { cells.Dispose(); throw; }

        IEnumerable<int> SelectedInOrder()
        {
            for (int i = 0; i < source.Count; i++)
            {
                if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
                if (ids.Contains(source.GetByOrdinal(i).Id)) yield return i;
            }
        }

        IEnumerable<int> Ordinals()
        {
            foreach (var id in ids)
            {
                cancel.ThrowIfCancellationRequested();
                if (id == default || !source.TryFindOrdinalById(id, out int index))
                    throw new InvalidOperationException("Select ordinary markers only. Project End cannot be copied.");
                yield return index;
            }
        }
    }
}

internal sealed class MusicMarkerStaging(BoundedEditResources resources, MusicObjectDescriptor expected)
    : MusicStaging, IReadOnlyCollection<ConductorEventClipboardSnapshot>
{
    private readonly MusicCells _cells = new(resources);
    private MusicGraph _graph;
    public int Count => expected.Count;

    internal override void Begin(MusicLayout layout)
    {
        if (layout.Objects != expected) throw new InvalidDataException("Unexpected music clipboard descriptor.");
    }

    internal void Append(MusicCell value, CancellationToken cancel) => _cells.Add(value, cancel);
    internal override void Seal(CancellationToken cancel)
    {
        if (_cells.Count != expected.Cells) throw new InvalidDataException("Incomplete marker data.");
        _cells.Seal(cancel);
        _graph = MusicGraph.Validate([expected.Roots], [], resources, cancel);
    }

    internal MusicAllocation Plan(long first) => _graph.Plan(first);

    public IEnumerator<ConductorEventClipboardSnapshot> GetEnumerator()
    {
        var token = BulkEditPreparationContext.Current?.Token ?? default;
        using var cells = _cells.Read(token).GetEnumerator();
        var reader = new MusicCodec.MarkerReader(expected);
        while (cells.MoveNext())
        {
            if (reader.Accept(cells.Current, out var name))
                yield return new(ConductorClipboardEventKind.Marker, Timing?.Point(reader.Tick) ?? reader.Tick, 0, 0, 0, false, name);
        }
        reader.Complete();
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override void Dispose() => _cells.Dispose();
}
