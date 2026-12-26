using System.Windows.Threading;
using Midora.Compiler;

namespace Midora.Desktop;

/// <summary>One serial producer, one replaceable pending request, one explicit preview owner.</summary>
internal interface IInstrumentPresetAuditionTarget
{
    void Enter();
    void Exit();
    void Start(Guid owner, InstrumentPresetPreviewRequest request, bool held);
    void Start(Guid owner, InstrumentPresetPreviewRequest request, bool held, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Start(owner, request, held);
    }
    void Stop(Guid owner);
    void Release(Guid owner);
}

internal sealed class InstrumentPresetAuditionSession(IInstrumentPresetAuditionTarget target, Dispatcher dispatcher,
    Action<string?> status)
{
    public InstrumentPresetAuditionSession(DesktopSessionController session, Dispatcher dispatcher, Action<string?> status)
        : this(new DesktopTarget(session), dispatcher, status) { }
    private sealed class DesktopTarget(DesktopSessionController session) : IInstrumentPresetAuditionTarget
    {
        public void Enter() => session.BeginPresetPreviewTransition();
        public void Exit() => session.EndPresetPreviewTransition();
        public void Start(Guid owner, InstrumentPresetPreviewRequest request, bool held) => Start(owner, request, held, default);
        public void Start(Guid owner, InstrumentPresetPreviewRequest request, bool held, CancellationToken cancellationToken) =>
            session.StartInstrumentPresetPreview(owner, request, held, cancellationToken);
        public void Stop(Guid owner) => session.StopInstrumentPresetPreview(owner);
        public void Release(Guid owner) => session.ReleaseInstrumentPresetPreviewKey(owner);
    }
    private readonly object _sync = new();
    private readonly Guid _owner = Guid.NewGuid();
    private Request? _pending;
    private Request? _latest;
    private TaskCompletionSource? _stopping;
    private bool _running;
    private long _revision;
    private bool _closing;

    private sealed class Request(long revision, InstrumentPresetPreviewRequest? value, bool held,
        TaskCompletionSource? completion = null)
    {
        internal long Revision { get; } = revision;
        internal InstrumentPresetPreviewRequest? Value { get; } = value;
        internal bool Held { get; } = held;
        internal TaskCompletionSource? Completion { get; } = completion;
        internal CancellationTokenSource? Starting;
        // P4 needs the input pair for ownership, never for a project-tempo
        // mapping. Keep these times with the admitted key, not in settings.
        internal long PressedAt;
        internal long? ReleasedAt;
        internal bool Released => ReleasedAt.HasValue;
        internal bool Started;
    }

    public long Play(InstrumentPresetPreviewRequest request, bool held, long? inputTimeTicks = null)
    {
        lock (_sync)
        {
            if (_closing || _stopping is not null) return 0;
            Queue(new(++_revision, request, held)
            {
                PressedAt = inputTimeTicks ?? Environment.TickCount64 * TimeSpan.TicksPerMillisecond
            });
            return _revision;
        }
    }

    // A release is state of the exact admitted key, not a new selection.
    public void Release(long? revision = null, long? inputTimeTicks = null)
    {
        lock (_sync)
        {
            if (_latest is not { Held: true, Released: false } key ||
                revision.HasValue && key.Revision != revision.Value) return;
            key.ReleasedAt = inputTimeTicks ?? Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
            if (!key.Started) return; // Drain consumes this immediately after Start.
            _pending = key;
            Schedule();
        }
    }

    public void Stop(long? revision = null)
    {
        lock (_sync)
        {
            if (_closing || _stopping is not null || revision.HasValue && revision.Value != _latest?.Revision) return;
            Queue(new(++_revision, null, false));
        }
    }

    public Task StopAsync() => StopBarrier(close: false);
    public Task CloseAsync() => StopBarrier(close: true);

    private Task StopBarrier(bool close)
    {
        lock (_sync)
        {
            _closing |= close;
            if (_stopping is not null) return _stopping.Task;
            _stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue(new(++_revision, null, false, _stopping));
            return _stopping.Task;
        }
    }

    private void Queue(Request request)
    {
        _latest?.Starting?.Cancel();
        _latest = _pending = request;
        Schedule();
    }

    private void Schedule()
    {
        if (_running) return;
        _running = true;
        _ = Task.Run(Drain);
    }

    private void Drain()
    {
        Exception? failedCleanup = null;
        while (true)
        {
            Request request;
            lock (_sync)
            {
                if (_pending is null) { _running = false; return; }
                request = _pending;
                _pending = null;
            }
            Exception? error = null;
            bool cleaning = false;
            try
            {
                target.Enter();
                try
                {
                    if (!request.Started)
                    {
                        cleaning = true;
                        target.Stop(_owner);
                        cleaning = false;
                        CancellationToken token = default;
                        lock (_sync)
                        {
                            if (request.Revision == _revision && !_closing && request.Value is not null && failedCleanup is null)
                            {
                                request.Starting = new();
                                token = request.Starting.Token;
                            }
                        }
                        if (request.Starting is not null && request.Value is { } value)
                        {
                            target.Start(_owner, value, request.Held, token);
                        }
                    }
                    bool release;
                    lock (_sync)
                    {
                        request.Started = failedCleanup is null;
                        release = request.Started && request.Held && request.Released && request.Revision == _revision && !_closing;
                        if (release) _latest = null;
                    }
                    if (release)
                    {
                        // Ending the old gate is cleanup too. If Close/Stop
                        // or a new key arrives during this call, it must not
                        // overtake a failed release or hide that failure.
                        cleaning = true;
                        target.Release(_owner);
                        cleaning = false;
                    }
                }
                finally { target.Exit(); }
            }
            catch (Exception exception)
            {
                if (exception is not OperationCanceledException || request.Starting?.IsCancellationRequested != true)
                    error = exception;
                if (cleaning)
                    failedCleanup = failedCleanup is null ? exception : new AggregateException(failedCleanup, exception);
            }

            string? message;
            lock (_sync)
            {
                request.Starting?.Dispose();
                request.Starting = null;
                if ((error is not null || failedCleanup is not null) && ReferenceEquals(_latest, request)) _latest = null;
                message = (failedCleanup ?? error)?.Message;
                if (request.Completion is not null)
                {
                    _stopping = null;
                    if (failedCleanup is null && error is null) request.Completion.TrySetResult();
                    else request.Completion.TrySetException((failedCleanup ?? error)!);
                }
                if (request.Revision == _revision) failedCleanup = null;
            }
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) continue;
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                lock (_sync) if (_closing || request.Revision != _revision) return;
                status(message is null ? null : "Preview unavailable: " + message);
            }));
        }
    }
}
