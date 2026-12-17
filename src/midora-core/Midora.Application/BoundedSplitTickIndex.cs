namespace Midora.Application;

// A split probes each original NoteOn, NoteOff, Channel and Opaque endpoint.
// Never binary-search the scalar spill indexer: every comparison would be a
// separate file read. Store page maxima and one reusable working page. The
// endpoints are usually ordered within a stream, but need not be.
internal sealed class BoundedSplitTickIndex : IDisposable
{
    private readonly BoundedEditRecordStore<long> _ticks;
    private readonly long[] _maxima;
    private readonly long[] _buffer;
    private readonly IDisposable _lease;
    private int _page = -1;

    internal BoundedSplitTickIndex(BoundedEditRecordStore<long> ticks, BoundedEditResources resources,
        CancellationToken token)
    {
        if (!ticks.IsSealed) throw new ArgumentException("Cut ticks must be sealed.", nameof(ticks));
        token.ThrowIfCancellationRequested();
        _ticks = ticks;
        int size = Math.Min(ticks.PageCapacity, ticks.Count);
        _lease = resources.ReserveWorking(checked(((long)size + ticks.PageCount) * sizeof(long)));
        try
        {
            _maxima = new long[ticks.PageCount];
            _buffer = new long[size];
            for (int i = 0; i < ticks.PageCount; ++i)
            {
                token.ThrowIfCancellationRequested();
                Load(i);
                _maxima[i] = _buffer[ticks.GetPageRecordCount(i) - 1];
                if (i == 0) First = _buffer[0];
            }
        }
        catch { _lease.Dispose(); throw; }
    }

    internal long First { get; }
    internal long Last => _maxima[^1];

    internal bool Contains(long tick)
    {
        if (_page < 0 || tick < First || tick > Last) return false;
        if (tick < _buffer[0] || tick > _maxima[_page])
        {
            int index = Array.BinarySearch(_maxima, tick);
            if (index >= 0) return true;
            int page = ~index;
            if (page != _page) Load(page);
        }
        return _buffer.AsSpan(0, _ticks.GetPageRecordCount(_page)).BinarySearch(tick) >= 0;
    }

    private void Load(int page)
    {
        _ticks.CopyPage(page, _buffer);
        _page = page;
    }

    public void Dispose() => _lease.Dispose();
}
