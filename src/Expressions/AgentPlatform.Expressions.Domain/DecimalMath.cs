// File: DecimalMath.cs
// Exact decimal arithmetic for the expression engine. Every operation is done on (BigInteger mantissa, scale) pairs, so the result is exact and
// language-independent (the TypeScript port does the same with BigInt) instead of depending on System.Decimal's internal rounding of over-long results.
// A result is stored back as System.Decimal only when it fits the engine's number range: at most 28 significant digits, scale at most 28, after trailing
// fractional zeros are removed. Anything else is refused (Overflow), never silently rounded. Division is the one inexact operation: it rounds half away
// from zero to ExpressionLimits.DivisionScale (10) decimal places. round() also rounds half away from zero.

using System.Globalization;
using System.Numerics;

namespace AgentPlatform.Expressions.Domain;

/// <summary>Exact decimal operations over normalized System.Decimal values.</summary>
public static class DecimalMath
{
    private static readonly BigInteger Limit = BigInteger.Pow(10, ExpressionLimits.MaxNumberDigits);

    /// <summary>Splits a decimal into its sign-carrying mantissa and scale, with trailing fractional zeros removed.</summary>
    /// <param name="value">The decimal.</param>
    /// <returns>The mantissa (signed) and the scale (digits after the point).</returns>
    /// <remarks>Steps: read the 96-bit mantissa and scale from decimal.GetBits; apply the sign; strip trailing zeros while the scale is above 0.</remarks>
    public static (BigInteger Mantissa, int Scale) Split(decimal value)
    {
        var bits = decimal.GetBits(value);
        var magnitude = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        var scale = (bits[3] >> 16) & 0xFF;
        var negative = (bits[3] & int.MinValue) != 0;
        return Strip(negative ? -magnitude : magnitude, scale);
    }

    /// <summary>Builds a decimal from a mantissa and scale when the result is within the engine's number range.</summary>
    /// <param name="mantissa">The signed mantissa.</param>
    /// <param name="scale">The digits after the point (0 or more).</param>
    /// <param name="value">The normalized decimal on success.</param>
    /// <returns>False when the number has more than 28 significant digits or a scale above 28.</returns>
    /// <remarks>Steps: strip trailing fractional zeros; refuse a magnitude of 10^28 or more, or a scale above 28; pack the magnitude into the decimal's three 32-bit words.</remarks>
    public static bool TryMake(BigInteger mantissa, int scale, out decimal value)
    {
        (mantissa, scale) = Strip(mantissa, scale);
        var magnitude = BigInteger.Abs(mantissa);
        if (magnitude >= Limit || scale > ExpressionLimits.MaxNumberDigits)
        {
            value = 0m;
            return false;
        }

        var mask = (BigInteger)uint.MaxValue;
        var lo = (int)(uint)(magnitude & mask);
        var mid = (int)(uint)((magnitude >> 32) & mask);
        var hi = (int)(uint)((magnitude >> 64) & mask);
        value = new decimal(lo, mid, hi, mantissa.Sign < 0, (byte)scale);
        return true;
    }

    /// <summary>Parses a number literal or a JSON number's text (digits, optional fraction, optional sign and exponent) into a normalized decimal.</summary>
    /// <param name="text">The text, such as 12, 0.10, -3.5 or 1E3.</param>
    /// <param name="allowSignAndExponent">True for JSON numbers; false for grammar literals (digits and one optional fraction only).</param>
    /// <param name="value">The decimal on success.</param>
    /// <returns>False when the text is not a number in range.</returns>
    /// <remarks>
    /// Steps: split the optional sign, integer digits, fraction digits and exponent by hand (no culture-dependent parsing); build the mantissa and scale;
    /// apply a positive exponent by multiplying and a negative one by raising the scale; refuse results outside the range.
    /// </remarks>
    public static bool TryParse(string text, bool allowSignAndExponent, out decimal value)
    {
        value = 0m;
        var i = 0;
        var negative = false;
        if (allowSignAndExponent && i < text.Length && text[i] == '-')
        {
            negative = true;
            i++;
        }

        var digits = new System.Text.StringBuilder();
        var scale = 0;
        var intDigits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            digits.Append(text[i++]);
            intDigits++;
        }

