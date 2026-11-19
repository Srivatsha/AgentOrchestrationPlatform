// File: ReadTableSqlBuilder.cs
// Builds the SQL of a read-table call ONLY from the published declaration (threat model R8, R9). Nothing here is text from the model:
//   * every identifier (schema, object, column) was matched ordinally to the declaration by the runtime, is checked here again against the declared list,
//     refused when empty, longer than 128 characters or holding a control character, and emitted as [name] with every ] doubled;
//   * the filter operators are the fixed FilterOperator enum, each value is its own bound parameter (@f0, @f1_0, ...), "in" takes 1 to 100 values,
//     startsWith escapes the escape character, %, _ and [ and binds value + "%" with ESCAPE '\';
//   * paging is OFFSET @o ROWS FETCH NEXT @n ROWS ONLY with bound integers (offset 0 to 100,000), over a DETERMINISTIC ORDER BY: the requested order columns,
//     then the declared key columns not yet listed, or, when there are no key columns, every selected column;
//   * a sensitive column is selected as the constant N'[redacted]' so its value never leaves the server (R24).
// The builder is pure (no connection), so its output is unit-tested directly.

using System.Text;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>The built statement.</summary>
/// <param name="Sql">The SQL text; holds only quoted declared identifiers and @ placeholders.</param>
/// <param name="Parameters">The typed parameters.</param>
/// <param name="ResultColumns">The columns the reader will return, in order.</param>
internal sealed record BuiltReadTable(string Sql, IReadOnlyList<SqlParameter> Parameters, IReadOnlyList<RelationalColumnDeclaration> ResultColumns);

/// <summary>The outcome of building: a statement or a stable code.</summary>
/// <param name="Statement">The statement, or null on refusal.</param>
/// <param name="ErrorCode">The refusal code (COLUMN_NOT_DECLARED or invalid_arguments), or null.</param>
internal sealed record ReadTableBuildResult(BuiltReadTable? Statement, string? ErrorCode);

/// <summary>Builds read-table SQL from a declaration.</summary>
internal static class ReadTableSqlBuilder
{
    /// <summary>The literal selected in place of a sensitive column.</summary>
    public const string RedactedText = "[redacted]";

