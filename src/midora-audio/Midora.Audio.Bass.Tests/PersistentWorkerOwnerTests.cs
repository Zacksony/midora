using System.Diagnostics;
using System.Runtime.Versioning;

namespace Midora.Audio.Bass.Tests;

[SupportedOSPlatform("windows")]
public class PersistentWorkerOwnerTests
{
    [Fact]
    public void OwnerMustMatchTheEntireProcessIdentity()
    {
        using var current = Process.GetCurrentProcess();
        long created = current.StartTime.ToUniversalTime().Ticks;
        Assert.Throws<InvalidDataException>(() => new PersistentWorkerOwner(current.Id, created - 1));
        using var owner = new PersistentWorkerOwner(current.Id, created);
        for (int i = 0; i < 512; ++i) owner.ThrowIfExited(force: true);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; ++i) owner.ThrowIfExited(force: true);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
    }

    [Fact]
    public void PinnedOwnerSignalsEvenWhenTheJobIsUnavailable()
    {
        using var parent = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ArgumentList = { "/d", "/q", "/c", "set /p answer=" },
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        try
        {
            using var owner = new PersistentWorkerOwner(parent.Id, parent.StartTime.ToUniversalTime().Ticks);
            Assert.False(owner.HasExited(force: true));
            parent.StandardInput.Close();
            Assert.True(parent.WaitForExit(5000));
            Assert.True(SpinWait.SpinUntil(() => owner.HasExited(), TimeSpan.FromSeconds(2)));
            Assert.Throws<OperationCanceledException>(() => owner.ThrowIfExited(force: true));
        }
        finally
        {
            parent.StandardInput.Close();
            parent.WaitForExit(5000);
        }
    }
}
