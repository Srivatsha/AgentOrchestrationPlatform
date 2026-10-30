// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the real
// local SQL Server instance at .\SRI, database AgentPlatformDev (the same database every other
// Tier 1-4 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated throwaway
// schema - this component maps onto tables build-data-model-migrations' own DbUp runner creates for
// real (0015_IdentityAccess_PermissionsAndRolePermissions.sql), and this chunk's own Definition of
// Done requires proving the real IPermissionChecker/Last-Admin guard against the real schema, not a
// substitute (architect.md 6a).
//
// Every tenant/user id this suite seeds uses a freshly generated Guid per test run (never a fixed
// constant), matching build-approvals-hitl's/build-projects-service's own TestSupport.cs precedent -
// seeded rows are intentionally never cleaned up, accumulating as small, harmless, clearly-named
// rows in the shared dev database exactly like every other chunk's own real-schema test fixtures.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

/// <summary>Shared connection string, seeding helpers, and context builders for real-database integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1-4 chunk's own tests already run against.</summary>
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>Builds an <see cref="IdentityAccessDbContext"/> against the real shared database.</summary>
    public static IdentityAccessDbContext BuildContext()
    {
        var options = new DbContextOptionsBuilder<IdentityAccessDbContext>()
            .UseSqlServer(ConnectionString)
            .Options;

        return new IdentityAccessDbContext(options);
    }

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Tenants</c> row.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="name">A unique, human-readable tenant name (must satisfy the table's UNIQUE constraint).</param>
    /// <returns>The newly generated TenantId.</returns>
    public static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name)
    {
        var tenantId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@TenantId, @Name, 'us-dev', SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Users</c> row, plus its <c>tenancy.TenantUsers</c> membership row for <paramref name="tenantId"/>.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The tenant this user is a member of.</param>
    /// <param name="displayName">A human-readable display name.</param>
    /// <returns>The newly generated UserId.</returns>
    public static async Task<Guid> SeedUserAsync(SqlConnection connection, Guid tenantId, string displayName)
    {
        var userId = Guid.NewGuid();
        var suffix = userId.ToString("N")[..8];

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            VALUES (@UserId, @Email, @Subject, @DisplayName, SYSUTCDATETIME());
            INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt) VALUES (@TenantId, @UserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Email", $"identityaccess-it-{suffix}@example.com");
        command.Parameters.AddWithValue("@Subject", $"identityaccess-it-subject-{suffix}");
        command.Parameters.AddWithValue("@DisplayName", displayName);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync();
        return userId;
    }

    /// <summary>Resolves a real, pre-seeded <c>tenancy.Roles.RoleId</c> by name (either one of the
    /// four build-multitenancy-library seed rows, or this chunk's own "Project Owner" row).</summary>
    public static async Task<Guid> GetRoleIdAsync(SqlConnection connection, string roleName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM tenancy.Roles WHERE Name = @RoleName;";
        command.Parameters.AddWithValue("@RoleName", roleName);
        var result = await command.ExecuteScalarAsync();
        return result is null ? throw new InvalidOperationException($"No tenancy.Roles row named '{roleName}' was found.") : (Guid)result;
    }

    /// <summary>Inserts a real <c>tenancy.TenantUserRoles</c> row directly via SQL, bypassing this
    /// component's own IPersonaAssignmentStore, so tests asserting against it never trust the same
    /// code path they are verifying.</summary>
    public static async Task SeedAssignmentAsync(SqlConnection connection, Guid tenantId, Guid userId, Guid roleId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            IF NOT EXISTS (SELECT 1 FROM tenancy.TenantUserRoles WHERE TenantId = @TenantId AND UserId = @UserId AND RoleId = @RoleId)
                INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) VALUES (@TenantId, @UserId, @RoleId);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@RoleId", roleId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Counts real <c>tenancy.TenantUserRoles</c> rows for (tenantId, roleId), read directly
    /// via SQL - never through this component's own store.</summary>
    public static async Task<int> CountAssignmentsAsync(SqlConnection connection, Guid tenantId, Guid roleId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE TenantId = @TenantId AND RoleId = @RoleId;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@RoleId", roleId);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}
