using Midora.Audio;

// Test program only: observe the existing Watch samples. Do not poll the
// device, create another thread or put tracing in any callback.
internal sealed class PlaybackSupplyWatch
{
    public readonly record struct Point(double At, long Position, long Rendered, long Under, int State);
    public readonly record struct Gap(Point Before, Point After);
    private int _count;
    private Point _first, _last, _lastAdvance;
    private Gap? _longestRead, _longestPlay, _longestRender, _firstUnder;
    private Point _lastRender;

    public void Observe(double now, AudioWorkerStatus status)
    {
        // Final Stop resets positions; never mistake that for a playback stall.
        if (status.State is not (AudioWorkerState.Playing or AudioWorkerState.Buffering or AudioWorkerState.Completed))
            return;
        Point point = new(now, status.PositionFrame, status.RenderPositionFrame, status.UnderrunCount, (int)status.State);
        if (_count++ == 0)
        {
            _first = _lastAdvance = _lastRender = point;
        }
        else
        {
            RetainLongest(ref _longestRead, _last, point);
            if (point.Position != _lastAdvance.Position)
            {
                RetainLongest(ref _longestPlay, _lastAdvance, point);
                _lastAdvance = point;
            }
            if (point.Rendered != _lastRender.Rendered)
            {
                RetainLongest(ref _longestRender, _lastRender, point);
                _lastRender = point;
            }
        }
        if (point.Under > 0) _firstUnder ??= new(_count == 1 ? point : _last, point);
        _last = point;
    }

    private static void RetainLongest(ref Gap? longest, Point before, Point after)
    {
        if (longest is not Gap g || after.At - before.At > g.After.At - g.Before.At)
            longest = new(before, after);
    }

    // Only called once the observer has joined.
    public object Result() => new
    {
        samples = _count, first = _first, last = _last,
        observer = _longestRead, play = _longestPlay, render = _longestRender,
        firstUnder = _firstUnder
    };
}
