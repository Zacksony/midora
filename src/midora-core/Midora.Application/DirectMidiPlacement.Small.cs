using Midora.Domain;

namespace Midora.Application;

internal static partial class DirectMidiPlacement
{
    internal sealed class Warnings
    {
        private List<(MidoraId Owner, long Tick)>? _examples;
        private long _count;

        internal long Count => _count;

        // A legacy selection adapter can discard an entire trial plan and
        // prepare the actual edit on a mirror. Keep any preceding siblings.
        internal void Rewind(long count)
        {
            if (count == _count) return;
            if (count < 0 || count > _count) throw new ArgumentOutOfRangeException(nameof(count));
            if (_examples is { } examples && count < examples.Count)
                examples.RemoveRange((int)count, examples.Count - (int)count);
            _count = count;
        }

        internal void Add(MidoraId owner, long tick)
        {
            _count++;
            if (_count <= 8) (_examples ??= []).Add((owner, tick));
        }

        internal string? Message => _count == 0 ? null :
            $"MIDI messages were appended at {_count} position(s) to preserve the existing sequence. " +
            "They may not affect the first note at the same tick.\n\n" +
            string.Join("\n", _examples!.Select(static x => $"Segment {x.Owner}, tick {x.Tick}")) +
            (_count > 8 ? $"\n… and {_count - 8} more." : "");
    }

    internal static bool Large(MidiSegment segment) => segment.OpaqueEvents.Count != 0 ||
        (long)segment.Notes.Count + segment.ChannelEvents.Count > 4096;

    internal static DirectMidiChannelEventValue Value(DirectMidiChannelEvent e) =>
        new(e.Id, e.Tick, e.Kind, e.Data1, e.Data2, e.Order);

    private static DirectMidiNoteValue Value(DirectMidiNote n) =>
        new(n.Id, n.StartTick, n.LengthTicks, n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOnOrder, n.NoteOffOrder);

    // Only legacy in-place edits with a small bounded owner use this adapter.
    // It captures the original endpoint coordinates *before* the gesture and
    // examines only final survivors *after* the exact-collision reducer.
    internal sealed class SmallSnapshot
    {
        private readonly Dictionary<MidoraId, DirectMidiNoteValue> _notes;
        private readonly Dictionary<MidoraId, DirectMidiChannelEventValue> _events;
        internal SmallSnapshot(MidiSegment segment)
        {
            if (Large(segment))
                throw new InvalidOperationException("A large MIDI edit requires the paged placement path.");
            _notes = segment.Notes.ToDictionary(static n => n.Id, static n => Value(n));
            _events = segment.ChannelEvents.ToDictionary(static e => e.Id, static e => Value(e));
        }

        internal SmallPatch Plan(MidiSegment segment, Warnings warnings)
        {
            using var scope = BulkEditPreparationContext.Enter(preferredPageRecordCount: 64);
            List<Item> items = new(checked(2 * segment.Notes.Count + segment.ChannelEvents.Count));
            bool arrived = false;
            foreach (var note in segment.Notes)
            {
                var value = Value(note);
                bool existing = _notes.TryGetValue(value.Id, out var before);
                long end = checked(value.StartTick + value.LengthTicks);
                long oldEnd = checked(before.StartTick + before.LengthTicks);
                bool startChanged = !existing || before.StartTick != value.StartTick;
                bool endChanged = !existing || oldEnd != end;
                arrived |= startChanged || endChanged;
                items.Add(Item.Note(value, true, existing ? before.StartTick : value.StartTick,
                    startChanged ? Placement.Arrive : Placement.Stay));
                items.Add(Item.Note(value, false, existing ? oldEnd : end,
                    endChanged ? Placement.Arrive : Placement.Stay));
            }

            foreach (var point in segment.ChannelEvents)
            {
                var value = Value(point);
                bool existing = _events.TryGetValue(point.Id, out var before);
                Placement placement = existing && BoundedDirectMidiEventSource.Key(before) == BoundedDirectMidiEventSource.Key(value)
                    ? Placement.Stay : Placement.Arrive;
                if (placement == Placement.Arrive && value.Tick == long.MaxValue)
                    throw new InvalidOperationException("A timeline point at Int64.MaxValue has no representable half-open footprint.");
                if (placement == Placement.Arrive && existing &&
                    segment.InstrumentChanges.TryGetByMember(point.Id, out var group) &&
                    InstrumentChangeResolver.TryRead(segment, group, out _))
                    placement = Placement.Instrument;
                bool changed = existing && Item.IsRawOff(before) != Item.IsRawOff(value);
                arrived |= placement != Placement.Stay || changed;
                items.Add(Item.Event(value, existing ? before.Tick : value.Tick, placement) with { TieChanged = changed });
            }

            SmallPatch patch = new(segment);
            if (!arrived) return patch;
            items.Sort(static (x, y) => x.Tick.CompareTo(y.Tick));
            using var planner = new Planner(scope, patch.Add, tick => warnings.Add(segment.Id, tick));
            foreach (var item in items) planner.Add(item);
            planner.Flush();
            return patch;
        }
    }

