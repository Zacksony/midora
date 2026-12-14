using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Midora.Application.Coordination;
using Midora.Common.Coordination;

namespace Midora.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class CoordinationFoundationTests
{
    private static CoordinationKey Key() =>
        CoordinationKey.Resource(new(1, 2, 3), Guid.NewGuid().ToString("N"));

    [Fact]
    public void ScopeSeparatedByPhysicalRootPurposeAndSession()
    {
        StorageIdentity a = new(1, 2, 3), b = new(1, 2, 4);
        Assert.Equal(24, Marshal.SizeOf<StorageIdentity>());
        Assert.NotEqual(CoordinationKey.File(a), CoordinationKey.File(b));
        Assert.NotEqual(CoordinationKey.File(a), CoordinationKey.File(new(4, 2, 3)));
        Assert.NotEqual(CoordinationKey.MusicSlot(a), CoordinationKey.MusicSlot(b));
        Assert.NotEqual(CoordinationKey.MusicSlot(a), CoordinationKey.Resource(a, "slot"));
        Assert.NotEqual(CoordinationKey.Resource(a, "quota"), CoordinationKey.Resource(a, "preferences"));
        Assert.NotEqual(CoordinationKey.Name(a, "p"), CoordinationKey.Name(b, "p"));
        Assert.Equal(CoordinationKey.Name(a, "P.midora"), CoordinationKey.Name(a, "p.MIDORA"));
        Assert.NotEqual(CoordinationKey.File(a).LocatorName(1), CoordinationKey.File(a).LocatorName(2));
    }

    [Fact]
    public void ClaimFailureRollsBackOnlyNewKeysAndReleaseDoesNotAffectNextOwner()
    {
        CoordinationKey[] keys = [Key(), Key()];
        Array.Sort(keys, (x, y) => string.CompareOrdinal(x.Digest, y.Digest));
        using var first = CoordinationLease.TryAcquire(keys[1], keys[1]).Lease;
        Assert.NotNull(first);
        ClaimResult denied = CoordinationLease.TryAcquire(keys[1], keys[0]);
        Assert.Equal(ClaimStatus.Occupied, denied.Status);
        Assert.Equal(keys[1], denied.Conflict);
        Assert.Null(denied.Lease);
        using var unblocked = CoordinationLease.TryAcquire(keys[0]).Lease;
        Assert.NotNull(unblocked);
        Assert.Equal(ClaimStatus.Occupied, CoordinationLease.TryAcquire(keys[1]).Status);
        first.Dispose();
        using var next = CoordinationLease.TryAcquire(keys[1]).Lease;
        Assert.NotNull(next);
        first.Dispose();
        Assert.Equal(ClaimStatus.Occupied, CoordinationLease.TryAcquire(keys[1]).Status);
    }

    [Fact]
    public void ConflictingObjectTypeNeverGrantsOwnership()
    {
        var key = Key();
        using var wrongType = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\Midora.Claim." + key.Digest);
        var result = CoordinationLease.TryAcquire(key);
        Assert.Equal(ClaimStatus.Indeterminate, result.Status);
        Assert.NotNull(result.Error);
        Assert.Null(result.Lease);
    }

    [Fact]
    public async Task CanReleaseOnAnotherThreadAndReacquire()
    {
        var key = Key();
        var start = CoordinationLease.TryAcquire(key);
        Assert.Equal(ClaimStatus.Acquired, start.Status);
        await Task.Run(start.Lease!.Dispose);
        using var next = CoordinationLease.TryAcquire(key).Lease;
        Assert.NotNull(next);
    }

