using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using P = Midora.Domain.LogicalParameterType;
using Shape = Midora.Application.MusicClipboard.MusicShape;

namespace Midora.Application.MusicClipboard;

// This adapter is only for the explicitly visible Lane. It never changes the
// meaning of null Lane in the lower-level, exact-target clipboard API.
internal sealed class MusicPointPaste
{
    internal const string NeedLane = "First open Lanes and activate an existing, writable event or parameter lane. Velocity and Inst. cannot receive individual points.";
    private const string Compound = "A compound Bank or Pitch Bend Range cannot be replaced by one number. Copy to the same target or select one independent component.";
    internal static bool IsPointPayload(MusicCurrent current) =>
        current.Objects?.Type is MusicType.ParameterSeries or MusicType.ParameterPoints ||
        current.Timeline is { Family: Kind.DirectMidiEvents } or
            { Family: Kind.SubVoiceTimelineEvents, Lane.Shape: not Shape.TemplateNote };

    internal static MusicDecision Check(ProjectDocumentSession doc, MusicEndpoint target, MusicOwner owner,
        MusicCurrent current, MusicTimeScale scale, long tick)
    {
        if (!IsPointPayload(current)) return new(NeedLane);
        if (current.Objects?.Type == MusicType.ParameterPoints)
            return new("This older parameter selection has no source ranges. Copy the points again.");
        if (target.Family == Kind.LogicalParameterLaneContent)
        {
            if (owner.Logical == null || target.Lane != null || target.ParameterLane == default) return new(NeedLane);
        }
        else if (target.Family is not (Kind.DirectMidiEvents or Kind.SubVoiceTimelineEvents)
            || target.Lane is not { } lane || lane.Shape is Shape.TemplateNote or Shape.Multiple ||
            lane is { Shape: Shape.Bank, Number: 3 } || !lane.ValidFor(target.Family)) return new(NeedLane);
        int count = current.Objects?.Count ?? current.Timeline!.Value.Count;
        long last = current.Objects?.LastOffset ?? current.Timeline!.Value.Span - 1;
        var end = tick + scale.Map(last) + 1;
        if (tick < 0 || end > long.MaxValue) return new("The pasted points would exceed the tick range.");
        // Independent points have no hard template end. The bounded SubVoice
        // edit extends the host from the actual survivors, not this upper bound.
        if (doc.Project.NextStableId <= 0 || doc.Project.NextStableId > long.MaxValue - count)
            return new("Not enough destination IDs.");
        return default;
    }

    private readonly MusicEndpoint _target;
    private readonly MusicStaging _data;
    private readonly BulkEditPreparationContext _scope;
    private readonly MusicPointDomain _to;
    private readonly MusicPointQuestion _question;
    private readonly MusicPointPolicy _policy;
    private readonly long _tick;
    private readonly int _sources;
    private readonly bool _special;
    private readonly MusicComponent _component;
    private readonly bool _fillRange;
    private readonly List<string> _examples = [];
    private int _dropped, _clamped, _merged, _replaced, _detached, _written;
    private CancellationToken Token => _scope.Token;
    private MusicLane Destination => _target.Lane.GetValueOrDefault();
    private bool IsExact(MusicLane source) => source.Matches(Destination) && (_component switch
    {
        MusicComponent.Msb => Destination.Number == 1,
        MusicComponent.Lsb => Destination.Number == 2,
        MusicComponent.Semitones or MusicComponent.Cents => _target.Component is MusicComponent.None ||
            _component == _target.Component,
        _ => true
    });

