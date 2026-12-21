using Midora.Domain;

namespace Midora.Application;

/// <summary>
/// Optional, synchronous observer for the desktop's selection-preserving edit.
/// Unlike a result selection this never selects anything. Only definitive
/// removals are reported, not planned targets, hidden objects or replaced roots.
/// Scope never crosses an await or flows to compilation/background workers.
/// </summary>
internal abstract class TimelineRemovalCapture
{
    [ThreadStatic] private static TimelineRemovalCapture? _current;

    // An inner edit without a sink must not leak into an outer transaction.
    internal static Scope Enter(TimelineRemovalCapture? capture)
    {
        var scope = new Scope(_current);
        _current = capture;
        return scope;
    }

    internal readonly ref struct Scope(TimelineRemovalCapture? previous)
    {
        public void Dispose() => _current = previous;
    }

    internal static void Removed(MidoraId id) => _current?.Record(id);
    internal static void Removed(MidoraId owner, MidoraId id) => _current?.Record(owner, id);
    protected virtual void Record(MidoraId owner, MidoraId id) => Record(id);

    internal static void Removed<T>(IReadOnlyCollection<T> values, Func<T, MidoraId> id)
    {
        if (_current is not { } capture) return;
        foreach (var value in values) capture.Record(id(value));
    }

    protected abstract void Record(MidoraId id);
    internal abstract void Prepare(CancellationToken cancellationToken);
    internal abstract void Publish();
}
