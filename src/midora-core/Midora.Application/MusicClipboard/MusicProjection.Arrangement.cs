using Midora.Domain;
using static Midora.Application.MusicClipboard.MusicTimeScale;

namespace Midora.Application.MusicClipboard;

internal sealed partial class MusicProjection
{
    internal MusicArrangement Arrangement(MusicArrangement source, MidoraProject project, MusicEndpoint target,
        BulkEditPreparationContext scope)
    {
        if (source.Instruments.Length != 0)
        {
            ClipboardCaptureScope.ReserveMetadata(source.Instruments.Length);
            var copies = new MusicInstrumentCopy[source.Instruments.Length];
            for (int i = 0; i < copies.Length; i++)
            {
                var item = source.Instruments[i];
                copies[i] = item with { Instrument = Structure(item.Instrument, scope) };
            }
            source = source with { Instruments = copies };
        }
        if (Scale.Mode == MusicTimingMode.KeepTicks) return source;
        void Report(int done) => scope.Report(new TimelineEditPreparationProgress(TimelineEditPreparationPhase.Planning,
            done, source.Tracks.Length) { Detail = "Converting clipboard timing" }.InWorkRange(0.2, 0.15));

        int anchor = source.Whole ? 0 : project.ArrangementTracks.FindIndex(t => t.TrackId == target.Owner);
        if (anchor < 0) throw new InvalidOperationException("Select a target track for the Segments.");
        ClipboardCaptureScope.ReserveMetadata(source.Tracks.Length);
        var tracks = new MusicTrackCopy[source.Tracks.Length];
        for (int i = 0; i < tracks.Length; i++)
        {
            Report(i);
            var row = source.Tracks[i];
            int index = checked(anchor + row.Offset);
            if (!source.Whole && (uint)index >= project.ArrangementTracks.Count)
                throw new InvalidOperationException("Cannot preserve the relative Track offsets at the target.");
            bool direct = source.Whole ? row.Direct : project.ArrangementTracks[index].Kind == ArrangementTrackKind.PureMidiTrack;
            ClipboardCaptureScope.ReserveMetadata(row.Segments.Length, 1024);
            var segments = new ArrangementSegmentClipboardSnapshot[row.Segments.Length];
            long previousEnd = 0;
            for (int j = 0; j < segments.Length; j++)
            {
                scope.Token.ThrowIfCancellationRequested();
                var item = row.Segments[j];
                var window = new ProjectionWindow(this, item);
                if (window.Start < previousEnd)
                    throw new InvalidOperationException($"Rounding would overlap Segments at Tick {Landing + window.Start}. Try keeping original ticks.");
                previousEnd = checked(window.Start + window.Length);
                segments[j] = item.Logical is { } logical
                    ? item with { Logical = window.Logical(logical, direct, scope) }
                    : item with { Direct = window.Midi(item.Direct!, direct, scope) };
            }
            tracks[i] = row with { Segments = segments };
        }
        Report(tracks.Length);
        scope.Token.ThrowIfCancellationRequested();
        return source with { Tracks = tracks };
    }

    private sealed class ProjectionWindow
    {
        private readonly MusicProjection _plan;
        private readonly ArrangementSegmentClipboardSnapshot _source;
        private readonly Int128 _origin, _mappedOrigin;
        private readonly long _crop, _sourceEnd, _cropEnd, _absolute;
        internal long Start { get; }
        internal long Length { get; }

        internal ProjectionWindow(MusicProjection plan, ArrangementSegmentClipboardSnapshot source)
        {
            _plan = plan;
            _source = source;
            _origin = (Int128)source.StartOffset - source.ContentOffsetTick;
            _mappedOrigin = plan.Scale.Map(_origin);
            var start = plan.Scale.Map(source.StartOffset);
            Start = Tick(start);
            _absolute = Tick(plan.Landing + start);
            _crop = Tick(start - _mappedOrigin);
            _sourceEnd = checked(source.ContentOffsetTick + source.LengthTicks);
            Length = Tick(plan.Scale.Map((Int128)source.StartOffset + source.LengthTicks) - start);
            if (Length == 0)
            {
                Length = 1;
                plan._extended++;
                Sample(MusicAdjustment.MinimumSegment, 0);
            }
            _cropEnd = Tick((Int128)_crop + Length);
            Tick((Int128)_absolute + Length);
            ProjectDomainEditCommands.ValidateSegmentRange(_absolute, Length, _crop);
        }