    internal sealed class SmallPatch(MidiSegment owner)
    {
        private readonly List<Change> _edits = [];
        internal void Add(Change change) => _edits.Add(change);
        internal IEnumerable<MidoraId> Notes => _edits.Where(static e => e.Item.Part is Part.On or Part.Off).Select(static e => e.Item.Id);
        internal IEnumerable<MidoraId> Events => _edits.Where(static e => e.Item.Part == Part.Event).Select(static e => e.Item.Id);
        internal void Apply(bool undo)
        {
            if (_edits.Count == 0) return;
            var notes = owner.Notes.ResolveByIds(Notes.Distinct().ToArray()).ToDictionary(n => n.Value.Id, n => n.Value);
            var events = owner.ChannelEvents.ResolveByIds(Events.ToArray()).ToDictionary(e => e.Value.Id, e => e.Value);
            using var noteBatch = notes.Count == 0 ? null : owner.Notes.BeginBatchChange(notes.Values.ToArray());
            using var eventBatch = events.Count == 0 ? null : owner.ChannelEvents.BeginBatchChange(events.Values.ToArray());

            foreach (var change in _edits)
            {
                long order = undo ? change.Item.Order : change.Order;
                switch (change.Item.Part)
                {
                    case Part.On: notes[change.Item.Id].NoteOnOrder = order; break;
                    case Part.Off: notes[change.Item.Id].NoteOffOrder = order; break;
                    case Part.Event: events[change.Item.Id].Order = order; break;
                }
            }
        }
    }

    internal static IPreparedProjectEdit Wrap(IPreparedProjectEdit edit, IEnumerable<MidiSegment> owners)
    {
        var segments = owners.Distinct().ToArray();
        return segments.Length == 0 ? edit :
            new OrderedEdit(edit, segments, BulkEditPreparationContext.Current?.PlacementWarnings ?? new());
    }

    private sealed class OrderedEdit(IPreparedProjectEdit source, MidiSegment[] owners,
        Warnings warnings) : IPreparedTimelineSelectionEdit, IDisposable
    {
        private SmallSnapshot[]? _snapshots = owners.Select(static s => new SmallSnapshot(s)).ToArray();
        private SmallPatch[]? _patches;
        private int _applied;
        public bool HasChanges => source.HasChanges;
        public ProjectChangeSet Changes => source.Changes;
        public bool HasPreparedSelection => source is IPreparedTimelineSelectionEdit { HasPreparedSelection: true };
        public PreparedTimelineSelection PreparedSelection => ((IPreparedTimelineSelectionEdit)source).PreparedSelection;

        public void Apply(MidoraProject project)
        {
            source.Apply(project);
            _patches ??= owners.Select((owner, index) => _snapshots![index].Plan(owner, warnings)).ToArray();
            _snapshots = null;
            for (; _applied < _patches.Length; _applied++)
                _patches[_applied].Apply(undo: false);
        }

        public void Undo(MidoraProject project)
        {
            while (_applied > 0) _patches![--_applied].Apply(undo: true);
            source.Undo(project);
        }

        public void Dispose() => (source as IDisposable)?.Dispose();
    }
}
