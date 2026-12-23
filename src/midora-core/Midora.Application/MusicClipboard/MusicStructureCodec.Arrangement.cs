using Midora.Domain;

namespace Midora.Application.MusicClipboard;

// Each bundle owns a typed track directory. Numeric identities below are
// generation-local references, never destination IDs in a foreign document.
internal sealed partial class MusicStructureCodec
{
    internal static FrozenObjects EncodeArrangement(MusicArrangement value, Guid session, long revision, int tpqn,
        BulkEditPreparationContext context)
    {
        var cells = new MusicCells(context.Resources);
        try
        {
            using var codec = new MusicStructureCodec(cells, value.Primary.Value, true, context.Token);
            var (last, missing) = value.Validate(context.Token);
            codec.Arrangement(value.Type, value.Primary, value.Anchor, value);
            if (codec._index != 0) cells.Add(codec._block, context.Token);
            cells.Seal(context.Token);
            var info = new MusicObjectDescriptor(session, revision, tpqn, value.Anchor, last, 1, cells.Count,
                value.Type, value.Primary.Value, codec._items, Missing: missing);
            info.Validate();
            MusicCodec.Size(info.Layout);
            return new(info, cells);
        }
        catch { cells.Dispose(); throw; }
    }

    internal static MusicArrangement DecodeArrangement(MusicObjectDescriptor info, MusicCells cells, CancellationToken token)
    {
        using var codec = new MusicStructureCodec(cells, info.Source, false, token);
        try
        {
            var value = codec.Arrangement(info.Type, new(info.Source), info.Anchor, null);
            Require(codec._items == info.Items && codec._remaining < MusicCell.Width
                && codec._block[codec._index..].IndexOfAnyExcept((byte)0) < 0 && !codec._input!.MoveNext());
            Require(value.Validate(token) == (info.LastOffset, info.Missing));
            return value;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Invalid Arrangement clipboard value.", ex);
        }
    }

    private MidoraId Id(MidoraId? id) => new(L(id?.Value ?? 0));
    private MidoraId? OptionalId(MidoraId? id) => Flag(id.HasValue) ? Id(id) : null;

    private void ArrangementHeader(MusicType type, MidoraId primary, long anchor)
    {
        _items = 1;
        Require(I(1) == 1 && I((int)type) == (int)type && Id(primary) == primary && L(anchor) == anchor);
    }

    private MusicLaneCopy ParameterContract(MusicLaneCopy? item)
    {
        var definition = Id(item?.Definition);
        var id = Id(item?.Parameter);
        return new MusicLaneCopy(definition, id, Flag(item?.Contract != null) ? ParameterValue(id, item?.Contract) : null);
    }

    private MusicArrangement Arrangement(MusicType type, MidoraId primary, long anchor, MusicArrangement? value)
    {
        ArrangementHeader(type, primary, anchor);
        bool whole = type is MusicType.LogicalTrack or MusicType.PureMidiTrack or MusicType.MixedTracks;
        var instruments = ArrayOf(value?.Instruments, item =>
        {
            var id = Id(item?.Id);
            _host = id.Value;
            var instrument = Structure(MusicType.EventInstrument, item?.Instrument);
            return new MusicInstrumentCopy(id, instrument);
        }, 2048);
        var roots = ArrayOf(value?.Roots, item =>
        {
            var route = item?.Route;
            return new MusicRootCopy(Id(item?.Id), new(Name(route?.Name), Code(route?.RoutingMode ?? default),
                Byte(route?.FixedZeroBasedPort ?? 0), Byte(route?.FixedZeroBasedChannel ?? 0), Code(route?.ChannelMode ?? default)));
        });
        var parameters = ArrayOf(value?.Parameters, ParameterContract);
        // Validate point domains during the existing stream pass on *both*
        // sides, before Cut can publish and without loading a second point set.
        // Only an explicitly missing source parameter has no domain.
        Dictionary<(MidoraId, MidoraId), MusicParameters.Contract?> domains = [];
        foreach (var item in instruments)
            foreach (var parameter in item.Instrument.Parameters)
                Register(item.Id, parameter.SourceId, parameter);
        foreach (var item in parameters) Register(item.Definition, item.Parameter, item.Contract);

        void Register(MidoraId owner, MidoraId id, LogicalParameterClipboardSnapshot? contract)
        {
            _token.ThrowIfCancellationRequested();
            Require(domains.TryAdd((owner, id), contract == null ? null : MusicParameters.Describe(contract, _token)));
        }

        var tracks = ArrayOf(value?.Tracks, t =>
        {
            var id = Id(t?.Id);
            int offset = I(t?.Offset ?? 0);
            bool direct = Flag(t?.Direct ?? false);
            var definition = direct ? null : OptionalId(t?.Definition);
            string name = whole ? Text(t?.Name) : "";
            MidoraColor? color = whole && Flag(t?.Color != null)
                ? new(Byte(t?.Color?.Red ?? 0), Byte(t?.Color?.Green ?? 0), Byte(t?.Color?.Blue ?? 0)) : null;
            string? last = whole && !direct ? NullableName(t?.LastBound) : null;
            var binding = whole ? OptionalId(t?.UsageOrRoot) : null;
            var segments = ArrayOf(t?.Segments, s => Segment(s, offset, direct, definition, domains), 2048);
            return new MusicTrackCopy(id, offset, direct, segments, name, color, last, binding, definition);
        }, 1024);
        return new(type, primary, anchor, tracks, instruments, roots, parameters);
    }

    private ArrangementSegmentClipboardSnapshot Segment(ArrangementSegmentClipboardSnapshot? source, int offset, bool direct,
        MidoraId? definition, Dictionary<(MidoraId, MidoraId), MusicParameters.Contract?> domains)
    {
        var id = Id(source?.SourceId);
        long start = L(source?.StartOffset ?? 0), length = L(source?.LengthTicks ?? 0), crop = L(source?.ContentOffsetTick ?? 0);
        ProjectDomainEditCommands.ValidateSegmentRange(start, length, crop);
        if (direct) return new(id, null, MidiContent(source?.Direct, offset, start, length, crop));

        var notes = Series(source?.Logical?.Notes, 18, n =>
        {
            var note = new LogicalNoteClipboardSnapshot(L(n.StartOffset), L(n.LengthTicks),
                Byte(checked((byte)n.Note)), Byte(checked((byte)n.Velocity)));
            ProjectDomainEditCommands.ValidateLogicalNote(note.StartOffset, note.LengthTicks, note.Note, note.Velocity);
            return note;
        });
        var lanes = ArrayOf(source?.Logical?.ParameterLanes, lane =>
        {
            var parameter = Id(lane?.ParameterId);
            Require(domains.TryGetValue((definition.GetValueOrDefault(), parameter), out var domain));
            var points = Series(lane?.Points, 16, p =>
            {
                long tick = L(p.Tick);
                Require(tick >= 0 && (!Writing || p.Interpolation == CurveInterpolation.Step));
                double value = D(p.Value);
                if (domain is { } contract && !contract.Accepts(value))
                    throw new InvalidDataException("A point is outside its source Logical Parameter's legal values.");
                return new CurvePointClipboardSnapshot(tick, value, CurveInterpolation.Step);
            });
            return new LogicalParameterLaneClipboardSnapshot(parameter, points);
        }, 1024);
        return new(id, new(offset, start, length, crop, notes, lanes), null);
    }
}
