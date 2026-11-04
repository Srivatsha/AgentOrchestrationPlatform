// File: SqlTestSupport.cs
// Shared connection string, real-schema seeding helpers, and a graph-document JSON builder for
// every Infrastructure/ReplayTests test in this project - the same "seed the real
// tenancy/registry/execution rows a real component's own tests already establish" pattern
// AgentPlatform.ApprovalsHitl.Tests/Integration/TestSupport.cs and
// AgentPlatform.AgentRuntime.Tests/Fixtures/RealRunFixture.cs already use, ported here (never
// referenced across test-project boundaries - each chunk's test project owns its own copy of this
// small helper, exactly like every sibling Tier 2 chunk's own test project already does).

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Text;
using System.Text.Json;

using Microsoft.Data.SqlClient;

/// <summary>Real-database seeding helpers shared by this project's Infrastructure and ReplayTests suites.</summary>
public static class SqlTestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1/2 chunk's own tests already run against.</summary>
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>The pre-existing dev user seeded by build-data-model-migrations' --seed fixtures - reused as WorkflowDefinitions.CreatedBy/WorkflowVersions.AuthorId.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// A private Durable Task schema name derived from a test run's task hub name. The SQL
    /// provider does not partition the queue by task hub name, so every test using the shared
    /// <c>dt</c> schema competed with any other worker on the database (including the dev stack's
    /// Agent Runner) - consuming each other's instances. Deriving the schema from the hub name
    /// keeps the worker process, its DTF clients and the approvals host of ONE test on the same
    /// private queue, and every other worker off it.
    /// </summary>
    /// <param name="taskHubName">The test's dedicated task hub name.</param>
    public static string DtfSchemaFor(string taskHubName)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(taskHubName));
        return "dtt" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    /// <summary>Best-effort drop of a private schema created by <see cref="DtfSchemaFor"/>; refuses the shared <c>dt</c> schema.</summary>
    /// <param name="schema">A schema name returned by <see cref="DtfSchemaFor"/>.</param>
    public static async Task DropDtfSchemaAsync(string schema)
    {
        if (!schema.StartsWith("dtt", StringComparison.Ordinal))
        {
            throw new ArgumentException("Refusing to drop a schema that is not a private test schema.", nameof(schema));
        }

        try
        {
            var service = new DurableTask.SqlServer.SqlOrchestrationService(
                new DurableTask.SqlServer.SqlOrchestrationServiceSettings(ConnectionString, schema, schema));
            await service.DeleteAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cleanup only: a leftover inert private schema harms nothing.
        }
    }

    /// <summary>Opens a fresh, already-open connection to the shared real database.</summary>
    public static async Task<SqlConnection> OpenConnectionAsync()
    {
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        return connection;
    }

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Tenants</c> row.</summary>
    public static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name)
    {
        var tenantId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@TenantId, @Name, 'us-dev', SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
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
        command.Parameters.AddWithValue("@Email", $"agentrunner-it-{suffix}@example.com");
        command.Parameters.AddWithValue("@Subject", $"agentrunner-it-subject-{suffix}");
        command.Parameters.AddWithValue("@DisplayName", displayName);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return userId;
    }

    /// <summary>Grants <paramref name="userId"/> the named role (e.g. "Admin", from the real seeded <c>tenancy.Roles</c>) within <paramref name="tenantId"/> - used to satisfy the real ApprovalAuthorizationService's override-role check.</summary>
    public static async Task GrantRoleAsync(SqlConnection connection, Guid tenantId, Guid userId, string roleName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
            SELECT @TenantId, @UserId, RoleId FROM tenancy.Roles WHERE Name = @RoleName;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@RoleName", roleName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Inserts a real <c>registry.WorkflowDefinitions</c> row plus its one <c>registry.WorkflowVersions</c>
    /// row, whose <c>GraphDocument</c> is the given, already-serialized graph JSON (see
    /// <see cref="BuildGraphDocumentJson"/>).
    /// </summary>
    /// <returns>The newly generated WorkflowVersionId - what a real Gateway dispatch's <c>WorkflowVersionId</c> points at.</returns>
    public static async Task<Guid> SeedWorkflowVersionAsync(SqlConnection connection, Guid tenantId, string workflowName, string graphDocumentJson)
    {
        var workflowId = Guid.NewGuid();
        var workflowVersionId = Guid.NewGuid();
        var contentHash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(graphDocumentJson));

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by AgentPlatform.AgentRunner.Tests', @DevUserId, SYSUTCDATETIME());

            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@WorkflowVersionId, @WorkflowId, 1, @GraphDocument, @ContentHash, 'Draft', @DevUserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", workflowName);
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@GraphDocument", graphDocumentJson);
        command.Parameters.AddWithValue("@ContentHash", contentHash);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);

        return workflowVersionId;
    }

    /// <summary>
    /// Inserts a real <c>execution.RunHistory</c> row for a specific, caller-chosen RunId (the
    /// DTF orchestration instance id every replay test dispatches under) - the row
    /// <c>hitl.ApprovalTasks</c>' own FK, and <c>ApprovalTaskService.GetOwningTenantIdAsync</c>'s
    /// own join, both require to exist before a Human Approval node's real CreateAsync call can
    /// succeed.
    /// </summary>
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
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Inserts a real <c>tenancy.TenantQuotas</c> row - the real Credential Broker's
    /// <c>PolicyEvaluatorService</c> fails every checkout CLOSED (Deny, never "no limit") when no
    /// quota row exists at all for the requesting tenant, so this must be seeded before any real
    /// credential checkout this chunk's own tests perform can succeed.
    /// </summary>
    public static async Task SeedTenantQuotaAsync(SqlConnection connection, Guid tenantId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour)
            VALUES (@TenantId, 50, 5000000, 500);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Inserts a real <c>registry.CredentialScopeDeclarations</c> row - the real Credential
    /// Broker's <c>EfCredentialScopeAuthorizationReader.IsScopeAuthorizedAsync</c> check this
    /// chunk's own real <c>HttpApiSessionProvider.OpenAsync</c> call is authorized under requires
    /// this exact (WorkflowVersionId, TargetType, ScopeName) row to exist before it will ever
    /// issue a lease - never bypassable, per that already-Approved chunk's own policy.
    /// </summary>
    public static async Task SeedCredentialScopeDeclarationAsync(SqlConnection connection, Guid workflowVersionId, string targetType, string scopeName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName)
            VALUES (@WorkflowVersionId, @TargetType, @ScopeName);";
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@TargetType", targetType);
        command.Parameters.AddWithValue("@ScopeName", scopeName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Serializes a graph document into the exact JSON shape
    /// <c>AgentPlatform.WorkflowRegistry.Application.Mapping.GraphDocumentJsonMapper.FromJson</c> -
    /// and therefore this chunk's own real <c>RegistryWorkflowGraphSource</c> - expects to read
    /// back out of <c>registry.WorkflowVersions.GraphDocument</c>.
    /// </summary>
    public static string BuildGraphDocumentJson(string startNodeId, IReadOnlyList<GraphNodeSeed> nodes, IReadOnlyList<GraphEdgeSeed> edges)
    {
        var dto = new
        {
            StartNodeId = startNodeId,
            Nodes = nodes.Select(n => new { n.NodeId, n.NodeType, DisplayName = (string?)null, n.Properties }),
            Edges = edges.Select(e => new { e.EdgeId, e.FromNodeId, e.ToNodeId, ConditionType = e.ConditionType })
        };

        return JsonSerializer.Serialize(dto);
    }

    /// <summary>One node in a graph document being built for seeding, in the Registry's own wire shape.</summary>
    public sealed record GraphNodeSeed(string NodeId, string NodeType, Dictionary<string, string> Properties);

    /// <summary>One edge in a graph document being built for seeding, in the Registry's own wire shape ("Always"/"OnSuccess"/"OnFailure").</summary>
    public sealed record GraphEdgeSeed(string EdgeId, string FromNodeId, string ToNodeId, string ConditionType);
}
