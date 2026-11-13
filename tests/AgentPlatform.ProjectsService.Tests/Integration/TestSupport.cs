// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database the test database (the same database every
// other Tier 1/2/3 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated
// throwaway schema - this component maps onto tables build-data-model-migrations' own DbUp runner
// creates for real (0014_Projects_SchemaAndTables.sql / 0014_Projects_SecurityGrants.sql), and this
// chunk's own Definition of Done requires proving tenant isolation and the authorization gate
// against the real schema, not a substitute.
//
// Every tenant/user/project id this suite seeds uses a freshly generated Guid per test run (never
// a fixed constant, except the pre-existing Dev Tenant/User for authorship), matching
// build-approvals-hitl's own TestSupport.cs precedent - seeded rows are intentionally never
// cleaned up, accumulating as small, harmless, clearly-named rows in the shared dev database
// exactly like every other chunk's own real-schema test fixtures.

namespace AgentPlatform.ProjectsService.Tests.Integration;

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

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Tenants</c> row.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="name">A unique, human-readable tenant name (must satisfy the table's UNIQUE constraint).</param>
    /// <returns>The newly generated TenantId.</returns>
    /// <summary>Builds the REAL SqlProjectAccessPolicy over the test database, with a permission checker whose GrantAll decides tenant-Admin-ness (personas.manage).</summary>
    /// <param name="grantAll">True makes every permission (including personas.manage) granted, i.e. a tenant Admin.</param>
    public static AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy AccessPolicy(bool grantAll) =>
        AccessPolicy(new AgentPlatform.ProjectsService.Tests.Fakes.FakePermissionChecker { GrantAll = grantAll });

    /// <summary>Builds the REAL SqlProjectAccessPolicy over the test database using the supplied permission checker.</summary>
    /// <param name="permissions">The checker deciding whether the caller holds personas.manage.</param>
    public static AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy AccessPolicy(AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker permissions) =>
        new SqlProjectAccessPolicy(ConnectionString, permissions);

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
        command.Parameters.AddWithValue("@Email", $"projectsservice-it-{suffix}@example.com");
        command.Parameters.AddWithValue("@Subject", $"projectsservice-it-subject-{suffix}");
        command.Parameters.AddWithValue("@DisplayName", displayName);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync();
        return userId;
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
        return projectId;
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
        return workflowId;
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
