using Midora.AudioDevice.BassWasapi.Internals;
using Midora.NativeInterops.BassWasapi;

namespace Midora.AudioDevice.BassWasapi.Tests;

public sealed class StoppedOutputSlotTests
{
    private static readonly OutputRequest Default = new(null, 50);
    private static readonly OutputEndpointHint Hint = new(3,
        new("endpoint", "Output", new(48000, 2, AudioSampleFormat.Float32), true), 2);

    [Theory]
    [InlineData(4999, null, 50, false, true)]
    [InlineData(5000, null, 50, false, false)]
    [InlineData(2, "endpoint", 50, false, false)]
    [InlineData(2, null, 25, false, false)]
    [InlineData(2, null, 50, true, false)]
    public void PitchHandoffAlwaysFreesBeforeReturningOnlyCurrentMetadata(
        int age, string? selection, int requestMs, bool invalidated, bool expected)
    {
        var clock = new Clock();
        using var slot = new StoppedOutputSlot<Device>(clock);
        var output = new Device { EndpointHint = Hint, Validate = _ => throw new InvalidOperationException() };
        Assert.True(slot.TryStore(output, Default, clock.GetTimestamp()));
        clock.Advance(age);
        output.ReuseInvalidated = invalidated;
        var hint = slot.ReleaseForPitch(new(selection, requestMs));
        Assert.Equal(expected ? Hint : (OutputEndpointHint?)null, hint);
        Assert.Equal(1, output.Disposals);
        Assert.Null(slot.ReleaseForPitch(Default));
        Assert.Null(slot.Take(Default));
        clock.Fire();
        Assert.Equal(1, output.Disposals);
    }

    [Fact]
    public void PitchReleaseFailureCannotIssueHintOrAllowNextOpen()
    {
        var clock = new Clock();
        var slot = new StoppedOutputSlot<Device>(clock);
        var output = new Device { EndpointHint = Hint, FailFree = true };
        Assert.True(slot.TryStore(output, Default, clock.GetTimestamp()));
        Assert.Throws<MidoraAudioDeviceException>(() => slot.ReleaseForPitch(Default));
        Assert.Throws<InvalidOperationException>(() => slot.Take(Default));
        Assert.Throws<InvalidOperationException>(slot.Dispose);
        Assert.Equal(1, output.Disposals);
    }

    [Fact]
    public void PitchLocatorIsNeverEndpointIdentityOrEvidenceOfTheCurrentDefault()
    {
        const uint enabled = BASSWASAPI.BASS_DEVICE_ENABLED;
        const uint normal = enabled | BASSWASAPI.BASS_DEVICE_DEFAULT;
        static bool Match(string? requested = null, string? id = "endpoint", uint flags = normal,
            uint rate = 48000, uint mix = 2) =>
            BassWasapiOutputDeviceFactory.MatchesHandoff(Hint, requested, flags, id, rate, mix);
        Assert.True(Match());
        Assert.True(Match("endpoint"));
        Assert.False(Match("other"));
        Assert.False(Match(id: "other"));
        Assert.False(Match(id: "Endpoint"));
        Assert.False(Match(id: null));
        Assert.False(Match(flags: enabled));
        Assert.False(Match(flags: normal | BASSWASAPI.BASS_DEVICE_INPUT));
        Assert.False(Match(flags: normal | BASSWASAPI.BASS_DEVICE_LOOPBACK));
        Assert.False(Match(flags: normal | BASSWASAPI.BASS_DEVICE_DISABLED));
        Assert.False(Match(flags: normal | BASSWASAPI.BASS_DEVICE_UNPLUGGED));
        Assert.False(Match(rate: 44100));
        Assert.False(Match(mix: 6));
        var fallback = Hint with { Info = Hint.Info with { IsSystemDefault = false } };
        Assert.False(BassWasapiOutputDeviceFactory.MatchesHandoff(fallback, null, enabled, "endpoint", 48000, 2));
        Assert.True(BassWasapiOutputDeviceFactory.MatchesHandoff(fallback, "endpoint", enabled, "endpoint", 48000, 2));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(200, true)]
    [InlineData(2000, true)]
    [InlineData(4999, true)]
    [InlineData(5000, false)]
    [InlineData(5001, false)]
    [InlineData(120000, false)]
    public void CheckoutUsesOriginalStopNotPollingOrFinalization(int milliseconds, bool expected)
    {
        Clock clock = new();
        using var slot = new StoppedOutputSlot<Device>(clock);
        var device = new Device();
        var stopped = clock.GetTimestamp();
        clock.Advance(milliseconds / 2);
        bool stored = slot.TryStore(device, Default, stopped);
        Assert.Equal(milliseconds / 2 < 5000, stored);
        if (!stored) device.Dispose(); // owner never changed
        slot.Poll();
        if (stored) Assert.Equal(5000 - milliseconds / 2, clock.Due.TotalMilliseconds);
        clock.Advance(milliseconds - milliseconds / 2);
        Device? result = slot.Take(Default);
        Assert.Equal(expected, ReferenceEquals(device, result));
        Assert.Equal(expected ? 0 : 1, device.Disposals);
        Assert.Null(slot.Take(Default));
        result?.Dispose();
    }

