// File: SqlConnectorAvailabilityReader.cs
// SQL implementation of IConnectorAvailabilityReader over connectors.ConnectorRegistry and connectors.ConnectorOperations.
// Platform built-ins only (TenantId IS NULL, the same fail-closed rule as the tool catalog's own availability read).
// All SQL is parameterized. A database failure propagates so the caller can fail closed (a transient error, not an execution).

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads connector operation availability straight from the operations catalog tables.</summary>
public sealed class SqlConnectorAvailabilityReader : IConnectorAvailabilityReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The database that holds the connectors schema.</param>
    public SqlConnectorAvailabilityReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Work out the effective key through ConnectorOperationRule (blank key on HttpApi means request; other connectors have no default).
    /// 2. Ask whether the platform built-in connector has any Available operation.
    /// 3. When there is an effective key, read that operation's Status and IsInternal flag (platform built-in only).
    /// 4. Return the facts; ConnectorAvailability.RefusalCode applies the one rule.
    /// </remarks>
    public async Task<ConnectorAvailability> GetAsync(string connectorType, string? operationKey, CancellationToken cancellationToken)
    {
        var effectiveKey = ConnectorOperationRule.EffectiveOperationKey(connectorType, operationKey);

        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);

        bool hasAvailable;
        await using (var availability = SqlCatalogSupport.Command(
            connection, null,
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.Status = N'Available') THEN 1 ELSE 0 END;",
            ("@C", connectorType)))
        {
            hasAvailable = Convert.ToInt32(await availability.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
        }

        string? status = null;
        var isInternal = false;
        if (effectiveKey is not null)
        {
            await using var operation = SqlCatalogSupport.Command(
                connection, null,
                "SELECT o.Status, o.IsInternal FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.OperationKey = @K;",
                ("@C", connectorType), ("@K", effectiveKey));
            await using var reader = await operation.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                status = reader.GetString(0);
                isInternal = reader.GetBoolean(1);
            }
        }

        return new ConnectorAvailability(connectorType, effectiveKey, status, hasAvailable, isInternal);
    }
}
