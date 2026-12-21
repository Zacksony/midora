using Midora.Domain;
using Footprint = Midora.Domain.ProjectTimelineContentChangeRange;

namespace Midora.Application;

internal static partial class ProjectTimelineOwnerChangeSetBuilder
{
    internal static void AddDirectNotePatch(ProjectChangeSet changes, MidiSegment previous, MidiSegment current,
        BoundedDirectMidiNoteSource source, BoundedImmutableValueSource<BoundedDirectNoteDelta> patch)
    {
        using var receipt = new DirectReceipt(previous.Id, source.FormalExtent, previous.Notes.Count, source.VisibleOrdinal);
        foreach (var item in patch)
        {
            var old = item.Original;
            var next = item.Value;
            receipt.Add(item.Ordinal, old.Id, next.Id, item.Deleted,
                old.Id == default ? default : NoteRange(old.StartTick, old.LengthTicks, old.Key),
                item.Deleted ? default : NoteRange(next.StartTick, next.LengthTicks, next.Key));
        }
        receipt.Finish(changes, previous.Id, ProjectTimelineSourceKind.DirectMidiNotes,
            previous.Notes.Generation, current.Notes.Generation, current.Notes.Count);
    }

    internal static void AddDirectEventPatch(ProjectChangeSet changes, MidiSegment previous, MidiSegment current,
        BoundedDirectMidiEventSource source, BoundedImmutableValueSource<BoundedDirectEventDelta> patch)
    {
        using var receipt = new DirectReceipt(previous.Id, source.FormalExtent, previous.ChannelEvents.Count, source.VisibleOrdinal);
        foreach (var item in ReconcileDirectInstrumentChanges(previous, current, patch, static v => v.Value.Id))
        {
            var old = item.Original;
            var next = item.Value;
            receipt.Add(item.Ordinal, old.Id, next.Id, item.Deleted,
                old.Id == default ? default : PointRange(old.Tick, DirectEventLane(old)),
                item.Deleted ? default : PointRange(next.Tick, DirectEventLane(next)));
        }
        receipt.Finish(changes, previous.Id, ProjectTimelineSourceKind.DirectMidiChannelEvents,
            previous.ChannelEvents.Generation, current.ChannelEvents.Generation, current.ChannelEvents.Count);
    }

    // Only for final, changed, physically ordered deltas BEFORE Apply's
    // normalization to the initial imported value. Old slots never move.
    // Rank the old live slot once; changes earlier in the stream account for
    // every shift in the new live sequence. Appends may themselves be deleted.
    private sealed class DirectReceipt(MidoraId owner, int extent, int previousCount, Func<int, int> visibleOrdinal) : IDisposable
    {
        private readonly ReceiptSide _previous = new();
        private readonly ReceiptSide _current = new();
        private readonly int _extent = extent;
        private readonly int _previousCount = previousCount;
        private int _lastSlot = -1;
        private int _nextAppend = extent;
        private int _count = previousCount;
        private bool _sameRanges = true;

        internal void Add(int slot, MidoraId originalId, MidoraId id, bool deleted,
            Footprint before, Footprint after)
        {
            if (slot <= _lastSlot || id == default)
                throw new InvalidOperationException("Direct MIDI patch slots must be ordered and unique.");
            _lastSlot = slot;
            if (slot < _extent)
            {
                if (originalId != id)
                    throw new InvalidOperationException("Direct MIDI update changed the identity of an existing slot.");
                int old = _previousCount == _extent ? slot : visibleOrdinal(slot);
                if ((uint)old >= (uint)_previousCount)
                    throw new InvalidOperationException("Direct MIDI update is outside the old sequence.");
                _previous.Add(old, before);
                if (deleted)
                {
                    TimelineRemovalCapture.Removed(owner, originalId);
                    _count--;
                }
                else _current.Add(checked(old - (_previousCount - _count)), after);
                _sameRanges &= !deleted && before == after;
            }
            else
            {
                if (slot != _nextAppend || originalId != default)
                    throw new InvalidOperationException("Direct MIDI appends require consecutive new slots.");
                _nextAppend = checked(_nextAppend + 1);
                if (deleted) return;
                _current.Add(_count, after);
                _count = checked(_count + 1);
                _sameRanges = false;
            }
        }

