// File: SqlCapabilityOperationSchemaReader.cs
// build-capabilities-17b. Reads the INPUT SCHEMA of one platform connector operation from the operations catalog (connectors.ConnectorOperations.InputSchema) so the model's argument shape for a
// capability action comes from data (the owner's no-hard-coding rule) and not from a C# copy. Reference data only: it reads platform built-in connectors (TenantId IS NULL), only Available
// operations, with a parameterised query. It returns the schema text and nothing else; no tenant data and no secret is involved.

using AgentPlatform.AgentRunner.Application.Interfaces;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>Reads connector operation input schemas for capability actions.</summary>
public interface ICapabilityOperationSchemaReader
{
    /// <summary>Reads the input schema of one Available platform connector operation.</summary>
    /// <param name="connectorType">The connector type (BrowserAutomation, Relational).</param>
    /// <param name="operationKey">The operation key.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The JSON Schema text, or null when the operation is not an Available platform built-in (the caller then refuses to offer the action).</returns>
    Task<string?> GetInputSchemaAsync(string connectorType, string operationKey, CancellationToken cancellationToken);
}

/// <summary>The SQL implementation over connectors.ConnectorOperations.</summary>
public sealed class SqlCapabilityOperationSchemaReader : ICapabilityOperationSchemaReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlCapabilityOperationSchemaReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open a connection and run one parameterised SELECT for the (connector type, operation key) of a platform built-in connector, Available only.
    /// 2. Return the schema text, or null when no row matches.
    /// </remarks>
    public async Task<string?> GetInputSchemaAsync(string connectorType, string operationKey, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT o.InputSchema FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.OperationKey = @K AND o.Status = N'Available';";
        command.Parameters.AddWithValue("@C", connectorType);
        command.Parameters.AddWithValue("@K", operationKey);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }
}