    internal MusicPointPaste(MidoraProject project, MusicEndpoint target, long tick, MusicStaging data,
        BulkEditPreparationContext scope, Func<MusicPointQuestion, MusicPointPolicy?>? choose)
    {
        (_target, _tick, _data, _scope) = (target, tick, data, scope);
        var owner = target.Resolve(project);
        string name;
        MusicParameters.Contract? parameter = null;
        if (owner.Logical != null)
        {
            var lane = owner.Logical.ParameterLanes.Single(l => l.Id == target.ParameterLane);
            var definition = MusicParameters.Definition(project, target.Owner).LogicalParameters.SingleOrDefault(p => p.Id == lane.ParameterId)
                ?? throw new InvalidOperationException(NeedLane);
            using var budget = scope.Resources.ReserveWorking(128L * definition.EnumItems.Count);
            parameter = MusicParameters.Describe(definition, Token);
            _to = MusicPointDomain.Parameter(definition.Type, definition.Minimum, definition.Maximum);
            name = definition.Name;
        }
        else
        {
            _to = MusicPointDomain.Midi(Destination, target.Component);
            name = Describe(Destination, target.Component);
        }
        bool prompt = false, canScale = true, converted = false;
        int count;
        List<string> samples = [];
        void CheckSource(MusicPointDomain domain, string label, byte[]? digest = null)
        {
            if (samples.Count < 3) samples.Add($"{label} ({domain.Range})");
            if (digest != null || parameter?.EnumDigest != null)
            {
                if (digest == null || parameter?.EnumDigest == null || !digest.AsSpan().SequenceEqual(parameter.Value.EnumDigest))
                    throw new InvalidOperationException("Enum points require the same complete value-to-name table.");
                return;
            }
            if (!domain.NeedsChoice(_to)) return;
            prompt = true;
            canScale &= domain.High > domain.Low && _to.High > _to.Low;
        }

        if (data is MusicEventStaging events)
        {
            count = events.Count;
            _sources = events.Series.Length;
            converted = true;
            foreach (var source in events.Series)
            {
                Token.ThrowIfCancellationRequested();
                CheckSource(MusicPointDomain.Parameter(source.Type, source.Minimum, source.Maximum), source.Name, source.EnumDigest);
            }
            if (parameter is { EnumDigest: not null } table) events.CheckEnumPoints(table, Token);
        }
        else
        {
            var timeline = (MusicTimelineStaging)data;
            _component = timeline.Descriptor.Component;
            count = timeline.Descriptor.Count;
            // This set is bounded by the supported MIDI address space, not the selection.
            HashSet<MusicLane> seen = [];
            var lane = timeline.Descriptor.Lane;
            if (_component != MusicComponent.None || lane.Shape is not (Shape.Multiple or Shape.Bank)) Inspect(lane);
            else
            {
                using var directory = scope.Resources.ReserveWorking(64L * Math.Min(33024, count));
                foreach (var row in timeline.OriginalRows(Token)) Inspect(row.Lane);
            }
            _sources = seen.Count;
            void Inspect(MusicLane source)
            {
                if (!seen.Add(source)) return;
                bool exact = IsExact(source);
                if (!exact && _component == MusicComponent.None &&
                    source is { Shape: Shape.Bank, Number: 3 } or { Shape: Shape.BendRange })
                    throw new InvalidOperationException(Compound);
                converted |= !exact;
                CheckSource(exact ? _to : MusicPointDomain.Midi(source, _component), Describe(source, _component));
            }
        }
        _fillRange = Destination.Shape == Shape.BendRange && converted;
        if (_fillRange && target.Component == MusicComponent.None) throw new InvalidOperationException(Compound);
        _special = converted && Special(Destination);
        _question = new(string.Join(", ", samples) + (_sources > samples.Count ? $" +{_sources - samples.Count}" : ""),
            $"{name} ({_to.Range})", count, canScale);
        if (!prompt) _policy = MusicPointPolicy.Clamp;
        else
        {
            if (choose == null) throw new InvalidOperationException("Select how to convert the source value ranges.");
            _policy = choose(_question) ?? throw new OperationCanceledException("Point conversion cancelled.", Token);
            Token.ThrowIfCancellationRequested();
            if (!Enum.IsDefined(_policy) || !canScale && _policy == MusicPointPolicy.Proportional)
                throw new InvalidOperationException("Invalid point conversion policy for this range.");
        }
    }

    internal static string Describe(MusicLane lane, MusicComponent component = MusicComponent.None) => lane.Shape switch
    {
        Shape.TemplateController or Shape.Controller => $"CC {lane.Number}",
        Shape.PolyPressure => $"Poly Pressure · Key {lane.Number}",
        Shape.Pressure => "Channel Pressure",
        Shape.Program or Shape.TemplateProgram => "Program",
        Shape.Bend or Shape.TemplateBend => "Pitch Bend",
        Shape.Bank when component == MusicComponent.Msb => "Bank MSB",
        Shape.Bank when component == MusicComponent.Lsb => "Bank LSB",
        Shape.Bank => lane.Number switch { 1 => "Bank MSB", 2 => "Bank LSB", _ => "Bank" },
        Shape.Rpn or Shape.Nrpn => $"{lane.Shape.ToString().ToUpperInvariant()} {lane.Number}",
        Shape.BendRange when component == MusicComponent.Semitones => "Pitch Bend Range · semitones",
        Shape.BendRange when component == MusicComponent.Cents => "Pitch Bend Range · cents",
        Shape.BendRange => "Pitch Bend Range",
        _ => throw new InvalidDataException("Not an independent event lane.")
    };

