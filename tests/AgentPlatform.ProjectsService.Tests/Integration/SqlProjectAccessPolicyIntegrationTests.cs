// File: SqlProjectAccessPolicyIntegrationTests.cs
// build-admin-users: the REAL SqlProjectAccessPolicy over real SQL (no fake), proving the one membership check
// every service shares: a member reaches only the projects they hold a member row on; a tenant Admin (here: the
// permission checker grants personas.manage) reaches every project of their OWN tenant and none of another
// tenant; only a member carrying the Project Owner persona (or an Admin) may administer a project; a user who is
// a member in a different tenant's project gets nothing in this one; a user with no membership gets an empty scope.

using AgentPlatform.ProjectsService.Application.Interfaces;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.ProjectsService.Tests.Integration;

/// <summary>Direct integration tests of <c>SqlProjectAccessPolicy</c>; see this file's header.</summary>
public sealed class SqlProjectAccessPolicyIntegrationTests
{
    /// <summary>Permission checker stub: only the listed users hold personas.manage.</summary>
    private sealed class FixedPermissions : IPermissionChecker
    {
        private readonly HashSet<Guid> _admins;

        /// <summary>Creates the stub.</summary>
        /// <param name="admins">User ids that hold personas.manage.</param>
        public FixedPermissions(params Guid[] admins) => _admins = admins.ToHashSet();

        /// <summary>Answers true only for personas.manage held by a listed user.</summary>
        /// <param name="tenantId">The tenant (ignored).</param>
        /// <param name="userId">The user to check.</param>
        /// <param name="permissionCode">The permission code.</param>
        /// <returns>True when the user is a listed admin and the code is personas.manage.</returns>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
            Task.FromResult(permissionCode == "personas.manage" && _admins.Contains(userId));
    }

    /// <summary>Inserts a project membership row for a user under the named persona.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="tenantId">The tenant owning the project.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The member to add.</param>
    /// <param name="persona">The persona (role) name the member holds in the project.</param>
    private async Task AddMemberAsync(SqlConnection connection, Guid tenantId, Guid projectId, Guid userId, string persona)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@U", userId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@R", persona);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Member, non-member, owner, Admin and cross-tenant behaviour of the shared policy.</summary>
    [Fact]
    public async Task Policy_MemberOwnerAdminAndCrossTenant_BehaveAsSpecified()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenant = await TestSupport.SeedTenantAsync(connection, "Policy tenant " + Guid.NewGuid().ToString("N"));
        var other = await TestSupport.SeedTenantAsync(connection, "Policy other " + Guid.NewGuid().ToString("N"));
        var admin = await TestSupport.SeedUserAsync(connection, tenant, "Admin");
        var owner = await TestSupport.SeedUserAsync(connection, tenant, "Owner");
        var member = await TestSupport.SeedUserAsync(connection, tenant, "Member");
        var nobody = await TestSupport.SeedUserAsync(connection, tenant, "Nobody");
        var foreigner = await TestSupport.SeedUserAsync(connection, other, "Foreigner");
        var projectA = await TestSupport.SeedProjectAsync(connection, tenant, admin, "A " + Guid.NewGuid().ToString("N"));
        var projectB = await TestSupport.SeedProjectAsync(connection, tenant, admin, "B " + Guid.NewGuid().ToString("N"));
        var foreignProject = await TestSupport.SeedProjectAsync(connection, other, foreigner, "F " + Guid.NewGuid().ToString("N"));
        await AddMemberAsync(connection, tenant, projectA, owner, "Project Owner");
        await AddMemberAsync(connection, tenant, projectA, member, "Author");
        await AddMemberAsync(connection, other, foreignProject, foreigner, "Project Owner");

        var policy = TestSupport.AccessPolicy(new FixedPermissions(admin));
        var ct = CancellationToken.None;

        Assert.True(await policy.CanAccessProjectAsync(tenant, member, projectA, ct));
        Assert.False(await policy.CanAccessProjectAsync(tenant, member, projectB, ct));
        Assert.False(await policy.CanAccessProjectAsync(tenant, nobody, projectA, ct));
        Assert.Equal(new[] { projectA }, (await policy.GetAccessScopeAsync(tenant, member, ct)).ProjectIds);
        Assert.Empty((await policy.GetAccessScopeAsync(tenant, nobody, ct)).ProjectIds);
        Assert.False((await policy.GetAccessScopeAsync(tenant, member, ct)).Unrestricted);

        Assert.True((await policy.GetAccessScopeAsync(tenant, admin, ct)).Unrestricted);
        Assert.True(await policy.CanAccessProjectAsync(tenant, admin, projectB, ct));
        Assert.False(await policy.CanAccessProjectAsync(tenant, admin, foreignProject, ct), "an Admin never reaches another tenant's project");

        Assert.True(await policy.CanAdministerProjectAsync(tenant, owner, projectA, ct));
        Assert.False(await policy.CanAdministerProjectAsync(tenant, member, projectA, ct), "a plain member cannot administer");
        Assert.False(await policy.CanAdministerProjectAsync(tenant, owner, projectB, ct), "an owner of A does not own B");
        Assert.True(await policy.CanAdministerProjectAsync(tenant, admin, projectB, ct));
        Assert.Equal(new[] { projectA }, await policy.ListOwnedProjectIdsAsync(tenant, owner, ct));

        Assert.False(await policy.CanAccessProjectAsync(tenant, foreigner, foreignProject, ct), "membership in another tenant's project grants nothing here");
        Assert.False(await policy.CanAccessProjectAsync(other, member, projectA, ct), "a tenant member row is never honoured across tenants");
    }
}
