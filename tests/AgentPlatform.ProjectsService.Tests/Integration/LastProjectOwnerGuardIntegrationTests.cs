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

using AgentPlatform.ProjectsService.Application.Interfaces;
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
    /// <param name="gate">Optional start gate: when given, the store call (upsert or remove) waits until every racing task has reached it.</param>
    private static ProjectMembershipService Service(Guid tenantId, Guid callerId, ProjectsDbContext db, StartGate? gate = null)
    {
        var permissions = new FakePermissionChecker { GrantAll = true };
        IProjectMemberStore store = new EfProjectMemberStore(db);
        return new ProjectMembershipService(
            gate is null ? store : new GatedStore(store, gate),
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

    /// <summary>Rounds each race test repeats; the start gate makes every round a genuine overlap, so a lost race shows within a few rounds.</summary>
    private const int RaceRounds = 25;

    /// <summary>Upper bound for one round of racing operations; exceeding it is treated as a deadlock.</summary>
    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs the actions concurrently, each on its own connection, released together by a start gate right before the store call.
    /// </summary>
    /// <param name="s">The tenant setup.</param>
    /// <param name="actions">The operations to race.</param>
    /// <returns>For each action, true when it succeeded and false when the guard refused it. Any other exception (a deadlock victim, say) fails the test.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Create one StartGate sized to the number of actions and one tenant-scoped context per action.
    /// 2. Start every action on the thread pool; each awaits the gate inside the store call, so all of them hit the database together.
    /// 3. Await all of them under RoundTimeout (a timeout means a deadlock or hang) and report which succeeded.
    /// </remarks>
    private static async Task<bool[]> RaceAsync(Setup s, params Func<ProjectMembershipService, Task>[] actions)
    {
        var gate = new StartGate(actions.Length);

        async Task<bool> TryAsync(Func<ProjectMembershipService, Task> action)
        {
            await using var db = TestSupport.BuildTenantScopedContext(s.TenantId);
            try
            {
                await action(Service(s.TenantId, s.AdminId, db, gate));
                return true;
            }
            catch (LastProjectOwnerException)
            {
                return false;
            }
        }

        var all = Task.WhenAll(actions.Select(a => Task.Run(() => TryAsync(a))));
        return await all.WaitAsync(RoundTimeout);
    }

    /// <summary>Two owners removed at the same instant: exactly one removal wins, the other is refused, one owner remains.</summary>
    [Fact]
    public async Task ConcurrentRemovalOfTwoOwners_NeverLeavesZeroOwners()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);

        for (var round = 0; round < RaceRounds; round++)
        {
            var owners = new List<Guid>();
            var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

            var results = await RaceAsync(s, svc => svc.RemoveMemberAsync(projectId, owners[0]), svc => svc.RemoveMemberAsync(projectId, owners[1]));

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

        for (var round = 0; round < RaceRounds; round++)
        {
            var owners = new List<Guid>();
            var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

            var results = await RaceAsync(s, svc => svc.RemoveMemberAsync(projectId, owners[0]), svc => svc.AddMemberAsync(projectId, owners[1], s.AuthorRole));

            Assert.Equal(1, results.Count(r => r));
            Assert.Equal(1, await OwnerCountAsync(connection, projectId));
        }
    }

    /// <summary>Both owners demoted to Author at the same instant: exactly one demotion wins and one owner remains.</summary>
    [Fact]
    public async Task ConcurrentDemotionOfTwoOwners_NeverLeavesZeroOwners()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);

        for (var round = 0; round < RaceRounds; round++)
        {
            var owners = new List<Guid>();
            var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);

            var results = await RaceAsync(s, svc => svc.AddMemberAsync(projectId, owners[0], s.AuthorRole), svc => svc.AddMemberAsync(projectId, owners[1], s.AuthorRole));

            Assert.Equal(1, results.Count(r => r));
            Assert.Equal(1, await OwnerCountAsync(connection, projectId));
        }
    }

    /// <summary>Adding a member while an owner is removed from the same project must finish (no deadlock) and both succeed, leaving one owner and the new member.</summary>
    [Fact]
    public async Task ConcurrentAddMemberAndRemove_OnSameProject_FinishesWithoutDeadlock()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var s = await NewTenantAsync(connection);

        for (var round = 0; round < RaceRounds; round++)
        {
            var owners = new List<Guid>();
            var projectId = await ProjectWithOwnersAsync(connection, s, 2, owners);
            var newcomer = await TestSupport.SeedUserAsync(connection, s.TenantId, "Newcomer " + round);

            var results = await RaceAsync(s, svc => svc.AddMemberAsync(projectId, newcomer, s.AuthorRole), svc => svc.RemoveMemberAsync(projectId, owners[0]));

            Assert.All(results, Assert.True);
            Assert.Equal(1, await OwnerCountAsync(connection, projectId));
            await using var check = connection.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P AND UserId = @U;";
            check.Parameters.AddWithValue("@P", projectId);
            check.Parameters.AddWithValue("@U", newcomer);
            Assert.Equal(1, (int)(await check.ExecuteScalarAsync())!);
        }
    }

    /// <summary>A start barrier: every participant awaits <see cref="ArriveAsync"/> and all continue only when the last one has arrived.</summary>
    private sealed class StartGate
    {
        private readonly int _participants;
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        /// <summary>Creates the gate.</summary>
        /// <param name="participants">How many tasks must arrive before any continues.</param>
        public StartGate(int participants) => _participants = participants;

        /// <summary>Signals arrival and waits for the others.</summary>
        /// <remarks>
        /// Steps:
        /// 1. Increment the arrival count; the last arrival opens the gate.
        /// 2. Everyone awaits the open gate (with a timeout so a missing participant cannot hang the run).
        /// </remarks>
        public async Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrived) == _participants)
            {
                _open.TrySetResult();
            }

            await _open.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>Decorates the real store so the two writing calls wait on the start gate first; reads pass straight through.</summary>
    private sealed class GatedStore : IProjectMemberStore
    {
        private readonly IProjectMemberStore _inner;
        private readonly StartGate _gate;

        /// <summary>Creates the decorator.</summary>
        /// <param name="inner">The real store.</param>
        /// <param name="gate">The gate to wait on before writing.</param>
        public GatedStore(IProjectMemberStore inner, StartGate gate)
        {
            _inner = inner;
            _gate = gate;
        }

        /// <inheritdoc />
        public Task<bool> ProjectExistsInTenantAsync(Guid projectId) => _inner.ProjectExistsInTenantAsync(projectId);

        /// <inheritdoc />
        /// <remarks>
        /// Steps:
        /// 1. Wait for every racing task to reach its write.
        /// 2. Forward to the real store.
        /// </remarks>
        public async Task UpsertAsync(AgentPlatform.ProjectsService.Application.Models.ProjectMember member)
        {
            await _gate.ArriveAsync();
            await _inner.UpsertAsync(member);
        }

        /// <inheritdoc />
        /// <remarks>
        /// Steps:
        /// 1. Wait for every racing task to reach its write.
        /// 2. Forward to the real store.
        /// </remarks>
        public async Task<bool> RemoveAsync(Guid projectId, Guid userId)
        {
            await _gate.ArriveAsync();
            return await _inner.RemoveAsync(projectId, userId);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<AgentPlatform.ProjectsService.Application.Models.ProjectMember>> ListAsync(Guid projectId) => _inner.ListAsync(projectId);

        /// <inheritdoc />
        public Task<AgentPlatform.ProjectsService.Application.Models.ProjectMemberPage> ListPageAsync(Guid projectId, int page, int pageSize) => _inner.ListPageAsync(projectId, page, pageSize);

        /// <inheritdoc />
        public Task<bool> IsAssignableMemberPersonaAsync(Guid personaRoleId) => _inner.IsAssignableMemberPersonaAsync(personaRoleId);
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
