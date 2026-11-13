// File: SqlProjectAccessPolicy.cs
// The one implementation of IProjectAccessPolicy and the only place the membership SQL lives. A tenant
// administrator is a caller holding personas.manage per the database personas (the permission only the
// Admin persona carries). Everyone else accesses exactly the projects where projects.ProjectMembers has
// their row, and owns exactly those where the member row carries the "Project Owner" persona.
//
// Raw parameterized ADO.NET, filtered by the explicit tenant and user ids (never ambient state), so the
// Gateway and the Registry API (which have different tenant-context plumbing) share one implementation.
// Every query joins projects.Projects on the tenant so a membership row can never grant a foreign project.

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Resolves project access and administration rights from personas and project membership.</summary>
public sealed class SqlProjectAccessPolicy : IProjectAccessPolicy
{
    /// <summary>The permission that marks a tenant administrator (held only by the Admin persona).</summary>
    public const string TenantAdministratorPermission = "personas.manage";

    /// <summary>The persona name that makes a project member an owner of that project.</summary>
    public const string ProjectOwnerPersona = "Project Owner";

    private readonly string _connectionString;
    private readonly IPermissionChecker _permissions;

    /// <summary>Creates the policy.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="permissions">The canonical permission checker (database personas), via the host's adapter.</param>
    public SqlProjectAccessPolicy(string connectionString, IPermissionChecker permissions)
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
    /// 1. A tenant administrator gets the unrestricted scope.
    /// 2. Otherwise read the caller's member project ids (tenant-checked) into an explicit scope.
    /// </remarks>
    public async Task<ProjectAccessScope> GetAccessScopeAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        if (await IsTenantAdministratorAsync(tenantId, userId, ct).ConfigureAwait(false))
        {
            return ProjectAccessScope.All();
        }

        return ProjectAccessScope.Only(await ReadProjectIdsAsync(tenantId, userId, ownerOnly: false, ct).ConfigureAwait(false));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A tenant administrator may access any project that exists in the tenant (checked, so a foreign id is refused).
    /// 2. Otherwise the caller must have a member row on that project.
    /// </remarks>
    public async Task<bool> CanAccessProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct)
    {
        if (await IsTenantAdministratorAsync(tenantId, userId, ct).ConfigureAwait(false))
        {
            return await ProjectExistsAsync(tenantId, projectId, ct).ConfigureAwait(false);
        }

        return (await ReadProjectIdsAsync(tenantId, userId, ownerOnly: false, ct).ConfigureAwait(false)).Contains(projectId);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyCollection<Guid>> ListOwnedProjectIdsAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        await ReadProjectIdsAsync(tenantId, userId, ownerOnly: true, ct).ConfigureAwait(false);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A tenant administrator may administer any project that exists in the tenant.
    /// 2. Otherwise the caller must be a member carrying the Project Owner persona on that project.
    /// </remarks>
    public async Task<bool> CanAdministerProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct)
    {
        if (await IsTenantAdministratorAsync(tenantId, userId, ct).ConfigureAwait(false))
        {
            return await ProjectExistsAsync(tenantId, projectId, ct).ConfigureAwait(false);
        }

        return (await ReadProjectIdsAsync(tenantId, userId, ownerOnly: true, ct).ConfigureAwait(false)).Contains(projectId);
    }

    /// <summary>Reads the caller's member (or owned) project ids for the tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="ownerOnly">True to keep only rows carrying the Project Owner persona.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The project ids.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Join the user's membership rows to projects of the explicit tenant (rows carry the tenant too).
    /// 2. When ownerOnly, join the persona and keep only the Project Owner one.
    /// </remarks>
    private async Task<HashSet<Guid>> ReadProjectIdsAsync(Guid tenantId, Guid userId, bool ownerOnly, CancellationToken ct)
    {
        var sql = @"
            SELECT pm.ProjectId
            FROM projects.ProjectMembers pm
            JOIN projects.Projects p ON p.ProjectId = pm.ProjectId AND p.TenantId = @TenantId"
            + (ownerOnly ? " JOIN tenancy.Roles r ON r.RoleId = pm.RoleId AND r.Name = @OwnerPersona" : string.Empty)
            + " WHERE pm.UserId = @UserId AND pm.TenantId = @TenantId;";

        var ids = new HashSet<Guid>();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        if (ownerOnly)
        {
            command.Parameters.AddWithValue("@OwnerPersona", ProjectOwnerPersona);
        }

        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Whether a project exists in the tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when the project row exists with that tenant.</returns>
    private async Task<bool> ProjectExistsAsync(Guid tenantId, Guid projectId, CancellationToken ct)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand("SELECT 1 FROM projects.Projects WHERE ProjectId = @ProjectId AND TenantId = @TenantId;", connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }
}