    /// <summary>Quotes an identifier as [name] with ] doubled.</summary>
    /// <param name="identifier">The identifier.</param>
    /// <returns>The quoted identifier, or null when it is empty, longer than 128 characters or contains a control character.</returns>
    public static string? QuoteIdentifier(string? identifier)
    {
        if (string.IsNullOrEmpty(identifier) || identifier.Length > RelationalLimits.MaxIdentifierLength || identifier.Any(char.IsControl))
        {
            return null;
        }

        return "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    /// <summary>Escapes a LIKE pattern value for ESCAPE '\' (escape character, %, _ and [).</summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The escaped value.</returns>
    public static string EscapeLike(string value)
    {
        var builder = new StringBuilder(value.Length + 4);
        foreach (var c in value)
        {
            if (c is '\\' or '%' or '_' or '[')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>Builds the statement.</summary>
    /// <param name="operation">The read-table operation (declaration plus typed filters).</param>
    /// <param name="rowLimit">How many rows to ask for (the effective cap plus one, so truncation can be detected).</param>
    /// <returns>The statement or a refusal code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Quote the object and check the offset; check every selected, filter, order and key column against the declared list (ordinal).
    /// 2. Build the select list (a sensitive column becomes N'[redacted]'), the WHERE clause (fixed operators, one bound parameter per value), and the deterministic ORDER BY.
    /// 3. Append OFFSET and FETCH with bound integers and return the SQL, parameters and the result columns.
    /// </remarks>
    public static ReadTableBuildResult Build(ReadTableOperation operation, int rowLimit)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var schema = QuoteIdentifier(operation.Schema);
        var objectName = QuoteIdentifier(operation.Object);
        if (schema is null || objectName is null || operation.Offset < 0 || operation.Offset > RelationalLimits.MaxOffset || rowLimit < 1 || operation.SelectedColumns.Count == 0)
        {
            return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
        }

        var declared = new Dictionary<string, RelationalColumnDeclaration>(StringComparer.Ordinal);
        foreach (var column in operation.DeclaredColumns)
        {
            declared[column.Name] = column;
        }

        var selected = new List<RelationalColumnDeclaration>();
        foreach (var name in operation.SelectedColumns)
        {
            if (!declared.TryGetValue(name, out var column) || selected.Any(s => string.Equals(s.Name, name, StringComparison.Ordinal)) || QuoteIdentifier(name) is null)
            {
                return new ReadTableBuildResult(null, RelationalErrorCodes.ColumnNotDeclared);
            }

            selected.Add(column);
        }

        var parameters = new List<SqlParameter>();
        var where = new List<string>();
        var counter = 0;
        foreach (var filter in operation.Filters)
        {
            if (!declared.TryGetValue(filter.Column, out var column) || QuoteIdentifier(filter.Column) is not { } quoted)
            {
                return new ReadTableBuildResult(null, RelationalErrorCodes.ColumnNotDeclared);
            }

            var index = counter++;
            switch (filter.Operator)
            {
                case FilterOperator.IsNull:
                case FilterOperator.IsNotNull:
                    if (filter.Values.Count != 0)
                    {
                        return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                    }

                    where.Add(quoted + (filter.Operator == FilterOperator.IsNull ? " IS NULL" : " IS NOT NULL"));
                    break;
                case FilterOperator.In:
                {
                    if (filter.Values.Count is < 1 or > RelationalLimits.MaxInValues)
                    {
                        return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                    }

                    var names = new List<string>();
                    for (var v = 0; v < filter.Values.Count; v++)
                    {
                        var parameter = SqlServerParameters.CreateForColumn($"@f{index}_{v}", column.SqlType, filter.Values[v]);
                        if (parameter is null)
                        {
                            return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                        }

                        parameters.Add(parameter);
                        names.Add(parameter.ParameterName);
                    }

                    where.Add(quoted + " IN (" + string.Join(", ", names) + ")");
                    break;
                }

                case FilterOperator.StartsWith:
                {
                    if (filter.Values.Count != 1 || filter.Values[0] is not string text || column.SqlType is not ("char" or "varchar" or "nchar" or "nvarchar"))
                    {
                        return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                    }

                    var parameter = SqlServerParameters.CreateForColumn($"@f{index}", column.SqlType, EscapeLike(text) + "%");
                    if (parameter is null)
                    {
                        return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                    }

                    parameters.Add(parameter);
                    where.Add(quoted + " LIKE " + parameter.ParameterName + " ESCAPE '\\'");
                    break;
                }

                default:
                {
                    var op = filter.Operator switch
                    {
                        FilterOperator.Eq => "=",
                        FilterOperator.Ne => "<>",
                        FilterOperator.Lt => "<",
                        FilterOperator.Le => "<=",
                        FilterOperator.Gt => ">",
                        FilterOperator.Ge => ">=",
                        _ => null,
                    };
                    if (op is null || filter.Values.Count != 1)
                    {
                        return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                    }

                    var parameter = SqlServerParameters.CreateForColumn($"@f{index}", column.SqlType, filter.Values[0]);
                    if (parameter is null)
                    {
                        return new ReadTableBuildResult(null, RelationalErrorCodes.InvalidArguments);
                    }

                    parameters.Add(parameter);
                    where.Add(quoted + " " + op + " " + parameter.ParameterName);
                    break;
                }
            }
        }

        var order = new List<string>();
        var ordered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in operation.OrderBy)
        {
            if (!declared.ContainsKey(item.Column) || QuoteIdentifier(item.Column) is not { } quoted)
            {
                return new ReadTableBuildResult(null, RelationalErrorCodes.ColumnNotDeclared);
            }

            if (ordered.Add(item.Column))
            {
                order.Add("[t]." + quoted + (item.Descending ? " DESC" : " ASC"));
            }
        }

        foreach (var key in operation.KeyColumns)
        {
            if (!declared.ContainsKey(key) || QuoteIdentifier(key) is not { } quoted)
            {
                return new ReadTableBuildResult(null, RelationalErrorCodes.ColumnNotDeclared);
            }

            if (ordered.Add(key))
            {
                order.Add("[t]." + quoted + " ASC");
            }
        }

        if (operation.KeyColumns.Count == 0)
        {
            foreach (var column in selected.Where(c => ordered.Add(c.Name)))
            {
                order.Add("[t]." + QuoteIdentifier(column.Name) + " ASC");
            }
        }

        var select = selected.Select(c => c.Sensitive
            ? "N'" + RedactedText + "' AS " + QuoteIdentifier(c.Name)
            : QuoteIdentifier(c.Name));
        parameters.Add(new SqlParameter { ParameterName = "@o", SqlDbType = System.Data.SqlDbType.Int, Value = operation.Offset });
        parameters.Add(new SqlParameter { ParameterName = "@n", SqlDbType = System.Data.SqlDbType.Int, Value = rowLimit });
        var sql = "SELECT " + string.Join(", ", select) + " FROM " + schema + "." + objectName + " AS [t]"
            + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : string.Empty)
            + " ORDER BY " + string.Join(", ", order)
            + " OFFSET @o ROWS FETCH NEXT @n ROWS ONLY";
        return new ReadTableBuildResult(new BuiltReadTable(sql, parameters, selected), null);
    }
}