        internal void Finish(ProjectChangeSet changes, MidoraId id, ProjectTimelineSourceKind kind,
            long previousRevision, long currentRevision, int count)
        {
            if (_count != count)
                throw new InvalidOperationException("Direct MIDI patch does not match the published count.");
            var oldOrdinals = _previous.FreezeOrdinals();
            var newOrdinals = _sameRanges ? oldOrdinals : _current.FreezeOrdinals();
            var oldRanges = _previous.FreezeRanges();
            var newRanges = _sameRanges ? oldRanges : _current.FreezeRanges();
            if (oldRanges.Count == 0 && newRanges.Count == 0) return;
            var all = UnionFootprints(oldRanges, newRanges);
            Append(changes, id, ProjectTimelineOwnerKind.DirectMidiSegment,
                new ProjectTimelineSourceChange(kind, null, previousRevision, currentRevision, oldOrdinals, [], all)
                {
                    PreviousContentRanges = oldRanges,
                    CurrentContentRanges = newRanges,
                    CurrentOrdinalRanges = newOrdinals
                });
        }

        public void Dispose()
        {
            _previous.Dispose();
            _current.Dispose();
        }
    }

    // Ordinals are strictly increasing. Lanes/ticks are not (e.g. a flip or
    // an older edit), so only skip the external sort if proven here.
    private sealed class ReceiptSide : IDisposable
    {
        private readonly BulkEditPreparationContext _scope = BulkEditPreparationContext.Current!;
        private BoundedEditRecordStore<TimelineOrdinalRange>? _ordinals;
        private BoundedEditRecordStore<Footprint>? _ranges;
        private int _first = -1, _end;
        private Footprint _last;
        private bool _ordered = true;

        internal void Add(int ordinal, Footprint range)
        {
            if (_first == -1) _first = ordinal;
            else if (ordinal < _end)
                throw new InvalidOperationException("Direct MIDI live ordinals must be strictly increasing.");
            else if (ordinal != _end)
            {
                _ordinals ??= new(_scope.Resources);
                _ordinals.Add(new(_first, _end - _first), _scope.Token);
                _first = ordinal;
            }
            _end = checked(ordinal + 1);
            if (_ranges is null) _ranges = new(_scope.Resources);
            else if (_ordered && RangeOrder.Compare(_last, range) > 0) _ordered = false;
            _ranges.Add(range, _scope.Token);
            _last = range;
        }

        internal IReadOnlyList<TimelineOrdinalRange> FreezeOrdinals()
        {
            if (_first < 0) return [];
            TimelineOrdinalRange tail = new(_first, _end - _first);
            if (_ordinals is null) return [tail];
            _ordinals.Add(tail, _scope.Token);
            _ordinals.Seal();
            var result = FreezeResult(_ordinals, _scope.Token);
            _ordinals = null; // ownership transferred
            return result;
        }

        internal IReadOnlyList<Footprint> FreezeRanges()
        {
            if (_ranges is null) return [];
            _ranges.Seal();
            return _ordered ? CoalesceRanges(_ranges.ReadValues(_scope.Token)) : MergeRanges(_ranges);
        }

        public void Dispose()
        {
            _ordinals?.Dispose();
            _ranges?.Dispose();
        }
    }

    private static IReadOnlyList<Footprint> UnionFootprints(IReadOnlyList<Footprint> previous,
        IReadOnlyList<Footprint> current)
    {
        var scope = BulkEditPreparationContext.Current!;
        if ((long)previous.Count + current.Count > scope.Resources.Budget.MaximumRecordCount)
            throw new InvalidOperationException("The edit sort exceeds its candidate-record limit.");
        if (previous.Count == 0) return current;
        if (current.Count == 0 || ReferenceEquals(previous, current)) return previous;
        return CoalesceRanges(Merge());

        IEnumerable<Footprint> Merge()
        {
            using var left = previous.GetEnumerator();
            using var right = current.GetEnumerator();
            bool a = left.MoveNext(), b = right.MoveNext();
            while (a || b)
            {
                if (a && (!b || RangeOrder.Compare(left.Current, right.Current) <= 0))
                {
                    yield return left.Current;
                    a = left.MoveNext();
                }
                else
                {
                    yield return right.Current;
                    b = right.MoveNext();
                }
            }
        }
    }
}
