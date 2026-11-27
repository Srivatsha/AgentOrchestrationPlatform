// File: RelationalProviderModels.cs
// The value types that cross the provider seam (IRelationalProvider). They are plain records with no SqlClient (or any driver) type, so Npgsql and
// Oracle adapters can implement the same seam later. Nothing here carries a secret except RelationalCallContext.Login, which is the redacting
// DatabaseLogin; the call context is never serialised or logged as a whole (its members are ids, limits, the redacted login and the details).
// Parameter VALUES live only in RelationalParameter.Value and in the filters of a read-table call: they are handed to the adapter to be bound with an
// explicit database type (R7), and never to a recorder, a log line or a span.

using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.Application.Provider;

/// <summary>The database type a parameter is bound with (R7). The adapter maps each to its driver type; never AddWithValue.</summary>
public enum RelationalValueType
{
    /// <summary>Unicode text, bound with the declared maximum length (at most 4,000).</summary>
    String = 0,

    /// <summary>64-bit integer.</summary>
    Int64 = 1,

    /// <summary>Exact decimal, bound with the declared precision and scale.</summary>
    Decimal = 2,

    /// <summary>Double-precision float (finite values only).</summary>
    Double = 3,

    /// <summary>Boolean.</summary>
    Boolean = 4,

    /// <summary>Calendar date.</summary>
    Date = 5,

    /// <summary>Date and time without offset (datetime2).</summary>
    DateTime2 = 6,

    /// <summary>Date and time with offset.</summary>
    DateTimeOffset = 7,

    /// <summary>GUID.</summary>
    Guid = 8
}

/// <summary>One bound parameter of an approved query.</summary>
/// <param name="Name">The declared name without the leading @ (matches ^[A-Za-z][A-Za-z0-9_]{0,63}$).</param>
/// <param name="Type">The declared type; the value has already been checked and converted to the matching CLR type.</param>
/// <param name="Value">The value: string, long, decimal, double, bool, DateOnly, DateTime, DateTimeOffset or Guid; or null (SQL NULL).</param>
/// <param name="MaxLength">The declared maximum length of a String (at most 4,000).</param>
/// <param name="Precision">The declared precision of a Decimal.</param>
/// <param name="Scale">The declared scale of a Decimal.</param>
public sealed record RelationalParameter(string Name, RelationalValueType Type, object? Value, int? MaxLength = null, byte? Precision = null, byte? Scale = null);

/// <summary>A declared parameter of an approved query as the validator sees it (the declaration, not a value).</summary>
/// <param name="Name">The declared name without the leading @.</param>
/// <param name="Type">The declared manifest type: string, integer, number, boolean, date, date-time or uuid.</param>
/// <param name="Sensitive">True when the manifest marks the parameter sensitive (R48); carried for a future step-details masker, never used to log a value (the engine logs none, E7).</param>
public sealed record RelationalParameterDeclaration(string Name, string Type, bool Sensitive = false);

/// <summary>A declared result or table column.</summary>
/// <param name="Name">The column name (as returned; for read-table, as in the table).</param>
/// <param name="SqlType">The declared SQL type, one of the R16 readable types (lower case).</param>
/// <param name="Sensitive">True masks the value in step details, logs and usage records (R24); it is still in the model result.</param>
public sealed record RelationalColumnDeclaration(string Name, string SqlType, bool Sensitive);

/// <summary>The operators of a read-table filter (R9). Fixed; never text from the model.</summary>
public enum FilterOperator
{
    /// <summary>Equal.</summary>
    Eq = 0,

    /// <summary>Not equal.</summary>
    Ne = 1,

    /// <summary>Less than.</summary>
    Lt = 2,

    /// <summary>Less than or equal.</summary>
    Le = 3,

    /// <summary>Greater than.</summary>
    Gt = 4,

    /// <summary>Greater than or equal.</summary>
    Ge = 5,

    /// <summary>In a list of at most 100 values, each its own bound parameter.</summary>
    In = 6,

    /// <summary>Is NULL.</summary>
    IsNull = 7,

    /// <summary>Is not NULL.</summary>
    IsNotNull = 8,

    /// <summary>Starts with; the adapter escapes %, _ and [ in the value.</summary>
    StartsWith = 9
}