    [Fact]
    public void EarlyTimerAndStaleQueuedTimerCannotCloseLaterGeneration()
    {
        var clock = new Clock();
        var slot = new StoppedOutputSlot<Device>(clock);
        Device device = new();
        Assert.True(slot.TryStore(device, Default, clock.GetTimestamp()));
        clock.Advance(4999);
        clock.Fire();
        Assert.Equal(1, clock.Due.TotalMilliseconds);
        Assert.Same(device, slot.Take(Default));
        clock.Advance(1);
        clock.Fire();
        Assert.Equal(0, device.Disposals);
        Assert.True(slot.TryStore(device, Default, clock.GetTimestamp()));
        clock.Advance(300);
        clock.Fire();
        Assert.Equal(4700, clock.Due.TotalMilliseconds);
        Assert.Equal(0, device.Disposals);
        clock.Advance(4700);
        clock.Fire();
        Assert.Equal(1, device.Disposals);
        slot.Dispose();
        clock.Fire();
        Assert.Equal(1, device.Disposals);
    }

    [Theory]
    [InlineData(null, "A", 50)]
    [InlineData("A", null, 50)]
    [InlineData("A", "a", 50)]
    [InlineData("A", "B", 50)]
    [InlineData(null, null, 5)]
    [InlineData("A", "A", 200)]
    public void PolicyEndpointOrBufferChangeAlwaysReleases(string? previous, string? next, int request)
    {
        var clock = new Clock();
        using var slot = new StoppedOutputSlot<Device>(clock);
        var device = new Device { Validate = _ => throw new InvalidOperationException() };
        Assert.True(slot.TryStore(device, new(previous, 50), clock.GetTimestamp()));
        Assert.Null(slot.Take(new(next, request)));
        Assert.Equal(1, device.Disposals);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("A", false)]
    public void ExpiryDuringRevalidationPreventsCheckout(string? id, bool expectedDefault)
    {
        var clock = new Clock();
        using var slot = new StoppedOutputSlot<Device>(clock);
        var request = new OutputRequest(id, 5);
        var device = new Device
        {
            Validate = followsDefault =>
            {
                Assert.Equal(expectedDefault, followsDefault);
                clock.Advance(1);
                return true;
            }
        };
        Assert.True(slot.TryStore(device, request, clock.GetTimestamp()));
        clock.Advance(4999);
        Assert.Null(slot.Take(request));
        Assert.Equal(1, device.Disposals);
    }

    [Fact]
    public void InvalidationAndTwoHostsAreIndependent()
    {
        var left = new Clock();
        var right = new Clock();
        using var a = new StoppedOutputSlot<Device>(left);
        using var b = new StoppedOutputSlot<Device>(right);
        Device old = new(), fresh = new(), other = new();
        Assert.True(a.TryStore(old, Default, left.GetTimestamp()));
        Assert.True(b.TryStore(other, Default, right.GetTimestamp()));
        Assert.Throws<InvalidOperationException>(() => a.TryStore(fresh, Default, left.GetTimestamp()));
        old.ReuseInvalidated = true;
        a.Poll();
        Assert.Equal(1, old.Disposals);
        Assert.False(a.TryStore(old, Default, left.GetTimestamp()));
        Assert.True(a.TryStore(fresh, Default, left.GetTimestamp()));
        fresh.Validate = _ => false;
        Assert.Null(a.Take(Default));
        Assert.Equal(1, fresh.Disposals);
        a.Release();
        Assert.Same(other, b.Take(Default));
        b.Dispose();
        Assert.Equal(0, other.Disposals);
        other.Dispose();
    }

    [Fact]
    public void TimerFailureNeverEscapesThreadPoolOrPermitsAnotherOpen()
    {
        var clock = new Clock();
        var slot = new StoppedOutputSlot<Device>(clock);
        var device = new Device { FailFree = true };
        Assert.True(slot.TryStore(device, Default, clock.GetTimestamp()));
        clock.Advance(5000);
        clock.Fire();
        Assert.Equal(1, device.Disposals);
        var error = Assert.Throws<InvalidOperationException>(slot.Poll);
        Assert.IsType<MidoraAudioDeviceException>(error.InnerException);
        Assert.Contains("42", error.InnerException.Message);
        Assert.Throws<InvalidOperationException>(() => slot.Take(Default));
        Assert.Throws<InvalidOperationException>(slot.Dispose);
        clock.Fire();
        Assert.Equal(1, device.Disposals);
    }

