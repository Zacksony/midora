using Midora.Compiler;
using Midora.Common;

namespace Midora.Playback;

public sealed class TempoSampleMap : IRetainedStorageSource
{
    private readonly CanonicalTempo[] _tempos;
    private readonly decimal[] _secondsAtTempo;

    public void CollectRetainedStorage(RetainedStorageCollector collector)
    {
        if (!collector.Add(this, 48)) return;
        collector.Array(_tempos);
        collector.Array(_secondsAtTempo);
    }

    public TempoSampleMap(int ticksPerQuarterNote, ReadOnlySpan<CanonicalTempo> tempos)
    {
        if (ticksPerQuarterNote <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ticksPerQuarterNote));
        }
        if (tempos.IsEmpty || tempos[0].Tick < 0)
        {
            throw new ArgumentException("Tempo map must contain an effective non-negative starting state.", nameof(tempos));
        }
        TicksPerQuarterNote = ticksPerQuarterNote;
        _tempos = tempos.ToArray();
        _secondsAtTempo = new decimal[_tempos.Length];
        // Prefixes are relative to the first effective tempo, not to project zero.
        // Subtracting two large absolute decimal times loses sub-frame precision.
        for (int i = 0; i < _tempos.Length; i++)
        {
            if (_tempos[i].Tick < 0 || _tempos[i].BeatsPerMinute <= 0
                || (i != 0 && _tempos[i].Tick <= _tempos[i - 1].Tick))
            {
                throw new ArgumentException("Tempo changes must be positive and strictly ordered.", nameof(tempos));
            }
            if (i != 0)
            {
                _secondsAtTempo[i] = checked(_secondsAtTempo[i - 1]
                    + SegmentSeconds(_tempos[i].Tick - _tempos[i - 1].Tick, _tempos[i - 1].BeatsPerMinute));
            }
        }
    }

    public int TicksPerQuarterNote { get; }

    public decimal SecondsAtTick(long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        int index = FindTempoIndex(tick);
        if (index == 0) return SegmentSeconds(tick, _tempos[0].BeatsPerMinute);
        return checked(SegmentSeconds(_tempos[0].Tick, _tempos[0].BeatsPerMinute)
            + _secondsAtTempo[index] + SegmentSeconds(tick - _tempos[index].Tick, _tempos[index].BeatsPerMinute));
    }

    public long TickToSampleFrame(long tick, long originTick, int sampleRate)
    {
        if (originTick < 0) throw new ArgumentOutOfRangeException(nameof(originTick));
        if (tick < originTick || sampleRate <= 0)
            throw new ArgumentOutOfRangeException(tick < originTick ? nameof(tick) : nameof(sampleRate));

        int index = FindTempoIndex(tick);
        decimal seconds;
        if (originTick == _tempos[0].Tick)
        {
            // All canonical event lookups use this indexed path.
            seconds = checked(_secondsAtTempo[index]
                + SegmentSeconds(tick - _tempos[index].Tick, _tempos[index].BeatsPerMinute));
        }
        else
        {
            // A subrange (e.g. loop after a lead-in) has its own origin.
            int first = FindTempoIndex(originTick);
            seconds = 0;
            for (int i = first; i < index; i++)
            {
                seconds += SegmentSeconds(_tempos[i + 1].Tick - originTick, _tempos[i].BeatsPerMinute);
                originTick = _tempos[i + 1].Tick;
            }
            seconds += SegmentSeconds(tick - originTick, _tempos[index].BeatsPerMinute);
        }
        decimal frames = checked(seconds * sampleRate);
        return checked((long)decimal.Round(frames, 0, MidpointRounding.AwayFromZero));
    }

    public static long ProjectFrameCount(CanonicalCompiledResult compiled, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        if (!compiled.IsConsumable || compiled.IsPartial)
            throw new ArgumentException("Frame count requires a consumable canonical result.", nameof(compiled));
        return new TempoSampleMap(compiled.TicksPerQuarterNote, compiled.Tempos)
            .TickToSampleFrame(compiled.EndTick, compiled.StartTick, sampleRate);
    }

    // Query windows require the *first* tick at a frame. The cursor below
    // intentionally returns the last tick; neither is the inverse of rounding.
    internal long LowerBoundTick(long frame, long originTick, int sampleRate, long endTick)
    {
        if (frame < 0 || originTick < 0 || sampleRate <= 0 || endTick < originTick)
            throw new ArgumentOutOfRangeException(nameof(frame));
        if (frame == 0) return originTick;
        long low = originTick, high = endTick;
        while (low < high)
        {
            long mid = low + ((high - low) >> 1);
            if (TickToSampleFrame(mid, originTick, sampleRate) < frame) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    public long SampleFrameToTick(long sampleFrame, long originTick, int sampleRate, long maximumTick)
    {
        if (sampleFrame < 0 || originTick < 0 || sampleRate <= 0 || maximumTick < originTick)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleFrame));
        }
        long low = originTick;
        long high = maximumTick;
        while (low < high)
        {
            long distance = high - low;
            long middle = low + (distance / 2) + (distance % 2);
            if (TickToSampleFrame(middle, originTick, sampleRate) <= sampleFrame)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }
        return low;
    }

    private decimal SegmentSeconds(long ticks, decimal bpm) =>
        checked((decimal)ticks * 60m / (bpm * TicksPerQuarterNote));

    private int FindTempoIndex(long tick)
    {
        int low = 0;
        int high = _tempos.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) >> 1;
            if (_tempos[middle].Tick <= tick)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }
        return low;
    }
}
