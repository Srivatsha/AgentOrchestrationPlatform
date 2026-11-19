// File: SqlServerRelationalProvider.cs
// STUB of the SQL Server provider adapter. The Backend Dev ships only the seam and this placeholder; the Data Dev (relational) fills it in behind
// IRelationalProvider. This project is the ONLY project under src/RelationalEngine that references Microsoft.Data.SqlClient (threat model R40).
//
// What the Data Dev implements here (all of it already specified by the threat model, R-numbers in brackets):
//   * the read-only statement validator (R1-R6) as an IReadOnlyStatementValidator, registered by AddRelationalEngine in place of the fail-closed default;
//   * ExecuteReadAsync: resolve the host ONCE and call DatabaseTargetPolicy.CheckResolved on every address, connect to the validated IP with
//     HostNameInCertificate (R30, R31); build the connection string from typed fields only with Pooling=false and the fixed keywords (R33, R34, R37);
//     build a SqlCredential from DatabaseLogin.UsePassword (R36); check DB_NAME() (R38); set the session options (R11) and run inside the engine's
//     always-rollback transaction (R12); bind parameters with explicit SqlDbType, never AddWithValue (R7); stream with SequentialAccess, stop at cap + 1
//     rows or the byte cap and Cancel() before closing (R19, R20); cut cells (R16); compare reader columns with the declaration (R15);
//   * DescribeSchemaAsync, IntrospectAsync and ProbeWriteRightsAsync with the fixed queries of R17, R41 and R43;
//   * SqlException mapping to RelationalErrorCodes inside this project only (R10); logs carry ids and codes only (R39);
//   * set IsOperational to true when the adapter really works (the connector catalog then reports Relational Available).
// Until then every method returns PROVIDER_NOT_IMPLEMENTED and IsOperational is false, so no tool can run through it.

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>The SQL Server provider adapter (stub: filled in by the Data Dev).</summary>
public sealed class SqlServerRelationalProvider : IRelationalProvider
{
    /// <inheritdoc/>
    public string ProviderName => RelationalConstants.SqlServerProvider;

    /// <inheritdoc/>
    /// <remarks>False until the Data Dev implements the adapter.</remarks>
    public bool IsOperational => false;

    /// <inheritdoc/>
    /// <remarks>Stub: refuses with PROVIDER_NOT_IMPLEMENTED; nothing is opened.</remarks>
    public Task<RelationalReadResult> ExecuteReadAsync(RelationalReadRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(RelationalReadResult.Fail(RelationalErrorCodes.ProviderNotImplemented));

    /// <inheritdoc/>
    /// <remarks>Stub: refuses with PROVIDER_NOT_IMPLEMENTED.</remarks>
    public Task<DescribeSchemaResult> DescribeSchemaAsync(DescribeSchemaRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(DescribeSchemaResult.Fail(RelationalErrorCodes.ProviderNotImplemented));

    /// <inheritdoc/>
    /// <remarks>Stub: refuses with PROVIDER_NOT_IMPLEMENTED.</remarks>
    public Task<IntrospectionResult> IntrospectAsync(IntrospectionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(IntrospectionResult.Fail(RelationalErrorCodes.ProviderNotImplemented));

    /// <inheritdoc/>
    /// <remarks>Stub: refuses with PROVIDER_NOT_IMPLEMENTED.</remarks>
    public Task<WriteRightsResult> ProbeWriteRightsAsync(RelationalCallContext context, CancellationToken cancellationToken) =>
        Task.FromResult(new WriteRightsResult(Array.Empty<string>(), RelationalErrorCodes.ProviderNotImplemented));

    /// <inheritdoc/>
    /// <remarks>Stub: reports PROVIDER_NOT_IMPLEMENTED.</remarks>
    public Task<ProviderTestOutcome> TestConnectionAsync(RelationalCallContext context, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderTestOutcome(RelationalErrorCodes.ProviderNotImplemented, 0));
}
