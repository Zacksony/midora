using System.Numerics;
using System.Runtime.CompilerServices;

namespace Midora.Domain;

/// <summary>Optional scratch plane for a single piano strip. Indexed by MIDI
/// key (not inverted display row); zero denotes no note. Never stored on a page.</summary>
public sealed class TimelineNoteVelocityColumns
{
    private readonly byte[] _cells;
    private readonly int _width;
    private readonly int _firstKey;

    public TimelineNoteVelocityColumns(int width, int firstKey, int endKey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        if (firstKey < 0 || endKey > 128 || firstKey >= endKey)
            throw new ArgumentOutOfRangeException(nameof(firstKey));
        _firstKey = firstKey;
        _width = width;
        _cells = new byte[checked(width * (endKey - firstKey))];
    }

    public int ByteSize => _cells.Length;
    public ReadOnlySpan<byte> Row(int key) => _cells.AsSpan((key - _firstKey) * _width, _width);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Include(int key, int start, int end, int velocity)
    {
        int offset = (key - _firstKey) * _width;
        var row = _cells.AsSpan(offset + start, end - start);
        byte value = (byte)Math.Clamp(velocity, 1, 127);
        for (int i = 0; i < row.Length; i++) row[i] = Math.Max(row[i], value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Include(int start, int end, ulong low, ulong high, double maximum)
    {
        int velocity = (int)(maximum * 127d + 0.5);
        while (low != 0)
        {
            Include(BitOperations.TrailingZeroCount(low), start, end, velocity);
            low &= low - 1;
        }
        while (high != 0)
        {
            Include(64 + BitOperations.TrailingZeroCount(high), start, end, velocity);
            high &= high - 1;
        }
    }

    internal bool Covers(int column, ulong low, ulong high, double upper)
    {
        int velocity = (int)(upper * 127d + .5);
        return CoversHalf(low, 0) && CoversHalf(high, 64);

        bool CoversHalf(ulong bits, int offset)
        {
            while (bits != 0)
            {
                int key = offset + BitOperations.TrailingZeroCount(bits) - _firstKey;
                if ((uint)key >= (uint)(_cells.Length / _width) ||
                    _cells[key * _width + column] < velocity) return false;
                bits &= bits - 1;
            }
            return true;
        }
    }
}
