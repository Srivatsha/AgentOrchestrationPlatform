// File: EfSessionProfileReader.cs
// The concrete ISessionProfileReader. Raw parameterized ADO.NET against tenancy.Tenants/
// tenancy.Users, not EF Core LINQ against this component's own WebApiGatewayDbContext: the
// tenancy schema is not this Gateway's own schema (it is owned by build-multitenancy-library /
// build-identity-access-service, per the Project structure convention's "one owning service per
// table" rule) - a hand-written read-only query over the shared connection string is the same
// honest shape EfApprovalTaskListReader.cs and EfPlatformMetricsService.cs already use for every
// other cross-schema read this component needs. Every query is parameterized (OWASP A03).

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>ADO.NET-backed <see cref="ISessionProfileReader"/>. See this file's header for why raw SQL, not EF Core, is the right shape here.</summary>
public sealed class EfSessionProfileReader : ISessionProfileReader
{
    private readonly string _connectionString;
    private readonly AgentPlatform.IdentityAccess.Application.Interfaces.IPersonaDefinitionReader _personas;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The same connection string this Gateway's own DbContext uses - tenancy.Tenants/tenancy.Users live in the same AgentPlatformDev database.</param>
    /// <param name="personas">Reads the caller's assigned personas and their permission codes.</param>
    public EfSessionProfileReader(string connectionString, AgentPlatform.IdentityAccess.Application.Interfaces.IPersonaDefinitionReader personas)
    {
        _connectionString = connectionString;
        _personas = personas;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the caller's personas for this tenant (explicit tenant and user ids, never client input).
    /// 2. Union their permission codes, de-duplicate and order them ordinally.
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetPermissionCodesAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var personas = await _personas.ListPersonasForUserAsync(tenantId, userId).ConfigureAwait(false);
        return personas.SelectMany(p => p.PermissionCodes).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
    }

    /// <inheritdoc />
    public async Task<SessionProfile?> GetSessionProfileAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        // Two independent scalar subqueries, not a JOIN: tenancy.Tenants and tenancy.Users have
        // no relationship to each other (a user's tenant membership is carried on the JWT/caller
        // context, not a FK between these two tables) - a JOIN here would be the wrong shape and
        // would silently return zero rows if either table briefly disagreed on cardinality.
        const string sql = @"
            SELECT
                (SELECT Name FROM tenancy.Tenants WHERE TenantId = @TenantId) AS TenantName,
                (SELECT DisplayName FROM tenancy.Users WHERE UserId = @UserId) AS UserDisplayName;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);

        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var tenantName = reader.IsDBNull(0) ? null : reader.GetString(0);
        var userDisplayName = reader.IsDBNull(1) ? null : reader.GetString(1);

        return tenantName is null && userDisplayName is null ? null : new SessionProfile(tenantName, userDisplayName);
    }
}
