using System.Numerics;
using Midora.Domain;
using P = Midora.Domain.LogicalParameterType;

namespace Midora.Application.MusicClipboard;

internal enum MusicPointPolicy { Proportional, DropOutside, Clamp }
internal sealed record MusicPointQuestion(string Source, string Target, int Count, bool CanScale);
internal sealed record MusicPointReview(MusicPointQuestion Input, MusicPointPolicy Policy,
    int Sources, int Dropped, int Clamped, int Merged, int Replaced, int Detached, int Result,
    string? Warning, IReadOnlyList<string> Examples)
{
    internal bool NeedsConfirmation => Sources > 1 || Dropped != 0 || Clamped != 0 || Merged != 0 ||
        Replaced != 0 || Detached != 0 || Warning != null;
}

// Domain is expressed in the numeric paste contract, NOT the on-screen axis.
// In particular Pitch Bend is unsigned here, even for a signed template.
internal readonly record struct MusicPointDomain(double Low, double High, bool Integer, double? Neutral = null,
    bool PackedBendRange = false)
{
    internal static MusicPointDomain Parameter(P type, double low, double high) =>
        new(low, high, type != P.Double, low < 0 && high > 0 ? 0 : null);

    internal static MusicPointDomain Midi(MusicLane lane, MusicComponent component = MusicComponent.None) => lane.Shape switch
    {
        MusicShape.BendRange when component == MusicComponent.Cents => new(0, 99, true),
        MusicShape.Bend or MusicShape.TemplateBend => new(0, 16383, true, 8192),
        MusicShape.Rpn or MusicShape.Nrpn => MidiParameterRules.IsAssignable(lane.Shape == MusicShape.Rpn, lane.Number)
            ? new(0, MidiParameterRules.MaximumData, true, PackedBendRange: lane is { Shape: MusicShape.Rpn, Number: 0 })
            : throw new InvalidOperationException(MidiParameterRules.ReservedNumberMessage),
        MusicShape.Controller or MusicShape.TemplateController when MidiEditingValueDomain.ControllerOffset(lane.Number) != 0 =>
            new(0, 127, true, 64),
        _ => new(0, 127, true)
    };

    internal bool NeedsChoice(MusicPointDomain target) =>
        Low != target.Low || High != target.High ||
        Neutral.HasValue && target.Neutral.HasValue && Neutral != target.Neutral;

    internal string Range => FormattableString.Invariant($"{Low:G}…{High:G}");

    internal bool ConvertTo(MusicPointDomain target, MusicPointPolicy policy, double value, out double result, out bool clamped)
    {
        if (!double.IsFinite(value) || value < Low || value > High || Integer && Math.Truncate(value) != value)
            throw new InvalidDataException("The point is outside its source domain.");
        clamped = false;
        result = value;
        if (policy == MusicPointPolicy.Proportional && NeedsChoice(target))
        {
            if (Low >= High || target.Low >= target.High)
                throw new InvalidOperationException("A single-value range cannot be scaled. Choose a literal value policy.");
            if (Neutral is { } from && target.Neutral is { } to)
                result = value <= from ? Scale(value, Low, from, target.Low, to, target.Integer)
                    : Scale(value, from, High, to, target.High, target.Integer);
            else result = Scale(value, Low, High, target.Low, target.High, target.Integer);
        }
        else if (value < target.Low || value > target.High)
        {
            if (policy == MusicPointPolicy.DropOutside) return false;
            clamped = true;
            result = Math.Clamp(value, target.Low, target.High);
        }
        if (target.Integer) result = Math.Round(result, MidpointRounding.AwayFromZero);
        if (target.PackedBendRange && !MidiParameterRules.IsValidBendRange((int)result))
            throw new InvalidOperationException(MidiParameterRules.InvalidBendRangeMessage);
        return true;
    }

    private static double Scale(double value, double low, double high, double min, double max, bool integer)
    {
        if (value == low) return min;
        if (value == high) return max;
        double span = high - low;
        // MIDI and ordinary integral ranges fit exactly in the significand.
        // Divide last: 7/10*45 is 31.499999999999996 but 315/10 is 31.5.
        if (SmallInteger(low) && SmallInteger(high) && SmallInteger(min) &&
            SmallInteger(max) && Math.Truncate(value) == value)
            return (min * (high - value) + max * (value - low)) / span;
        double fraction = double.IsFinite(span)
            ? (value - low) / span
            : (.5 * value - .5 * low) / (.5 * high - .5 * low);
        double mapped = double.IsFinite(max - min)
            ? Math.FusedMultiplyAdd(max - min, fraction, min)
            : min * (1 - fraction) + max * fraction;
        // Re-evaluate only the uncertain rounding boundary. Do not nudge by
        // an epsilon: even the adjacent representable inputs must stay apart.
        if (integer && Math.Abs(mapped - Math.Floor(mapped) - .5) <=
            Math.Max(Math.Abs(min), Math.Abs(max)) * 4e-15)
            return RoundRatio(value, low, high, min, max);
        return Math.Clamp(mapped, min, max);

        static bool SmallInteger(double x) => Math.Abs(x) <= (1 << 24) && x == Math.Truncate(x);
    }

    private static double RoundRatio(double value, double low, double high, double min, double max)
    {
        // Exact dyadic coordinates in a common unit; no large-integer work
        // on the MIDI path. Integer targets have integral endpoints.
        static int Exponent(double d) => d == 0 ? int.MaxValue : Math.ILogB(d);
        int unit = Math.Min(Exponent(low), Math.Min(Exponent(high), Exponent(value))) - 52;
        BigInteger Units(double d)
        {
            if (d == 0) return BigInteger.Zero;
            int e = Math.ILogB(d) - 52;
            return new BigInteger(Math.ScaleB(d, -e)) << (e - unit);
        }
        var a = Units(low);
        var b = Units(high);
        var v = Units(value);
        var numerator = (BigInteger)min * (b - v) + (BigInteger)max * (v - a);
        var whole = BigInteger.DivRem(numerator, b - a, out var rest);
        if (BigInteger.Abs(rest) * 2 >= b - a) whole += numerator.Sign;
        return Math.Clamp((double)whole, min, max);
    }
}
