using System.Windows.Threading;

// Diagnostic-only desktop companion. No reflection into Dispatcher operations,
// no hook on the producer, device or Worker, and no change to the polling interval.
static partial class StartupCases
{
    private sealed class StopWatchpoints : IDisposable
    {
        private readonly PlaybackController _controller;
        private readonly Dispatcher _dispatcher;
        private readonly Slice[] _slices = new Slice[512];
        private DispatcherOperation? _running;
        private int _count;
        private bool _invalid;
        private long _start;
        private DispatcherPriority _priority;
        internal long Retiring, Unlocked, InputStart;

        internal readonly record struct Slice(int Priority, long Start, long End);

        internal StopWatchpoints(PlaybackController controller, Dispatcher dispatcher)
        {
            _controller = controller;
            _dispatcher = dispatcher;
            _controller.StateChanged += Capture;
            dispatcher.Hooks.OperationStarted += Begin;
            dispatcher.Hooks.OperationCompleted += End;
        }

        private void Capture(object? sender, EventArgs args)
        {
            if (_controller.State == PlaybackState.Stopping)
                Interlocked.CompareExchange(ref Retiring, Stopwatch.GetTimestamp(), 0);
            if (_controller.State == PlaybackState.Stopped)
                Interlocked.CompareExchange(ref Unlocked, Stopwatch.GetTimestamp(), 0);
        }

        private bool _tracking;
        internal void Arm() => _tracking = true;

        private void Begin(object? sender, DispatcherHookEventArgs e)
        {
            if (!_tracking) return;
            if (_running != null) _invalid = true;
            _running = e.Operation;
            _priority = e.Operation.Priority;
            _start = Stopwatch.GetTimestamp();
        }

        private void End(object? sender, DispatcherHookEventArgs e)
        {
            // The Play click itself began before Arm().
            if (!_tracking || _running == null) return;
            long end = Stopwatch.GetTimestamp();
            if (_running != e.Operation || _count == _slices.Length) _invalid = true;
            else _slices[_count++] = new((int)_priority, _start, end);
            _running = null;
        }

        internal void Arrived()
        {
            if (_running == null || _priority != DispatcherPriority.Input) _invalid = true;
            InputStart = _start;
            _tracking = false;
            _running = null;
            Detach();
        }

        private void Detach()
        {
            _dispatcher.Hooks.OperationStarted -= Begin;
            _dispatcher.Hooks.OperationCompleted -= End;
        }

        internal Slice[] Snapshot() => _invalid || _tracking
            ? throw new InvalidOperationException("Nested, incomplete or excessive input probe activity.")
            : _slices[.._count];

        public void Dispose()
        {
            _controller.StateChanged -= Capture;
            Detach();
        }
    }
}
