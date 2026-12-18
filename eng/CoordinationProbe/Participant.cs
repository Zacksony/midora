using System.ComponentModel;
using System.IO.Pipes;
using Midora.Application;
using Midora.Application.Coordination;
using Midora.Common.Coordination;
using Midora.Common;

namespace Midora.CoordinationProbe;

internal sealed class Participant(Fixtures files, int role) : IAsyncDisposable
{
    private readonly Guid _instance = Guid.NewGuid();
    private readonly Dictionary<string, CoordinationLease> _held = new(StringComparer.Ordinal);
    private FileStream? _reader;
    private NamedPipeServerStream? _server;
    private Task? _service;
    private SingleApplicationInstanceCoordinator? _legacy;
    private readonly ProjectParticipant _projects = new(files);

    private string LegacyId => "Midora.Portable." + MidoraProgramData.Resolve(Root).SingleInstanceScope;
    private string Root => files.Installation(role);
    private static ProjectCoordinates Observe(string path) => WindowsStorageIdentity.Observe(path);

    internal async Task RunAsync()
    {
        files.Verify();
        using var barrier = EventWaitHandle.OpenExisting(files.Barrier);
        using var resources = new ResourceParticipant(Root, role, barrier);
        using var music = new MusicParticipant(files.A, barrier);
        // The older music scenarios intentionally share A, regardless of participant role.
        // Scope checks must instead use this process's own physical installation.
        using var localMusic = new MusicParticipant(Root, barrier);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        Console.WriteLine($"READY {_instance:N} {WindowsStorageIdentity.DirectoryId(Root).Token}");
        while (await Console.In.ReadLineAsync().WaitAsync(timeout.Token) is { } command)
        {
            // Bound each request and the subsequent idle wait, not the lifetime of a healthy session.
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            if (command == "exit")
                break;
            try
            {
                if (command.StartsWith("bulk ", StringComparison.Ordinal))
                {
                    // Large spilled edits are bounded by the controller's
                    // 600 s deadline; start the idle deadline after the edit.
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    Console.WriteLine("ACK");
                    Console.WriteLine(command == "bulk retained" ? BulkProbe.RetentionSample()
                        : BulkProbe.Measure(MidoraProgramData.Resolve(Root), command[5..], files));
                    timeout.CancelAfter(TimeSpan.FromMinutes(4));
                    continue;
                }
                if (command.StartsWith("local-music-", StringComparison.Ordinal))
                {
                    Console.WriteLine(localMusic.Execute(command[12..]));
                    continue;
                }
                if (command.StartsWith("music-", StringComparison.Ordinal))
                {
                    Console.WriteLine(music.Execute(command[6..]));
                    continue;
                }
                if (command.StartsWith("resource-", StringComparison.Ordinal))
                {
                    Console.WriteLine(resources.Execute(command[9..]));
                    continue;
                }
                if (command is "race" or "race-create" or "race-copy" or "race-open")
                {
                    Console.WriteLine("ARMED");
                    if (!barrier.WaitOne(TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("Start barrier was never released.");
                    command = command == "race" ? "p" : "editor-" + command[5..];
                }
                string result = command.StartsWith("editor-", StringComparison.Ordinal)
                    ? await _projects.ExecuteAsync(command[7..], timeout.Token)
                    : await ExecuteAsync(command, timeout.Token);
                Console.WriteLine(result);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
            {
                // IOException(inner: Win32Exception) otherwise reports COR_E_IO
                // (5664), hiding a sharing violation, missing file, etc. Report
                // only the native code and method names, not paths or payloads.
                int code = ex.GetBaseException() is Win32Exception w ? w.NativeErrorCode : ex.HResult & 0xffff;
                if (code != 32 || command.StartsWith("music-fault ", StringComparison.Ordinal))
                {
                    string calls = string.Join(" <- ", new System.Diagnostics.StackTrace(ex, false)
                        .GetFrames().Take(6).Select(frame => frame.GetMethod()?.Name));
                    Console.Error.WriteLine($"{command}: {ex.GetType().Name} {code} at {calls}");
                }
                Console.WriteLine($"ERROR {ex.GetType().Name} {code}");
            }
        }
    }

    private string Claim(string name, params ReadOnlySpan<CoordinationKey> keys)
    {
        ClaimResult result = CoordinationLease.TryAcquire(keys);
        if (result.Error != null)
            throw result.Error;
        if (result.Lease is { } lease)
            _held.Add(name, lease);
        return result.Status.ToString();
    }

    private async Task<string> ExecuteAsync(string command, CancellationToken token)
    {
        switch (command)
        {
            case "p": return Claim(command, Observe(files.P).Keys);
            case "p-name": return Claim(command, Observe(files.P).Name);
            case "alias-object": return Claim(command, CoordinationKey.File(Observe(files.Alias).File!.Value));
            case "staged-object":
                string staged = Directory.EnumerateFiles(files.Base, ".*.midora-temp-*").Single();
                return Claim(command, CoordinationKey.File(Observe(staged).File!.Value));
            case "p-object": return Claim(command, CoordinationKey.File(Observe(files.P).File!.Value));
            case "first": return Claim(command, Observe(Path.Combine(files.B, "first.midora")).Keys);
            case "first-object": return Claim(command, CoordinationKey.File(
                Observe(Path.Combine(files.B, "first.midora")).File!.Value));
            case "alias": return Claim(command, Observe(files.Alias).Keys);
            case "q": return Claim(command, Observe(files.Q).Keys);
            case "next": return Claim(command, Observe(files.Next).Keys);
            case "slot": return Claim(command, CoordinationKey.MusicSlot(WindowsStorageIdentity.DirectoryId(Root)));
            case "quota": return Claim(command, CoordinationKey.Resource(WindowsStorageIdentity.DirectoryId(Root), "quota"));
            case "release":
                foreach (CoordinationLease lease in _held.Values)
                    lease.Dispose();
                _held.Clear();
                return "OK";
            case "listen":
            case "deny":
            case "listen-for-offer":
            case "busy":
                if (!_held.ContainsKey("p"))
                    throw new InvalidOperationException("No corresponding lease.");
                _server = OwnerLocator.Listen(Observe(files.P).Name);
                _service = OwnerLocator.ServeOnceAsync(_server, _instance, () =>
                {
                    if (command == "busy") return LocateStatus.Busy;
                    if (command == "deny") return LocateStatus.ForegroundDenied;
                    if (command != "listen-for-offer") return LocateStatus.Located;
                    using var offered = EventWaitHandle.OpenExisting(files.Barrier);
                    return offered.WaitOne(0) ? LocateStatus.Located : LocateStatus.ForegroundDenied;
                }, token);
                return "Listening";
            case "served":
                try { await _service!; }
                finally { _server!.Dispose(); }
                return "OK";
            case "locate":
            case "other-version":
            case "unreachable":
                var reply = await OwnerLocator.LocateAsync(Observe(files.P).Name,
                    TimeSpan.FromMilliseconds(command == "unreachable" ? 200 : 3000), token,
                    command == "other-version" ? (byte)255 : OwnerLocator.Version);
                return reply.Error is { } error
                    ? $"{reply.Status} {error}" : $"{reply.Status} {reply.Instance:N}";
            case "cancel-listener":
                _server!.Dispose();
                try { await _service!; }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
                return "OK";
            case "legacy":
                var result = await SingleApplicationInstanceCoordinator.StartOrForwardAsync(
                    LegacyId, new ApplicationStartupRequest(Root, ["test"]), cancellationToken: token);
                _legacy = result.PrimaryInstance;
                return result.Outcome.ToString();
            case "legacy-marker":
                using (var marker = new Mutex(false, SingleApplicationInstanceCoordinator.CreateMutexName(
                    SingleApplicationInstanceCoordinator.CreateObjectSuffix(LegacyId)), out bool created))
                    return created ? "Missing" : "Present";
            case "received":
                var message = await _legacy!.ReceiveAsync(token);
                return message.Arguments.Single();
            case "pin":
                using (var index = File.OpenRead(files.Current))
                {
                    if (index.ReadByte() != 'X')
                        throw new InvalidDataException();
                    _reader = File.Open(files.X, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                return "Pinned";
            case "unpin":
                using (var text = new StreamReader(_reader!))
                    return await text.ReadToEndAsync(token);
            case "reclaim":
                File.Delete(files.X);
                return "OK";
            case "read":
                return File.ReadAllText(files.Current) == "Y" ? File.ReadAllText(files.Y) : "Old";
            case "replace-index":
                File.Replace(files.Index, files.Current, null);
                return "OK";
            case "move-index":
                File.Move(files.Index, files.Current, true);
                return "OK";
            default: throw new InvalidDataException("Unknown probe command.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _projects.Dispose();
        _reader?.Dispose();
        _server?.Dispose();
        if (_legacy != null)
            await _legacy.DisposeAsync();
        foreach (CoordinationLease lease in _held.Values)
            lease.Dispose();
    }
}
