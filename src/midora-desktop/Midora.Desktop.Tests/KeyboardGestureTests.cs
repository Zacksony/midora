using Midora.Desktop.Presentation.Controls;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed class KeyboardGestureTests
{
    [Theory]
    [InlineData(100, 10_000L, 1)]
    [InlineData(100, 120_000L, 2)]
    [InlineData(100, 125_000L, 3)]
    [InlineData(100, 130_000L, 3)]
    [InlineData(480, 0L, 1)]
    [InlineData(480, 500_000L, 48)]
    [InlineData(480, 5_000_000L, 480)]
    public void OnlyInputTimeAffectsLength(int tpqn, long held, int expected)
    {
        object owner = new();
        var press = new PianoKeyEventArgs(60, 80) { Gesture = 11, InputTimeTicks = 77 };
        var key = new KeyboardGesture(owner, press, 120, tpqn);
        Assert.False(key.Matches(owner, new(60, 80) { Gesture = 10 }));
        Assert.False(key.Matches(new object(), press));
        Assert.True(key.Matches(owner, press));
        key.Release(77 + held);
        key.Release(977777777);
        Assert.Equal(expected, key.Length);
    }

    [Theory]
    [InlineData(100, 99)]
    [InlineData(0x80000000L, 0x7fffffffL)]
    [InlineData(0x100000000L, 0xffffffffL)]
    [InlineData(0x200000010L, 0x200000500L)]
    public void MessageClockSkewCannotAddAnEpoch(long start, long readAt)
    {
        long press = PianoKeyEventArgs.ExpandTimestamp(unchecked((int)start), readAt);
        long release = PianoKeyEventArgs.ExpandTimestamp(unchecked((int)(start + 50)), start + 10000);
        Assert.Equal(start * TimeSpan.TicksPerMillisecond, press);
        Assert.Equal(48, KeyboardGesture.GateLength(release - press, 120, 480));
        // A long hold still uses expanded timestamps, not their 32-bit difference.
        long later = start + (1L << 32) + 50;
        Assert.Equal((later - start) * TimeSpan.TicksPerMillisecond,
            PianoKeyEventArgs.ExpandTimestamp(unchecked((int)later), later + 20) - press);
    }

    [Fact]
    public void WrapAndExactDecimalRateDoNotFallBackToConsumption()
    {
        long then = PianoKeyEventArgs.ExpandTimestamp(-20, 0x100000030);
        long now = PianoKeyEventArgs.ExpandTimestamp(30, 0x100000100);
        Assert.Equal(50 * TimeSpan.TicksPerMillisecond, now - then);
        Assert.Equal(48, KeyboardGesture.GateLength(now - then, 120.001m, 480));
        Assert.Equal(1, KeyboardGesture.GateLength(1, decimal.One, 1));
        Assert.Throws<ArgumentException>(() => KeyboardGesture.GateLength(-1, 120, 480));
        Assert.Throws<OverflowException>(() => KeyboardGesture.GateLength(long.MaxValue, 60, 10_000_000));
        Assert.Equal(long.MaxValue - 1, KeyboardGesture.GateLength(long.MaxValue-1, 60, 10_000_000));
        Assert.Throws<OverflowException>(() => KeyboardGesture.GateLength(long.MaxValue, decimal.MaxValue, 32767));
    }
}
