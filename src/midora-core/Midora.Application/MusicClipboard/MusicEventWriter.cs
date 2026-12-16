using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Code = Midora.Application.MusicClipboard.MusicEventCode;

namespace Midora.Application.MusicClipboard;

internal sealed class MusicEventWriter(ProjectDocumentSession document, long revision, BulkEditPreparationContext scope)
{
    private MusicCells _cells = null!;
    private long _anchor = -1, _last;
    private int _key;
    private CancellationToken Token => scope.Token;

    internal FrozenObjects Build(MusicType type, int expected, Action write, long source = 0)
    {
        _cells = new(scope.Resources);
        try
        {
            write();
            Token.ThrowIfCancellationRequested();
            if (_key != expected || !document.IsMusicRevision(revision))
                throw new InvalidOperationException("The selection changed or contains objects outside its source.");
            _cells.Seal(Token);
            var info = new MusicObjectDescriptor(document.MusicSessionId, revision, document.Project.TicksPerQuarterNote,
                Math.Max(0, _anchor), _last, _key, _cells.Count, type, source);
            MusicCodec.Size(info.Layout);
            return new(info, _cells);
        }
        catch { _cells.Dispose(); throw; }
    }

    internal void Append(MusicEvent value, string? name = null)
    {
        if (_anchor < 0) _anchor = value.Tick;
        if (value.Tick < 0 || value.Tick - _anchor < _last) throw new InvalidDataException("Invalid source order.");
        _last = value.Tick - _anchor;
        var relative = value with { Tick = _last };
        if (name == null) _cells.Add(MusicCodec.EventCell(++_key, relative), Token);
        else MusicCodec.AppendText(_cells, ++_key, relative, name, Token);
    }

    private readonly record struct Address(long Tick, int Kind, int Index);

    private BoundedEditRecordStore<Address> Order(IEnumerable<Address> values) =>
        BoundedEditSort.Sort(values, Comparer<Address>.Create(static (a, b) =>
        {
            int tick = a.Tick.CompareTo(b.Tick);
            return tick != 0 ? tick : a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Index.CompareTo(b.Index);
        }), scope.Resources, Token, scope.ProgressInRange(0, .5));

    internal FrozenObjects Conductor(IReadOnlySet<MidoraId> ids, bool cut)
    {
        var track = document.Project.Conductor.CloneFrozen();
        var tempos = track.Tempos.CreateQuerySnapshot();
        var times = track.TimeSignatures.CreateQuerySnapshot();
        var keys = track.KeySignatures.CreateQuerySnapshot();
        var markers = track.Markers.CreateQuerySnapshot();
        var absolute = Selected(tempos, Code.Tempo, static x => (x.Id, x.Tick))
            .Concat(Selected(times, Code.Time, static x => (x.Id, x.Tick)))
            .Concat(Selected(keys, Code.Key, static x => (x.Id, x.Tick)));
        if (!absolute.Any()) return FrozenMarkers.Capture(document, ids, Token, scope.ProgressInRange(0, 1));
        using var order = Order(absolute.Concat(Selected(markers, Code.Marker, static x => (x.Id, x.Tick))));
        if (order.Count != ids.Count)
            throw new InvalidOperationException("Every selected object must be an ordinary Conductor event. Project End cannot be copied.");
        return Build(MusicType.Conductor, ids.Count, () =>
        {
            foreach (var row in order.ReadValues(Token))
            {
                Code kind = (Code)row.Kind;
                if (cut && row.Tick == 0 && kind is Code.Tempo or Code.Time)
                    throw new InvalidOperationException("The initial Tempo and Time Signature cannot be cut.");
                switch (kind)
                {
                    case Code.Tempo:
                        Append(MusicCodec.Bpm(row.Tick, tempos[row.Index].BeatsPerMinute));
                        break;
                    case Code.Time:
                        var time = times[row.Index];
                        Append(new(row.Tick, kind, time.Numerator, time.Denominator));
                        break;
                    case Code.Key:
                        var key = keys[row.Index];
                        Append(new(row.Tick, kind, key.SharpsFlats, key.IsMinor ? 1 : 0));
                        break;
                    case Code.Marker:
                        Append(new(row.Tick, kind), markers[row.Index].Name);
                        break;
                }
                if ((_key & 255) == 0) scope.Checkpoint(_key, ids.Count, TimelineEditPreparationPhase.BuildingResult, .5, .5);
            }
        });

        IEnumerable<Address> Selected<T>(ConductorQuerySnapshot<T> values, Code kind,
            Func<T, (MidoraId Id, long Tick)> read) where T : class
        {
            if (ids.Count < values.Count / 32)
            {
                foreach (var id in ids)
                {
                    Token.ThrowIfCancellationRequested();
                    if (values.TryFindOrdinalById(id, out int i)) yield return new(read(values[i]).Tick, (int)kind, i);
                }
                yield break;
            }
            for (int i = 0; i < values.Count; i++)
            {
                if ((i & 255) == 0) Token.ThrowIfCancellationRequested();
                var item = read(values[i]);
                if (ids.Contains(item.Id)) yield return new(item.Tick, (int)kind, i);
            }
        }
    }

