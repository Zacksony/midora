using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Application;
using Midora.Domain;

namespace Midora.CoordinationProbe;

internal static partial class BulkProbe
{
    // Hash deterministic fields only. No object.GetHashCode, object identity,
    // wall clock, process-specific cache keys, struct padding or random salt.
    private sealed class Fingerprint : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = new byte[65536];
        private int _bytes;

        internal void Add(params ReadOnlySpan<long> values)
        {
            foreach (long value in values)
            {
                BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_bytes), value);
                _bytes += sizeof(long);
                if (_bytes == _buffer.Length) Flush();
            }
        }

        internal void SelectionAndTrace(PreparedTimelineSelection? selection, ProjectChangeSet? changes)
        {
            Add(selection?.OriginalSelectionIds.Count ?? -1, selection?.ResultSelectionIds.Count ?? -1);
            if (selection != null)
            {
                foreach (var id in selection.OriginalSelectionIds) Add(id.Value);
                foreach (var id in selection.ResultSelectionIds) Add(id.Value);
            }
            Add(changes?.TimelineOwnerChanges.Count ?? -1);
            if (changes == null) return;
            foreach (var owner in changes.TimelineOwnerChanges)
            {
                Add(owner.OwnerId.Value, (int)owner.OwnerKind, owner.Sources.Length);
                foreach (var source in owner.Sources)
                {
                    Add((int)source.SourceKind, source.LaneOrCurveId?.Value ?? -1);
                    Ordinals(source.OrdinalRanges);
                    Ordinals(source.CurrentOrdinalRanges);
                    Ranges(source.PreviousContentRanges);
                    Ranges(source.CurrentContentRanges);
                    Ranges(source.ContentRanges);
                }
            }

            void Ordinals(IReadOnlyList<TimelineOrdinalRange> ranges)
            {
                Add(ranges.Count);
                foreach (var r in ranges) Add(r.FirstOrdinal, r.Count);
            }

            void Ranges(IReadOnlyList<ProjectTimelineContentChangeRange> ranges)
            {
                Add(ranges.Count);
                foreach (var r in ranges) Add(r.StartTick, r.EndTick, r.MinimumLane, r.MaximumLane);
            }
        }

        private void Flush()
        {
            _hash.AppendData(_buffer, 0, _bytes);
            _bytes = 0;
        }

        internal string Finish()
        {
            Flush();
            return Convert.ToHexStringLower(_hash.GetHashAndReset());
        }
        public void Dispose() => _hash.Dispose();
    }
}