        if (intDigits == 0)
        {
            return false;
        }

        if (i < text.Length && text[i] == '.')
        {
            i++;
            var fractionDigits = 0;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                digits.Append(text[i++]);
                fractionDigits++;
            }

            if (fractionDigits == 0)
            {
                return false;
            }

            scale = fractionDigits;
        }

        var exponent = 0;
        if (i < text.Length && allowSignAndExponent && (text[i] == 'e' || text[i] == 'E'))
        {
            i++;
            var expNegative = false;
            if (i < text.Length && (text[i] == '+' || text[i] == '-'))
            {
                expNegative = text[i] == '-';
                i++;
            }

            var expDigits = 0;
            while (i < text.Length && char.IsAsciiDigit(text[i]) && expDigits < 5)
            {
                exponent = (exponent * 10) + (text[i++] - '0');
                expDigits++;
            }

            if (expDigits == 0)
            {
                return false;
            }

            if (expNegative)
            {
                exponent = -exponent;
            }
        }

        if (i != text.Length)
        {
            return false;
        }

        var mantissa = BigInteger.Parse(digits.ToString(), CultureInfo.InvariantCulture);
        if (negative)
        {
            mantissa = -mantissa;
        }

        if (exponent > 0)
        {
            if (exponent > 60)
            {
                return false;
            }

            var shifted = scale - exponent;
            if (shifted >= 0)
            {
                scale = shifted;
            }
            else
            {
                mantissa *= BigInteger.Pow(10, -shifted);
                scale = 0;
            }
        }
        else if (exponent < 0)
        {
            scale += -exponent;
            if (scale > 400)
            {
                return false;
            }
        }

        return TryMake(mantissa, scale, out value);
    }

    /// <summary>Adds two numbers exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="result">The sum on success.</param>
    /// <returns>False on Overflow.</returns>
    /// <remarks>Steps: split both; align to the larger scale; add the mantissas; make the result.</remarks>
    public static bool TryAdd(decimal a, decimal b, out decimal result) => Combine(a, b, subtract: false, out result);

    /// <summary>Subtracts <paramref name="b"/> from <paramref name="a"/> exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="result">The difference on success.</param>
    /// <returns>False on Overflow.</returns>
    public static bool TrySubtract(decimal a, decimal b, out decimal result) => Combine(a, b, subtract: true, out result);

    /// <summary>Multiplies two numbers exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="result">The product on success.</param>
    /// <returns>False on Overflow (more than 28 significant digits or scale above 28 after removing trailing zeros).</returns>
    /// <remarks>Steps: split both; multiply the mantissas and add the scales; make the result.</remarks>
    public static bool TryMultiply(decimal a, decimal b, out decimal result)
    {
        var (ma, sa) = Split(a);
        var (mb, sb) = Split(b);
        return TryMake(ma * mb, sa + sb, out result);
    }

    /// <summary>Divides <paramref name="a"/> by <paramref name="b"/>, rounding half away from zero to 10 decimal places.</summary>
    /// <param name="a">The dividend.</param>
    /// <param name="b">The divisor (not zero; the caller reports DivisionByZero).</param>
    /// <param name="result">The quotient on success.</param>
    /// <returns>False on Overflow.</returns>
    /// <remarks>
    /// Steps: split both; the exact quotient is (ma * 10^sb) / (mb * 10^sa); scale it by 10^10, divide the magnitudes with remainder, add one when twice the
    /// remainder reaches the divisor (half away from zero), apply the sign; make the result at scale 10.
    /// </remarks>
    public static bool TryDivide(decimal a, decimal b, out decimal result)
    {
        var (ma, sa) = Split(a);
        var (mb, sb) = Split(b);
        var numerator = BigInteger.Abs(ma) * BigInteger.Pow(10, sb) * BigInteger.Pow(10, ExpressionLimits.DivisionScale);
        var denominator = BigInteger.Abs(mb) * BigInteger.Pow(10, sa);
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        if (remainder * 2 >= denominator)
        {
            quotient += 1;
        }

        if (ma.Sign * mb.Sign < 0)
        {
            quotient = -quotient;
        }

        return TryMake(quotient, ExpressionLimits.DivisionScale, out result);
    }

    /// <summary>Rounds to a number of decimal places, half away from zero.</summary>
    /// <param name="value">The number.</param>
    /// <param name="digits">The decimal places to keep (0 or more).</param>
    /// <returns>The rounded number (never overflows: rounding cannot add a digit beyond the range of a value already in range, except 9.99..9 at the limit, which is refused by returning the input unchanged only if it fits).</returns>
    /// <remarks>Steps: split; when the scale is already at most <paramref name="digits"/> return the value; otherwise divide the magnitude by 10^(scale-digits) with remainder, add one when twice the remainder reaches the divisor, restore the sign.</remarks>
    public static decimal Round(decimal value, int digits)
    {
        var (m, s) = Split(value);
        if (s <= digits)
        {
            return value;
        }

        var divisor = BigInteger.Pow(10, s - digits);
        var quotient = BigInteger.DivRem(BigInteger.Abs(m), divisor, out var remainder);
        if (remainder * 2 >= divisor)
        {
            quotient += 1;
        }

        if (m.Sign < 0)
        {
            quotient = -quotient;
        }

        // Rounding reduces the number of digits except for an all-nines carry (still at most 28 digits because the scale shrank), so this always fits.
        TryMake(quotient, digits, out var rounded);
        return rounded;
    }

    /// <summary>The canonical text of a number: plain digits, optional leading minus, a point only when there is a fraction, no trailing zeros, zero as 0.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The canonical text, identical in every language port.</returns>
    /// <remarks>Steps: split (which strips trailing zeros); render the magnitude; pad with leading zeros so the point can be placed; add the sign.</remarks>
    public static string ToCanonical(decimal value)
    {
        var (m, s) = Split(value);
        var digits = BigInteger.Abs(m).ToString(CultureInfo.InvariantCulture);
        if (s > 0)
        {
            digits = digits.PadLeft(s + 1, '0');
            digits = digits[..^s] + "." + digits[^s..];
        }

        return m.Sign < 0 ? "-" + digits : digits;
    }

    /// <summary>Adds or subtracts exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="subtract">True to subtract.</param>
    /// <param name="result">The result on success.</param>
    /// <returns>False on Overflow.</returns>
    /// <remarks>Steps: split both; align to the larger scale; add or subtract the mantissas; make the result.</remarks>
    private static bool Combine(decimal a, decimal b, bool subtract, out decimal result)
    {
        var (ma, sa) = Split(a);
        var (mb, sb) = Split(b);
        var scale = Math.Max(sa, sb);
        var left = ma * BigInteger.Pow(10, scale - sa);
        var right = mb * BigInteger.Pow(10, scale - sb);
        return TryMake(subtract ? left - right : left + right, scale, out result);
    }

    /// <summary>Removes trailing fractional zeros (zero becomes 0 at scale 0).</summary>
    /// <param name="mantissa">The mantissa.</param>
    /// <param name="scale">The scale.</param>
    /// <returns>The normalized mantissa and scale.</returns>
    private static (BigInteger Mantissa, int Scale) Strip(BigInteger mantissa, int scale)
    {
        if (mantissa.IsZero)
        {
            return (BigInteger.Zero, 0);
        }

        var ten = new BigInteger(10);
        while (scale > 0)
        {
            var quotient = BigInteger.DivRem(mantissa, ten, out var remainder);
            if (!remainder.IsZero)
            {
                break;
            }

            mantissa = quotient;
            scale--;
        }

        return (mantissa, scale);
    }
}
