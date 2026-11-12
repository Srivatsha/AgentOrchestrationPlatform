// File: SqlProjectAccessResolver.cs
// The concrete IProjectAccessResolver. A tenant administrator is a caller holding personas.manage (the
// permission only the Admin persona carries) per the database personas; everyone else owns exactly the
// projects where projects.ProjectMembers gives them the "Project Owner" persona. One parameterized read
// filtered by the explicit tenant and user ids; raw ADO.NET because projects.* is owned by the Projects
// service and this is a narrow cross-schema read, the same reason EfTriggerCallerVerifier uses it.

using AgentPlatform.WebApiGateway.Application.Interfaces;

using Microsoft.Data.SqlClient;

using IdentityAccessPermissionChecker = AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Resolves per-project administration rights from personas and project membership.</summary>
public sealed class SqlProjectAccessResolver : IProjectAccessResolver
{
    /// <summary>The permission that marks a tenant administrator (held only by the Admin persona).</summary>
    public const string TenantAdministratorPermission = "personas.manage";

    /// <summary>The persona name that makes a project member an owner of that project.</summary>
    public const string ProjectOwnerPersona = "Project Owner";

    private readonly string _connectionString;
    private readonly IdentityAccessPermissionChecker _permissions;

    /// <summary>Creates the resolver.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="permissions">The canonical permission checker (database personas).</param>
    public SqlProjectAccessResolver(string connectionString, IdentityAccessPermissionChecker permissions)
    {
        _connectionString = connectionString;
        _permissions = permissions;
    }

    /// <inheritdoc/>
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        _permissions.HasPermissionAsync(tenantId, userId, TenantAdministratorPermission);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Join the user's membership rows to their persona, keeping only the Project Owner persona.
    /// 2. Restrict to projects of the explicit tenant (membership rows carry the tenant too).
    /// </remarks>
    public async Task<IReadOnlyCollection<Guid>> ListOwnedProjectIdsAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        const string sql = @"
            SELECT pm.ProjectId
            FROM projects.ProjectMembers pm
            JOIN projects.Projects p ON p.ProjectId = pm.ProjectId AND p.TenantId = @TenantId
            JOIN tenancy.Roles r ON r.RoleId = pm.PersonaRoleId
            WHERE pm.UserId = @UserId AND pm.TenantId = @TenantId AND r.Name = @OwnerPersona;";

        var ids = new List<Guid>();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@OwnerPersona", ProjectOwnerPersona);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <inheritdoc/>
    public async Task<bool> CanAdministerProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct)
    {
        if (await IsTenantAdministratorAsync(tenantId, userId, ct).ConfigureAwait(false))
        {
            return true;
        }

        return (await ListOwnedProjectIdsAsync(tenantId, userId, ct).ConfigureAwait(false)).Contains(projectId);
    }
}
