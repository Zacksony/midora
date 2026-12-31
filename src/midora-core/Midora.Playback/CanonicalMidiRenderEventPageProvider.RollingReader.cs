using Midora.Audio;
using Midora.Domain;

namespace Midora.Playback;

internal sealed partial class CanonicalMidiRenderEventPageProvider
{
    IRollingMidiEventReader IRollingMidiEventSource.OpenReader(long maximumWindowFrames) =>
        new RollingReader(this, maximumWindowFrames) { FirstRequest = true };

    // Owner: a single event producer, not the immutable provider or the Worker.
    // Reuse a position within pages already reached by real requests. Extending
    // a small request by another window would go *beyond* Target High at steady
    // state. No private event suffix, widened interval or delayed publication.
    internal sealed class RollingReader : IRollingMidiEventReader
    {
        private readonly CanonicalMidiRenderEventPageProvider _provider;
        private readonly long _maximumFrames;
        private MidiRenderEventDemandSnapshot? _demand;
        private long _nextFrame = -1;
        private long _until;
        private long _queries, _pages, _empty, _invalidations;
        internal readonly HashSet<MidoraId> Selected = [];
        internal readonly HashSet<MidoraId> ControlsOnly = [];
        internal readonly PureMidiContentPack.EndpointReader Endpoints;
        internal bool FirstRequest { get; set; }

        internal RollingReader(CanonicalMidiRenderEventPageProvider provider, long maximumWindowFrames,
            int capacity = 8_192)
        {
            _provider = provider;
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWindowFrames);
            _maximumFrames = Math.Min(maximumWindowFrames, Math.Max(1, provider._sampleRate / 4));
            Endpoints = new(capacity);
        }

        public RollingMidiReadStatistics Statistics => new(
            _queries, _pages, Endpoints.Lookups, Endpoints.PageRequests,
            Endpoints.Reuses, Endpoints.Merges, Endpoints.Overflows, _empty,
            Endpoints.PeakPositions, _invalidations, Endpoints.ColdPages, Endpoints.ColdBytes, Endpoints.ColdLanes);

        public void Reset()
        {
            FirstRequest = false;
            _nextFrame = -1;
            _demand = null;
            Selected.Clear();
            ControlsOnly.Clear();
            Endpoints.Reset();
        }

        public IEnumerable<ScheduledPortMidiMessage> Query(long startFrame, long endFrame,
            MidiRenderEventDemandSnapshot demand, int demandedSources, CancellationToken cancellationToken)
        {
            bool first = FirstRequest;
            FirstRequest = false;
            bool success = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (startFrame < 0 || startFrame >= endFrame || endFrame > _provider._totalFrames)
                    throw new ArgumentOutOfRangeException(nameof(startFrame));
                if (demandedSources == 0)
                {
                    Reset();
                    success = true;
                    yield break;
                }
                // Never retain a second unbounded copy of a very large
                // source set. The regular exact reader already handles it.
                if (demandedSources > 8192)
                {
                    Reset();
                    _queries++;
                    foreach (var item in _provider.Query(startFrame, endFrame, demand, cancellationToken))
                        yield return item;
                    success = true;
                    yield break;
                }
                if (_nextFrame != startFrame || !ReferenceEquals(_demand, demand) || endFrame > _until)
                {
                    if (_demand is not null) _invalidations++;
                    Reset();
                    long limit = startFrame + Math.Min(_maximumFrames, _provider._totalFrames - startFrame);
                    _until = demand.NextBoundary(startFrame, limit);
                    _demand = demand;
                    _pages++;
                    foreach ((MidoraId id, int index) in _provider._sourceIndices)
                    {
                        if (!demand.MayDemandSource(index, startFrame, endFrame)) continue;
                        Selected.Add(id);
                        if (!demand.IsNoteSourceEnabled(index)) ControlsOnly.Add(id);
                    }
                }
                _nextFrame = -1; // disposing a partially read window cannot advance the cursor
                if (Selected.Count != 0)
                {
                    Endpoints.CanBatch = first && startFrame == 0 && endFrame <= _until;
                    _queries++;
                    bool any = false;
                    foreach (var item in _provider.QueryCore(startFrame, endFrame, demand, cancellationToken,
                        reader: this))
                    {
                        any = true;
                        yield return item;
                    }
                    if (!any) _empty++;
                }
                success = true;
                _nextFrame = endFrame;
            }
            finally
            {
                Endpoints.ReleaseBatch();
                if (!success || endFrame >= _until) Reset();
            }
        }
    }
}
