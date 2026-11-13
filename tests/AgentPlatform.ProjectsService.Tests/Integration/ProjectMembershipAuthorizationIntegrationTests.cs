// File: ProjectMembershipAuthorizationIntegrationTests.cs
// Real-database proof of component-technical-specification.md §15's Security checklist item:
// "IProjectMembershipService writes require the caller to hold projects.manage (§18) in the target
// project's tenant, re-checked server-side on every call" - "proven with a real unauthorized-caller
// test, not just a passing happy path" (this chunk's own Definition of Done, verbatim). Uses the
// real ProjectMembershipService composed over the real EfProjectMemberStore/ProjectsDbContext
// stack against the real, DbUp-migrated projects.ProjectMembers table; only IPermissionChecker is
// a fake, because build-identity-access-service's real implementation does not exist yet (see
// IPermissionChecker.cs's header) - everything downstream of that one seam is real.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;
using AgentPlatform.ProjectsService.Tests.Fakes;

using Xunit;

/// <summary>Real-database proof of component-technical-specification.md §15's membership-write authorization gate. See this file's header.</summary>
public sealed class ProjectMembershipAuthorizationIntegrationTests
{
    /// <summary>A caller lacking projects.manage is rejected server-side with ProjectAuthorizationException, and no membership row is persisted as a result of the attempt.</summary>
    [Fact]
    public async Task AddMemberAsync_UnauthorizedCaller_RejectedServerSide_AndNoRowIsPersisted()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT MembershipAuthz {Guid.NewGuid():N}");
        var ownerId = await TestSupport.SeedUserAsync(connection, tenantId, "Project Owner");
        var unauthorizedCallerId = await TestSupport.SeedUserAsync(connection, tenantId, "Unauthorized Caller");
        var targetUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Target Member");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, ownerId, $"Membership Authz Target {Guid.NewGuid():N}");
        var personaRoleId = await SeedRoleIdAsync(connection, "Viewer");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var store = new EfProjectMemberStore(db);
        var permissionChecker = new FakePermissionChecker { GrantAll = false }; // the real seam - denies, as a caller with no persona grant genuinely would
        var service = new ProjectMembershipService(
            store,
            permissionChecker,
            TestSupport.AccessPolicy(permissionChecker),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(unauthorizedCallerId),
            TimeProvider.System,
            NullLogger<ProjectMembershipService>.Instance);

        await Assert.ThrowsAsync<ProjectAuthorizationException>(
            () => service.AddMemberAsync(projectId, targetUserId, personaRoleId));

        // Read the real table back directly - never through this component's own store, so the
        // assertion never trusts the same code path it is verifying.
        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @ProjectId AND UserId = @UserId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectId);
        verifyCommand.Parameters.AddWithValue("@UserId", targetUserId);
        var rowCount = (int)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(0, rowCount);
    }

    /// <summary>An authorized caller's AddMemberAsync persists a real, readable membership row; ListMembersAsync then surfaces it, and a subsequent RemoveMemberAsync genuinely deletes it.</summary>
    [Fact]
    public async Task AddMemberAsync_AuthorizedCaller_PersistsARealRow_ThenRemoveMemberAsync_DeletesIt()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT MembershipHappy {Guid.NewGuid():N}");
        var ownerId = await TestSupport.SeedUserAsync(connection, tenantId, "Project Owner");
        var authorizedCallerId = await TestSupport.SeedUserAsync(connection, tenantId, "Authorized Caller");
        var targetUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Target Member");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, ownerId, $"Membership Happy Target {Guid.NewGuid():N}");
        var personaRoleId = await SeedRoleIdAsync(connection, "Approver");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var store = new EfProjectMemberStore(db);
        var permissionChecker = new FakePermissionChecker { GrantAll = true };
        var service = new ProjectMembershipService(
            store,
            permissionChecker,
            TestSupport.AccessPolicy(permissionChecker),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(authorizedCallerId),
            TimeProvider.System,
            NullLogger<ProjectMembershipService>.Instance);

        await service.AddMemberAsync(projectId, targetUserId, personaRoleId);

        await using var afterAddCommand = connection.CreateCommand();
        afterAddCommand.CommandText = "SELECT RoleId FROM projects.ProjectMembers WHERE ProjectId = @ProjectId AND UserId = @UserId;";
        afterAddCommand.Parameters.AddWithValue("@ProjectId", projectId);
        afterAddCommand.Parameters.AddWithValue("@UserId", targetUserId);
        var persistedRoleId = (Guid)(await afterAddCommand.ExecuteScalarAsync())!;
        Assert.Equal(personaRoleId, persistedRoleId);

        var members = await service.ListMembersAsync(projectId);
        Assert.Contains(members, m => m.UserId == targetUserId && m.PersonaRoleId == personaRoleId);

        await service.RemoveMemberAsync(projectId, targetUserId);

        await using var afterRemoveCommand = connection.CreateCommand();
        afterRemoveCommand.CommandText = "SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @ProjectId AND UserId = @UserId;";
        afterRemoveCommand.Parameters.AddWithValue("@ProjectId", projectId);
        afterRemoveCommand.Parameters.AddWithValue("@UserId", targetUserId);
        var rowCountAfterRemove = (int)(await afterRemoveCommand.ExecuteScalarAsync())!;
        Assert.Equal(0, rowCountAfterRemove);
    }

    /// <summary>Resolves a real, pre-seeded <c>tenancy.Roles.RoleId</c> by name (build-multitenancy-library's own seed: "Viewer"/"Author"/"Approver"/"Admin").</summary>
    private static async Task<Guid> SeedRoleIdAsync(SqlConnection connection, string roleName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM tenancy.Roles WHERE Name = @RoleName;";
        command.Parameters.AddWithValue("@RoleName", roleName);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }
}