        private void Sample(MusicAdjustment reason, long content) =>
            _plan.Sample(reason, _source.TrackOffset, _absolute, content);

        private long Local(long u) => Tick(_plan.Scale.Map(_origin + u) - _mappedOrigin);

        private long Point(long u)
        {
            long result = Local(u);
            Compare(u, result);
            return result;
        }

        private (long Tick, long Gate) Note(long tick, long gate)
        {
            long start = Local(tick), end = checked(tick + gate);
            long length = _plan.Gate(start, Local(end));
            Compare(tick, start, end, Tick((Int128)start + length));
            return (start, length);
        }

        private void Compare(long before, long after, long end = 0, long newEnd = 0)
        {
            bool wasVisible = before >= _source.ContentOffsetTick && before < _sourceEnd;
            bool visible = after >= _crop && after < _cropEnd;
            if (visible != wasVisible)
            {
                if (visible) _plan._visible++;
                else _plan._hidden++;
                Sample(visible ? MusicAdjustment.BecameVisible : MusicAdjustment.BecameHidden, after);
            }
            else if (visible && (end > _sourceEnd) != (newEnd > _cropEnd))
            {
                _plan._clipping++;
                Sample(MusicAdjustment.ClippingChanged, after);
            }
        }

        private static IReadOnlyList<T> Store<T>(IEnumerable<T> rows, int count) where T : unmanaged =>
            ClipboardCaptureScope.CaptureSeries(rows, count, reportReadProgress: false);

        internal SegmentClipboardSnapshot Logical(SegmentClipboardSnapshot value, bool direct, BulkEditPreparationContext scope)
        {
            var input = value.Notes;
            // Logical winners are first by start, then by stable source ordinal.
            // For a cross-type transfer let the common conversion service count all losses.
            using var ordered = direct && _plan.Scale.Reduces && input.Count > 1
                ? Ordered(input, static n => n.StartOffset, static _ => 0, scope) : null;
            using var removed = !direct && _plan.Scale.Reduces && input.Count > 1
                ? Rejected(input, n => new(Local(n.StartOffset), n.StartOffset, n.Note), Collision.Logical, scope) : null;
            _plan._notes += removed?.Count ?? 0;
            var notes = ordered != null ? ordered.Select(n => n.Item) : Survivors(input, removed, scope.Token);
            return value with { StartOffset = Start, LengthTicks = Length, ContentOffsetTick = _crop,
                ParameterLanes = Lanes(value.ParameterLanes, direct, scope),
                Notes = Store(notes.Select(n =>
                {
                    var (tick, length) = Note(n.StartOffset, n.LengthTicks);
                    return n with { StartOffset = tick, LengthTicks = length };
                }), input.Count - (removed?.Count ?? 0)) };
        }

        private LogicalParameterLaneClipboardSnapshot[] Lanes(LogicalParameterLaneClipboardSnapshot[] lanes,
            bool direct, BulkEditPreparationContext scope)
        {
            if (lanes.Length == 0) return lanes;
            ClipboardCaptureScope.ReserveMetadata(lanes.Length);
            var projected = new LogicalParameterLaneClipboardSnapshot[lanes.Length];
            for (int i = 0; i < lanes.Length; i++)
            {
                scope.Token.ThrowIfCancellationRequested();
                var input = lanes[i].Points;
                // Cross-kind conversion accounts for every discarded point, even coincident ones.
                using var removed = !direct && _plan.Scale.Reduces && input.Count > 1
                    ? Rejected(input, p => new(Local(p.Tick), p.Tick, 0), Collision.Channel, scope) : null;
                _plan._events += removed?.Count ?? 0;
                projected[i] = lanes[i] with { Points = Store(Survivors(input, removed, scope.Token)
                    .Select(p => p with { Tick = Point(p.Tick) }), input.Count - (removed?.Count ?? 0)) };
            }
            return projected;
        }

