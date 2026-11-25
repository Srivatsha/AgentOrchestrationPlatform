// File: EfTenantMembershipReader.cs
// The concrete ITenantMembershipReader. Raw parameterized ADO.NET over the shared connection string
// against tenancy.* - the same shape (and the same reason) as EfSessionProfileReader: the tenancy
// schema is not this Gateway's own. Every query is parameterized (OWASP A03).

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using Microsoft.Data.SqlClient;

/// <summary>ADO.NET-backed <see cref="ITenantMembershipReader"/>.</summary>
public sealed class EfTenantMembershipReader : ITenantMembershipReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The shared database connection string.</param>
    public EfTenantMembershipReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select the user's memberships joined to the tenant name, with the user's persona names
    ///    (left join, so a member with no persona still lists).
    /// 2. Group rows per tenant in memory, preserving the name ordering.
    /// </remarks>
    public async Task<IReadOnlyList<TenantMembership>> ListMembershipsAsync(Guid userId, CancellationToken ct)
    {
        const string sql = @"
            SELECT t.TenantId, t.Name, r.Name
            FROM tenancy.TenantUsers tu
            JOIN tenancy.Tenants t ON t.TenantId = tu.TenantId
            LEFT JOIN tenancy.TenantUserRoles tur ON tur.TenantId = tu.TenantId AND tur.UserId = tu.UserId
            LEFT JOIN tenancy.Roles r ON r.RoleId = tur.RoleId
            WHERE tu.UserId = @UserId
            ORDER BY t.Name, t.TenantId, r.Name;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);

        var order = new List<Guid>();
        var names = new Dictionary<Guid, string>();
        var personas = new Dictionary<Guid, List<string>>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var tenantId = reader.GetGuid(0);
            if (!names.ContainsKey(tenantId))
            {
                order.Add(tenantId);
                names[tenantId] = reader.GetString(1);
                personas[tenantId] = new List<string>();
            }

            if (!reader.IsDBNull(2))
            {
                personas[tenantId].Add(reader.GetString(2));
            }
        }

        return order.Select(id => new TenantMembership(id, names[id], personas[id])).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Probe tenancy.TenantUsers for the exact (tenant, user) pair with bound parameters.
    /// </remarks>
    public async Task<bool> IsMemberAsync(Guid userId, Guid tenantId, CancellationToken ct)
    {
        const string sql = "SELECT CASE WHEN EXISTS (SELECT 1 FROM tenancy.TenantUsers WHERE TenantId = @TenantId AND UserId = @UserId) THEN 1 ELSE 0 END;";
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 1;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select every (user, tenant) membership pair with the user's display name and email.
    /// 2. Group per user in memory; users with no membership never appear (inner join).
    /// </remarks>
    public async Task<IReadOnlyList<DevSignInUser>> ListDevSignInUsersAsync(CancellationToken ct)
    {
        const string sql = @"
            SELECT u.UserId, u.DisplayName, u.Email, t.TenantId, t.Name
            FROM tenancy.Users u
            JOIN tenancy.TenantUsers tu ON tu.UserId = u.UserId
            JOIN tenancy.Tenants t ON t.TenantId = tu.TenantId
            -- Dev seed tenants only (ids 11111111-1111-1111-1111-…): a shared test database holds tens of thousands of
            -- test-generated tenants and users, which made the dev sign-in list time out (owner, 2026-11-25).
            WHERE CONVERT(char(36), t.TenantId) LIKE '11111111-1111-1111-1111-%'
            ORDER BY u.DisplayName, u.UserId, t.Name;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);

        var order = new List<Guid>();
        var users = new Dictionary<Guid, (string Name, string Email, List<DevSignInTenant> Tenants)>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var userId = reader.GetGuid(0);
            if (!users.ContainsKey(userId))
            {
                order.Add(userId);
                users[userId] = (reader.GetString(1), reader.GetString(2), new List<DevSignInTenant>());
            }

            users[userId].Tenants.Add(new DevSignInTenant(reader.GetGuid(3), reader.GetString(4)));
        }

        return order.Select(id => new DevSignInUser(id, users[id].Name, users[id].Email, users[id].Tenants)).ToList();
    }
}