    internal FrozenObjects Opaque(MidiSegment segment, IReadOnlySet<MidoraId> ids)
    {
        var source = segment.OpaqueEvents.CreateObjectSource();
        using var order = Order(Addresses());
        return Build(MusicType.Opaque, ids.Count, () =>
        {
            foreach (var address in order.ReadValues(Token))
            {
                var e = source.GetByOrdinal(address.Index);
                using var borrow = scope.Resources.BorrowPayload(e.Payload);
                if (!ids.Contains(e.Id) || e.Tick != address.Tick || e.Payload.Length > 0x0FFF_FFFF || e.Order < 0)
                    throw new InvalidDataException("Invalid imported MIDI event.");
                Code code = e.Kind switch
                {
                    OpaqueMidiEventKind.Meta => Code.Meta,
                    OpaqueMidiEventKind.SystemExclusive => Code.SysEx,
                    OpaqueMidiEventKind.SystemExclusiveContinuation => Code.Continuation,
                    _ => throw new InvalidDataException("Unknown imported MIDI event.")
                };
                Append(new(e.Tick, code, e.Payload.Length, Order: e.Order, Auxiliary: e.MetaType));
                MusicCodec.AppendBytes(_cells, e.Payload.Span, Token);
                if ((_key & 255) == 0) scope.Checkpoint(_key, ids.Count, TimelineEditPreparationPhase.BuildingResult, .5, .5);
            }
        });

        IEnumerable<Address> Addresses()
        {
            if (ids.Count < source.Count / 32)
            {
                foreach (var id in ids)
                {
                    Token.ThrowIfCancellationRequested();
                    if (source.TryFindOrdinalById(id, out int i))
                        yield return new(source.GetByOrdinal(i).Tick, 0, i);
                }
                yield break;
            }
            for (int i = 0; i < source.Count; i++)
            {
                Token.ThrowIfCancellationRequested();
                var value = source.GetByOrdinal(i);
                if (ids.Contains(value.Id)) yield return new(value.Tick, 0, i);
            }
        }
    }

    internal FrozenObjects Changes(MusicEndpoint source, IReadOnlySet<MidoraId> ids)
    {
        var owner = source.GroupOwner;
        int members = owner.IsDirectMidi ? 3 : 2;
        var context = InstrumentChangeSelectionQuery.Capture(document.Project, owner);
        using var values = BoundedEditSort.Sort(Selected(), Comparer<InstrumentChangeValue>.Create(static (a, b) =>
        {
            int byTick = a.Tick.CompareTo(b.Tick);
            return byTick != 0 ? byTick : a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Id.CompareTo(b.Id);
        }), scope.Resources, Token, scope.ProgressInRange(0, .7));
        if (values.Count == 0 || values.Count * (long)members != ids.Count)
            throw new InvalidOperationException("Select complete Instrument Changes separately from individual events.");
        return Build(MusicType.Instrument, values.Count, () =>
        {
            foreach (var v in values.ReadValues(Token))
                Append(new(v.Tick, Code.Change, v.BankMsb, v.BankLsb, v.Order, v.Program));
        });

        IEnumerable<InstrumentChangeValue> Selected()
        {
            foreach (var group in InstrumentChangeSelectionQuery.EnumerateGroups(context.Groups, ids, Token))
                yield return ReadGroup(context, group, owner.IsDirectMidi);
        }
    }