    [Fact]
    public void FileIdentityIsNotAPathOrAContentVersion()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"{Guid.NewGuid():N}.midora");
        var absent = WindowsStorageIdentity.Observe(path);
        Assert.Null(absent.File);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
        file.WriteByte(10);
        var current = WindowsStorageIdentity.Observe(path);
        Assert.Equal(absent.Name, current.Name);
        Assert.Equal(WindowsStorageIdentity.Read(file.SafeFileHandle), current.File);
        file.WriteByte(15);
        file.Flush();
        Assert.Equal(current, WindowsStorageIdentity.Observe(path));
        Assert.Equal(current, WindowsStorageIdentity.Observe(Path.Combine(
            Path.GetDirectoryName(path)!, ".", Path.GetFileName(path))));
    }

    [Fact]
    public void OnlyGenuineMissingLeafIsConsideredUnclaimed()
    {
        Assert.Throws<ArgumentException>(() => WindowsStorageIdentity.Observe(@"relative\test.midora"));
        Assert.Throws<ArgumentException>(() => WindowsStorageIdentity.Observe(@"\\server\share\p.midora"));
        Assert.Throws<ArgumentException>(() => WindowsStorageIdentity.Observe(
            Path.Combine(AppContext.BaseDirectory, "p.midora:stream")));
        Assert.Throws<ArgumentException>(() => WindowsStorageIdentity.Observe(
            Path.Combine(AppContext.BaseDirectory, "p.midora.")));
        Assert.Throws<ArgumentException>(() => WindowsStorageIdentity.Observe(
            Path.Combine(AppContext.BaseDirectory, "p.midora ")));
        Assert.Throws<DirectoryNotFoundException>(() => WindowsStorageIdentity.Observe(
            Path.Combine(AppContext.BaseDirectory, $"{Guid.NewGuid():N}", "p.midora")));
        Assert.Throws<IOException>(() => WindowsStorageIdentity.Observe(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)));
    }

    [Fact]
    public void LocatorAcknowledgesOnlyMatchingBoundedRequests()
    {
        Guid instance = Guid.NewGuid();
        byte[] request = OwnerLocator.CreateRequest(OwnerLocator.Version);
        byte[] reply = OwnerLocator.Respond(request, instance, () => LocateStatus.Located);
        Assert.Equal(new LocateReply(LocateStatus.Located, instance), OwnerLocator.ParseReply(request, reply));
        Assert.Equal(LocateStatus.Busy,
            OwnerLocator.ParseReply(request, OwnerLocator.Respond(request, instance, () => LocateStatus.Busy)).Status);
        Assert.Equal(LocateStatus.ForegroundDenied, OwnerLocator.ParseReply(request,
            OwnerLocator.Respond(request, instance, () => LocateStatus.ForegroundDenied)).Status);
        byte[] unknown = OwnerLocator.CreateRequest(255);
        Assert.Equal(LocateStatus.Incompatible, OwnerLocator.ParseReply(unknown,
            OwnerLocator.Respond(unknown, instance, () => throw new InvalidOperationException())).Status);
        Assert.Equal(LocateStatus.Indeterminate, OwnerLocator.ParseReply(
            OwnerLocator.CreateRequest(OwnerLocator.Version), reply).Status);
        Assert.Equal(LocateStatus.Indeterminate, OwnerLocator.ParseReply(request, reply[..^1]).Status);
        reply[request.Length] = 255;
        Assert.Equal(LocateStatus.Indeterminate, OwnerLocator.ParseReply(request, reply).Status);
    }

    [Fact]
    public void BadRequestsDoNotRunAnyAction()
    {
        byte[] request = OwnerLocator.CreateRequest(OwnerLocator.Version);
        var zeroNonce = (byte[])request.Clone();
        zeroNonce.AsSpan(5).Clear();
        foreach (byte[] bad in new byte[][] { request[..^1], [.. request, 1], zeroNonce, new byte[request.Length] })
            Assert.Throws<InvalidDataException>(() => OwnerLocator.Respond(
                bad, Guid.NewGuid(), () => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task CancelledLookupNeverTakesOrReleasesOwnership()
    {
        CoordinationKey key = Key();
        using var owner = CoordinationLease.TryAcquire(key).Lease;
        Assert.NotNull(owner);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OwnerLocator.LocateAsync(key, TimeSpan.FromSeconds(1), new CancellationToken(true)));
        Assert.Equal(ClaimStatus.Occupied, CoordinationLease.TryAcquire(key).Status);
    }
}
