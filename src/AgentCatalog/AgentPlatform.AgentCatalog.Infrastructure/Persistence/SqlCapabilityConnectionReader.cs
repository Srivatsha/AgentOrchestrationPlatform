// File: SqlCapabilityConnectionReader.cs
// ICapabilityConnectionReader over connectors.Connections and connectors.ConnectorDefinitions (build-capabilities-17a). It answers, for the connections a capability declaration names,
// only: does it exist in the caller's tenant, what engine type does its definition have, and is it Active (not archived, with an Active revision pointer). Every statement is
// parameterized and filters by tenant on BOTH the connection and its definition, so another tenant's connection is simply absent, exactly like a missing one. It reads no
// credential pair, host or secret.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads the connection facts a capability declaration is judged on.</summary>
public sealed class SqlCapabilityConnectionReader : ICapabilityConnectionReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlCapabilityConnectionReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. No ids, no query.
    /// 2. Select each connection of the tenant with its definition's engine type; Active means not archived and an ActiveRevisionId is set.
    /// 3. Ids that match no row (missing or foreign) are left out of the result.
    /// </remarks>
    public async Task<IReadOnlyList<CapabilityConnectionFacts>> GetAsync(Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken)
    {
        if (connectionIds.Count == 0)
        {
            return Array.Empty<CapabilityConnectionFacts>();
        }

        var (names, idParameters) = SqlCatalogSupport.InList("c", connectionIds);
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            $@"SELECT c.ConnectionId, d.EngineType, CASE WHEN c.ArchivedAt IS NULL AND c.ActiveRevisionId IS NOT NULL THEN 1 ELSE 0 END
               FROM connectors.Connections c
               INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
               WHERE c.TenantId = @T AND c.ConnectionId IN ({names});",
            idParameters.Append(("@T", (object?)tenantId)).ToArray());
        var facts = new List<CapabilityConnectionFacts>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            facts.Add(new CapabilityConnectionFacts(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2) == 1));
        }

        return facts;
    }
}
