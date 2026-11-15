// File: LastProjectOwnerGuardIntegrationTests.cs
// Real-database proof of the last-owner guard (build-membership-hardening): removing or demoting the only
// Project Owner member of a project is refused with LastProjectOwnerException, while removing or demoting one
// of two owners, and assigning a new owner before removing the old one, all succeed. The concurrency test runs
// two removals of the two owners at the same moment (each on its own connection) and requires that exactly one
// wins and the project is never left with zero owners. Tenant isolation: another tenant's context can neither
// remove nor demote a member of this tenant's project. The caller is a tenant Admin (GrantAll) throughout, which
// proves the guard binds an Admin too. Everything is checked against the real table, never through the store.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;
using AgentPlatform.ProjectsService.Tests.Fakes;

using Xunit;

/// <summary>Real-database tests of the last-owner guard; see this file's header.</summary>
public sealed class LastProjectOwnerGuardIntegrationTests
{
    /// <summary>A tenant, its Admin caller and the persona ids one test works with.</summary>
    private sealed record Setup(Guid TenantId, Guid AdminId, Guid OwnerRole, Guid AuthorRole);

    /// <summary>Seeds a fresh tenant with an Admin caller and resolves the two persona ids used.</summary>
    /// <param name="connection">An open connection.</param>
    private static async Task<Setup> NewTenantAsync(SqlConnection connection)
    {
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"LastOwner IT {Guid.NewGuid():N}");
        var admin = await TestSupport.SeedUserAsync(connection, tenantId, "Admin caller");
        return new Setup(tenantId, admin, await RoleIdAsync(connection, "Project Owner"), await RoleIdAsync(connection, "Author"));
    }

    /// <summary>Resolves a seeded persona id by name.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="name">The persona name.</param>
    private static async Task<Guid> RoleIdAsync(SqlConnection connection, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM tenancy.Roles WHERE Name = @N;";
        command.Parameters.AddWithValue("@N", name);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Builds the real membership service for a tenant, acting as the given caller (always a tenant Admin).</summary>
    /// <param name="tenantId">The ambient tenant.</param>
    /// <param name="callerId">The caller.</param>
    /// <param name="db">The tenant-scoped context (owned by the caller of this helper).</param>
    private static ProjectMembershipService Service(Guid tenantId, Guid callerId, ProjectsDbContext db)
    {
        var permissions = new FakePermissionChecker { GrantAll = true };
        return new ProjectMembershipService(
            new EfProjectMemberStore(db),
            permissions,
            TestSupport.AccessPolicy(permissions),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(callerId),
            TimeProvider.System,
            NullLogger<ProjectMembershipService>.Instance);
    }

    /// <summary>Inserts a member row directly (not through the code under test).</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The member.</param>
    /// <param name="roleId">The persona.</param>
    private static async Task InsertMemberAsync(SqlConnection connection, Guid tenantId, Guid projectId, Guid userId, Guid roleId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.ProjectMembers (ProjectId, TenantId, UserId, RoleId, AddedAt) VALUES (@P, @T, @U, @R, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@U", userId);
        command.Parameters.AddWithValue("@R", roleId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Counts the Project Owner member rows of a project, read straight from the table.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="projectId">The project.</param>
    private static async Task<int> OwnerCountAsync(SqlConnection connection, Guid projectId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM projects.ProjectMembers pm JOIN tenancy.Roles r ON r.RoleId = pm.RoleId WHERE pm.ProjectId = @P AND r.Name = 'Project Owner';";
        command.Parameters.AddWithValue("@P", projectId);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Creates a project with the listed owner users and returns its id.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="s">The tenant setup.</param>
    /// <param name="ownerCount">How many Project Owner members to seed.</param>
    /// <param name="owners">Receives the owner user ids.</param>
    private static async Task<Guid> ProjectWithOwnersAsync(SqlConnection connection, Setup s, int ownerCount, List<Guid> owners)
    {
        var projectId = await TestSupport.SeedProjectAsync(connection, s.TenantId, s.AdminId, $"LastOwner {Guid.NewGuid():N}");
        for (var i = 0; i < ownerCount; i++)
        {
            var user = await TestSupport.SeedUserAsync(connection, s.TenantId, "Owner " + i);
            owners.Add(user);
            await InsertMemberAsync(connection, s.TenantId, projectId, user, s.OwnerRole);
        }

        return projectId;
    }

    /// <summary>Removing the only owner is refused (even for an Admin) and the owner row survives.</summary>
    [Fact]
    public async Task RemoveMember_LastOwner_IsRefused_AndRowSurvives()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 1, owners);

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        var ex = await Assert.ThrowsAsync<LastProjectOwnerException>(() => Service(s.TenantId, s.AdminId, db).RemoveMemberAsync(projectId, owners[0]));

        Assert.Equal("last_project_owner", LastProjectOwnerException.ErrorCode);
        Assert.Equal(projectId, ex.ProjectId);
        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>Changing the only owner to Author is refused and the persona is unchanged.</summary>
    [Fact]
    public async Task AddMember_DemotingLastOwner_IsRefused_AndPersonaUnchanged()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 1, owners);

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        await Assert.ThrowsAsync<LastProjectOwnerException>(() => Service(s.TenantId, s.AdminId, db).AddMemberAsync(projectId, owners[0], s.AuthorRole));

        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>Re-granting Project Owner to the only owner is a harmless no-op, not a demotion.</summary>
    [Fact]
    public async Task AddMember_ReGrantingOwnerToLastOwner_Succeeds()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 1, owners);

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        await Service(s.TenantId, s.AdminId, db).AddMemberAsync(projectId, owners[0], s.OwnerRole);

        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>With two owners, removing one succeeds and demoting the other is then refused.</summary>
    [Fact]
    public async Task TwoOwners_RemoveOneSucceeds_ThenTheRemainingOwnerIsProtected()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        var service = Service(s.TenantId, s.AdminId, db);
        await service.RemoveMemberAsync(projectId, owners[0]);

        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
        await Assert.ThrowsAsync<LastProjectOwnerException>(() => service.AddMemberAsync(projectId, owners[1], s.AuthorRole));
        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>With two owners, demoting one to Author succeeds.</summary>
    [Fact]
    public async Task TwoOwners_DemoteOneSucceeds()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        await Service(s.TenantId, s.AdminId, db).AddMemberAsync(projectId, owners[0], s.AuthorRole);

        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>The Admin workflow: assign a new owner first, then the old owner can be removed.</summary>
    [Fact]
    public async Task AssignNewOwnerFirst_ThenRemoveOldOwner_Succeeds()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 1, owners);
        var successor = await TestSupport.SeedUserAsync(connection, s.TenantId, "Successor");

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        var service = Service(s.TenantId, s.AdminId, db);
        await Assert.ThrowsAsync<LastProjectOwnerException>(() => service.RemoveMemberAsync(projectId, owners[0]));
        await service.AddMemberAsync(projectId, successor, s.OwnerRole);
        await service.RemoveMemberAsync(projectId, owners[0]);

        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>Removing a non-owner member never trips the guard, even when the project has a single owner.</summary>
    [Fact]
    public async Task RemoveMember_NonOwner_IsUnaffectedByTheGuard()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 1, owners);
        var author = await TestSupport.SeedUserAsync(connection, s.TenantId, "Author");
        await InsertMemberAsync(connection, s.TenantId, projectId, author, s.AuthorRole);

        await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
        await Service(s.TenantId, s.AdminId, db).RemoveMemberAsync(projectId, author);

        Assert.Equal(1, await OwnerCountAsync(connection, projectId));
    }

    /// <summary>Two owners removed at the same instant: exactly one removal wins, the other is refused, one owner remains. Repeated to make the race likely.</summary>
    [Fact]
    public async Task ConcurrentRemovalOfTwoOwners_NeverLeavesZeroOwners()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);

        for (var round = 0; round < 10; round++)
        {
            var owners = new List<Guid>();
            var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

            async Task<bool> TryRemoveAsync(Guid owner)
            {
                await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
                try
                {
                    await Service(s.TenantId, s.AdminId, db).RemoveMemberAsync(projectId, owner);
                    return true;
                }
                catch (LastProjectOwnerException)
                {
                    return false;
                }
            }

            var results = await Task.WhenAll(Task.Run(() => TryRemoveAsync(owners[0])), Task.Run(() => TryRemoveAsync(owners[1])));

            Assert.Equal(1, results.Count(r => r));
            Assert.Equal(1, await OwnerCountAsync(connection, projectId));
        }
    }

    /// <summary>One removal racing one demotion of the two owners also leaves exactly one owner.</summary>
    [Fact]
    public async Task ConcurrentRemoveAndDemote_NeverLeavesZeroOwners()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);

        for (var round = 0; round < 10; round++)
        {
            var owners = new List<Guid>();
            var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

            async Task<bool> TryAsync(Func<ProjectMembershipService, Task> action)
            {
                await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
                try
                {
                    await action(Service(s.TenantId, s.AdminId, db));
                    return true;
                }
                catch (LastProjectOwnerException)
                {
                    return false;
                }
            }

            var results = await Task.WhenAll(
                Task.Run(() => TryAsync(svc => svc.RemoveMemberAsync(projectId, owners[0]))),
                Task.Run(() => TryAsync(svc => svc.AddMemberAsync(projectId, owners[1], s.AuthorRole))));

            Assert.Equal(1, results.Count(r => r));
            Assert.Equal(1, await OwnerCountAsync(connection, projectId));
        }
    }

    /// <summary>Another tenant's context can neither remove nor demote a member of this tenant's project (the store sees no such project).</summary>
    [Fact]
    public async Task OtherTenantContext_CannotRemoveOrDemote_OwnersOfThisTenantsProject()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);
        var other = await NewTenantAsync(connection);
        var owners = new List<Guid>();
        var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

        await using var foreignDb = TestSupport.BuildTenantScopedContext(other.TenantId);
        var foreignStore = new EfProjectMemberStore(foreignDb);

        Assert.False(await foreignStore.RemoveAsync(projectId, owners[0]));
        await foreignStore.UpsertAsync(new AgentPlatform.ProjectsService.Application.Models.ProjectMember(projectId, owners[0], s.AuthorRole, DateTimeOffset.UtcNow));

        Assert.Equal(2, await OwnerCountAsync(connection, projectId));
    }
}