/// <summary>One typed filter of a read-table call.</summary>
/// <param name="Column">A declared column name (already matched ordinally against the declaration).</param>
/// <param name="Operator">The operator.</param>
/// <param name="Values">The values converted to the column's CLR type: none for IsNull and IsNotNull, one for the comparison operators and StartsWith, 1 to 100 for In.</param>
public sealed record ReadTableFilter(string Column, FilterOperator Operator, IReadOnlyList<object?> Values);

/// <summary>One order-by item of a read-table call.</summary>
/// <param name="Column">A declared column name.</param>
/// <param name="Descending">True for descending.</param>
public sealed record ReadTableOrder(string Column, bool Descending);

/// <summary>Something to read. The adapter builds nothing from model text: every identifier here was matched to the published declaration.</summary>
public abstract record RelationalOperation;

/// <summary>An approved parameterised query: the reviewed template, the typed parameters and the declared result columns (R7, R15).</summary>
/// <param name="Template">The author-written template, already re-validated by the read-only validator (R13).</param>
/// <param name="Parameters">The typed parameter values.</param>
/// <param name="Columns">The declared result columns; the adapter compares the reader's columns with these before reading a row (R15).</param>
/// <param name="ReadsFrom">SE-B12: the table and view names the validator found in the template (a display and pre-check aid, never an authority); when not empty the adapter resolves each with a parameterised OBJECT_ID lookup and refuses anything that is not a table or a view (OBJECT_TYPE_NOT_ALLOWED) before running. Null or empty skips the check (older callers).</param>
public sealed record ApprovedQueryOperation(string Template, IReadOnlyList<RelationalParameter> Parameters, IReadOnlyList<RelationalColumnDeclaration> Columns, IReadOnlyList<string>? ReadsFrom = null) : RelationalOperation;

/// <summary>SE-B04: one statement of a query test run: the validated template, its typed parameters and the limits of what may be shown.</summary>
/// <param name="Template">The template, already re-validated by the read-only validator (R13).</param>
/// <param name="Parameters">The typed parameter values.</param>
/// <param name="ReadsFrom">The names the validator found (SE-B12 pre-check).</param>
/// <param name="SensitiveColumns">Result column names the maker marked sensitive: never read, shown as the fixed text "[redacted]" (R24). Convenience, not a control (SE-B04).</param>
/// <param name="RowCap">At most this many rows are returned (10).</param>
/// <param name="MaxColumns">At most this many columns are shown (50); values of later columns are never read.</param>
/// <param name="MaxCellCharacters">Characters kept of one cell (200).</param>
public sealed record QueryTestStatement(
    string Template, IReadOnlyList<RelationalParameter> Parameters, IReadOnlyList<string> ReadsFrom, IReadOnlyCollection<string> SensitiveColumns,
    int RowCap = QueryTestLimits.MaxRows, int MaxColumns = QueryTestLimits.MaxColumns, int MaxCellCharacters = QueryTestLimits.MaxCellCharacters);

/// <summary>The fixed bounds of a query test result (SE-B04).</summary>
public static class QueryTestLimits
{
    /// <summary>Most rows a test run returns.</summary>
    public const int MaxRows = 10;

    /// <summary>Most columns a test run shows.</summary>
    public const int MaxColumns = 50;

    /// <summary>Characters kept of one cell.</summary>
    public const int MaxCellCharacters = 200;

    /// <summary>Largest ResultJson in characters (256 K); trailing rows are dropped to fit.</summary>
    public const int MaxResultJsonCharacters = 262_144;

    /// <summary>How long a result is kept after it is stored.</summary>
    public static readonly TimeSpan ResultLifetime = TimeSpan.FromMinutes(15);
}

/// <summary>One column of a query test result: the schema comes from the reader, not from a declaration.</summary>
/// <param name="Name">The column name as the database reports it (untrusted text; cut by the caller).</param>
/// <param name="SqlType">The SQL type name in lower case.</param>
/// <param name="Readable">False for binary, xml, sql_variant, CLR and other types the engine never reads; no value of such a column is read.</param>
public sealed record QueryTestColumn(string Name, string SqlType, bool Readable);

