// File: ProjectMemberStoreTenantIsolationIntegrationTests.cs
// Real-database proof of post-completion review #1's security finding R5 (Blade): unlike its
// siblings RemoveAsync/ListAsync, EfProjectMemberStore.UpsertAsync's MERGE previously had no tenant
// predicate of its own inside the statement - its only defense was the Application layer's
// ProjectExistsInTenantAsync call, which a future caller resolving the public IProjectMemberStore
// registration directly (bypassing ProjectMembershipService entirely) would never go through. This
// test drives EfProjectMemberStore.UpsertAsync DIRECTLY - never through the service - with another
// tenant's real ProjectId, and proves via a direct ADO read that zero rows are written, now that the
// MERGE's own USING source is tenant-scoped (see EfProjectMemberStore.cs's header).

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ProjectsService.Application.Models;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Xunit;

/// <summary>Real-database proof that <see cref="EfProjectMemberStore.UpsertAsync"/> is self-guarding against a cross-tenant ProjectId even when called directly, bypassing the service. See this file's header.</summary>
public sealed class ProjectMemberStoreTenantIsolationIntegrationTests
{
    /// <summary>Calling UpsertAsync directly, as tenant B, with tenant A's real ProjectId writes no row at all - the tenant-scoped MERGE source is empty, so neither the UPDATE nor the INSERT branch ever fires.</summary>
    [Fact]
    public async Task UpsertAsync_CalledDirectly_AnotherTenantsRealProjectId_WritesNoRow()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT MemberTenantIsoA {Guid.NewGuid():N}");
        var ownerAId = await TestSupport.SeedUserAsync(connection, tenantAId, "Tenant A Owner");
        var projectOwnedByA = await TestSupport.SeedProjectAsync(connection, tenantAId, ownerAId, $"Tenant A Isolation Project {Guid.NewGuid():N}");

        var tenantBId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT MemberTenantIsoB {Guid.NewGuid():N}");
        var targetUserId = await TestSupport.SeedUserAsync(connection, tenantBId, "Tenant B Target User");
        var personaRoleId = await SeedRoleIdAsync(connection, "Viewer");

        await using var dbAsTenantB = TestSupport.BuildTenantScopedContext(tenantBId);
        var storeAsTenantB = new EfProjectMemberStore(dbAsTenantB);

        var member = new ProjectMember(projectOwnedByA, targetUserId, personaRoleId, DateTimeOffset.UtcNow);

        // Calling the store DIRECTLY - never through ProjectMembershipService - is the whole point:
        // the Application-layer ProjectExistsInTenantAsync check is bypassed entirely here, so only
        // the MERGE's own tenant-scoped USING source can close the gap.
        await storeAsTenantB.UpsertAsync(member);

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @ProjectId AND UserId = @UserId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectOwnedByA);
        verifyCommand.Parameters.AddWithValue("@UserId", targetUserId);
        var rowCount = (int)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(0, rowCount);
    }

    /// <summary>Resolves a real, pre-seeded <c>tenancy.Roles.RoleId</c> by name (build-multitenancy-library's own seed: "Viewer"/"Author"/"Approver"/"Admin").</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="roleName">The seeded role's display name.</param>
    private static async Task<Guid> SeedRoleIdAsync(SqlConnection connection, string roleName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM tenancy.Roles WHERE Name = @RoleName;";
        command.Parameters.AddWithValue("@RoleName", roleName);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }
}
