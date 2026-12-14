using System.IO.Pipes;
using Midora.Application.Coordination;
using Midora.Common.Coordination;
using Midora.Persistence;

namespace Midora.Application;

public sealed class ProjectInUseException : IOException
{
    public bool Located { get; }
    internal bool ForegroundDenied { get; }

    private ProjectInUseException(LocateStatus status) : base(status switch
    {
        LocateStatus.Located => "The project is already open. Midora notified its existing window.",
        LocateStatus.ForegroundDenied => "The project is already open, but Windows did not bring its window to the foreground. Switch to it using the taskbar.",
        LocateStatus.Busy => "The project is already open and its window is busy. Try again later.",
        LocateStatus.Incompatible => "The project is open in an incompatible version of Midora.",
        LocateStatus.Unreachable => "The project is in use, but its owner could not be reached. No second copy was opened.",
        _ => "Midora could not safely identify the project owner. The project was not opened."
    })
    {
        Located = status == LocateStatus.Located;
        ForegroundDenied = status == LocateStatus.ForegroundDenied;
    }

    internal static async Task<ProjectInUseException> LocateAsync(ProjectClaimException conflict, CancellationToken token,
        Action<uint>? offerForeground)
    {
        if (!OperatingSystem.IsWindows()) return new(LocateStatus.Indeterminate);
        var reply = await OwnerLocator.LocateAsync(conflict.Key, TimeSpan.FromMilliseconds(650), token,
                offerForeground: offerForeground)
            .ConfigureAwait(false);
        return new(reply.Status);
    }
}

// One listener for each active name and physical identity. A stale listener is retired
// before the underlying claim is given up. Failed location never releases ownership.
internal sealed class ProjectLocation(Func<CancellationToken, LocateStatus> tryActivate)
{
    private static readonly Guid Instance = Guid.NewGuid();
    private readonly Dictionary<CoordinationKey, Listener> _listeners = [];

    internal static bool Matches(ProjectSaveTarget baseline, string path)
    {
        var point = ProjectFileVersion.Observe(path);
        return point.Name == baseline.Coordinates.Name ||
            (point.File is not null && point.File == baseline.Coordinates.File);
    }

    internal void Update(ProjectCoordinates? active)
    {
        var keys = active?.Keys ?? [];
        foreach (var existing in _listeners.Keys.ToArray())
            if (!keys.Contains(existing) && _listeners.Remove(existing, out var old))
                old.Dispose();
        foreach (var key in keys)
            if (!_listeners.ContainsKey(key))
                _listeners.Add(key, new(key, tryActivate));
    }

    private sealed class Listener : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;
        private readonly object _gate = new();
        private NamedPipeServerStream? _server;

        internal Listener(CoordinationKey key, Func<CancellationToken, LocateStatus> activate) =>
            _serving = RunAsync(key, activate, _stop.Token);

        private async Task RunAsync(CoordinationKey key, Func<CancellationToken, LocateStatus> activate, CancellationToken token)
        {
            if (!OperatingSystem.IsWindows()) return;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    NamedPipeServerStream server;
                    lock (_gate)
                    {
                        if (token.IsCancellationRequested) return;
                        _server = server = OwnerLocator.Listen(key);
                    }
                    using (server)
                        await OwnerLocator.ServeOnceAsync(server, Instance,
                            () => token.IsCancellationRequested ? LocateStatus.Busy : activate(token), token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or OperationCanceledException or InvalidOperationException or TimeoutException)
                {
                    if (token.IsCancellationRequested) return;
                    // A client can disconnect before sending its entire request. Do not spin
                    // if the endpoint itself is unavailable.
                    try { await Task.Delay(100, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _stop.Cancel();
                _server?.Dispose();
            }
            _ = _serving.ContinueWith(t => { _ = t.Exception; _stop.Dispose(); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