        internal MidiSegmentClipboardSnapshot Midi(MidiSegmentClipboardSnapshot value, bool direct, BulkEditPreparationContext scope)
        {
            var input = value.Notes;
            using var removedNotes = direct && _plan.Scale.Reduces && input.Count > 1
                ? Rejected(input, n => new(Local(n.StartOffset), n.StartOffset, n.Key), Collision.Midi, scope) : null;
            _plan._notes += removedNotes?.Count ?? 0;
            var events = value.Events;
            using var removed = direct && _plan.Scale.Reduces && events.Count > 1
                ? Rejected(events, EventTarget, Collision.Channel, scope) : null;
            _plan._events += removed?.Count ?? 0;
            int noteCount = input.Count - (removedNotes?.Count ?? 0);
            int eventCount = events.Count - (removed?.Count ?? 0);
            var savedNotes = Survivors(input, removedNotes, scope.Token);
            var savedEvents = Survivors(events, removed, scope.Token);
            var headers = value.OpaqueContent?.Headers ?? [];
            using var order = direct && _plan.Scale.Reduces
                ? MidiStructureOrder.Project(scope, savedNotes, savedEvents, headers,
                    2L * noteCount + eventCount + headers.Count, Local) : null;
            var notes = MidiNotes(input, direct, scope, order?.Notes(savedNotes) ?? savedNotes, noteCount);
            var channels = Store((order?.Channels(savedEvents) ?? savedEvents)
                .Select(e => e with { Tick = Point(e.Tick) }), eventCount);
            var groups = value.InstrumentChanges;
            if (removed is { Count: > 0 } && groups.Count > 0)
            {
                var kept = RemapGroups(groups, removed, scope);
                if (kept.Count < groups.Count)
                {
                    _plan._wrappers += groups.Count - kept.Count;
                    Sample(MusicAdjustment.LostWrapper, 0);
                }
                groups = kept;
            }
            var opaque = value.OpaqueContent;
            if (opaque != null)
                opaque = opaque with { Headers = Store((order?.Headers(headers) ?? headers).Select(h =>
                    h with { Tick = Point(h.Tick) }), opaque.Headers.Count) };
            return value with { StartOffset = Start, LengthTicks = Length, ContentOffsetTick = _crop,
                VerifiedPerformanceOrder = order != null,
                Notes = notes, Events = channels, InstrumentChanges = groups, OpaqueContent = opaque };
        }

        private CollisionKey? EventTarget(DirectMidiEventClipboardSnapshot item)
        {
            if (item.Kind is DirectMidiChannelEventKind.NoteOn or DirectMidiChannelEventKind.NoteOff) return null;
            var key = BoundedDirectMidiEventSource.Key(new(default, item.Tick, item.Kind, item.Data1, item.Data2, item.Order));
            return new(Local(item.Tick), item.Tick, checked((int)key.Kind * 128 + key.Data1));
        }

        private IReadOnlyList<DirectMidiNoteClipboardSnapshot> MidiNotes(
            IReadOnlyList<DirectMidiNoteClipboardSnapshot> input, bool direct, BulkEditPreparationContext scope,
            IEnumerable<DirectMidiNoteClipboardSnapshot> survivors, int count)
        {
            using var ordered = !direct && _plan.Scale.Reduces && input.Count > 1
                ? Ordered(input, static n => n.StartOffset, static n => n.NoteOnOrder, scope) : null;
            var notes = ordered != null ? ordered.Select(n => n.Item) : survivors;
            return Store(notes.Select((n, i) =>
            {
                var (tick, length) = Note(n.StartOffset, n.LengthTicks);
                // Conversion to logical sorts again on the *new* Tick. Give it
                // the source rank as tie-breaker; direct copies use the merged orders.
                return n with { StartOffset = tick, LengthTicks = length,
                    NoteOnOrder = ordered == null ? n.NoteOnOrder : i };
            }), count);
        }
    }
}
