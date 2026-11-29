// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database the test database (the same database every
// other Tier 1/2 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated
// throwaway schema - this component maps onto tables build-data-model-migrations already created
// for real via DbUp, and this chunk's own dispatch brief requires proving the tenant-filter-
// through-parent pattern and the concurrency race against the real schema, not a substitute.
//
// Tenants and users are the FIXED test tenants and users of tests/Shared/FixedTestData (queue step 16,
// owner 2026-11-29): this suite inserts no tenant and no user. Approvals notify every Approver of a tenant and
// the tests count recipients, resolvers and escalations, so every fixture or test class that seeds tenant data holds
// the Test Settings lock (and Test Isolation as "the other tenant" when it needs a second one) through
// HoldTenantsAsync, which strips the tenants' persona grants so the test grants exactly the personas it needs to the
// fixed users it is handed (SeedUserAsync). The hold purges the workflows, runs and approval tasks on release and the
// lock's reset restores projects, memberships and persona grants, so nothing is left behind. Workflow, version and run
// ids stay freshly generated per run; names carry a per-run GUID.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.Runtime.CompilerServices;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

/// <summary>Shared connection string, seeding helpers, and context builders for real-database integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1/2 chunk's own tests already run against.</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>The pre-existing dev user seeded by build-data-model-migrations' --seed fixtures - reused as WorkflowDefinitions.CreatedBy/WorkflowVersions.AuthorId.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// Builds an <see cref="ApprovalsHitlDbContext"/> whose ambient tenant is fixed to
    /// <paramref name="tenantId"/> - simulating the request-scoped Api path where
    /// TenantResolutionMiddleware has already populated the ambient tenant.
    /// </summary>
    /// <param name="tenantId">The tenant this context should act as.</param>
    public static ApprovalsHitlDbContext BuildTenantScopedContext(Guid tenantId)
    {
        var options = new DbContextOptionsBuilder<ApprovalsHitlDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        return new ApprovalsHitlDbContext(options, new FixedTenantContextAccessor(new TenantId(tenantId)));
    }

    /// <summary>
    /// Builds an <see cref="ApprovalsHitlDbContext"/> with NO ambient tenant resolved at all -
    /// simulating the real Worker host's SLA-sweep path exactly (see
    /// ApprovalsHitlDbContext.cs's and EfApprovalTaskStore.cs's headers): reading
    /// <c>.RunHistory</c> without <c>IgnoreQueryFilters()</c> from a context built this way would
    /// throw <see cref="TenantContextNotSetException"/>, which is precisely what proves the
    /// production sweep code path's marker-commented override is load-bearing, not incidental.
    /// </summary>
    public static ApprovalsHitlDbContext BuildTenantFreeContext()
    {
        var options = new DbContextOptionsBuilder<ApprovalsHitlDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        return new ApprovalsHitlDbContext(options, new NeverResolvedTenantContextAccessor());
    }

    /// <summary>Takes the exclusive hold on the Test Settings tenant (and Test Isolation when <paramref name="withOther"/> is true) for a fixture or test class.</summary>
    /// <param name="withOther">True when the test needs a second tenant (Test Isolation).</param>
    /// <returns>The hold; dispose it in DisposeAsync of the fixture or class.</returns>
    /// <remarks>Steps: 1. Take the locks (Settings first). 2. Strip the persona grants and purge leftovers. 3. On dispose, purge the tenants' workflow, run and approval rows and release.</remarks>
    public static async Task<IAsyncDisposable> HoldTenantsAsync(bool withOther = false) => await TestTenantHold.AcquireAsync(withOther);

    /// <summary>Returns the held Test Settings tenant (nothing is inserted).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <param name="name">Unused; the fixed tenant has its own name.</param>
    /// <returns>The Test Settings tenant id.</returns>
    public static Task<Guid> SeedTenantAsync(SqlConnection connection, string name) => Task.FromResult(FixedTestData.TestSettings);

    /// <summary>Returns the held Test Isolation tenant, the "other tenant" (nothing is inserted).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <returns>The Test Isolation tenant id.</returns>
    public static Task<Guid> SeedOtherTenantAsync(SqlConnection connection) => Task.FromResult(FixedTestData.TestIsolation);

    /// <summary>Returns the next unused fixed user of a held tenant, a plain member with no persona (nothing is inserted).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <param name="tenantId">The held tenant.</param>
    /// <param name="displayName">Unused; the fixed user has its own name.</param>
    /// <returns>The fixed user id.</returns>
    public static Task<Guid> SeedUserAsync(SqlConnection connection, Guid tenantId, string displayName) =>
        Task.FromResult(TestTenantHold.For(tenantId).NextUser(tenantId));

    /// <summary>Grants <paramref name="userId"/> the named persona (e.g. "Approver"/"Admin", from the real seeded <c>tenancy.Roles</c>) within a held tenant; the lock's reset removes it at release.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The held tenant the grant applies within.</param>
    /// <param name="userId">The fixed user receiving the persona (from <see cref="SeedUserAsync"/>).</param>
    /// <param name="roleName">The persona name (<c>tenancy.Roles.Name</c>) or the name of a custom role the test made.</param>
    public static Task GrantRoleAsync(SqlConnection connection, Guid tenantId, Guid userId, string roleName) =>
        TestTenantHold.GrantAsync(connection, tenantId, userId, roleName);

    /// <summary>Inserts a real <c>registry.WorkflowDefinitions</c> row (Status "Draft") plus its one <c>registry.WorkflowVersions</c> row, authored by the pre-existing dev user.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The owning tenant, from <see cref="SeedTenantAsync"/>.</param>
    /// <param name="workflowName">A unique, human-readable workflow name (must satisfy the table's per-tenant UNIQUE constraint).</param>
    /// <returns>The newly generated WorkflowVersionId.</returns>
    public static async Task<Guid> SeedWorkflowVersionAsync(SqlConnection connection, Guid tenantId, string workflowName)
    {
        var workflowId = Guid.NewGuid();
        var workflowVersionId = Guid.NewGuid();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by AgentPlatform.ApprovalsHitl.Tests', @DevUserId, SYSUTCDATETIME());

            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@WorkflowVersionId, @WorkflowId, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @DevUserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", workflowName);
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        await command.ExecuteNonQueryAsync();

        return workflowVersionId;
    }

    /// <summary>Inserts a real <c>execution.RunHistory</c> row, "Running" status - the row this component's <c>RunHistoryRecord</c> actually reads through.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="workflowVersionId">The workflow version this run is executing, from <see cref="SeedWorkflowVersionAsync"/>.</param>
    /// <returns>The newly generated RunId.</returns>
    public static async Task<Guid> SeedRunHistoryAsync(SqlConnection connection, Guid tenantId, Guid workflowVersionId)
    {
        var runId = Guid.NewGuid();
        var dtfInstanceId = $"approvalshitl-it-{runId:N}";

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@RunId, @TenantId, @WorkflowVersionId, NULL, 'Running', @DtfInstanceId, SYSUTCDATETIME(), NULL);";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@DtfInstanceId", dtfInstanceId);
        await command.ExecuteNonQueryAsync();

        return runId;
    }

    /// <summary>Minimal <see cref="ITenantContextAccessor"/> double returning a fixed tenant, matching build-workflow-registry's identical <c>TestSupport.FixedTenantContextAccessor</c> precedent.</summary>
    private sealed class FixedTenantContextAccessor : ITenantContextAccessor
    {
        /// <summary>Creates the double, fixing <see cref="Current"/> to <paramref name="tenantId"/> for its lifetime.</summary>
        public FixedTenantContextAccessor(TenantId tenantId) => Current = tenantId;

        /// <inheritdoc />
        public TenantId Current { get; }
    }

    /// <summary>An <see cref="ITenantContextAccessor"/> double that never resolves a tenant - simulating the real Worker host's ambient-tenant-free state exactly.</summary>
    private sealed class NeverResolvedTenantContextAccessor : ITenantContextAccessor
    {
        /// <inheritdoc />
        public TenantId Current => throw new TenantContextNotSetException();
    }
}
