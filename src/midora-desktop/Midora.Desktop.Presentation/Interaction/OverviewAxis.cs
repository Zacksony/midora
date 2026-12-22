namespace Midora.Desktop.Presentation.Interaction;

// One pair of values for the entire horizontal axis. Notify only after
// both coordinates are valid, including when the start is near Int64.MaxValue.
public sealed class OverviewAxis
{
    private readonly Action<bool, bool> _notify;

    internal OverviewAxis(long initialSpan, Action<bool, bool> notify)
    {
        Committed = new(0, initialSpan);
        _notify = notify;
    }

    internal OverviewWindow Committed { get; private set; }
    private OverviewWindow? _preview;
    private Action? _cancel;
    internal OverviewWindow Visible => _preview ?? Committed;
    internal bool Previewing => _preview.HasValue;

    internal void Set(OverviewWindow next)
    {
        Cancel();
        var old = Committed;
        Committed = next;
        Changed(old, next);
    }

    internal void Begin(Action cancel)
    {
        Cancel();
        _preview = Committed;
        _cancel = cancel;
    }

    internal void Preview(OverviewWindow next)
    {
        if (_preview is not { } old) return;
        _preview = next;
        Changed(old, next);
    }

    internal void End(bool commit)
    {
        if (_preview is not { } last) return;
        _cancel = null;
        if (commit)
        {
            _preview = null;
            Set(last);
        }
        else
        {
            // The editor registry ignores both preview and rollback notifications.
            _preview = Committed;
            try { Changed(last, Committed); }
            finally { _preview = null; }
        }
    }

    internal void Cancel() => _cancel?.Invoke();

    private void Changed(OverviewWindow old, OverviewWindow next)
    {
        if (old != next) _notify(old.Start != next.Start, old.Span != next.Span);
    }
}
