// File: ExprValue.cs
// The value model of the expression engine: number (System.Decimal), text, boolean, date (a UTC instant with millisecond precision) and list (rows of
// named scalar values, which only a binding can supply). Immutable. Numbers are always held in normalized form (no trailing fractional zeros, at most 28
// significant digits, scale at most 28), so equal numbers have equal canonical text in every language port.

using System.Globalization;

namespace AgentPlatform.Expressions.Domain;

/// <summary>The type of an expression value. <see cref="Any"/> is used only by the static check, when a type cannot be known before a run.</summary>
public enum ExprType
{
    /// <summary>A decimal number.</summary>
    Number,

    /// <summary>Text.</summary>
    Text,

    /// <summary>A yes/no value (written true or false).</summary>
    Bool,

    /// <summary>A UTC instant.</summary>
    Date,

    /// <summary>A list of rows; supplied by a binding only.</summary>
    List,

    /// <summary>Unknown before a run (static check only).</summary>
    Any
}

/// <summary>One immutable expression value.</summary>
public sealed class ExprValue
{
    private ExprValue(ExprType type, decimal number, string? text, bool boolean, DateTime date, IReadOnlyList<IReadOnlyDictionary<string, ExprValue>>? rows)
    {
        Type = type;
        NumberValue = number;
        TextValue = text;
        BoolValue = boolean;
        DateValue = date;
        Rows = rows;
    }

    /// <summary>The value's type.</summary>
    public ExprType Type { get; }

    /// <summary>The number (valid when <see cref="Type"/> is Number).</summary>
    public decimal NumberValue { get; }

    /// <summary>The text (valid when Type is Text).</summary>
    public string? TextValue { get; }

    /// <summary>The boolean (valid when Type is Bool).</summary>
    public bool BoolValue { get; }

    /// <summary>The UTC instant (valid when Type is Date).</summary>
    public DateTime DateValue { get; }

    /// <summary>The rows (valid when Type is List).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, ExprValue>>? Rows { get; }

    /// <summary>Creates a number value. The caller guarantees the number is already normalized (see <see cref="DecimalMath"/>).</summary>
    /// <param name="value">The number.</param>
    /// <returns>The value.</returns>
    public static ExprValue FromNumber(decimal value) => new(ExprType.Number, value, null, false, default, null);

    /// <summary>Creates a text value.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The value.</returns>
    public static ExprValue FromText(string value) => new(ExprType.Text, 0m, value, false, default, null);

    /// <summary>Creates a boolean value.</summary>
    /// <param name="value">The boolean.</param>
    /// <returns>The value.</returns>
    public static ExprValue FromBool(bool value) => new(ExprType.Bool, 0m, null, value, default, null);

    /// <summary>Creates a date value.</summary>
    /// <param name="utc">The instant (kind Utc, millisecond precision).</param>
    /// <returns>The value.</returns>
    public static ExprValue FromDate(DateTime utc) => new(ExprType.Date, 0m, null, false, utc, null);

    /// <summary>Creates a list value.</summary>
    /// <param name="rows">The rows.</param>
    /// <returns>The value.</returns>
    public static ExprValue FromList(IReadOnlyList<IReadOnlyDictionary<string, ExprValue>> rows) => new(ExprType.List, 0m, null, false, default, rows);

    /// <summary>The canonical text of a scalar value: normalized number text, the text itself, true or false, or ISO 8601 UTC for a date.</summary>
    /// <returns>The canonical text. A list renders as its row count in brackets (diagnostic use only).</returns>
    /// <remarks>Steps: switch on the type; a number goes through <see cref="DecimalMath.ToCanonical"/>; a date through <see cref="IsoDates.Format"/>.</remarks>
    public string ToCanonicalString() => Type switch
    {
        ExprType.Number => DecimalMath.ToCanonical(NumberValue),
        ExprType.Text => TextValue!,
        ExprType.Bool => BoolValue ? "true" : "false",
        ExprType.Date => IsoDates.Format(DateValue),
        _ => "[list of " + (Rows?.Count ?? 0).ToString(CultureInfo.InvariantCulture) + " rows]"
    };

    /// <summary>The lower-case type name used in vectors and diagnostics (number, text, bool, date, list, any).</summary>
    /// <param name="type">The type.</param>
    /// <returns>The name.</returns>
    public static string TypeName(ExprType type) => type switch
    {
        ExprType.Number => "number",
        ExprType.Text => "text",
        ExprType.Bool => "bool",
        ExprType.Date => "date",
        ExprType.List => "list",
        _ => "any"
    };
}

/// <summary>One named result of a Calculate step.</summary>
/// <param name="Name">The value's name.</param>
/// <param name="Value">The value.</param>
public sealed record NamedValue(string Name, ExprValue Value);

/// <summary>What a binding reference resolved to: a value, or a stable error code (for example MissingValue) when it could not be turned into one.</summary>
/// <param name="Value">The value, or null when it failed.</param>
/// <param name="ErrorCode">The reason code, or null on success.</param>
public readonly record struct BindingValue(ExprValue? Value, string? ErrorCode)
{
    /// <summary>A resolved binding.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The binding value.</returns>
    public static BindingValue Of(ExprValue value) => new(value, null);

    /// <summary>A binding that could not be used.</summary>
    /// <param name="code">The reason code from <see cref="ReasonCodes"/>.</param>
    /// <returns>The binding value.</returns>
    public static BindingValue Failed(string code) => new(null, code);
}
