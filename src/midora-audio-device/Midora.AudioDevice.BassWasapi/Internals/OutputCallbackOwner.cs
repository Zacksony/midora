namespace Midora.AudioDevice.BassWasapi.Internals;

/// <summary>
/// The native user value is an opaque number, never a dereferenceable
/// handle. Native callbacks arriving after unsuccessful unregistration
/// must not reach an old source or whichever device reused its address.
/// </summary>
internal sealed class OutputCallbackOwner<T> : IDisposable where T : class
{
    // Register/retire on control threads only. In the Worker there is
    // normally exactly one output; separate instances have separate tables.
    private static readonly object Gate = new();
    private static OutputCallbackOwner<T>[] s_active = [];
    private static long s_serial;
    private int _readers;

    internal OutputCallbackOwner(T target)
    {
        Target = target;
        lock (Gate)
        {
            Token = checked((nint)(++s_serial));
            Volatile.Write(ref s_active, [.. s_active, this]);
        }
    }

    internal T Target { get; }
    internal nint Token { get; }
    internal bool Retired => Volatile.Read(ref _readers) < 0;

    // No retry on the consumer side. A reader racing retirement either
    // keeps the control thread here or observes the sign bit and fails.
    internal static OutputCallbackOwner<T>? Enter(nint token)
    {
        foreach (var entry in Volatile.Read(ref s_active))
        {
            if (entry.Token != token) continue;
            if (Interlocked.Increment(ref entry._readers) > 0) return entry;
            entry.Exit();
            break;
        }
        return null;
    }
    internal void Exit() => Interlocked.Decrement(ref _readers);

    public void Dispose()
    {
        lock (Gate)
        {
            if (!Retired)
            {
                Interlocked.Or(ref _readers, int.MinValue);
                Volatile.Write(ref s_active, s_active.Length == 1 ? [] : Array.FindAll(s_active, x => x != this));
            }
        }
        var spin = new SpinWait();
        while (Volatile.Read(ref _readers) != int.MinValue) spin.SpinOnce();
    }
}
