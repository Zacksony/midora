namespace Midora.Common.Coordination;

internal enum ClaimStatus
{
    Indeterminate,
    Acquired,
    Occupied
}

internal readonly record struct ClaimResult(
    ClaimStatus Status,
    CoordinationLease? Lease,
    CoordinationKey? Conflict = null,
    Exception? Error = null);

/// <summary>
/// Exclusion by existence, NOT by thread ownership. Only the creator keeps its handle.
/// No waiting, even if callers already hold other leases across an async operation.
/// </summary>
internal sealed class CoordinationLease : IDisposable
{
    private Mutex[]? _markers;

    private CoordinationLease(Mutex[] markers) => _markers = markers;

    internal static ClaimResult TryAcquire(params ReadOnlySpan<CoordinationKey> keys)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows coordination is required.");
        if (keys.IsEmpty)
            throw new ArgumentException("Missing coordination keys.", nameof(keys));

        var ordered = keys.ToArray().Distinct().OrderBy(key => key.Digest, StringComparer.Ordinal).ToArray();
        var markers = new Mutex[ordered.Length];
        int count = 0;
        try
        {
            foreach (CoordinationKey key in ordered)
            {
                if (string.IsNullOrEmpty(key.Digest))
                    throw new ArgumentException("Invalid coordination key.", nameof(keys));

                var marker = new Mutex(false, @"Global\Midora.Claim." + key.Digest, out bool created);
                if (!created)
                {
                    marker.Dispose();
                    return new(ClaimStatus.Occupied, null, key);
                }
                markers[count++] = marker;
            }

            var lease = new CoordinationLease(markers);
            count = 0;
            return new(ClaimStatus.Acquired, lease);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return new(ClaimStatus.Indeterminate, null, Error: ex);
        }
        finally
        {
            while (count > 0)
                markers[--count].Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _markers, null) is not { } markers)
            return;
        for (int i = markers.Length - 1; i >= 0; i--)
            markers[i].Dispose();
    }
}
