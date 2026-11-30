// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database the test database (the same database every
// other Tier 1/2/3 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated
// throwaway schema - this component maps onto tables build-data-model-migrations' own DbUp runner
// creates for real (0014_Projects_SchemaAndTables.sql / 0014_Projects_SecurityGrants.sql), and this
// chunk's own Definition of Done requires proving tenant isolation and the authorization gate
// against the real schema, not a substitute.
//
// Tenants and users are the FIXED test tenants and users of tests/Shared/FixedTestData (queue step 16,
// owner 2026-11-28/29): this suite inserts no tenant and no user. Everyday tests work in Test Main (Acme
// Corp is "the other tenant"); the access-policy test, which asserts a user's whole project scope, holds the
// Test Settings lock. Each test opens a TestRows (OpenRowsAsync); the projects and workflows it seeds are
// tracked there and deleted when the test ends (workflows first, then project memberships and projects).
// Project names carry a per-run GUID, so tests in Test Main never collide.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using System.Runtime.CompilerServices;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

/// <summary>Shared connection string, seeding helpers, and context builders for real-database integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1-4 chunk's own tests already run against.</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>
    /// Builds a <see cref="ProjectsDbContext"/> whose ambient tenant is fixed to
    /// <paramref name="tenantId"/> - simulating the request-scoped path where tenant resolution
    /// has already populated the ambient tenant.
    /// </summary>
    /// <param name="tenantId">The tenant this context should act as.</param>
    public static ProjectsDbContext BuildTenantScopedContext(Guid tenantId)
    {
        var options = new DbContextOptionsBuilder<ProjectsDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        return new ProjectsDbContext(options, new FixedTenantContextAccessor(new TenantId(tenantId)));
    }

    /// <summary>Builds the REAL SqlProjectAccessPolicy over the test database, with a permission checker whose GrantAll decides tenant-Admin-ness (personas.manage).</summary>
    /// <param name="grantAll">True makes every permission (including personas.manage) granted, i.e. a tenant Admin.</param>
    public static AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy AccessPolicy(bool grantAll) =>
        AccessPolicy(new AgentPlatform.ProjectsService.Tests.Fakes.FakePermissionChecker { GrantAll = grantAll });

    /// <summary>Builds the REAL SqlProjectAccessPolicy over the test database using the supplied permission checker.</summary>
    /// <param name="permissions">The checker deciding whether the caller holds personas.manage.</param>
    public static AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy AccessPolicy(AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker permissions) =>
        new SqlProjectAccessPolicy(ConnectionString, permissions);

    private static readonly ConditionalWeakTable<SqlConnection, TestRows> Trackers = new();

    /// <summary>Opens a connection to the test database wrapped in a <see cref="TestRows"/>; dispose it (await using) at the end of the test to delete the projects and workflows it made.</summary>
    /// <returns>The open rows tracker; its <see cref="TestRows.Connection"/> is the connection every Seed helper takes.</returns>
    /// <remarks>Steps: 1. Make sure the fixed test data exists. 2. Open the connection. 3. Register the tracker for the connection so the Seed helpers can track what they insert.</remarks>
    public static async Task<TestRows> OpenRowsAsync()
    {
        await FixedTestData.EnsureAsync();
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        var rows = new TestRows(connection);
        Trackers.Add(connection, rows);
        return rows;
    }

    /// <summary>Returns the fixed Test Main tenant (nothing is inserted).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <param name="name">Unused; the fixed tenant has its own name.</param>
    /// <returns>The Test Main tenant id.</returns>
    public static Task<Guid> SeedTenantAsync(SqlConnection connection, string name) => Task.FromResult(FixedTestData.TestMain);

    /// <summary>Returns Acme Corp, the fixed "other tenant" of cross-tenant checks (nothing is inserted).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <returns>The Acme Corp tenant id.</returns>
    public static Task<Guid> SeedOtherTenantAsync(SqlConnection connection) => Task.FromResult(FixedTestData.AcmeCorp);

    /// <summary>Returns a fixed user that is a member of <paramref name="tenantId"/> (nothing is inserted); successive calls on one connection return different users.</summary>
    /// <param name="connection">The connection from <see cref="OpenRowsAsync"/> (its call counter picks the user).</param>
    /// <param name="tenantId">Test Main, Acme Corp, Test Settings or Test Isolation.</param>
    /// <param name="displayName">Unused; the fixed user has its own name.</param>
    /// <returns>The fixed user id.</returns>
    /// <remarks>Steps: 1. Pick the tenant's user list (Test Main: Maker, Maker Two, Checker, Checker Two, Viewer, Operator, Maker Checker, Project Owner, Project Owner Two). 2. Return the next entry for this connection, wrapping around.</remarks>
    public static Task<Guid> SeedUserAsync(SqlConnection connection, Guid tenantId, string displayName)
    {
        Guid[] pool =
            tenantId == FixedTestData.TestMain ? new[]
            {
                FixedTestData.Users.MainMaker, FixedTestData.Users.MainMakerTwo, FixedTestData.Users.MainChecker, FixedTestData.Users.MainCheckerTwo, FixedTestData.Users.MainViewer,
                FixedTestData.Users.MainOperator, FixedTestData.Users.MainMakerChecker, FixedTestData.Users.MainProjectOwner, FixedTestData.Users.MainProjectOwnerTwo,
            }
            : tenantId == FixedTestData.AcmeCorp ? new[] { FixedTestData.Users.AcmeAdmin }
            : tenantId == FixedTestData.TestSettings ? new[] { FixedTestData.Users.SettingsAdmin, FixedTestData.Users.SettingsProjectOwner, FixedTestData.Users.SettingsAuthor, FixedTestData.Users.SettingsNoAccess, FixedTestData.Users.SettingsApprover, FixedTestData.Users.SettingsViewer }
            : tenantId == FixedTestData.TestIsolation ? new[] { FixedTestData.Users.IsolationAdmin, FixedTestData.Users.IsolationProjectOwner, FixedTestData.Users.IsolationAuthor }
            : throw new ArgumentException("Only the fixed test tenants have fixed users.", nameof(tenantId));
        var next = Trackers.TryGetValue(connection, out var rows) ? rows.NextUserSlot() : 0;
        return Task.FromResult(pool[next % pool.Length]);
    }

    /// <summary>Inserts a real <c>projects.Projects</c> row, Active, directly via SQL (bypassing
    /// this component's own store, so tests asserting against it never trust the same code path
    /// they are verifying).</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="createdBy">The creating user.</param>
    /// <param name="name">A unique, human-readable project name.</param>
    /// <returns>The newly generated ProjectId.</returns>
    public static async Task<Guid> SeedProjectAsync(SqlConnection connection, Guid tenantId, Guid createdBy, string name)
    {
        var projectId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
            VALUES (@ProjectId, @TenantId, @Name, 'Seeded by AgentPlatform.ProjectsService.Tests', 1, @CreatedBy, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@CreatedBy", createdBy);
        await command.ExecuteNonQueryAsync();
        TrackProject(connection, projectId);
        return projectId;
    }

    /// <summary>Tracks a project the code under test created (or one seeded by hand) so it is deleted, with its memberships, when the test ends.</summary>
    /// <param name="connection">The connection from <see cref="OpenRowsAsync"/>.</param>
    /// <param name="projectId">The project id.</param>
    public static void TrackProject(SqlConnection connection, Guid projectId)
    {
        if (Trackers.TryGetValue(connection, out var rows))
        {
            rows.TrackProject(projectId);
        }
    }

    /// <summary>Inserts a real <c>registry.WorkflowDefinitions</c> row pointing at the given project
    /// via its additive ProjectId column - used to prove archiving never orphans this reference.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="projectId">The project this workflow is scoped to.</param>
    /// <param name="createdBy">The creating user.</param>
    /// <param name="workflowName">A unique, human-readable workflow name.</param>
    /// <returns>The newly generated WorkflowId.</returns>
    public static async Task<Guid> SeedWorkflowInProjectAsync(SqlConnection connection, Guid tenantId, Guid projectId, Guid createdBy, string workflowName)
    {
        var workflowId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, ProjectId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @ProjectId, @Name, 'Seeded by AgentPlatform.ProjectsService.Tests', @CreatedBy, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Name", workflowName);
        command.Parameters.AddWithValue("@CreatedBy", createdBy);
        await command.ExecuteNonQueryAsync();
        if (Trackers.TryGetValue(connection, out var rows))
        {
            rows.TrackWorkflow(workflowId);
        }

        return workflowId;
    }

    /// <summary>The connection of one test plus the projects and workflows it made; disposing deletes them (workflows first, then memberships and projects) and closes the connection.</summary>
    public sealed class TestRows : IAsyncDisposable
    {
        private readonly List<Guid> _projects = new();

        private readonly List<Guid> _workflows = new();

        private int _userSlot;

        /// <summary>Creates the tracker around an open connection.</summary>
        /// <param name="connection">The open connection.</param>
        internal TestRows(SqlConnection connection) => Connection = connection;

        /// <summary>The open connection the test passes to the Seed helpers.</summary>
        public SqlConnection Connection { get; }

        /// <summary>Hands out 0, 1, 2 ... so successive SeedUserAsync calls return different fixed users.</summary>
        /// <returns>The next slot number.</returns>
        internal int NextUserSlot() => _userSlot++;

        /// <summary>Remembers a project for removal.</summary>
        /// <param name="projectId">The project id.</param>
        internal void TrackProject(Guid projectId)
        {
            lock (_projects)
            {
                _projects.Add(projectId);
            }
        }

        /// <summary>Remembers a workflow for removal.</summary>
        /// <param name="workflowId">The workflow id.</param>
        internal void TrackWorkflow(Guid workflowId)
        {
            lock (_workflows)
            {
                _workflows.Add(workflowId);
            }
        }

        /// <summary>Deletes what the test made, then closes the connection.</summary>
        /// <returns>A task that completes when the cleanup was attempted (failures are swallowed: the sweep of FixedTestData retries test-prefixed projects, and names are unique to the run).</returns>
        /// <remarks>Steps: 1. Delete the tracked workflows. 2. Delete each project with its memberships (a refused delete is left). 3. Dispose the connection.</remarks>
        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach (var workflowId in _workflows.ToArray())
                {
                    try
                    {
                        await using var command = Connection.CreateCommand();
                        command.CommandText = "DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @W;";
                        command.Parameters.AddWithValue("@W", workflowId);
                        await command.ExecuteNonQueryAsync();
                    }
                    catch (SqlException)
                    {
                        // Left behind: the name is unique to this run.
                    }
                }

                foreach (var projectId in _projects.ToArray())
                {
                    await FixedTestData.TryDeleteProjectAsync(Connection, projectId, CancellationToken.None);
                }
            }
            finally
            {
                await Connection.DisposeAsync();
            }
        }
    }

    /// <summary>Minimal <see cref="ITenantContextAccessor"/> double returning a fixed tenant, matching build-approvals-hitl's identical <c>TestSupport.FixedTenantContextAccessor</c> precedent.</summary>
    private sealed class FixedTenantContextAccessor : ITenantContextAccessor
    {
        /// <summary>Creates the double, fixing <see cref="Current"/> to <paramref name="tenantId"/> for its lifetime.</summary>
        public FixedTenantContextAccessor(TenantId tenantId) => Current = tenantId;

        /// <inheritdoc />
        public TenantId Current { get; }
    }
}