    [Fact]
    public async Task RacingDeadlineAndStartNeverDoubleOwnOrFreeAnActiveDevice()
    {
        var clock = new Clock();
        using var slot = new StoppedOutputSlot<Device>(clock);
        for (int i = 0; i < 1024; i++)
        {
            Device device = new();
            Assert.True(slot.TryStore(device, Default, clock.GetTimestamp()));
            clock.Advance(4999);
            Task timer = Task.Run(() => { clock.Advance(1); clock.Fire(); });
            Device? active = slot.Take(Default);
            await timer;
            Assert.Equal(active is null ? 1 : 0, device.Disposals);
            active?.Dispose();
            Assert.Equal(1, device.Disposals);
        }
    }

    [Fact]
    public async Task FinalStatusWaitsForInFlightFreeAndObservesItsFailure()
    {
        var clock = new Clock();
        var slot = new StoppedOutputSlot<Device>(clock);
        using var insideFree = new ManualResetEventSlim();
        using var finishFree = new ManualResetEventSlim();
        using var polling = new ManualResetEventSlim();
        var device = new Device
        {
            FailFree = true,
            OnDispose = () =>
            {
                insideFree.Set();
                if (!finishFree.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }
        };
        Assert.True(slot.TryStore(device, Default, clock.GetTimestamp()));
        clock.Advance(5000);
        Task timer = Task.Factory.StartNew(clock.Fire, TaskCreationOptions.LongRunning);
        Assert.True(insideFree.Wait(TimeSpan.FromSeconds(5)));
        var terminal = Task.Factory.StartNew(() =>
        {
            polling.Set();
            return Record.Exception(slot.Poll);
        }, TaskCreationOptions.LongRunning);
        try
        {
            Assert.True(polling.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotSame(terminal, await Task.WhenAny(terminal, Task.Delay(50)));
        }
        finally
        {
            finishFree.Set();
            await timer;
        }
        var observed = Assert.IsType<InvalidOperationException>(await terminal);
        Assert.IsType<MidoraAudioDeviceException>(observed.InnerException);
        Assert.Throws<InvalidOperationException>(slot.Dispose);
        Assert.Equal(1, device.Disposals);
    }

    [Fact]
    public void SchedulingFailureLeavesExactlyOneOwner()
    {
        var clock = new Clock();
        using var slot = new StoppedOutputSlot<Device>(clock);
        Device original = new(), retained = new();
        clock.RefuseChange = true;
        Assert.Throws<InvalidOperationException>(() => slot.TryStore(original, Default, clock.GetTimestamp()));
        Assert.Null(slot.Take(Default));
        Assert.Equal(0, original.Disposals);
        original.Dispose();
        clock.RefuseChange = false;
        Assert.True(slot.TryStore(retained, Default, clock.GetTimestamp()));
        clock.RefuseChange = true;
        Assert.Throws<InvalidOperationException>(() => slot.Take(Default));
        slot.Release();
        clock.Fire();
        Assert.Equal(1, retained.Disposals);
        Assert.Equal(1, original.Disposals);
    }

    private sealed class Device : IStoppedOutput
    {
        public OutputEndpointHint? EndpointHint { get; init; }
        public bool ReuseInvalidated { get; set; }
        internal bool FailFree { get; init; }
        public bool CleanupFaulted => Disposals != 0 && FailFree;
        public int CleanupErrorCode => 42;
        internal Func<bool, bool> Validate { get; set; } = _ => true;
        public bool CanReserveAgain(bool followDefault) => Validate(followDefault);
        public int Disposals;
        internal Action? OnDispose { get; init; }
        public void Dispose()
        {
            Interlocked.Increment(ref Disposals);
            OnDispose?.Invoke();
        }
    }

    private sealed class Clock : TimeProvider, ITimer
    {
        private long _now;
        private TimerCallback? _callback;
        private object? _state;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Volatile.Read(ref _now);
        internal bool RefuseChange { get; set; }
        internal TimeSpan Due { get; private set; }
        internal void Advance(int ms) => Interlocked.Add(ref _now, ms);
        internal void Fire() => _callback!(_state);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = callback;
            _state = state;
            Change(dueTime, period);
            return this;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            if (RefuseChange) return false;
            Due = dueTime;
            return true;
        }

        public void Dispose() { }
        public ValueTask DisposeAsync() => default;
    }
}
