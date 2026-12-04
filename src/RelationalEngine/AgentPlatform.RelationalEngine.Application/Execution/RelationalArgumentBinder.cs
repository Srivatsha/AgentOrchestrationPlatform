// File: RelationalArgumentBinder.cs
// Turns the model's arguments (JSON) into a typed RelationalOperation, using ONLY the published operation declaration (threat model R5, R7, R8, R9,
// R26, C30). Nothing the model sends becomes SQL text, an identifier, an operator or a server choice:
//   * approvedQuery: the argument keys must be exactly the declared parameter names (an undeclared key, such as a tenant or connection id, is
//     refused); required parameters must be present; each value is converted to the declared type and range BEFORE any connection is opened (strings
//     above maxLength, NaN and Infinity, out-of-range numbers and malformed dates are refused);
//   * readTable: columns, filters and order items must name DECLARED columns (exact ordinal match first, else the single declared column that matches ignoring letter case, which is then used under its DECLARED name; COLUMN_NOT_DECLARED otherwise, and the refusal text lists the declared column names); operators come from a
//     fixed set; "in" takes at most 100 values; offset at most 100,000; the limit can only lower the cap;
//   * describeSchema: takes no arguments.
// The result holds converted CLR values for the adapter to bind with explicit database types; the binder never logs values and its errors are codes.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Execution;

/// <summary>The binder's answer.</summary>
/// <param name="Operation">The typed operation, or null on failure (describeSchema has none).</param>
/// <param name="RequestedLimit">The caller's own limit (readTable), which can only lower the cap.</param>
/// <param name="ErrorCode">invalid_arguments or COLUMN_NOT_DECLARED, else null.</param>
public sealed record BindResult(RelationalOperation? Operation, int? RequestedLimit, string? ErrorCode)
{
    /// <summary>SE-B15: a fixed sentence naming the input and the type in words ("Input amount must be a whole number."), never the value; null when the code's own fixed text applies.</summary>
    public string? Message { get; init; }

    /// <summary>True when binding succeeded.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The failure.</returns>
    public static BindResult Fail(string code) => new(null, null, code);
}

/// <summary>Binds model arguments onto a declared operation.</summary>
public static class RelationalArgumentBinder
{
    /// <summary>SE-B15: an integer given as text. [0-9] and not \d, which matches non-ASCII digits in .NET; \z and not $, which allows a trailing newline.</summary>
    private static readonly Regex IntegerText = new(@"^-?[0-9]{1,18}\z", RegexOptions.CultureInvariant);