/// <summary>The result of a query test read.</summary>
/// <param name="Columns">At most MaxColumns columns, in order.</param>
/// <param name="ColumnsTruncated">True when the result had more columns than are shown.</param>
/// <param name="Rows">At most RowCap rows; each aligned to <paramref name="Columns"/>: text, null for SQL NULL or an unreadable column, "[redacted]" for a sensitive column.</param>
/// <param name="Truncated">True when more rows existed than were returned.</param>
/// <param name="CellsTruncated">True when any cell was cut at the cell cap.</param>
/// <param name="ErrorCode">A code on failure, else null. Never a driver message.</param>
public sealed record QueryTestReadResult(IReadOnlyList<QueryTestColumn> Columns, bool ColumnsTruncated, IReadOnlyList<IReadOnlyList<string?>> Rows, bool Truncated, bool CellsTruncated, string? ErrorCode)
{
    /// <summary>True when no error occurred.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <returns>A failed result.</returns>
    public static QueryTestReadResult Fail(string code) => new(Array.Empty<QueryTestColumn>(), false, Array.Empty<IReadOnlyList<string?>>(), false, false, code);
}

/// <summary>A read of a declared table or view with typed filters, order and paging (R8, R9).</summary>
/// <param name="Schema">The declared schema.</param>
/// <param name="Object">The declared table or view name.</param>
/// <param name="DeclaredColumns">Every declared column (name, SQL type, sensitive); the adapter checks them against the live object by OBJECT_ID (SCHEMA_DRIFT).</param>
/// <param name="SelectedColumns">The columns to return, a subset of the declared columns in declaration order.</param>
/// <param name="Filters">The typed filters, combined with AND.</param>
/// <param name="OrderBy">Order items; the adapter appends the key columns for a deterministic order.</param>
/// <param name="KeyColumns">Declared key columns used for a deterministic order.</param>
/// <param name="Offset">Rows to skip (0 to 100,000).</param>
public sealed record ReadTableOperation(
    string Schema, string Object, IReadOnlyList<RelationalColumnDeclaration> DeclaredColumns, IReadOnlyList<string> SelectedColumns, IReadOnlyList<ReadTableFilter> Filters,
    IReadOnlyList<ReadTableOrder> OrderBy, IReadOnlyList<string> KeyColumns, int Offset) : RelationalOperation;

/// <summary>The limits of one call, already clamped by the platform ceilings.</summary>
/// <param name="EffectiveCap">The record cap: the reader stops at cap + 1 records (R19).</param>
/// <param name="MaxBytes">The byte cap of the result, counted as UTF-8 cell bytes while streaming (R19).</param>
/// <param name="TimeoutSeconds">The command timeout and the wall-clock deadline of the whole call (R21).</param>
/// <param name="MaxCellCharacters">Characters kept of one character cell (R16).</param>
public sealed record RelationalExecutionLimits(int EffectiveCap, long MaxBytes, int TimeoutSeconds, int MaxCellCharacters = RelationalLimits.MaxCellCharacters);

/// <summary>Everything an adapter needs to open one connection and run one call. Disposed by the caller after the call; the adapter never keeps the login.</summary>
/// <param name="TenantId">The run's tenant (for adapter logging by id; never used to choose a server).</param>
/// <param name="ConnectionId">The connection (ids only in logs, R39).</param>
/// <param name="RevisionId">The connection revision whose details these are.</param>
/// <param name="Details">The details of that revision (server, port, database, TLS, read intent).</param>
/// <param name="Login">The login (R36); the adapter turns a password into a credential object, never into a connection-string fragment.</param>
/// <param name="Limits">The clamped limits.</param>
/// <param name="Policy">The target policy the adapter applies after its single DNS resolution (R30, R31).</param>
public sealed record RelationalCallContext(Guid TenantId, Guid ConnectionId, Guid RevisionId, ConnectionDetails Details, DatabaseLogin Login, RelationalExecutionLimits Limits, DatabaseTargetPolicy Policy);

/// <summary>A read request: the call context and what to read.</summary>
/// <param name="Context">The call context.</param>
/// <param name="Operation">An approved query or a read-table call.</param>
public sealed record RelationalReadRequest(RelationalCallContext Context, RelationalOperation Operation);

