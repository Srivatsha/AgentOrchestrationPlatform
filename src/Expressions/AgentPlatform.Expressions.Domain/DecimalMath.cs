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
    private static readonly UInt128 SmallLimit = Pow10Of(ExpressionLimits.MaxNumberDigits);
    private static readonly UInt128 MultiplyLimit = (UInt128)1 << 63;
    private static readonly UInt128[] Pow10U = Enumerable.Range(0, 30).Select(Pow10Of).ToArray();
    private static readonly BigInteger[] Pow10Big = Enumerable.Range(0, 80).Select(n => BigInteger.Pow(10, n)).ToArray();

    /// <summary>10 to the power <paramref name="n"/> as a 128-bit unsigned integer (n at most 38).</summary>
    /// <param name="n">The exponent.</param>
    /// <returns>The power.</returns>
    private static UInt128 Pow10Of(int n)
    {
        UInt128 result = 1;
        for (var k = 0; k < n; k++)
        {
            result *= 10;
        }

        return result;
    }

    /// <summary>10 to the power <paramref name="n"/> as a big integer, from a table for small exponents.</summary>
    /// <param name="n">The exponent (0 or more).</param>
    /// <returns>The power.</returns>
    private static BigInteger PowTen(int n) => n < Pow10Big.Length ? Pow10Big[n] : BigInteger.Pow(10, n);

    /// <summary>Splits a decimal into its sign-carrying mantissa and scale, with trailing fractional zeros removed.</summary>
    /// <param name="value">The decimal.</param>
    /// <returns>The mantissa (signed) and the scale (digits after the point).</returns>
    /// <remarks>Steps: read the 96-bit mantissa and scale from decimal.GetBits; apply the sign; strip trailing zeros while the scale is above 0.</remarks>
    public static (BigInteger Mantissa, int Scale) Split(decimal value)
    {
        var magnitude = SplitSmall(value, out var negative, out var scale);
        var big = ((BigInteger)(ulong)(magnitude >> 64) << 64) | (ulong)magnitude;
        return (negative ? -big : big, scale);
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
    /// Steps (security review S2: linear in the text length, no big-integer work before the size checks):
    /// 1. Refuse text longer than <see cref="ExpressionLimits.MaxNumberTextLength"/> (400) characters.
    /// 2. Scan the sign, integer digits, fraction digits and exponent (at most 5 exponent digits) by hand (no culture-dependent parsing).
    /// 3. Refuse a positive exponent above 60, and a fraction length plus negative exponent above 400.
    /// 4. In the digit string: drop leading zeros (a number that is all zeros is 0); the scale is the fraction length minus the exponent; while the scale is above 0 drop
    ///    trailing zeros and lower the scale; a negative scale is applied by appending zeros.
    /// 5. Refuse more than 28 significant digits or a scale above 28 (before any BigInteger exists), then build the decimal from at most 28 digits.
    /// </remarks>
    public static bool TryParse(string text, bool allowSignAndExponent, out decimal value)
    {
        value = 0m;
        if (text.Length > ExpressionLimits.MaxNumberTextLength)
        {
            return false;
        }

        var i = 0;
        var negative = false;
        if (allowSignAndExponent && i < text.Length && text[i] == '-')
        {
            negative = true;
            i++;
        }

        var intStart = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        var intEnd = i;
        if (intEnd == intStart)
        {
            return false;
        }

        var fractionStart = i;
        var fractionEnd = i;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            fractionStart = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            fractionEnd = i;
            if (fractionEnd == fractionStart)
            {
                return false;
            }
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

        var fractionLength = fractionEnd - fractionStart;
        if (exponent > 60 || (exponent < 0 && fractionLength - exponent > 400))
        {
            return false;
        }

        // The digits are the integer digits followed by the fraction digits; skip leading zeros without copying.
        var digitsLength = (intEnd - intStart) + fractionLength;
        var lead = 0;
        while (lead < digitsLength && DigitAt(text, intStart, intEnd, fractionStart, lead) == '0')
        {
            lead++;
        }

        if (lead == digitsLength)
        {
            value = 0m;
            return true;
        }

        var scale = fractionLength - exponent;
        var end = digitsLength;
        while (scale > 0 && end > lead && DigitAt(text, intStart, intEnd, fractionStart, end - 1) == '0')
        {
            end--;
            scale--;
        }

        var significant = end - lead;
        var extraZeros = scale < 0 ? -scale : 0;
        if (scale < 0)
        {
            scale = 0;
        }

        if (significant + extraZeros > ExpressionLimits.MaxNumberDigits || scale > ExpressionLimits.MaxNumberDigits)
        {
            return false;
        }

        UInt128 magnitude = 0;
        for (var k = lead; k < end; k++)
        {
            magnitude = (magnitude * 10) + (uint)(DigitAt(text, intStart, intEnd, fractionStart, k) - '0');
        }

        for (var k = 0; k < extraZeros; k++)
        {
            magnitude *= 10;
        }

        return TryMakeSmall(magnitude, negative, scale, out value);
    }

    /// <summary>Reads digit number <paramref name="index"/> of the integer digits followed by the fraction digits.</summary>
    /// <param name="text">The number text.</param>
    /// <param name="intStart">Index of the first integer digit.</param>
    /// <param name="intEnd">Index after the last integer digit.</param>
    /// <param name="fractionStart">Index of the first fraction digit.</param>
    /// <param name="index">The 0-based digit position across both parts.</param>
    /// <returns>The digit character.</returns>
    private static char DigitAt(string text, int intStart, int intEnd, int fractionStart, int index)
    {
        var integerLength = intEnd - intStart;
        return index < integerLength ? text[intStart + index] : text[fractionStart + (index - integerLength)];
    }

    /// <summary>Builds a decimal from a small unsigned magnitude, a sign and a scale (the magnitude must already be below 10^29, so it cannot overflow 128 bits).</summary>
    /// <param name="magnitude">The unsigned mantissa.</param>
    /// <param name="negative">True for a negative number.</param>
    /// <param name="scale">The digits after the point (0 to 56).</param>
    /// <param name="value">The decimal on success.</param>
    /// <returns>False when, after removing trailing fractional zeros, the magnitude is 10^28 or more or the scale is above 28.</returns>
    /// <remarks>Steps: strip trailing zeros while the scale is above 0; refuse a magnitude of 10^28 or more or a scale above 28; pack into the decimal's words.</remarks>
    private static bool TryMakeSmall(UInt128 magnitude, bool negative, int scale, out decimal value)
    {
        if (magnitude == 0)
        {
            value = 0m;
            return true;
        }

        while (scale > 0 && magnitude % 10 == 0)
        {
            magnitude /= 10;
            scale--;
        }

        if (magnitude >= SmallLimit || scale > ExpressionLimits.MaxNumberDigits)
        {
            value = 0m;
            return false;
        }

        value = new decimal((int)(uint)magnitude, (int)(uint)(magnitude >> 32), (int)(uint)(magnitude >> 64), negative, (byte)scale);
        return true;
    }

    /// <summary>Splits a decimal into its unsigned 96-bit magnitude (as 128 bits), its sign and its scale with trailing fractional zeros removed (the fast path's Split).</summary>
    /// <param name="value">The decimal.</param>
    /// <param name="negative">True when negative.</param>
    /// <param name="scale">The scale after stripping.</param>
    /// <returns>The magnitude.</returns>
    private static UInt128 SplitSmall(decimal value, out bool negative, out int scale)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        var magnitude = ((UInt128)(uint)bits[2] << 64) | ((UInt128)(uint)bits[1] << 32) | (uint)bits[0];
        scale = (bits[3] >> 16) & 0xFF;
        negative = (bits[3] & int.MinValue) != 0;
        if (magnitude == 0)
        {
            scale = 0;
            return 0;
        }

        while (scale > 0 && magnitude % 10 == 0)
        {
            magnitude /= 10;
            scale--;
        }

        return magnitude;
    }

    /// <summary>The fast, exact add, subtract or multiply on 128-bit integers, when the operands are small enough that nothing can overflow 128 bits.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="operation">'+', '-' or '*'.</param>
    /// <param name="result">The result when the answer is known.</param>
    /// <returns>1 when the result is in <paramref name="result"/>, 0 when the exact result does not fit the number range (Overflow), -1 when the operands are too large for this path (use the big-integer path).</returns>
    /// <remarks>
    /// Steps: split both into magnitude, sign and scale; multiply needs both magnitudes below 2^63 (the product then fits 126 bits); add and subtract need a scale difference of at
    /// most 9 (the aligned magnitudes stay below 10^37); compute with sign applied; make the result, which strips zeros and checks the range exactly as the big-integer path does.
    /// </remarks>
    private static int TryFast(decimal a, decimal b, char operation, out decimal result)
    {
        result = 0m;
        var ma = SplitSmall(a, out var na, out var sa);
        var mb = SplitSmall(b, out var nb, out var sb);
        Int128 left;
        Int128 right;
        int scale;
        if (operation == '*')
        {
            if (ma >= MultiplyLimit || mb >= MultiplyLimit)
            {
                return -1;
            }

            var product = (UInt128)ma * mb;
            scale = sa + sb;
            return TryMakeSmall(product, na != nb, scale, out result) ? 1 : 0;
        }

        var diff = Math.Abs(sa - sb);
        if (diff > 9)
        {
            return -1;
        }

        scale = Math.Max(sa, sb);
        left = (Int128)(ma * Pow10U[scale - sa]);
        right = (Int128)(mb * Pow10U[scale - sb]);
        if (na)
        {
            left = -left;
        }

        if (nb)
        {
            right = -right;
        }

        var sum = operation == '+' ? left + right : left - right;
        var negative = sum < 0;
        return TryMakeSmall(negative ? (UInt128)(-sum) : (UInt128)sum, negative, scale, out result) ? 1 : 0;
    }

    /// <summary>Adds two numbers exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="result">The sum on success.</param>
    /// <returns>False on Overflow.</returns>
    /// <remarks>Steps: split both; align to the larger scale; add the mantissas; make the result.</remarks>
    public static bool TryAdd(decimal a, decimal b, out decimal result)
    {
        var fast = TryFast(a, b, '+', out result);
        return fast >= 0 ? fast == 1 : Combine(a, b, subtract: false, out result);
    }

    /// <summary>Subtracts <paramref name="b"/> from <paramref name="a"/> exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="result">The difference on success.</param>
    /// <returns>False on Overflow.</returns>
    public static bool TrySubtract(decimal a, decimal b, out decimal result)
    {
        var fast = TryFast(a, b, '-', out result);
        return fast >= 0 ? fast == 1 : Combine(a, b, subtract: true, out result);
    }

    /// <summary>Multiplies two numbers exactly.</summary>
    /// <param name="a">The left operand.</param>
    /// <param name="b">The right operand.</param>
    /// <param name="result">The product on success.</param>
    /// <returns>False on Overflow (more than 28 significant digits or scale above 28 after removing trailing zeros).</returns>
    /// <remarks>Steps: split both; multiply the mantissas and add the scales; make the result.</remarks>
    public static bool TryMultiply(decimal a, decimal b, out decimal result)
    {
        var fast = TryFast(a, b, '*', out result);
        if (fast >= 0)
        {
            return fast == 1;
        }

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
        var numerator = BigInteger.Abs(ma) * PowTen(sb + ExpressionLimits.DivisionScale);
        var denominator = BigInteger.Abs(mb) * PowTen(sa);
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

        var divisor = PowTen(s - digits);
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
        var left = ma * PowTen(scale - sa);
        var right = mb * PowTen(scale - sb);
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
