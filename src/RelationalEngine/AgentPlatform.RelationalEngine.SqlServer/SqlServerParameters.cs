// File: SqlServerParameters.cs
// Creates SqlParameter objects with an EXPLICIT SqlDbType and size for every bound value (threat model R7; AddWithValue is banned by an architecture test).
// Two entry points: approved-query parameters (type from the declared manifest type, string size from the declared maxLength, at most 4,000) and
// read-table filter values (type from the declared SQL type of the column). Values are checked BEFORE connecting: a string longer than its size, a
// non-finite double, a decimal that does not fit its declared precision and scale, an integer outside the column's range or a date outside the column
// type's range returns null (the caller maps that to invalid_arguments), so SqlClient never truncates or overflows silently. No SQL text is ever built
// from a value; a value is only ever a parameter.

using System.Data;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>Builds typed SQL parameters.</summary>
internal static class SqlServerParameters
{
    /// <summary>Creates the parameter of an approved query.</summary>
    /// <param name="parameter">The typed value from the binder.</param>
    /// <returns>The parameter named "@" + name, or null when the value does not fit its declared type.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A null value binds SQL NULL with the declared type.
    /// 2. Otherwise check the CLR type matches the declared value type and the value is inside the type's range (length, precision and scale, finiteness).
    /// 3. Set SqlDbType, Size (strings), Precision and Scale (decimals) explicitly.
    /// </remarks>
    public static SqlParameter? CreateApproved(RelationalParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var name = "@" + parameter.Name;
        switch (parameter.Type)
        {
            case RelationalValueType.String:
            {
                var size = Math.Clamp(parameter.MaxLength ?? RelationalLimits.MaxStringParameterLength, 1, RelationalLimits.MaxStringParameterLength);
                if (parameter.Value is not null && (parameter.Value is not string text || text.Length > size))
                {
                    return null;
                }

                return Make(name, SqlDbType.NVarChar, size, parameter.Value);
            }

            case RelationalValueType.Int64:
                return parameter.Value is null or long ? Make(name, SqlDbType.BigInt, 0, parameter.Value) : null;
            case RelationalValueType.Decimal:
            {
                if (parameter.Value is null)
                {
                    return Make(name, SqlDbType.Decimal, 0, null, parameter.Precision ?? 38, parameter.Scale ?? 0);
                }

                if (parameter.Value is not decimal value)
                {
                    return null;
                }

                var precision = parameter.Precision ?? 38;
                var scale = parameter.Scale ?? ScaleOf(value);
                return FitsDecimal(value, precision, scale) ? Make(name, SqlDbType.Decimal, 0, value, precision, scale) : null;
            }

            case RelationalValueType.Double:
                return parameter.Value is null || (parameter.Value is double d && double.IsFinite(d)) ? Make(name, SqlDbType.Float, 0, parameter.Value) : null;
            case RelationalValueType.Boolean:
                return parameter.Value is null or bool ? Make(name, SqlDbType.Bit, 0, parameter.Value) : null;
            case RelationalValueType.Date:
                return parameter.Value switch
                {
                    null => Make(name, SqlDbType.Date, 0, null),
                    DateOnly dateOnly => Make(name, SqlDbType.Date, 0, dateOnly.ToDateTime(TimeOnly.MinValue)),
                    DateTime dateTime => Make(name, SqlDbType.Date, 0, dateTime.Date),
                    _ => null,
                };
            case RelationalValueType.DateTime2:
                return parameter.Value is null or DateTime ? Make(name, SqlDbType.DateTime2, 0, parameter.Value) : null;
            case RelationalValueType.DateTimeOffset:
                return parameter.Value is null or DateTimeOffset ? Make(name, SqlDbType.DateTimeOffset, 0, parameter.Value) : null;
            case RelationalValueType.Guid:
                return parameter.Value is null or Guid ? Make(name, SqlDbType.UniqueIdentifier, 0, parameter.Value) : null;
            default:
                return null;
        }
    }