/// <summary>The result of a read.</summary>
/// <param name="Records">At most EffectiveCap + 1 records, each a JSON object keyed by the declared column names (the extra record only proves more existed).</param>
/// <param name="Truncated">True when more rows existed than were returned, or the byte cap stopped the read.</param>
/// <param name="TruncatedBy">"rows" or "bytes" when Truncated, else null.</param>
/// <param name="BytesRead">UTF-8 cell bytes read.</param>
/// <param name="CellsTruncated">True when any character cell was cut at the cell cap (R16).</param>
/// <param name="ErrorCode">A <see cref="RelationalErrorCodes"/> code on failure, else null. The adapter never lets a driver exception or message cross the seam (R10).</param>
public sealed record RelationalReadResult(IReadOnlyList<JsonElement> Records, bool Truncated, string? TruncatedBy, long BytesRead, bool CellsTruncated, string? ErrorCode)
{
    /// <summary>True when no error occurred.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <returns>A failed result with no records.</returns>
    public static RelationalReadResult Fail(string code) => new(Array.Empty<JsonElement>(), false, null, 0, false, code);
}

/// <summary>An object a describe-schema call may describe (declared by the published definition, R17).</summary>
/// <param name="Schema">The schema.</param>
/// <param name="Name">The table or view name.</param>
public sealed record DeclaredObject(string Schema, string Name);

/// <summary>A describe-schema request.</summary>
/// <param name="Context">The call context.</param>
/// <param name="Objects">The declared objects, and only those, are described.</param>
public sealed record DescribeSchemaRequest(RelationalCallContext Context, IReadOnlyList<DeclaredObject> Objects);

/// <summary>One described column.</summary>
/// <param name="Name">Column name, treated as untrusted text downstream (R18).</param>
/// <param name="SqlType">The SQL type name.</param>
/// <param name="Nullable">True when the column allows NULL.</param>
public sealed record DescribedColumn(string Name, string SqlType, bool Nullable);

/// <summary>One described object.</summary>
/// <param name="Schema">Schema.</param>
/// <param name="Name">Object name.</param>
/// <param name="Found">False when the object does not exist (no columns).</param>
/// <param name="Columns">Columns in ordinal order.</param>
public sealed record DescribedObject(string Schema, string Name, bool Found, IReadOnlyList<DescribedColumn> Columns);

/// <summary>The result of a describe-schema call.</summary>
/// <param name="Objects">One entry per declared object.</param>
/// <param name="ErrorCode">A code on failure, else null.</param>
public sealed record DescribeSchemaResult(IReadOnlyList<DescribedObject> Objects, string? ErrorCode)
{
    /// <summary>True when no error occurred.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <returns>A failed result.</returns>
    public static DescribeSchemaResult Fail(string code) => new(Array.Empty<DescribedObject>(), code);
}

/// <summary>The bounds of an introspection (R43).</summary>
/// <param name="MaxSchemas">At most 50 schemas.</param>
/// <param name="MaxObjects">At most 500 objects.</param>
/// <param name="MaxColumnsPerObject">At most 200 columns per object.</param>
/// <param name="TimeoutSeconds">At most 30 seconds.</param>
/// <param name="MaxProposalBytes">At most 2 MiB of proposal JSON.</param>
public sealed record IntrospectionBounds(int MaxSchemas = 50, int MaxObjects = 500, int MaxColumnsPerObject = 200, int TimeoutSeconds = 30, int MaxProposalBytes = 2 * 1024 * 1024);

/// <summary>An introspection request.</summary>
/// <param name="Context">The call context.</param>
/// <param name="Bounds">The bounds.</param>
public sealed record IntrospectionRequest(RelationalCallContext Context, IntrospectionBounds Bounds);

/// <summary>A column found by introspection (metadata only; never defaults, computed definitions or data).</summary>
/// <param name="Name">Name (untrusted text).</param>
/// <param name="SqlType">The SQL type name, already filtered to the R16 readable types by the adapter.</param>
/// <param name="Nullable">Nullability.</param>
/// <param name="IsKey">True when the column is part of the primary key.</param>
public sealed record IntrospectedColumn(string Name, string SqlType, bool Nullable, bool IsKey);

