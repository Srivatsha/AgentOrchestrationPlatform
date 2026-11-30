// File: ValueComparer.cs
// The one definition of how two values compare, used by the expression engine's == != < <= > >= and by the Decision step when it compares two values.
//   * number with number: numerically (exact decimal).
//   * text with text: ordinal (UTF-16 code unit order), CASE-SENSITIVE by default; a caller may ask for ordinal ignore-case (the Decision step does, because its
//     Equals has always been case-insensitive).
//   * boolean with boolean: only == and != are allowed.
//   * date with date: by instant. date with text: the text is parsed as an ISO 8601 date (a text that is not a date is a type mismatch).
//   * number with text: a type mismatch, unless the caller asks for numeric-text coercion (the Decision step does, because values arriving from JSON or CSV
//     may be text like "12.50"): then the text must be a plain decimal number.
//   * anything else (including lists): a type mismatch. Never an exception; the result carries a reason code.

namespace AgentPlatform.Expressions.Domain;

/// <summary>A comparison operator.</summary>
public enum CompareOp
{
    /// <summary>Equal (==).</summary>
    Eq,

    /// <summary>Not equal (!=).</summary>
    Ne,

    /// <summary>Less than (&lt;).</summary>
    Lt,

    /// <summary>Less than or equal (&lt;=).</summary>
    Le,

    /// <summary>Greater than (&gt;).</summary>
    Gt,

    /// <summary>Greater than or equal (&gt;=).</summary>
    Ge
}

/// <summary>Switches for the comparison rules; the default is the engine's own rules.</summary>
/// <param name="IgnoreCase">Compare text ordinally ignoring case.</param>
/// <param name="CoerceNumericText">Let a number be compared with text that is a plain decimal number.</param>
public readonly record struct CompareOptions(bool IgnoreCase = false, bool CoerceNumericText = false);

/// <summary>The outcome of a comparison.</summary>
/// <param name="Ok">True when the two values could be compared.</param>
/// <param name="Value">The answer (valid only when Ok).</param>
/// <param name="ErrorCode">TypeMismatch or InvalidDate... when not Ok.</param>
public readonly record struct CompareResult(bool Ok, bool Value, string? ErrorCode);

/// <summary>Compares expression values by the shared rules.</summary>
public static class ValueComparer
{
    /// <summary>Compares two values with an operator.</summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <param name="op">The operator.</param>
    /// <param name="options">Optional switches; default is the engine's rules.</param>
    /// <returns>The answer, or a failure with a reason code.</returns>
    /// <remarks>
    /// Steps: pick the rule by the pair of types (see the file header); reduce the pair to one ordering sign (or an equality flag for booleans); apply the
    /// operator to the sign. A pair with no rule fails with TypeMismatch.
    /// </remarks>
    public static CompareResult Compare(ExprValue left, ExprValue right, CompareOp op, CompareOptions options = default)
    {
        int sign;
        switch (left.Type, right.Type)
        {
            case (ExprType.Number, ExprType.Number):
                sign = left.NumberValue.CompareTo(right.NumberValue);
                break;
            case (ExprType.Text, ExprType.Text):
                sign = string.Compare(left.TextValue, right.TextValue, options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                break;
            case (ExprType.Bool, ExprType.Bool):
                if (op is not (CompareOp.Eq or CompareOp.Ne))
                {
                    return Fail(ReasonCodes.TypeMismatch);
                }

                sign = left.BoolValue == right.BoolValue ? 0 : 1;
                break;
            case (ExprType.Date, ExprType.Date):
                sign = left.DateValue.CompareTo(right.DateValue);
                break;
            case (ExprType.Date, ExprType.Text):
                if (!IsoDates.TryParse(right.TextValue!, out var rightDate))
                {
                    return Fail(ReasonCodes.TypeMismatch);
                }

                sign = left.DateValue.CompareTo(rightDate);
                break;
            case (ExprType.Text, ExprType.Date):
                if (!IsoDates.TryParse(left.TextValue!, out var leftDate))
                {
                    return Fail(ReasonCodes.TypeMismatch);
                }

                sign = leftDate.CompareTo(right.DateValue);
                break;
            case (ExprType.Number, ExprType.Text) when options.CoerceNumericText:
                if (!DecimalMath.TryParse(right.TextValue!.Trim(), allowSignAndExponent: true, out var rightNumber))
                {
                    return Fail(ReasonCodes.TypeMismatch);
                }

                sign = left.NumberValue.CompareTo(rightNumber);
                break;
            case (ExprType.Text, ExprType.Number) when options.CoerceNumericText:
                if (!DecimalMath.TryParse(left.TextValue!.Trim(), allowSignAndExponent: true, out var leftNumber))
                {
                    return Fail(ReasonCodes.TypeMismatch);
                }

                sign = leftNumber.CompareTo(right.NumberValue);
                break;
            default:
                return Fail(ReasonCodes.TypeMismatch);
        }

        var answer = op switch
        {
            CompareOp.Eq => sign == 0,
            CompareOp.Ne => sign != 0,
            CompareOp.Lt => sign < 0,
            CompareOp.Le => sign <= 0,
            CompareOp.Gt => sign > 0,
            _ => sign >= 0
        };
        return new CompareResult(true, answer, null);
    }

    /// <summary>A failed comparison with a reason code.</summary>
    /// <param name="code">The reason code.</param>
    /// <returns>The failed result.</returns>
    private static CompareResult Fail(string code) => new(false, false, code);
}
