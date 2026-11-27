// File: IRelationalProvider.cs
// The provider seam of the Relational engine (owner scope item 1). One implementation per database vendor: SqlServer today (the adapter project
// AgentPlatform.RelationalEngine.SqlServer, the only project that references a driver); Npgsql and Oracle adapters can plug in later without touching
// the runtime. The contract the adapter must keep (threat model R7-R12, R14-R16, R19-R21, R30-R34, R37-R39, R41, R43):
//   * the adapter owns DNS resolution (once), the target policy check on every resolved address, the connection string built from typed fields only,
//     Pooling off, one connection per call, the always-rollback transaction, the session settings, the streaming reader with cap + 1 rows and the byte
//     cap (cancel before close), cell caps and the column type allow-list;
//   * every driver exception is mapped to a RelationalErrorCodes code INSIDE the adapter; no driver exception, message, server name, login name or SQL
//     text ever crosses this seam (R10), and logs carry ids and codes only (R39);
//   * the DatabaseLogin in the call context is used for this call only and never stored;
//   * TestQueryAsync (project connections part b) shows a maker the schema and at most ten capped rows of one validated SELECT, through the same call session as every read.

namespace AgentPlatform.RelationalEngine.Application.Provider;

/// <summary>Runs relational operations against one vendor's database.</summary>
public interface IRelationalProvider
{
    /// <summary>The provider name a definition manifest names, for example "SqlServer".</summary>
    string ProviderName { get; }

    /// <summary>True when the adapter really works. A registered stub returns false, so the connector catalog never reports Relational as Available for it and the runtime refuses with ENGINE_NOT_AVAILABLE.</summary>
    bool IsOperational { get; }

    /// <summary>Runs an approved query or a read-table call and streams at most cap + 1 records.</summary>
    /// <param name="request">The call context and the operation.</param>
    /// <param name="cancellationToken">Cancels the call; the adapter cancels the server-side command too (R21).</param>
    /// <returns>The records, or a failure with a stable code. Never throws for a database failure.</returns>
    Task<RelationalReadResult> ExecuteReadAsync(RelationalReadRequest request, CancellationToken cancellationToken);

    /// <summary>SE-B04: runs one maker-written, already validated SELECT for a test run and returns the result's column schema and at most a few rows. Opens its session through the same call session as every read (no second open path).</summary>
    /// <param name="context">The call context (already governed: cost limit never off, timeout at most 30 s, SE-B06).</param>
    /// <param name="statement">The template, typed parameters, reads-from names, sensitive column names and display limits.</param>
    /// <param name="cancellationToken">Cancels the call; the adapter cancels the server-side command too.</param>
    /// <returns>Columns and rows, or a failure with a stable code; never a driver message.</returns>
    Task<QueryTestReadResult> TestQueryAsync(RelationalCallContext context, QueryTestStatement statement, CancellationToken cancellationToken);

    /// <summary>Describes the declared objects through fixed metadata queries (R17).</summary>
    /// <param name="request">The call context and the declared objects.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>One entry per declared object, or a failure with a stable code.</returns>
    Task<DescribeSchemaResult> DescribeSchemaAsync(DescribeSchemaRequest request, CancellationToken cancellationToken);

    /// <summary>Lists schemas, tables, views and readable columns by fixed metadata queries, within the bounds (R43).</summary>
    /// <param name="request">The call context and the bounds.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Metadata only, or a failure with a stable code.</returns>
    Task<IntrospectionResult> IntrospectAsync(IntrospectionRequest request, CancellationToken cancellationToken);

    /// <summary>Detects write rights by fixed read-only queries inside the always-rollback transaction; never attempts a write (R41).</summary>
    /// <param name="context">The call context.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Warning codes, or a failure with a stable code.</returns>
    Task<WriteRightsResult> ProbeWriteRightsAsync(RelationalCallContext context, CancellationToken cancellationToken);

    /// <summary>Opens a connection (target policy, TLS, login, DB_NAME check) and closes it; returns a code and the elapsed time only (R32).</summary>
    /// <param name="context">The call context.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>OK or a stable code; never a version, banner, address or error text.</returns>
    Task<ProviderTestOutcome> TestConnectionAsync(RelationalCallContext context, CancellationToken cancellationToken);
}
