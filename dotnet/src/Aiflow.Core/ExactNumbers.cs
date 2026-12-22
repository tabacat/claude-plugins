using System.Globalization;
using System.Numerics;

namespace Aiflow.Core;

/// <summary>Rounding of the exact binary value of a number, a tie to the even digit, the same in every culture.</summary>
public static class ExactNumbers
{
    /// <summary>
    /// Fixed-point text of the exact binary value with <paramref name="digits"/> digits after the point: a tie goes to
    /// the even last digit, the point is always <c>.</c>, whatever the current culture is. Special values are
    /// <c>nan</c>, <c>inf</c> and <c>-inf</c>.
    /// </summary>
    public static string Fixed(double x, int digits)
    {
        if (double.IsNaN(x))
        {
            return "nan";
        }

        if (double.IsInfinity(x))
        {
            return x > 0 ? "inf" : "-inf";
        }

        ArgumentOutOfRangeException.ThrowIfNegative(digits);
        var bits = BitConverter.DoubleToInt64Bits(x);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0)
        {
            exponent = 1;
        }
        else
        {
            mantissa |= 1L << 52;
        }

        // |x| = mantissa × 2^exponent, exactly
        exponent -= 1075;
        var numerator = new BigInteger(mantissa) * BigInteger.Pow(10, digits);
        var denominator = BigInteger.One;
        if (exponent >= 0)
        {
            numerator <<= exponent;
        }
        else
        {
            denominator <<= -exponent;
        }

        var quotient = BigInteger.DivRem(numerator, denominator, out var rest);
        var tie = (rest * 2).CompareTo(denominator);
        if (tie > 0 || (tie == 0 && !quotient.IsEven))
        {
            quotient += 1;
        }

        var text = quotient.ToString(CultureInfo.InvariantCulture);
        if (digits > 0)
        {
            text = text.PadLeft(digits + 1, '0');
            text = text[..^digits] + "." + text[^digits..];
        }

        return (bits < 0 ? "-" : string.Empty) + text;
    }

    /// <summary>
    /// The exact binary value rounded to <paramref name="digits"/> digits after the point, a tie goes to the even digit;
    /// <c>NaN</c> and infinity stay as they are.
    /// </summary>
    public static double Round(double x, int digits) =>
        double.IsFinite(x) ? double.Parse(Fixed(x, digits), NumberStyles.Float, CultureInfo.InvariantCulture) : x;

    /// <summary>The nearest integer, a tie goes to the even one.</summary>
    public static long RoundInt(double x) => (long)Math.Round(x, MidpointRounding.ToEven);
}
