// File: SqlWordLists.cs
// The ALLOW-LISTS and the never-an-identifier sets of the read-only statement validator (threat model 6.1 condition 1, section 6.2; R2, R4, R6).
// The control is the allow-list: a keyword outside AllowedKeywords is refused in every grammar position, a function outside BuiltInFunctions is
// refused wherever a name is followed by "(", and a type outside AllowedTypes is refused in CAST and CONVERT. NeverIdentifier is the second wall: it is
// every T-SQL reserved word, every allow-listed keyword and a list of dangerous non-reserved words (GO, THROW, OUTPUT, APPLY, table hints, ...), so a
// word the authors of the lists forgot can never slip through as a bare alias or column name in a position the grammar would otherwise accept.
// The lists only grow through review by the Security Architect (threat model 6.2).

namespace AgentPlatform.RelationalEngine.Application.Validation;

/// <summary>The word lists of the validator. All lookups are case-insensitive.</summary>
public static class SqlWordLists
{
    /// <summary>Keywords the grammar may use (threat model 6.2). WITH is accepted only at the start of the statement (a CTE list).</summary>
    public static readonly IReadOnlySet<string> AllowedKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "DISTINCT", "TOP", "FROM", "WHERE", "AS", "AND", "OR", "NOT", "IN", "EXISTS", "BETWEEN", "LIKE", "ESCAPE", "IS", "NULL",
        "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC", "OFFSET",
        "ROWS", "ROW", "FETCH", "NEXT", "FIRST", "ONLY", "UNION", "ALL", "EXCEPT", "INTERSECT", "CASE", "WHEN", "THEN", "ELSE", "END", "WITH", "OVER",
        "PARTITION", "CAST", "CONVERT", "TRY_CAST", "TRY_CONVERT", "COLLATE", "ANY", "SOME",
    };

    /// <summary>Built-in functions a template may call (threat model 6.2). Never a metadata, security or system function, never a user-defined or table-valued one.</summary>
    public static readonly IReadOnlySet<string> BuiltInFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "COUNT", "COUNT_BIG", "SUM", "AVG", "MIN", "MAX", "STRING_AGG", "ROW_NUMBER", "RANK", "DENSE_RANK", "NTILE", "LAG", "LEAD",
        "UPPER", "LOWER", "LTRIM", "RTRIM", "TRIM", "LEN", "DATALENGTH", "SUBSTRING", "LEFT", "RIGHT", "REPLACE", "CHARINDEX", "CONCAT", "COALESCE", "ISNULL", "NULLIF", "IIF",
        "ABS", "ROUND", "FLOOR", "CEILING", "DATEADD", "DATEDIFF", "DATEPART", "DATEFROMPARTS", "EOMONTH", "YEAR", "MONTH", "DAY", "GETDATE", "GETUTCDATE",
        "SYSDATETIME", "SYSUTCDATETIME",
    };

    /// <summary>Functions that take a date part word as their first argument.</summary>
    public static readonly IReadOnlySet<string> DatePartFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DATEADD", "DATEDIFF", "DATEPART" };

    /// <summary>Functions that are only valid with an OVER clause.</summary>
    public static readonly IReadOnlySet<string> WindowOnlyFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ROW_NUMBER", "RANK", "DENSE_RANK", "NTILE", "LAG", "LEAD" };

    /// <summary>Functions that may take an OVER clause.</summary>
    public static readonly IReadOnlySet<string> AggregateFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "COUNT", "COUNT_BIG", "SUM", "AVG", "MIN", "MAX" };

    /// <summary>Date part words (the closed list of DATEADD, DATEDIFF and DATEPART).</summary>
    public static readonly IReadOnlySet<string> DateParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "year", "yy", "yyyy", "quarter", "qq", "q", "month", "mm", "m", "dayofyear", "dy", "y", "day", "dd", "d", "week", "wk", "ww", "weekday", "dw",
        "hour", "hh", "minute", "mi", "n", "second", "ss", "s", "millisecond", "ms",
    };

    /// <summary>Data type names allowed in CAST and CONVERT: the R16 readable types, so a cast cannot produce a type the engine refuses to read.</summary>
    public static readonly IReadOnlySet<string> AllowedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "tinyint", "smallint", "int", "bigint", "bit", "decimal", "numeric", "money", "smallmoney", "float", "real", "char", "varchar", "nchar", "nvarchar",
        "date", "time", "datetime", "datetime2", "smalldatetime", "datetimeoffset", "uniqueidentifier",
    };

    /// <summary>The T-SQL reserved keywords plus the ODBC and future reserved words that matter; none can be a bare identifier.</summary>
    private static readonly string[] Reserved =
    {
        "ADD", "ALL", "ALTER", "AND", "ANY", "AS", "ASC", "AUTHORIZATION", "BACKUP", "BEGIN", "BETWEEN", "BREAK", "BROWSE", "BULK", "BY", "CASCADE", "CASE", "CHECK", "CHECKPOINT",
        "CLOSE", "CLUSTERED", "COALESCE", "COLLATE", "COLUMN", "COMMIT", "COMPUTE", "CONSTRAINT", "CONTAINS", "CONTAINSTABLE", "CONTINUE", "CONVERT", "CREATE", "CROSS", "CURRENT",
        "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "CURRENT_USER", "CURSOR", "DATABASE", "DBCC", "DEALLOCATE", "DECLARE", "DEFAULT", "DELETE", "DENY", "DESC", "DISK",
        "DISTINCT", "DISTRIBUTED", "DOUBLE", "DROP", "DUMP", "ELSE", "END", "ERRLVL", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "EXIT", "EXTERNAL", "FETCH", "FILE",
        "FILLFACTOR", "FOR", "FOREIGN", "FREETEXT", "FREETEXTTABLE", "FROM", "FULL", "FUNCTION", "GOTO", "GRANT", "GROUP", "HAVING", "HOLDLOCK", "IDENTITY", "IDENTITY_INSERT",
        "IDENTITYCOL", "IF", "IN", "INDEX", "INNER", "INSERT", "INTERSECT", "INTO", "IS", "JOIN", "KEY", "KILL", "LEFT", "LIKE", "LINENO", "LOAD", "MERGE", "NATIONAL", "NOCHECK",
        "NONCLUSTERED", "NOT", "NULL", "NULLIF", "OF", "OFF", "OFFSETS", "ON", "OPEN", "OPENDATASOURCE", "OPENQUERY", "OPENROWSET", "OPENXML", "OPTION", "OR", "ORDER", "OUTER",
        "OVER", "PERCENT", "PIVOT", "PLAN", "PRECISION", "PRIMARY", "PRINT", "PROC", "PROCEDURE", "PUBLIC", "RAISERROR", "READ", "READTEXT", "RECONFIGURE", "REFERENCES",
        "REPLICATION", "RESTORE", "RESTRICT", "RETURN", "REVERT", "REVOKE", "RIGHT", "ROLLBACK", "ROWCOUNT", "ROWGUIDCOL", "RULE", "SAVE", "SCHEMA", "SECURITYAUDIT", "SELECT",
        "SEMANTICKEYPHRASETABLE", "SEMANTICSIMILARITYDETAILSTABLE", "SEMANTICSIMILARITYTABLE", "SESSION_USER", "SET", "SETUSER", "SHUTDOWN", "SOME", "STATISTICS", "SYSTEM_USER",
        "TABLE", "TABLESAMPLE", "TEXTSIZE", "THEN", "TO", "TOP", "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY_CONVERT", "TSEQUAL", "UNION", "UNIQUE", "UNPIVOT", "UPDATE",
        "UPDATETEXT", "USE", "USER", "VALUES", "VARYING", "VIEW", "WAITFOR", "WHEN", "WHERE", "WHILE", "WITH", "WITHIN", "WRITETEXT",
    };

    /// <summary>Dangerous non-reserved words: batch separators, error raising, output clauses, table hints, query hints, XML and JSON forms.</summary>
    private static readonly string[] Dangerous =
    {
        "GO", "THROW", "OUTPUT", "APPLY", "OPENJSON", "NOLOCK", "XLOCK", "UPDLOCK", "TABLOCK", "TABLOCKX", "PAGLOCK", "ROWLOCK", "READPAST", "READUNCOMMITTED", "READCOMMITTED",
        "REPEATABLEREAD", "SERIALIZABLE", "SNAPSHOT", "NOWAIT", "FORCESEEK", "FORCESCAN", "XML", "JSON", "TIES", "RECOMPILE", "MAXDOP", "SEQUENCE", "DELAY", "TRY", "CATCH",
        "OPENROWSET_BULK", "RESTORE", "SAVE", "SYNONYM", "MOVE", "KEEPFIXED", "FAST", "HASH", "LOOP", "LOOKUP", "USE_HINT", "OPTIMIZE", "EXPAND", "FORCE",
    };

    private static readonly HashSet<string> NeverIdentifier = BuildNeverIdentifier();

    /// <summary>Gets whether a bare word may never be used as an identifier or alias (reserved, allow-listed keyword, or dangerous), or looks like a procedure name.</summary>
    /// <param name="word">The bare word as written.</param>
    /// <returns>True when the validator must refuse it in an identifier position.</returns>
    public static bool IsNeverIdentifier(string word) =>
        NeverIdentifier.Contains(word)
        || word.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)
        || word.StartsWith("xp_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds the never-an-identifier set.</summary>
    private static HashSet<string> BuildNeverIdentifier()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in Reserved.Concat(Dangerous).Concat(AllowedKeywords))
        {
            set.Add(word);
        }

        return set;
    }
}