    private static bool Special(MusicLane lane) => lane.Shape switch
    {
        Shape.Program or Shape.TemplateProgram or Shape.Bank or Shape.Rpn or Shape.Nrpn or Shape.BendRange => true,
        Shape.Controller or Shape.TemplateController => lane.Number is 0 or 32 or 6 or 38 or 96 or 97 or 98 or 99 or 100 or 101 or >= 120,
        _ => false
    };

    private void Example(long tick, string action)
    {
        if (_examples.Count < 5) _examples.Add($"{action} at tick {tick:N0}");
    }

    internal void Replacing(long tick)
    {
        _replaced++;
        Example(tick, "Replace");
    }

    internal void Replacing(TemplateEventSnapshotValue old, int matchedFields)
    {
        // Collision details can share a key without sharing a representation.
        // Never erase the other half of a Bank, or a range by writing RPN 0.
        if (_fillRange || old.Kind == TemplateEventKind.Bank && old.HasBankMsb && old.HasBankLsb && matchedFields < 2 ||
            old.Kind == TemplateEventKind.PitchBendRange && Destination.Shape != Shape.BendRange)
            throw new InvalidOperationException(Compound);
        Replacing(old.Tick);
    }

    internal void Detached(int count) => _detached = count;
    internal MusicPointReview Review(int count)
    {
        if (count != _written || _question.Count != count + _dropped + _merged)
            throw new InvalidOperationException("The point edit did not preserve the reviewed collision groups.");
        return new(_question, _policy, _sources, _dropped, _clamped, _merged, _replaced, _detached, count,
            _fillRange ? "This changes the pitch bend range. New points use " +
                (_target.Component == MusicComponent.Cents ? "2 semitones." : "0 cents.") :
                _special ? "This target can switch instruments, change channel mode or send MIDI protocol commands." : null,
            _examples.AsReadOnly());
    }

    private readonly record struct Point(long Original, long Tick, MusicLane Lane, int Series, double Value,
        long Order, int Secondary, int Flags)
    {
        internal bool SameSource(Point other) => Original == other.Original && Lane == other.Lane && Series == other.Series;
    }

    private IEnumerable<Point> Converted(bool count)
    {
        if (_data is MusicEventStaging events)
        {
            foreach (var e in events.OriginalPoints(Token))
            {
                var info = events.Series[e.A - 1];
                var from = MusicPointDomain.Parameter(info.Type, info.Minimum, info.Maximum);
                long tick = Project(e.Tick);
                if (Convert(from, e.Value, tick, count, out double value))
                    yield return new(e.Tick, tick, default, e.A, value, 0, 0, 0);
            }
        }
        else
        {
            foreach (var row in ((MusicTimelineStaging)_data).OriginalRows(Token))
            {
                long tick = Project(row.Tick);
                var lane = row.Lane;
                if (IsExact(lane))
                {
                    yield return new(row.Tick, tick, lane, 0, row.Value, row.Order, row.Secondary, row.Flags);
                    continue;
                }
                int raw = row.Shape switch
                {
                    Shape.Bend => row.Value | (row.Secondary << 7),
                    Shape.TemplateBend => row.Value + 8192,
                    Shape.Bank when lane.Number == 2 || _component == MusicComponent.Lsb => row.Secondary,
                    Shape.BendRange when _component == MusicComponent.Cents => row.Secondary,
                    _ => row.Value
                };
                if (Convert(MusicPointDomain.Midi(lane, _component), raw, tick, count, out double value))
                    yield return new(row.Tick, tick, lane, 0, value, row.Order, 0, 0);
            }
        }
    }

    private long Project(long offset) => checked(_tick + (_data.Timing is { } timing
        ? MusicTimeScale.Tick(timing.Scale.Map(offset)) : offset));

    private bool Convert(MusicPointDomain from, double raw, long tick, bool count, out double value)
    {
        bool keep = from.ConvertTo(_to, _policy, raw, out value, out bool clamped);
        if (count && !keep) { _dropped++; Example(tick, "Drop"); }
        if (count && clamped) { _clamped++; Example(tick, "Clamp"); }
        return keep;
    }

