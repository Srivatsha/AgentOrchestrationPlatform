// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database AgentPlatformDev (the same database every
// other Tier 1/2 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated
// throwaway schema - this component maps onto tables build-data-model-migrations already created
// for real via DbUp, and this chunk's own dispatch brief requires proving the tenant-filter-
// through-parent pattern and the concurrency race against the real schema, not a substitute.
//
// Every tenant/workflow/version/run/user id this suite seeds uses a freshly generated Guid per
// test run (never a fixed constant, except the pre-existing Dev Tenant/User for authorship),
// matching build-credential-broker's own CredentialBrokerIntegrationFixture precedent - seeded
// rows are intentionally never cleaned up, accumulating as small, harmless, clearly-named rows in
// the shared dev database exactly like every other Tier 2 chunk's own real-schema test fixtures.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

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
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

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
    /// <c>.RunHistory</c> without <c>.IgnoreQueryFilters()</c> from a context built this way would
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
        command.Parameters.AddWithValue("@Email", $"approvalshitl-it-{suffix}@example.com");
        command.Parameters.AddWithValue("@Subject", $"approvalshitl-it-subject-{suffix}");
        command.Parameters.AddWithValue("@DisplayName", displayName);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync();
        return userId;
    }

    /// <summary>Grants <paramref name="userId"/> the named role (e.g. "Approver"/"Admin", from the real seeded <c>tenancy.Roles</c>) within <paramref name="tenantId"/>.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The tenant the grant applies within.</param>
    /// <param name="userId">The user receiving the role - must already be a member of <paramref name="tenantId"/> via <see cref="SeedUserAsync"/>.</param>
    /// <param name="roleName">The real, pre-seeded <c>tenancy.Roles.Name</c> value.</param>
    public static async Task GrantRoleAsync(SqlConnection connection, Guid tenantId, Guid userId, string roleName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
            SELECT @TenantId, @UserId, RoleId FROM tenancy.Roles WHERE Name = @RoleName;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@RoleName", roleName);
        await command.ExecuteNonQueryAsync();
    }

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
