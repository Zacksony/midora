using Midora.AudioDevice.BassWasapi.Internals;
using Xunit;

namespace Midora.AudioDevice.BassWasapi.Tests;

public sealed class OutputCallbackOwnerTests
{
    private sealed class TestTarget;

    [Fact]
    public void OldCookieNeverRebindsAndIndependentOwnerIsNotLost()
    {
        using var first = new OutputCallbackOwner<TestTarget>(new());
        using var other = new OutputCallbackOwner<TestTarget>(new());
        first.Dispose();
        for (int i = 0; i < 128; i++)
        {
            using var next = new OutputCallbackOwner<TestTarget>(new());
            Assert.NotEqual(first.Token, next.Token);
            Assert.Null(OutputCallbackOwner<TestTarget>.Enter(first.Token));
            Assert.Null(OutputCallbackOwner<TestTarget>.Enter(0));
            Assert.Null(OutputCallbackOwner<TestTarget>.Enter(-1));
            Check(other);
            Check(next);
        }

        static void Check(OutputCallbackOwner<TestTarget> owner)
        {
            var held = OutputCallbackOwner<TestTarget>.Enter(owner.Token);
            try { Assert.Same(owner.Target, held?.Target); }
            finally { held?.Exit(); }
        }
    }

    [Fact]
    public async Task RetiringOwnerRejectsLateCallbackAndWaitsForBothReaders()
    {
        using var owner = new OutputCallbackOwner<TestTarget>(new());
        var read = OutputCallbackOwner<TestTarget>.Enter(owner.Token);
        var notify = OutputCallbackOwner<TestTarget>.Enter(owner.Token);
        Task drained = Task.Run(owner.Dispose);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => owner.Retired, TimeSpan.FromSeconds(5)));
            Assert.Null(OutputCallbackOwner<TestTarget>.Enter(owner.Token));
            Assert.False(drained.IsCompleted);
            notify!.Exit();
            notify = null;
            Assert.False(drained.IsCompleted);
        }
        finally
        {
            notify?.Exit();
            read?.Exit();
        }
        await drained.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(OutputCallbackOwner<TestTarget>.Enter(owner.Token));
    }

    [Fact]
    public void ReadingAndRejectingCallbacksDoNotAllocate()
    {
        using var current = new OutputCallbackOwner<TestTarget>(new());
        int valid = 0;
        var token = current.Token;
        OutputCallbackOwner<TestTarget>.Enter(token)!.Exit();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8192; i++)
        {
            var entry = OutputCallbackOwner<TestTarget>.Enter(i % 2 == 0 ? token : -1);
            if (entry is null) continue;
            valid++;
            entry.Exit();
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(4096, valid);
    }
}
