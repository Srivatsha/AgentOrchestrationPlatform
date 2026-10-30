// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the real
// local SQL Server instance at .\SRI, database AgentPlatformDev (the same database every other
// Tier 1-4 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated throwaway
// schema - this component maps onto tables build-data-model-migrations' own DbUp runner creates for
// real (0017_Assets_SchemaAndTables.sql / 0017_Assets_SecurityGrants.sql), and this chunk's own
// Definition of Done requires proving the override lookup and the real Credential Broker checkout
// against the real schema, not a substitute.
//
// Every tenant/user/project/workflow id this suite seeds uses a freshly generated Guid per test run
// (never a fixed constant, except the pre-existing Dev User for authorship), matching
// build-projects-service's own Integration/TestSupport.cs precedent - seeded rows are intentionally
// never cleaned up, accumulating as small, harmless, clearly-named rows in the shared dev database
// exactly like every other chunk's own real-schema test fixtures.
//
// The Credential Broker seeding helpers (SeedTenantQuotaAsync/SeedWorkflowVersionAsync/
// SeedRunHistoryAsync/SeedCredentialScopeDeclarationAsync) are ported from
// AgentPlatform.AgentRunner.Tests/TestSupport/SqlTestSupport.cs (same real prerequisites a real
// Broker policy check requires), never referenced across test-project boundaries - each chunk's
// test project owns its own copy, exactly like every sibling Tier 2+ chunk's own test project
// already does.

namespace AgentPlatform.AssetsService.Tests.Integration;

using System.Text;
using System.Text.Json;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>Shared connection string, seeding helpers, and context builders for real-database integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1-4 chunk's own tests already run against.</summary>
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>The pre-existing dev user seeded by build-data-model-migrations' --seed fixtures - reused as WorkflowVersions.AuthorId/WorkflowDefinitions.CreatedBy.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// Builds an <see cref="AssetsDbContext"/> whose ambient tenant is fixed to
    /// <paramref name="tenantId"/> - simulating the request-scoped path where tenant resolution has
    /// already populated the ambient tenant.
    /// </summary>
    /// <param name="tenantId">The tenant this context should act as.</param>
    public static AssetsDbContext BuildTenantScopedContext(Guid tenantId)
    {
        var options = new DbContextOptionsBuilder<AssetsDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        return new AssetsDbContext(options, new FixedTenantContextAccessor(new TenantId(tenantId)));
    }

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Tenants</c> row.</summary>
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
        command.Parameters.AddWithValue("@Email", $"assetsservice-it-{suffix}@example.com");
        command.Parameters.AddWithValue("@Subject", $"assetsservice-it-subject-{suffix}");
        command.Parameters.AddWithValue("@DisplayName", displayName);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync();
        return userId;
    }

    /// <summary>Inserts a real <c>projects.Projects</c> row, Active, directly via SQL.</summary>
    public static async Task<Guid> SeedProjectAsync(SqlConnection connection, Guid tenantId, Guid createdBy, string name)
    {
        var projectId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
            VALUES (@ProjectId, @TenantId, @Name, 'Seeded by AgentPlatform.AssetsService.Tests', 1, @CreatedBy, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@CreatedBy", createdBy);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }

    /// <summary>Inserts a real <c>assets.Assets</c> Text-typed row directly via SQL - bypassing this
    /// component's own writer, so override-lookup tests never trust the same code path they are
    /// verifying.</summary>
    public static async Task SeedTextAssetAsync(SqlConnection connection, Guid tenantId, Guid? projectId, string name, string value)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, CreatedAt, UpdatedAt)
            VALUES (NEWID(), @TenantId, @ProjectId, @Name, 1, @Value, SYSUTCDATETIME(), SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@Value", value);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a real <c>assets.Assets</c> Credential-typed row (pointer only, never a secret) directly via SQL.</summary>
    public static async Task SeedCredentialAssetAsync(SqlConnection connection, Guid tenantId, Guid? projectId, string name, string targetType, string scopeName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CreatedAt, UpdatedAt)
            VALUES (NEWID(), @TenantId, @ProjectId, @Name, 5, @TargetType, @ScopeName, SYSUTCDATETIME(), SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@TargetType", targetType);
        command.Parameters.AddWithValue("@ScopeName", scopeName);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a real <c>tenancy.TenantQuotas</c> row - the real Credential Broker's
    /// PolicyEvaluatorService fails every checkout CLOSED (Deny) when no quota row exists at all for
    /// the requesting tenant.</summary>
    public static async Task SeedTenantQuotaAsync(SqlConnection connection, Guid tenantId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour)
            VALUES (@TenantId, 50, 5000000, 500);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a minimal real <c>registry.WorkflowDefinitions</c> row plus its one
    /// <c>registry.WorkflowVersions</c> row - the WorkflowVersionId a real Broker policy check
    /// evaluates a CredentialScopeDeclaration against.</summary>
    public static async Task<Guid> SeedWorkflowVersionAsync(SqlConnection connection, Guid tenantId, string workflowName)
    {
        var workflowId = Guid.NewGuid();
        var workflowVersionId = Guid.NewGuid();
        var graphDocumentJson = JsonSerializer.Serialize(new
        {
            StartNodeId = "Start",
            Nodes = new[] { new { NodeId = "Start", NodeType = "terminal.success", DisplayName = (string?)null, Properties = new Dictionary<string, string>() } },
            Edges = Array.Empty<object>(),
        });
        var contentHash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(graphDocumentJson));

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by AgentPlatform.AssetsService.Tests', @DevUserId, SYSUTCDATETIME());

            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@WorkflowVersionId, @WorkflowId, 1, @GraphDocument, @ContentHash, 'Draft', @DevUserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", workflowName);
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@GraphDocument", graphDocumentJson);
        command.Parameters.AddWithValue("@ContentHash", contentHash);
        await command.ExecuteNonQueryAsync();

        return workflowVersionId;
    }

    /// <summary>Inserts a real <c>execution.RunHistory</c> row for a specific, caller-chosen RunId - the row the real Broker's own IPolicyEvaluator reads to confirm "is this RunId actually Running."</summary>
    public static async Task SeedRunHistoryAsync(SqlConnection connection, Guid runId, Guid tenantId, Guid workflowVersionId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@RunId, @TenantId, @WorkflowVersionId, NULL, 'Running', @DtfInstanceId, SYSUTCDATETIME(), NULL);";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@DtfInstanceId", runId.ToString());
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a real <c>registry.CredentialScopeDeclarations</c> row - required before the real Broker's own policy evaluator will ever Allow a checkout for this (WorkflowVersionId, TargetType, ScopeName).</summary>
    public static async Task SeedCredentialScopeDeclarationAsync(SqlConnection connection, Guid workflowVersionId, string targetType, string scopeName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName)
            VALUES (@WorkflowVersionId, @TargetType, @ScopeName);";
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@TargetType", targetType);
        command.Parameters.AddWithValue("@ScopeName", scopeName);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Minimal <see cref="ITenantContextAccessor"/> double returning a fixed tenant.</summary>
    private sealed class FixedTenantContextAccessor : ITenantContextAccessor
    {
        public FixedTenantContextAccessor(TenantId tenantId) => Current = tenantId;

        public TenantId Current { get; }
    }
}
