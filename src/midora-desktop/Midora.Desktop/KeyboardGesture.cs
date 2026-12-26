using System.Numerics;
using Midora.Desktop.Presentation.Controls;

namespace Midora.Desktop;

/// <summary>Dispatcher-owned pair. Input ticks use TimeSpan units, not score ticks or device frames.</summary>
internal sealed class KeyboardGesture(object sender, PianoKeyEventArgs down, decimal tempo, int tpqn)
{
    private long? _released;
    internal bool Started { get; set; }
    internal bool Released => _released.HasValue;
    internal bool Matches(object? source, PianoKeyEventArgs up) => ReferenceEquals(sender, source)
        && down.Gesture == up.Gesture && down.Note == up.Note;

    internal void Release(long timestamp) => _released ??= timestamp;
    internal long Length => GateLength(checked(_released!.Value - down.InputTimeTicks), tempo, tpqn);

    internal static long GateLength(long elapsedTicks, decimal bpm, int tpqn)
    {
        if (elapsedTicks < 0 || bpm <= 0 || tpqn <= 0)
            throw new ArgumentException("The keyboard preview input time or tempo is invalid.");
        // Do not round BPM or intermediate products; in particular never
        // convert long.MaxValue (open gate) to a valid final mapping length.
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(bpm, bits);
        BigInteger coefficient = ((BigInteger)(uint)bits[2] << 64)
            | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        var denominator = BigInteger.Pow(10, (bits[3] >> 16) & 0xff) * TimeSpan.TicksPerMinute;
        var length = (elapsedTicks * coefficient * tpqn + denominator / 2) / denominator;
        if (length >= long.MaxValue) throw new OverflowException("Keyboard preview input duration is too long.");
        return Math.Max(1, (long)length);
    }
}
