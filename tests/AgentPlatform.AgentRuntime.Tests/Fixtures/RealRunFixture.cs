// File: RealRunFixture.cs
// Test-only helper that inserts a REAL, FK-valid execution.RunHistory row (plus the
// registry.WorkflowDefinitions/WorkflowVersions/CredentialScopeDeclarations chain it requires)
// directly via ADO.NET against the real .\SRI/AgentPlatformDev database - the same pattern
// build-credential-broker's and build-workflow-registry's own integration tests already
// established (inserting real fixture rows directly rather than going through another
// component's own write path, since this chunk does not own any of those tables). This is what
// lets this chunk's tests exercise the REAL Credential Broker's policy evaluation (run must be
// Running, scope must be declared, tenant quota must have headroom) rather than a fake
// short-circuit. Reuses the platform's existing dev-seed tenant/user
// (11111111-1111-1111-1111-111111111111 / 22222222-2222-2222-2222-222222222222, confirmed live
// via a direct sqlcmd query against tenancy.Tenants/Users before writing this fixture) rather
// than inserting new ones, avoiding the tenancy.Tenants.Name uniqueness constraint entirely.

namespace AgentPlatform.AgentRuntime.Tests.Fixtures;

using Microsoft.Data.SqlClient;

/// <summary>Inserts and tears down one real, FK-valid <c>execution.RunHistory</c> fixture row per test.</summary>
public sealed class RealRunFixture : IAsyncDisposable
{
    /// <summary>The real dev-seed tenant every Tier 1/2 chunk's own integration tests already reuse.</summary>
    public static readonly Guid DevTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>The real dev-seed user every Tier 1/2 chunk's own integration tests already reuse.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// The real connection string to the shared local development database. Connect Timeout is
    /// raised well above the 15s default because this instance is shared, concurrently, by
    /// every other Tier 2 chunk's own integration test run during this build wave.
    /// </summary>
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=60;";

    private readonly Guid _workflowId = Guid.NewGuid();
    private readonly Guid _workflowVersionId = Guid.NewGuid();

    /// <summary>The real, FK-valid RunId this fixture created.</summary>
    public Guid RunId { get; private set; }

    /// <summary>
    /// Inserts a WorkflowDefinition, a WorkflowVersion, a CredentialScopeDeclaration authorizing
    /// (targetType, scopeName), and a RunHistory row with the given status.
    /// </summary>
    /// <param name="targetType">The target type to authorize the workflow version for (e.g. "server-tcp").</param>
    /// <param name="scopeName">The scope name to authorize.</param>
    /// <param name="runStatus">The RunHistory.Status to insert (e.g. "Running", "Completed") - drives IPolicyEvaluator's run-active check.</param>
    /// <returns>The newly created, real RunId.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Insert a uniquely-named WorkflowDefinition under the shared dev tenant/user.
    /// 2. Insert a WorkflowVersion under it (Status = 'Draft' is fine - RunHistory's own FK only
    ///    requires the row to exist, not be promoted).
    /// 3. Insert a CredentialScopeDeclaration row so the real Credential Broker's
    ///    IPolicyEvaluator finds this scope authorized for this workflow version.
    /// 4. Insert the RunHistory row itself with a unique DtfInstanceId and the requested status.
    /// </remarks>
    public async Task<Guid> CreateRunAsync(string targetType, string scopeName, string runStatus = "Running")
    {
        RunId = Guid.NewGuid();

        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        await ExecuteAsync(connection,
            "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@WorkflowId, @TenantId, @Name, @CreatedBy);",
            ("@WorkflowId", _workflowId), ("@TenantId", DevTenantId), ("@Name", $"AgentRuntimeTest {Guid.NewGuid():N}"), ("@CreatedBy", DevUserId));

        await ExecuteAsync(connection,
            "INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@WorkflowVersionId, @WorkflowId, 1, '{}', 0x00, 'Draft', @AuthorId);",
            ("@WorkflowVersionId", _workflowVersionId), ("@WorkflowId", _workflowId), ("@AuthorId", DevUserId));

        await ExecuteAsync(connection,
            "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) VALUES (@WorkflowVersionId, @TargetType, @ScopeName);",
            ("@WorkflowVersionId", _workflowVersionId), ("@TargetType", targetType), ("@ScopeName", scopeName));

        await ExecuteAsync(connection,
            "INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@RunId, @TenantId, @WorkflowVersionId, @Status, @DtfInstanceId, SYSUTCDATETIME());",
            ("@RunId", RunId), ("@TenantId", DevTenantId), ("@WorkflowVersionId", _workflowVersionId), ("@Status", runStatus), ("@DtfInstanceId", $"agent-runtime-test-{Guid.NewGuid():N}"));

        return RunId;
    }

    /// <summary>Runs one parameterized, non-query statement against the given open connection.</summary>
    /// <param name="connection">An already-open connection.</param>
    /// <param name="sql">The parameterized SQL text.</param>
    /// <param name="parameters">Name/value pairs bound as SQL parameters - never string-concatenated into <paramref name="sql"/>.</param>
    private static async Task ExecuteAsync(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 }; // generous timeout: this shared dev SQL Server instance is under heavy concurrent load from sibling Tier 2 chunks' own integration test runs during this build wave.
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Deliberately a no-op - see this file's header. security.CredentialAuditLog (a real,
    /// enforced NOT NULL FOREIGN KEY REFERENCES execution.RunHistory) means RunHistory can never
    /// be deleted once the real Credential Broker has audited a request against it (confirmed by
    /// a real DELETE-conflict SqlException the first time this fixture tried to clean up after
    /// itself) - and that FK is exactly the point: an audit trail must outlive the run it
    /// describes. build-credential-broker's own integration test fixture
    /// (CredentialBrokerIntegrationFixture.DisposeAsync) already established this same
    /// no-cleanup precedent for the identical reason. Fixture rows are uniquely named
    /// ("AgentRuntimeTest {guid}") and harmless to leave in the shared dev database.
    /// </summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