/// <summary>A table or view found by introspection.</summary>
/// <param name="Schema">Schema (untrusted text).</param>
/// <param name="Name">Name (untrusted text).</param>
/// <param name="IsView">True for a view.</param>
/// <param name="Columns">Readable columns.</param>
/// <param name="ObjectKind">Display kind (table, view, indexedView); null means derive it from IsView. Display metadata only.</param>
public sealed record IntrospectedObject(string Schema, string Name, bool IsView, IReadOnlyList<IntrospectedColumn> Columns, string? ObjectKind = null)
{
    /// <summary>The kind to show: the reported one, else view or table from IsView.</summary>
    public string EffectiveKind => ObjectKind ?? (IsView ? IntrospectedObjectKinds.View : IntrospectedObjectKinds.Table);
}

/// <summary>The display kinds of a readTable object (D2). Display only; the runtime reads by OBJECT_ID over types U and V.</summary>
public static class IntrospectedObjectKinds
{
    /// <summary>A base table.</summary>
    public const string Table = "table";

    /// <summary>A plain view.</summary>
    public const string View = "view";

    /// <summary>A view with a clustered index.</summary>
    public const string IndexedView = "indexedView";

    /// <summary>Reserved for PostgreSQL and Oracle providers; no SQL Server path emits it.</summary>
    public const string MaterializedView = "materializedView";

    /// <summary>The kinds the manifest parser accepts.</summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal) { Table, View, IndexedView, MaterializedView };
}

/// <summary>The result of an introspection.</summary>
/// <param name="Objects">Objects found, within the bounds.</param>
/// <param name="Truncated">True when a bound cut the listing.</param>
/// <param name="TruncationCode">Which bound (SCHEMAS, OBJECTS, COLUMNS, TIME), or null.</param>
/// <param name="ErrorCode">A code on failure, else null.</param>
public sealed record IntrospectionResult(IReadOnlyList<IntrospectedObject> Objects, bool Truncated, string? TruncationCode, string? ErrorCode)
{
    /// <summary>True when no error occurred.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <returns>A failed result.</returns>
    public static IntrospectionResult Fail(string code) => new(Array.Empty<IntrospectedObject>(), false, null, code);
}

/// <summary>The warning codes of write-right detection (R41). Warnings never block a test.</summary>
public static class WriteRightWarnings
{
    /// <summary>The login can insert, update or delete somewhere.</summary>
    public const string LoginCanWrite = "LOGIN_CAN_WRITE";

    /// <summary>The login can alter or create objects.</summary>
    public const string LoginCanAlter = "LOGIN_CAN_ALTER";

    /// <summary>The login can execute procedures.</summary>
    public const string LoginCanExecute = "LOGIN_CAN_EXECUTE";

    /// <summary>The login is a server sysadmin.</summary>
    public const string LoginIsSysadmin = "LOGIN_IS_SYSADMIN";

    /// <summary>The login can reach other user databases.</summary>
    public const string LoginCanReachOtherDatabases = "LOGIN_CAN_REACH_OTHER_DATABASES";

    /// <summary>
    /// build-project-connections-b SE-B11 (owner, 2026-11-27): the connection answered but the write-rights probe did not, so the login's rights are UNKNOWN. A Test that carries it never counts as
    /// "checked read-only" when a query is approved (fail closed); it is not a can-write code.
    /// </summary>
    public const string LoginRightsUnknown = "LOGIN_RIGHTS_UNKNOWN";
}

/// <summary>The result of write-right detection.</summary>
/// <param name="WarningCodes">Codes from <see cref="WriteRightWarnings"/>.</param>
/// <param name="ErrorCode">A code on failure, else null.</param>
public sealed record WriteRightsResult(IReadOnlyList<string> WarningCodes, string? ErrorCode)
{
    /// <summary>True when no error occurred.</summary>
    public bool IsOk => ErrorCode is null;
}

/// <summary>The result of one connection test at the provider.</summary>
/// <param name="ResultCode">OK, or one of DB_UNREACHABLE, DB_TLS_FAILED, DB_LOGIN_FAILED, DB_TIMEOUT, DATABASE_MISMATCH, SERVER_NOT_ALLOWED, ADDRESS_NOT_ALLOWED, DNS_FAILED (R32).</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
public sealed record ProviderTestOutcome(string ResultCode, long ElapsedMs)
{
    /// <summary>The code of a successful test.</summary>
    public const string Ok = "OK";

    /// <summary>True when the test passed.</summary>
    public bool IsOk => string.Equals(ResultCode, Ok, StringComparison.Ordinal);
}
