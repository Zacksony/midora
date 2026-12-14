using System.Buffers.Binary;
using Midora.Common.Coordination;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using System.Security.Principal;

namespace Midora.Application.Coordination;

internal enum LocateStatus : byte
{
    Indeterminate,
    Located,
    Busy,
    Incompatible,
    Unreachable,
    // Append only: a v1 reader that does not recognize this reply fails closed.
    ForegroundDenied
}

internal readonly record struct LocateReply(LocateStatus Status, Guid Instance = default, int? Error = null);

/// <summary>
/// A one-shot, same-user/session rendezvous for an already occupied key. No path,
/// arguments, payload or queue. A reply never carries permission to edit.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class OwnerLocator
{
    private const uint Magic = 0x314C444D;
    internal const byte Version = 1;
    private const int RequestSize = 21; // magic, version, request nonce
    private const int ReplySize = RequestSize + 1 + 16;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private static string Endpoint(CoordinationKey key)
    {
        using var process = Process.GetCurrentProcess();
        return key.LocatorName(process.SessionId);
    }

    internal static NamedPipeServerStream Listen(CoordinationKey key) =>
        new(Endpoint(key), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            Options | PipeOptions.FirstPipeInstance, RequestSize, ReplySize);

    internal static async Task ServeOnceAsync(NamedPipeServerStream server,
        Guid instance, Func<LocateStatus> tryLocate, CancellationToken cancellationToken)
    {
        if (instance == Guid.Empty)
            throw new ArgumentException("Missing instance identity.", nameof(instance));
        await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        RequireSameSession(server, server: true);
        byte[] request = new byte[RequestSize];
        await server.ReadExactlyAsync(request, limit.Token).ConfigureAwait(false);
        limit.Token.ThrowIfCancellationRequested();
        await server.WriteAsync(Respond(request, instance, tryLocate), limit.Token).ConfigureAwait(false);
    }

    internal static byte[] CreateRequest(byte version)
    {
        var request = new byte[RequestSize];
        BinaryPrimitives.WriteUInt32LittleEndian(request, Magic);
        request[4] = version;
        Guid.NewGuid().TryWriteBytes(request.AsSpan(5));
        return request;
    }

    internal static byte[] Respond(ReadOnlySpan<byte> request, Guid instance, Func<LocateStatus> tryLocate)
    {
        if (request.Length != RequestSize || BinaryPrimitives.ReadUInt32LittleEndian(request) != Magic ||
            new Guid(request[5..]) == Guid.Empty || instance == Guid.Empty)
            throw new InvalidDataException("Invalid locator request.");

        byte[] frame = new byte[ReplySize];
        request.CopyTo(frame);
        var status = frame[4] != Version ? LocateStatus.Incompatible : tryLocate();
        frame[RequestSize] = (byte)status;
        instance.TryWriteBytes(frame.AsSpan(RequestSize + 1));
        return frame;
    }

    internal static LocateReply ParseReply(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
        if (request.Length != RequestSize || reply.Length != ReplySize ||
            !request.SequenceEqual(reply[..RequestSize]))
            return new(LocateStatus.Indeterminate);
        var status = (LocateStatus)reply[RequestSize];
        Guid instance = new(reply[(RequestSize + 1)..]);
        if (instance == Guid.Empty ||
            status is not (LocateStatus.Located or LocateStatus.Busy or LocateStatus.Incompatible
                or LocateStatus.ForegroundDenied))
            return new(LocateStatus.Indeterminate);
        return new(status, instance);
    }

    internal static async Task<LocateReply> LocateAsync(CoordinationKey key, TimeSpan timeout,
        CancellationToken cancellationToken, byte version = Version, Action<uint>? offerForeground = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromSeconds(5))
            throw new ArgumentOutOfRangeException(nameof(timeout));

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using var client = new NamedPipeClientStream(".", Endpoint(key), PipeDirection.InOut,
                Options, TokenImpersonationLevel.Identification);
            await client.ConnectAsync(limit.Token).ConfigureAwait(false);
            RequireSameSession(client, server: false);
            byte[] request = CreateRequest(version);
            // The requesting desktop can let this pipe's peer bring its own window
            // forward. Never take a PID from a message or grant ASFW_ANY. The
            // owner's response, not the grant, decides whether activation succeeded.
            if (offerForeground != null && version == Version &&
                GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid) &&
                pid is not (0 or uint.MaxValue) && pid != Environment.ProcessId)
            {
                limit.Token.ThrowIfCancellationRequested();
                offerForeground(pid);
            }
            await client.WriteAsync(request, limit.Token).ConfigureAwait(false);
            byte[] reply = new byte[ReplySize];
            await client.ReadExactlyAsync(reply, limit.Token).ConfigureAwait(false);
            return ParseReply(request, reply);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(LocateStatus.Unreachable);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            return new(LocateStatus.Unreachable);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new(LocateStatus.Indeterminate, Error: ex.HResult & 0xffff);
        }
    }

    private static void RequireSameSession(PipeStream stream, bool server)
    {
        bool ok = server
            ? GetNamedPipeClientSessionId(stream.SafePipeHandle, out uint peer)
            : GetNamedPipeServerSessionId(stream.SafePipeHandle, out peer);
        using var process = Process.GetCurrentProcess();
        if (!ok || peer != process.SessionId)
            throw new UnauthorizedAccessException("Cannot verify the locator session.");
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint sessionId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