    /// <summary>Creates the parameter for a read-table filter value, typed from the column's declared SQL type.</summary>
    /// <param name="name">The parameter name including "@".</param>
    /// <param name="sqlType">The declared SQL type of the column (lower case, one of the R16 readable types).</param>
    /// <param name="value">The value converted by the binder to the matching CLR type (never null for a comparison).</param>
    /// <returns>The parameter, or null when the value is outside the column type's range or has the wrong CLR type.</returns>
    public static SqlParameter? CreateForColumn(string name, string sqlType, object? value)
    {
        if (value is null)
        {
            return null;
        }

        switch (sqlType)
        {
            case "tinyint":
                return value is long b && b is >= 0 and <= 255 ? Make(name, SqlDbType.TinyInt, 0, (byte)b) : null;
            case "smallint":
                return value is long s && s is >= short.MinValue and <= short.MaxValue ? Make(name, SqlDbType.SmallInt, 0, (short)s) : null;
            case "int":
                return value is long i && i is >= int.MinValue and <= int.MaxValue ? Make(name, SqlDbType.Int, 0, (int)i) : null;
            case "bigint":
                return value is long ? Make(name, SqlDbType.BigInt, 0, value) : null;
            case "bit":
                return value is bool ? Make(name, SqlDbType.Bit, 0, value) : null;
            case "decimal" or "numeric":
                return value is decimal dec && FitsDecimal(dec, 38, ScaleOf(dec)) ? Make(name, SqlDbType.Decimal, 0, dec, 38, ScaleOf(dec)) : null;
            case "money":
                return value is decimal m && Math.Abs(m) <= 922337203685477.5807m ? Make(name, SqlDbType.Money, 0, m) : null;
            case "smallmoney":
                return value is decimal sm && Math.Abs(sm) <= 214748.3647m ? Make(name, SqlDbType.SmallMoney, 0, sm) : null;
            case "float":
                return value is double f && double.IsFinite(f) ? Make(name, SqlDbType.Float, 0, f) : null;
            case "real":
                return value is double r && double.IsFinite(r) && Math.Abs(r) <= float.MaxValue ? Make(name, SqlDbType.Real, 0, (float)r) : null;
            case "char" or "varchar":
                // A non-ASCII value would be converted through the column's code page and could match something else, so it is bound as Unicode.
                return value is string t && t.Length <= RelationalLimits.MaxStringParameterLength
                    ? Make(name, t.All(c => c < 0x80) ? SqlDbType.VarChar : SqlDbType.NVarChar, RelationalLimits.MaxStringParameterLength, t)
                    : null;
            case "nchar" or "nvarchar":
                return value is string u && u.Length <= RelationalLimits.MaxStringParameterLength ? Make(name, SqlDbType.NVarChar, RelationalLimits.MaxStringParameterLength, u) : null;
            case "date":
                return value switch
                {
                    DateOnly d => Make(name, SqlDbType.Date, 0, d.ToDateTime(TimeOnly.MinValue)),
                    DateTime dt => Make(name, SqlDbType.Date, 0, dt.Date),
                    _ => null,
                };
            case "datetime":
                return value is DateTime a && a >= new DateTime(1753, 1, 1) ? Make(name, SqlDbType.DateTime, 0, a) : null;
            case "smalldatetime":
                return value is DateTime sd && sd >= new DateTime(1900, 1, 1) && sd < new DateTime(2079, 6, 7) ? Make(name, SqlDbType.SmallDateTime, 0, sd) : null;
            case "datetime2":
                return value is DateTime d2 ? Make(name, SqlDbType.DateTime2, 0, d2) : null;
            case "datetimeoffset":
                return value is DateTimeOffset o ? Make(name, SqlDbType.DateTimeOffset, 0, o) : null;
            case "uniqueidentifier":
                return value is Guid g ? Make(name, SqlDbType.UniqueIdentifier, 0, g) : null;
            default:
                return null;
        }
    }

    /// <summary>Gets the number of decimal places of a decimal value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The scale 0 to 28.</returns>
    public static byte ScaleOf(decimal value) => (byte)((decimal.GetBits(value)[3] >> 16) & 0xFF);

    /// <summary>Checks a decimal fits precision and scale without rounding.</summary>
    /// <param name="value">The value.</param>
    /// <param name="precision">Total digits (1 to 38).</param>
    /// <param name="scale">Digits after the point.</param>
    /// <returns>True when it fits exactly.</returns>
    private static bool FitsDecimal(decimal value, byte precision, byte scale)
    {
        if (precision is 0 or > 38 || scale > precision || scale > 28)
        {
            return false;
        }

        if (Math.Round(value, scale) != value)
        {
            return false;
        }

        var integerDigits = precision - scale;
        return integerDigits >= 29 || Math.Abs(value) < Pow10(integerDigits);
    }

    /// <summary>Computes 10 to the power n for n up to 28.</summary>
    private static decimal Pow10(int n)
    {
        var result = 1m;
        for (var i = 0; i < n; i++)
        {
            result *= 10m;
        }

        return result;
    }

    /// <summary>Builds a parameter with every property set explicitly.</summary>
    private static SqlParameter Make(string name, SqlDbType type, int size, object? value, byte precision = 0, byte scale = 0)
    {
        var parameter = new SqlParameter { ParameterName = name, SqlDbType = type, Value = value ?? DBNull.Value, Direction = ParameterDirection.Input };
        if (size > 0)
        {
            parameter.Size = size;
        }

        if (type == SqlDbType.Decimal)
        {
            parameter.Precision = precision == 0 ? (byte)38 : precision;
            parameter.Scale = scale;
        }

        return parameter;
    }
}