    private static InstrumentChangeValue ReadGroup(
        (InstrumentChangeSet Groups, Func<InstrumentChange, InstrumentChangeValue?> Read) context,
        InstrumentChange group, bool direct)
    {
        InstrumentChangeCopies.ValidateMembership(context.Groups, group, direct);
        return context.Read(group) ?? throw new InvalidOperationException("Incomplete Instrument Change.");
    }

    internal FrozenObjects Parameter(MusicEndpoint source, Segment segment, IReadOnlySet<MidoraId> ids)
    {
        var instrument = MusicParameters.Definition(document.Project, segment.Id);
        var lane = segment.ParameterLanes.Single(x => x.Id == source.ParameterLane);
        var parameter = instrument.LogicalParameters.SingleOrDefault(x => x.Id == lane.ParameterId)
            ?? throw new InvalidOperationException("Rebind the broken Logical Parameter Lane before copying.");
        using var budget = scope.Resources.ReserveWorking(parameter.EnumItems.Count * 128L);
        var contract = MusicParameters.Describe(parameter, Token);
        bool whole = source.Family == Kind.LogicalParameterLane;
        if (whole && (ids.Count != 1 || !ids.Contains(lane.Id)))
            throw new InvalidOperationException("Select the source parameter lane.");
        var points = lane.Points.CreateQuerySnapshot();
        // The generic sparse reader installs a persistent ordinal index. Do not
        // build one for a whole lane, a small source, or a dense selection.
        bool scan = whole || points.Count <= 4096 || ids.Count * 8L >= points.Count;
        using var order = BoundedEditSort.Sort(scan ? Scan() :
            ProjectTimelineReadPreparation.ReadSelectedValues(document.Project, points, ids, Token, scope.ProgressInRange(0, .4)),
            Comparer<CurvePointSnapshotValue>.Create(static (a, b) =>
            {
                int c = a.Tick.CompareTo(b.Tick);
                return c != 0 ? c : a.Id.CompareTo(b.Id);
            }), scope.Resources, Token, scope.ProgressInRange(.4, .3));
        return Build(whole ? MusicType.ParameterLane : MusicType.ParameterPoints,
            whole ? checked(points.Count + 1) : ids.Count, () =>
            {
                Code code = parameter.Type switch
                {
                    LogicalParameterType.Integer => Code.Integer, LogicalParameterType.Double => Code.Double,
                    LogicalParameterType.Enum => Code.Enum, _ => throw new InvalidDataException()
                };
                MusicCodec.AppendText(_cells, _key = whole ? 1 : 0, new(0, code), parameter.Name, Token);
                if (contract.EnumDigest != null) MusicCodec.AppendBytes(_cells, contract.EnumDigest, Token);
                foreach (var point in order.ReadValues(Token))
                {
                    if (point.Interpolation != CurveInterpolation.Step || !contract.Accepts(point.Value))
                        throw new InvalidOperationException("Only valid discrete Step points can be shared.");
                    Append(new(point.Tick, Code.Step, Order: BitConverter.DoubleToInt64Bits(point.Value)));
                }
            }, parameter.Id.Value);

        IEnumerable<CurvePointSnapshotValue> Scan()
        {
            for (int i = 0; i < points.Count; i++)
            {
                Token.ThrowIfCancellationRequested();
                var point = points.GetByOrdinal(i);
                if (whole || ids.Contains(point.Id)) yield return point;
                if ((i & 255) == 0) scope.Checkpoint(i, points.Count, TimelineEditPreparationPhase.ReadingSelection, 0, .4);
            }
        }
    }
}
