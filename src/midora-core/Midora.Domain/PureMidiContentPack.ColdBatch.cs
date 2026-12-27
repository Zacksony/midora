using System.Runtime.ExceptionServices;

namespace Midora.Domain;

public sealed partial class PureMidiContentPack
{
    internal sealed partial class EndpointReader
    {
        // First requested playback slice only. Never a timer, a second
        // range request, or a persistent set of workers. A reader cannot
        // rearm on a rewind or after a completely suppressed first slice.
        private ColdBatch? _batch;
        internal bool CanBatch { get; set; }
        // Every segment may need three distinct cursor positions.
        internal int FirstBatchSegmentLimit => _limit / 3;
        internal int ColdPages { get; private set; }
        internal long ColdBytes { get; private set; }
        internal int ColdLanes { get; private set; }

        internal void ConsiderFirstNotes(DirectMidiNoteCollection notes, long start, long end)
        {
            if (!CanBatch || !notes.IsPristinePagedSource || notes.PagedSource is not SegmentSource source
                || notes.Count == 0 || start >= end) return;
            Consider(source, source.Starts, start, end);
            Consider(source, source.Ends, start, end);
        }

        private void Consider(SegmentSource source, SegmentSource.PageRangeIndex index, long start, long end)
        {
            if (_batch is { Full: true } || !index.TrySingle(start, end, out var page, out _)
                || page is null || !source.Pack._decodedCache.IsCold(source.Pack, page.Index)) return;
            (_batch ??= new()).Add(source.Pack, page);
        }

        internal void DecodeFirstNotes(CancellationToken cancellationToken)
        {
            CanBatch = false;
            try
            {
                // A cancelled first request must also release an empty, hot
                // or below-threshold plan before any serial fallback.
                cancellationToken.ThrowIfCancellationRequested();
                var batch = _batch;
                if (batch is null) return;
                int lanes = batch.Run(cancellationToken);
                if (lanes == 0) ReleaseBatch();
                else
                {
                    ColdLanes = lanes;
                    ColdPages = batch.Count;
                    ColdBytes = batch.Bytes;
                }
            }
            catch
            {
                ReleaseBatch();
                throw;
            }
        }

        internal void ReleaseBatch()
        {
            CanBatch = false;
            _batch = null;
        }

        private sealed class ColdBatch
        {
            private const int MaximumPages = 1024;
            private const long MaximumBytes = 32L * 1024 * 1024;
            // The first unvisited On + Off pages in an ordinary 16-track
            // song usually fit below this. Do not pay for scheduling there.
            private const int MinimumBytes = 2 * 1024 * 1024;
            private readonly Dictionary<PageDescriptor, int> _slots = new(ReferenceEqualityComparer.Instance);
            private readonly List<Job> _jobs = [];
            private struct Job(PureMidiContentPack pack, PageDescriptor page)
            {
                internal readonly PureMidiContentPack Pack = pack;
                internal readonly PageDescriptor Page = page;
                internal object? Value;
                internal ExceptionDispatchInfo? Failure;
            }

            internal int Count => _jobs.Count;
            internal long Bytes { get; private set; }
            internal bool Full { get; private set; }

            internal void Add(PureMidiContentPack pack, PageDescriptor page)
            {
                int itemSize = page.Kind == PureMidiContentRecordKind.NoteOnEndpoint
                    ? System.Runtime.CompilerServices.Unsafe.SizeOf<DirectMidiNoteValue>()
                    : System.Runtime.CompilerServices.Unsafe.SizeOf<PackedNoteOff>();
                long charge = (24L + itemSize * (long)page.RecordCount + 7) & ~7L;
                if (charge > MaximumBytes - Bytes)
                {
                    Full = true;
                    return;
                }
                if (!_slots.TryAdd(page, _jobs.Count)) return;
                _jobs.Add(new(pack, page));
                Bytes += charge;
                Full = _jobs.Count == MaximumPages;
            }

            internal int Run(CancellationToken token)
            {
                if (Bytes < MinimumBytes || Count < 4 || Environment.ProcessorCount < 4) return 0;
                int lanes = Math.Min(4, Environment.ProcessorCount - 2);
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = lanes,
                    TaskScheduler = TaskScheduler.Default,
                    CancellationToken = token
                };
                // No structural change to the list until all workers join.
                // Break stops higher indices, never a lower (earlier) one.
                // Replay errors on the producer, in canonical traversal order.
                Parallel.For(0, Count, options, (i, loop) =>
                {
                    token.ThrowIfCancellationRequested();
                    ref var slot = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_jobs)[i];
                    try
                    {
                        slot.Value = slot.Pack.GetDecodedPage(slot.Page.Index, token);
                    }
                    catch (Exception error)
                    {
                        slot.Failure = ExceptionDispatchInfo.Capture(error);
                        loop.Break();
                    }
                });
                token.ThrowIfCancellationRequested();
                return lanes;
            }

            internal object? Take(PageDescriptor page)
            {
                if (!_slots.TryGetValue(page, out int i)) return null;
                ref var slot = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_jobs)[i];
                slot.Failure?.Throw();
                object? value = slot.Value;
                slot.Value = null;
                return value;
            }
        }
    }
}