    /// <summary>SE-B15: a number given as text: no plus sign, exponent, separator or hex.</summary>
    private static readonly Regex NumberText = new(@"^-?[0-9]{1,29}(\.[0-9]{1,28})?\z", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, FilterOperator> Operators = new(StringComparer.Ordinal)
    {
        ["eq"] = FilterOperator.Eq, ["ne"] = FilterOperator.Ne, ["lt"] = FilterOperator.Lt, ["le"] = FilterOperator.Le, ["gt"] = FilterOperator.Gt, ["ge"] = FilterOperator.Ge,
        ["in"] = FilterOperator.In, ["isNull"] = FilterOperator.IsNull, ["isNotNull"] = FilterOperator.IsNotNull, ["startsWith"] = FilterOperator.StartsWith,
    };

    /// <summary>Binds the arguments of one call.</summary>
    /// <param name="spec">The published operation declaration.</param>
    /// <param name="argumentsJson">The model's arguments.</param>
    /// <returns>The typed operation or a stable failure code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the arguments as a bounded JSON object (depth 8); anything else is invalid_arguments.
    /// 2. By kind: bind the declared parameters (approvedQuery), the declared columns, filters, order and paging (readTable), or require no arguments (describeSchema).
    /// </remarks>
    public static BindResult Bind(RelationalOperationSpec spec, string argumentsJson)
    {
        ArgumentNullException.ThrowIfNull(spec);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }

            return spec.Kind switch
            {
                RelationalConstants.ApprovedQueryKind => BindQuery(spec, root),
                RelationalConstants.ReadTableKind => BindReadTable(spec, root),
                RelationalConstants.DescribeSchemaKind => root.EnumerateObject().Any() ? BindResult.Fail(RelationalErrorCodes.InvalidArguments) : new BindResult(null, null, null),
                _ => BindResult.Fail(RelationalErrorCodes.DefinitionInvalid),
            };
        }
    }

    /// <summary>Binds an approved query's declared parameters.</summary>
    private static BindResult BindQuery(RelationalOperationSpec spec, JsonElement root)
    {
        var declared = spec.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!declared.ContainsKey(property.Name))
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }
        }

        var bound = new List<RelationalParameter>();
        foreach (var parameter in spec.Parameters)
        {
            var type = ParameterType(parameter);
            if (!root.TryGetProperty(parameter.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (parameter.Required)
                {
                    return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
                }

                bound.Add(new RelationalParameter(parameter.Name, type, null, parameter.MaxLength ?? RelationalLimits.MaxStringParameterLength, parameter.Precision, parameter.Scale));
                continue;
            }

            if (!TryConvert(value, type, parameter.MaxLength ?? RelationalLimits.MaxStringParameterLength, parameter.Precision, parameter.Scale, out var converted))
            {
                return new BindResult(null, null, RelationalErrorCodes.InvalidArguments) { Message = "Input " + parameter.Name + " must be " + TypeInWords(parameter.Type) + "." };
            }

            bound.Add(new RelationalParameter(parameter.Name, type, converted, parameter.MaxLength ?? RelationalLimits.MaxStringParameterLength, parameter.Precision, parameter.Scale));
        }

        return new BindResult(new ApprovedQueryOperation(spec.Sql!, bound, spec.Columns), null, null);
    }

    /// <summary>Binds a read-table call's columns, filters, order and paging.</summary>
    private static BindResult BindReadTable(RelationalOperationSpec spec, JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not ("columns" or "filters" or "orderBy" or "limit" or "offset"))
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }
        }

        var declared = spec.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var notDeclared = NotDeclared(spec);
        var selected = new List<string>();
        if (root.TryGetProperty("columns", out var columns))
        {
            if (columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() == 0 || columns.GetArrayLength() > declared.Count)
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }

            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var column in columns.EnumerateArray())
            {
                var name = column.ValueKind == JsonValueKind.String ? ResolveColumn(spec.Columns, column.GetString()) : null;
                if (name is null)
                {
                    return notDeclared;
                }

                wanted.Add(name);
            }

            selected.AddRange(spec.Columns.Where(c => wanted.Contains(c.Name)).Select(c => c.Name));
        }
        else
        {
            selected.AddRange(spec.Columns.Select(c => c.Name));
        }

        var filters = new List<ReadTableFilter>();
        if (root.TryGetProperty("filters", out var filterArray))
        {
            if (filterArray.ValueKind != JsonValueKind.Array || filterArray.GetArrayLength() > 20)
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }

            foreach (var filter in filterArray.EnumerateArray())
            {
                var bound = BindFilter(filter, spec.Columns, declared, out var code);
                if (bound is null)
                {
                    return code == RelationalErrorCodes.ColumnNotDeclared ? notDeclared : BindResult.Fail(code!);
                }

                filters.Add(bound);
            }
        }

        var order = new List<ReadTableOrder>();
        if (root.TryGetProperty("orderBy", out var orderArray))
        {
            if (orderArray.ValueKind != JsonValueKind.Array || orderArray.GetArrayLength() > 8)
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }

            foreach (var item in orderArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Any(p => p.Name is not ("column" or "direction")))
                {
                    return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
                }

                var name = item.TryGetProperty("column", out var c) && c.ValueKind == JsonValueKind.String ? ResolveColumn(spec.Columns, c.GetString()) : null;
                if (name is null)
                {
                    return notDeclared;
                }

                var direction = item.TryGetProperty("direction", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : "asc";
                if (direction is not ("asc" or "desc"))
                {
                    return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
                }

                order.Add(new ReadTableOrder(name, direction == "desc"));
            }
        }

        int? limit = null;
        if (root.TryGetProperty("limit", out var limitElement))
        {
            if (limitElement.ValueKind != JsonValueKind.Number || !limitElement.TryGetInt32(out var l) || l < 1 || l > RelationalLimits.HardCapRecords)
            {
                return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
            }

            limit = l;
        }

        var offset = 0;
        if (root.TryGetProperty("offset", out var offsetElement) && (offsetElement.ValueKind != JsonValueKind.Number || !offsetElement.TryGetInt32(out offset) || offset < 0 || offset > RelationalLimits.MaxOffset))
        {
            return BindResult.Fail(RelationalErrorCodes.InvalidArguments);
        }

        var operation = new ReadTableOperation(spec.Schema!, spec.Object!, spec.Columns, selected, filters, order, spec.KeyColumns, offset);
        return new BindResult(operation, limit, null);
    }

    /// <summary>Resolves a column name the model gave to a DECLARED column name.</summary>
    /// <param name="columns">The operation's declared columns.</param>
    /// <param name="given">The name the model sent.</param>
    /// <returns>The declared (canonical) name, or null when none matches or more than one matches ignoring case.</returns>
    /// <remarks>
    /// Steps:
    /// 1. An exact ordinal match wins.
    /// 2. Otherwise, if exactly one declared column matches ignoring letter case, return that column's declared name.
    /// 3. Zero or several case-only matches return null (COLUMN_NOT_DECLARED); only declared identifiers are ever returned.
    /// </remarks>
    public static string? ResolveColumn(IReadOnlyList<RelationalColumnDeclaration> columns, string? given)
    {
        if (given is null)
        {
            return null;
        }

        foreach (var column in columns)
        {
            if (string.Equals(column.Name, given, StringComparison.Ordinal))
            {
                return column.Name;
            }
        }

        string? found = null;
        foreach (var column in columns)
        {
            if (string.Equals(column.Name, given, StringComparison.OrdinalIgnoreCase))
            {
                if (found is not null)
                {
                    return null;
                }

                found = column.Name;
            }
        }

        return found;
    }

    /// <summary>Builds the COLUMN_NOT_DECLARED refusal that tells the model which columns the operation declares.</summary>
    /// <param name="spec">The operation declaration.</param>
    /// <returns>The failure with code COLUMN_NOT_DECLARED and a sentence listing the declared column names (names only), at most RelationalLimits.MaxColumnsInRefusal then "...".</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the declared column names, at most the cap; add "..." when more exist.
    /// 2. Append them to the code's fixed text with a note that names match ignoring letter case.
    /// </remarks>
    public static BindResult NotDeclared(RelationalOperationSpec spec)
    {
        var names = spec.Columns.Select(c => c.Name).Take(RelationalLimits.MaxColumnsInRefusal).ToList();
        var message = RelationalErrorCodes.MessageFor(RelationalErrorCodes.ColumnNotDeclared);
        if (names.Count > 0)
        {
            message += " Declared columns: " + string.Join(", ", names) + (spec.Columns.Count > names.Count ? ", ..." : string.Empty) + ". Use these names exactly (letter case is ignored when only one matches).";
        }

        return new BindResult(null, null, RelationalErrorCodes.ColumnNotDeclared) { Message = message };
    }

    /// <summary>Binds one filter object.</summary>
    private static ReadTableFilter? BindFilter(JsonElement filter, IReadOnlyList<RelationalColumnDeclaration> columns, Dictionary<string, RelationalColumnDeclaration> declared, out string? code)
    {
        code = RelationalErrorCodes.InvalidArguments;
        if (filter.ValueKind != JsonValueKind.Object || filter.EnumerateObject().Any(p => p.Name is not ("column" or "op" or "value" or "values")))
        {
            return null;
        }

        var name = filter.TryGetProperty("column", out var c) && c.ValueKind == JsonValueKind.String ? ResolveColumn(columns, c.GetString()) : null;
        if (name is null || !declared.TryGetValue(name, out var column))
        {
            code = RelationalErrorCodes.ColumnNotDeclared;
            return null;
        }

        var opText = filter.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
        if (opText is null || !Operators.TryGetValue(opText, out var op))
        {
            return null;
        }

        var type = ColumnValueType(column.SqlType);
        if (type is null || (op == FilterOperator.StartsWith && type != RelationalValueType.String))
        {
            return null;
        }

        var values = new List<object?>();
        switch (op)
        {
            case FilterOperator.IsNull or FilterOperator.IsNotNull:
                if (filter.TryGetProperty("value", out _) || filter.TryGetProperty("values", out _))
                {
                    return null;
                }

                break;
            case FilterOperator.In:
                if (!filter.TryGetProperty("values", out var many) || many.ValueKind != JsonValueKind.Array || many.GetArrayLength() is 0 or > RelationalLimits.MaxInValues || filter.TryGetProperty("value", out _))
                {
                    return null;
                }

                foreach (var item in many.EnumerateArray())
                {
                    if (!TryConvert(item, type.Value, RelationalLimits.MaxStringParameterLength, null, null, out var converted) || converted is null)
                    {
                        return null;
                    }

                    values.Add(converted);
                }

                break;
            default:
                if (!filter.TryGetProperty("value", out var one) || filter.TryGetProperty("values", out _) || !TryConvert(one, type.Value, RelationalLimits.MaxStringParameterLength, null, null, out var single) || single is null)
                {
                    return null;
                }

                values.Add(single);
                break;
        }

        code = null;
        return new ReadTableFilter(name, op, values);
    }

    /// <summary>SE-B15: the declared parameter type in plain words for an error sentence.</summary>
    /// <param name="declaredType">The manifest type.</param>
    /// <returns>Words such as "a whole number".</returns>
    private static string TypeInWords(string declaredType) => declaredType switch
    {
        "string" => "text",
        "integer" => "a whole number",
        "number" => "a number",
        "boolean" => "true or false",
        "date" => "a date (yyyy-MM-dd)",
        "date-time" => "a date and time",
        _ => "an ID",
    };

    /// <summary>Maps a declared manifest parameter to its database value type.</summary>
    private static RelationalValueType ParameterType(RelationalParameterSpec parameter) => parameter.Type switch
    {
        "string" => RelationalValueType.String,
        "integer" => RelationalValueType.Int64,
        "number" => parameter.Precision is not null ? RelationalValueType.Decimal : RelationalValueType.Double,
        "boolean" => RelationalValueType.Boolean,
        "date" => RelationalValueType.Date,
        "date-time" => RelationalValueType.DateTimeOffset,
        _ => RelationalValueType.Guid,
    };

    /// <summary>Maps a readable SQL type to the value type a filter on it is bound with, or null when filters on it are not supported.</summary>
    /// <param name="sqlType">The declared SQL type (lower case).</param>
    /// <returns>The value type, or null (for example time).</returns>
    public static RelationalValueType? ColumnValueType(string sqlType) => sqlType switch
    {
        "tinyint" or "smallint" or "int" or "bigint" => RelationalValueType.Int64,
        "bit" => RelationalValueType.Boolean,
        "decimal" or "numeric" or "money" or "smallmoney" => RelationalValueType.Decimal,
        "float" or "real" => RelationalValueType.Double,
        "char" or "varchar" or "nchar" or "nvarchar" => RelationalValueType.String,
        "date" => RelationalValueType.Date,
        "datetime" or "datetime2" or "smalldatetime" => RelationalValueType.DateTime2,
        "datetimeoffset" => RelationalValueType.DateTimeOffset,
        "uniqueidentifier" => RelationalValueType.Guid,
        _ => null,
    };

    /// <summary>SE-B15: checks a number given as text: at most 38 characters and the exact pattern.</summary>
    /// <param name="text">The text.</param>
    /// <returns>True when the text is a plain signed decimal number.</returns>
    private static bool IsNumberText(string text) => text.Length <= 38 && NumberText.IsMatch(text);

    /// <summary>Converts one JSON value to the CLR type of a database value type, checking range and length. SE-B15: a JSON string is also accepted, only for integer, number and boolean, by exact rules (no trimming, plus sign, exponent, separators, hex or 1/0/yes).</summary>
    /// <param name="value">The JSON value.</param>
    /// <param name="type">The target type.</param>
    /// <param name="maxLength">The maximum string length.</param>
    /// <param name="precision">The declared decimal precision, or null.</param>
    /// <param name="scale">The declared decimal scale, or null.</param>
    /// <param name="converted">The converted value.</param>
    /// <returns>True when the value fits the type; false for a wrong kind, an out-of-range number, NaN or Infinity, an over-long string or a malformed date or GUID.</returns>
    public static bool TryConvert(JsonElement value, RelationalValueType type, int maxLength, byte? precision, byte? scale, out object? converted)
    {
        converted = null;
        switch (type)
        {
            case RelationalValueType.String:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                var text = value.GetString()!;
                if (text.Length > Math.Min(maxLength, RelationalLimits.MaxStringParameterLength))
                {
                    return false;
                }

                converted = text;
                return true;
            case RelationalValueType.Int64:
                long l;
                if (value.ValueKind == JsonValueKind.String)
                {
                    var asText = value.GetString()!;
                    if (!IntegerText.IsMatch(asText) || !long.TryParse(asText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
                    {
                        return false;
                    }
                }
                else if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out l))
                {
                    return false;
                }

                converted = l;
                return true;
            case RelationalValueType.Decimal:
                decimal m;
                if (value.ValueKind == JsonValueKind.String)
                {
                    var decimalText = value.GetString()!;
                    if (!IsNumberText(decimalText) || !decimal.TryParse(decimalText, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out m))
                    {
                        return false;
                    }
                }
                else if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out m))
                {
                    return false;
                }

                if (precision is { } p)
                {
                    var s = scale ?? 0;
                    if (decimal.Round(m, s) != m || Math.Abs(m) >= (decimal)Math.Pow(10, p - s))
                    {
                        return false;
                    }
                }

                converted = m;
                return true;
            case RelationalValueType.Double:
                double d;
                if (value.ValueKind == JsonValueKind.String)
                {
                    var doubleText = value.GetString()!;
                    if (!IsNumberText(doubleText) || !double.TryParse(doubleText, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out d))
                    {
                        return false;
                    }
                }
                else if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out d))
                {
                    return false;
                }

                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    return false;
                }

                converted = d;
                return true;
            case RelationalValueType.Boolean:
                if (value.ValueKind == JsonValueKind.String)
                {
                    var flag = value.GetString();
                    if (string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        converted = true;
                        return true;
                    }

                    if (string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        converted = false;
                        return true;
                    }

                    return false;
                }

                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return false;
                }

                converted = value.GetBoolean();
                return true;
            case RelationalValueType.Date:
                if (value.ValueKind != JsonValueKind.String || !DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return false;
                }

                converted = date;
                return true;
            case RelationalValueType.DateTime2:
                if (value.ValueKind != JsonValueKind.String || !DateTime.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                {
                    return false;
                }

                converted = dt;
                return true;
            case RelationalValueType.DateTimeOffset:
                if (value.ValueKind != JsonValueKind.String || !DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
                {
                    return false;
                }

                converted = dto;
                return true;
            case RelationalValueType.Guid:
                if (value.ValueKind != JsonValueKind.String || !Guid.TryParseExact(value.GetString(), "D", out var g))
                {
                    return false;
                }

                converted = g;
                return true;
            default:
                return false;
        }
    }
}
