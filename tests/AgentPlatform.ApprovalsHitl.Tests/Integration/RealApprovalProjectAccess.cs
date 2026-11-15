// File: RealApprovalProjectAccess.cs
// Test helper that builds the production-shaped project-access seam for Approvals integration tests:
// ApprovalsProjectAccess over SqlProjectAccessPolicy over a permission checker that reads the real database personas
// (tenancy.TenantUserRoles -> RolePermissions -> Permissions), the same chain production reads. No fake scope is used.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ApprovalsHitl.Api.Auth;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

/// <summary>Builds the real <see cref="ApprovalsProjectAccess"/> over the test database.</summary>
internal static class RealApprovalProjectAccess
{
    /// <summary>Builds the production-shaped policy adapter over the real database personas.</summary>
    /// <returns>The adapter.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Wrap the test connection string in a persona permission checker.
    /// 2. Hand it to SqlProjectAccessPolicy and wrap that in ApprovalsProjectAccess.
    /// </remarks>
    public static ApprovalsProjectAccess Build() =>
        new(new SqlProjectAccessPolicy(TestSupport.ConnectionString, new SqlPersonaPermissionChecker(TestSupport.ConnectionString)));

    /// <summary>A permission checker over the real database personas.</summary>
    private sealed class SqlPersonaPermissionChecker : AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker
    {
        private readonly string _connectionString;

        /// <summary>Creates the checker.</summary>
        /// <param name="connectionString">Test database.</param>
        public SqlPersonaPermissionChecker(string connectionString) => _connectionString = connectionString;

        /// <inheritdoc />
        /// <remarks>
        /// Steps:
        /// 1. Join the user's roles in the tenant to their permissions.
        /// 2. True when the requested permission code is among them.
        /// </remarks>
        public async Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode)
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"SELECT 1 FROM tenancy.TenantUserRoles tur
                JOIN tenancy.RolePermissions rp ON rp.RoleId = tur.RoleId
                JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
                WHERE tur.TenantId = @T AND tur.UserId = @U AND p.Code = @C;";
            command.Parameters.AddWithValue("@T", tenantId);
            command.Parameters.AddWithValue("@U", userId);
            command.Parameters.AddWithValue("@C", permissionCode);
            return await command.ExecuteScalarAsync() is not null;
        }
    }
}
