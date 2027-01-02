using System.Collections;
using Midora.Domain;
using Kind = Midora.Application.ConductorClipboardEventKind;
using Code = Midora.Application.MusicClipboard.MusicEventCode;

namespace Midora.Application.MusicClipboard;

// Scalars and continuation cells have separate sequential cursors. No offsets
// or sizes from an untrusted message are used to allocate payload arrays.
internal sealed class MusicEventStaging : MusicStaging, IReadOnlyCollection<ConductorEventClipboardSnapshot>
{
    private readonly BoundedEditRecordStore<MusicEvent> _events;
    private readonly MusicCells _data;
    internal MusicObjectDescriptor Descriptor { get; }

    internal MusicEventStaging(BoundedEditResources resources, MusicObjectDescriptor descriptor)
    {
        Descriptor = descriptor;
        _events = new(resources);
        try { _data = new(resources); }
        catch { _events.Dispose(); throw; }
    }

    public int Count => _events.Count;
    internal string ParameterName { get; private set; } = "";
    internal LogicalParameterType ParameterType { get; private set; }
    internal double? Minimum { get; private set; }
    internal double? Maximum { get; private set; }
    internal byte[]? EnumDigest { get; private set; }
    internal MusicSeriesDomain[] Series { get; private set; } = [];
    private IDisposable? _directoryBudget;
    internal void SetSeries(MusicSeriesDomain[] domains)
    {
        Series = domains;
        // Non-interactive, exact-target readers retain the old one-lane checks.
        if (domains.Length == 1)
        {
            SetParameter(domains[0].Name, domains[0].Type);
            EnumDigest = domains[0].EnumDigest;
        }
    }
    internal void OwnDirectory(IDisposable? budget) => _directoryBudget = budget;
    internal IEnumerable<MusicEvent> OriginalPoints(CancellationToken token) => _events.ReadValues(token);
    internal void SetParameter(string name, LogicalParameterType type) => (ParameterName, ParameterType) = (name, type);
    internal void SetEnumDigest(ReadOnlySpan<byte> digest) => EnumDigest = digest.ToArray();

    internal override void Begin(MusicLayout layout)
    {
        if (layout.Objects != Descriptor) throw new InvalidDataException("The clipboard selection changed.");
    }

    internal MusicProjection? ReducedMidi => Timing?.Scale.Reduces == true && Descriptor.Family is
        ProjectObjectClipboardKind.DirectMidiEvents or ProjectObjectClipboardKind.OpaqueMidiEvents ? Timing : null;
    private long _previous = -1;
    internal int Coalesced { get; private set; }

    internal void Append(MusicEvent e, CancellationToken token)
    {
        if (Timing != null && !ProjectPoints && ReducedMidi == null)
        {
            e = e with { Tick = Timing.Point(e.Tick) };
            if (e.Tick == _previous && e.Code is Code.Step or Code.Change) Coalesced++;
            _previous = e.Tick;
        }
        _events.Add(e, token);
        if (e.Code == Code.Step)
        {
            Minimum = Math.Min(Minimum ?? e.Value, e.Value);
            Maximum = Math.Max(Maximum ?? e.Value, e.Value);
        }
    }
    internal void Data(MusicCell cell, CancellationToken token) => _data.Add(cell, token);

    internal override void Seal(CancellationToken cancel)
    {
        _events.Seal();
        _data.Seal(cancel);
    }
    public override void Dispose()
    {
        Series = [];
        _directoryBudget?.Dispose();
        _directoryBudget = null;
        _events.Dispose();
        _data.Dispose();
    }

    internal void CheckEnumPoints(MusicParameters.Contract contract, CancellationToken token)
    {
        foreach (var e in _events.ReadValues(token))
            if (!contract.Accepts(e.Value)) throw new InvalidDataException("Undefined enum value in shared parameter data.");
    }

    internal IReadOnlyList<CurvePointClipboardSnapshot> Points =>
        new ProjectedClipboardList<MusicEvent, CurvePointClipboardSnapshot>(_events,
            static e => new(e.Tick, e.Value, CurveInterpolation.Step));
    internal IReadOnlyList<DirectMidiEventClipboardSnapshot> Channels =>
        new ProjectedClipboardList<MusicEvent, DirectMidiEventClipboardSnapshot>(_events,
            static e => new(e.Tick, e.ChannelKind, e.A, e.B, e.Order));

    internal IEnumerable<InstrumentChangeValue> Changes(long tick, CancellationToken token)
    {
        int index = 0;
        foreach (var value in _events.ReadValues(token))
            yield return new(new(++index), checked(tick + value.Tick), value.A, value.B, value.Auxiliary,
                Timing?.Scale.Reduces == true ? index : value.Order);
    }

    internal IProjectEditCommand PasteOpaque(MidoraId owner, long tick, CancellationToken token)
    {
        return ProjectDomainEditCommands.PasteOpaqueBlocks(owner, Read, ReducedMidi == null ? null :
            _events.ReadValues(token).Select(static e => new DirectMidiPlacement.Origin(e.Tick)));
        IEnumerable<DirectMidiChannelEventValue> Read(long firstId, BoundedOpaqueMidiSource.PayloadWriter writer)
        {
            using var data = _data.Read(token).GetEnumerator();
            int left = 0;
            foreach (var e in _events.ReadValues(token))
            {
                left = e.A;
                int payload = writer.AddBlocks(e.A, NextBlock);
                yield return new(new(checked(firstId++)), checked(tick + (ReducedMidi?.Point(e.Tick) ?? e.Tick)), (DirectMidiChannelEventKind)e.OpaqueKind,
                    e.Auxiliary, payload, e.Order);
            }
            if (data.MoveNext()) throw new InvalidDataException("Extra MIDI payload data.");

            BoundedOpaqueMidiSource.PayloadBlock NextBlock()
            {
                BoundedOpaqueMidiSource.PayloadBlock block = default;
                Copy(data, block[..Math.Min(64, left)]);
                left -= 64;
                return block;
            }
        }
    }

    private static void Copy(IEnumerator<MusicCell> data, Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            if (!data.MoveNext()) throw new InvalidDataException("Incomplete clipboard data.");
            var cell = data.Current;
            int count = Math.Min(destination.Length, MusicCell.Width);
            cell[..count].CopyTo(destination);
            destination = destination[count..];
        }
    }

    public IEnumerator<ConductorEventClipboardSnapshot> GetEnumerator()
    {
        var token = BulkEditPreparationContext.Current?.Token ?? default;
        using var data = _data.Read(token).GetEnumerator();
        byte[] text = new byte[ProjectTextRules.ShortTextMaximumScalars * 4];
        foreach (var item in _events.ReadValues(token))
        {
            switch (item.Code)
            {
                case Code.Tempo: yield return new(Kind.Tempo, item.Tick, item.Tempo, 0, 0, false, null); break;
                case Code.Time: yield return new(Kind.TimeSignature, item.Tick, 0, item.A, item.B, false, null); break;
                case Code.Key: yield return new(Kind.KeySignature, item.Tick, 0, item.A, 0, item.B != 0, null); break;
                case Code.Marker:
                    Copy(data, text.AsSpan(0, item.A));
                    yield return new(Kind.Marker, item.Tick, 0, 0, 0, false, MusicCodec.Text(text.AsSpan(0, item.A)));
                    break;
                default: throw new InvalidDataException("Unexpected Conductor event.");
            }
        }
        if (data.MoveNext()) throw new InvalidDataException("Extra Conductor data.");
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