    // On a merge two forward cursors suffice even for a million simultaneous
    // imported messages. Decide which complete source group wins, then emit just
    // that group in its original order. Both cursor reads are from sealed pages.
    private IEnumerable<Point> Survivors()
    {
        if (_sources == 1 && _data.Timing?.Scale.Reduces != true)
        {
            long prior = -1;
            foreach (var point in Converted(true))
            {
                if (point.Tick == prior) CheckRepeated();
                prior = point.Tick;
                _written++;
                yield return point;
            }
        }
        else
        {
            using var scan = Converted(true).GetEnumerator();
            using var emit = Converted(false).GetEnumerator();
            bool more = scan.MoveNext();
            while (more)
            {
                var winner = scan.Current;
                int size = 1;
                while ((more = scan.MoveNext()) && scan.Current.Tick == winner.Tick)
                {
                    var next = scan.Current;
                    size++;
                    if (next.Original != winner.Original)
                    {
                        if (winner.Lane is { Shape: Shape.Bank, Number: 3 } && IsExact(winner.Lane) && winner.Lane != next.Lane)
                            throw new InvalidOperationException(Compound);
                        winner = next;
                    }
                    // The codec verifies ascending parameter source indices and
                    // Direct MIDI ranks. Both are frozen before crossing windows.
                    else if (next.Series != 0 || _data is MusicTimelineStaging { Descriptor.Family: Kind.DirectMidiEvents }
                        || TemplateOrder(next.Lane).CompareTo(TemplateOrder(winner.Lane)) > 0)
                        winner = next;
                }

                bool emitted = false;
                for (int i = 0; i < size; i++)
                {
                    if (!emit.MoveNext()) throw new InvalidDataException("Incomplete point data.");
                    var point = emit.Current;
                    if (!winner.SameSource(point)) { _merged++; Example(point.Tick, "Merge"); continue; }
                    if (emitted) CheckRepeated();
                    emitted = true;
                    _written++;
                    yield return point;
                }
            }
        }
        if (_written == 0)
            throw new InvalidOperationException($"All {_dropped:N0} points are outside the destination range. Nothing was pasted.");
    }

    private void CheckRepeated()
    {
        if (_target.Family == Kind.LogicalParameterLaneContent)
            throw new InvalidOperationException("A parameter lane cannot hold a simultaneous group. Copy one point per tick.");
    }

    // Preserve semantic priority first. For otherwise unordered targets use
    // stable wire type and controller number, never UI or allocation order.
    private static (int Priority, int Type, int Number) TemplateOrder(MusicLane lane) => (lane.Shape switch
    {
        Shape.Bank => 1, Shape.TemplateProgram => 2,
        Shape.BendRange or Shape.Rpn or Shape.Nrpn => 3,
        Shape.TemplateController => 4, Shape.TemplateBend => 5,
        _ => throw new InvalidDataException()
    }, (int)lane.Shape, lane.Number);

    internal IEnumerable<CurvePointSnapshotValue> ParameterValues() =>
        Survivors().Select(static p => new CurvePointSnapshotValue(default, p.Tick, p.Value, CurveInterpolation.Step));

    internal IEnumerable<DirectMidiChannelEventValue> ChannelValues(long first)
    {
        foreach (var point in Survivors())
        {
            var value = MusicTimelineStaging.Channel(Encode(point));
            yield return new(new(checked(first++)), point.Tick, value.Kind, value.Data1, value.Data2, value.Order);
        }
    }

    internal IEnumerable<TemplateEventSnapshotValue> TemplateValues()
    {
        foreach (var point in Survivors())
        {
            var value = MusicTimelineStaging.TemplateValue(Encode(point));
            yield return new(default, value.Kind, point.Tick, 0, value.Number, value.Value, value.SecondaryValue,
                value.HasBankMsb, value.HasBankLsb, value.FollowPitchDelta);
        }
    }

    private MusicRow Encode(Point point)
    {
        int v = checked((int)point.Value);
        if (IsExact(point.Lane))
            return new(point.Tick, 0, point.Order, 0, point.Lane.Shape,
                point.Lane.Shape == Shape.Bank ? 0 : point.Lane.Number, v, point.Secondary, point.Flags);
        var lane = Destination;
        if (lane.Shape == Shape.BendRange)
            return _target.Component == MusicComponent.Cents
                ? new(point.Tick, 0, 0, 0, lane.Shape, 0, 2, v, 7)
                : new(point.Tick, 0, 0, 0, lane.Shape, 0, v, 0, 7);
        return new(point.Tick, 0, point.Order, 0, lane.Shape, lane.Shape == Shape.Bank ? 0 : lane.Number,
            lane.Shape switch
            {
                Shape.Bend => v & 127, Shape.TemplateBend => v - 8192,
                Shape.Bank when lane.Number == 2 => 0, _ => v
            },
            lane.Shape == Shape.Bend ? v >> 7 : lane is { Shape: Shape.Bank, Number: 2 } ? v : 0,
            lane.Shape == Shape.Bank ? lane.Number | 4 : _target.Family == Kind.SubVoiceTimelineEvents ? 7 : 0);
    }
}
