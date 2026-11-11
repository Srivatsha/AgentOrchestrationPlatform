// File: CostLedgerIntegrationFixture.cs
// Seeds, exactly once per test run, the real tenant/workflow-version/run-history rows every real-DB
// test in this folder shares - the same shared-xUnit-fixture pattern
// CredentialBrokerIntegrationFixture already established in this solution (see that file's own
// header for why: xUnit creates one test-class instance per [Fact], so per-test seeding under
// full-suite parallelism previously produced real SqlException contention in that chunk's own
// history). Every id here is freshly generated per test run (never a fixed constant) for the same
// reason that fixture documented: observability.CostLedger rows this test writes accumulate
// permanently in the shared dev database (RunId is a real FK to execution.RunHistory, and this
// suite never deletes what it seeds), so a fixed id would let repeated suite runs interfere with
// each other's token-sum assertions.

namespace AgentPlatform.LlmGateway.Tests.Integration;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>
/// Seeds the real tenant/workflow-version/run-history stack every <c>EfTenantTokenBudgetGuard</c>
/// real-DB test in this project shares.
/// </summary>
public sealed class CostLedgerIntegrationFixture : IAsyncLifetime
{
    /// <summary>Connection string to the real, shared local SQL Server database - matching every other real-schema test in this solution (e.g. TenantQuotaServiceRealSchemaTests, CredentialBrokerRealDbIntegrationTests).</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>The pre-existing dev user seeded by build-data-model-migrations' own DevSeed fixture, reused as WorkflowDefinitions.CreatedBy / WorkflowVersions.AuthorId.</summary>
    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A tenant seeded with a deliberately tiny MaxTokensPerDay (10), so a single realistic call trips the daily-budget check.</summary>
    public Guid TinyDailyBudgetTenantId { get; private set; }

    /// <summary>A real, Running run against <see cref="TinyDailyBudgetTenantId"/>.</summary>
    public Guid TinyDailyBudgetRunId { get; private set; }

    /// <summary>A tenant with the normal (large) default daily budget, for run-level-budget and general write/read tests.</summary>
    public Guid NormalTenantId { get; private set; }

    /// <summary>A real, Running run against <see cref="NormalTenantId"/>.</summary>
    public Guid NormalRunId { get; private set; }

    /// <summary>A second, independent tenant with its own run, used only by the cross-tenant isolation test (as the "other" tenant whose usage must never leak).</summary>
    public Guid IsolationOtherTenantId { get; private set; }

    /// <summary>A real, Running run against <see cref="IsolationOtherTenantId"/>.</summary>
    public Guid IsolationOtherRunId { get; private set; }

    /// <summary>The isolation test's own tenant (paired with <see cref="IsolationOtherTenantId"/>), dedicated so its cumulative sum is never touched by any other test.</summary>
    public Guid IsolationSelfTenantId { get; private set; }

    /// <summary>A real, Running run against <see cref="IsolationSelfTenantId"/>.</summary>
    public Guid IsolationSelfRunId { get; private set; }

    /// <summary>A dedicated tenant/run pair used only by the "row is really written and readable" test, so its raw-SQL read-back never contends with any budget-evaluation test's own writes.</summary>
    public Guid WriteReadTenantId { get; private set; }

    /// <summary>A real, Running run against <see cref="WriteReadTenantId"/>.</summary>
    public Guid WriteReadRunId { get; private set; }

    /// <summary>Seeds five independent tenant/workflow-version/run triples, one per test scenario below, so no two tests' cumulative-sum assertions can ever interfere with each other.</summary>
    public async Task InitializeAsync()
    {
        var runSuffix = Guid.NewGuid().ToString("N")[..8];

        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();

        TinyDailyBudgetTenantId = await SeedTenantAsync(connection, $"LlmGateway IT TinyBudget {runSuffix}", maxTokensPerDay: 10);
        var tinyWorkflowVersionId = await SeedWorkflowVersionAsync(connection, TinyDailyBudgetTenantId, $"LlmGateway IT TinyBudget Workflow {runSuffix}");
        TinyDailyBudgetRunId = await SeedRunHistoryAsync(connection, TinyDailyBudgetTenantId, tinyWorkflowVersionId, $"llmgw-it-tiny-{runSuffix}");

        NormalTenantId = await SeedTenantAsync(connection, $"LlmGateway IT Normal {runSuffix}", maxTokensPerDay: 5_000_000);
        var normalWorkflowVersionId = await SeedWorkflowVersionAsync(connection, NormalTenantId, $"LlmGateway IT Normal Workflow {runSuffix}");
        NormalRunId = await SeedRunHistoryAsync(connection, NormalTenantId, normalWorkflowVersionId, $"llmgw-it-normal-{runSuffix}");

        // Both isolation tenants deliberately share the SAME small quota (100) - see the security
        // review comment on EfTenantTokenBudgetGuardRealDbTests' isolation test for why this matters:
        // with a shared quota, the isolation test's assertion is only true if the tenant predicate
        // genuinely excludes the "other" tenant's rows from "self"'s own sum. A prior version of
        // this fixture gave each isolation tenant its own enormous, unshared 5,000,000 quota, which
        // made the isolation test pass whether or not the tenant predicate was even present (an
        // arithmetically inert assertion - flagged and fixed per that review).
        IsolationOtherTenantId = await SeedTenantAsync(connection, $"LlmGateway IT IsolationOther {runSuffix}", maxTokensPerDay: 100);
        var isolationOtherWorkflowVersionId = await SeedWorkflowVersionAsync(connection, IsolationOtherTenantId, $"LlmGateway IT IsolationOther Workflow {runSuffix}");
        IsolationOtherRunId = await SeedRunHistoryAsync(connection, IsolationOtherTenantId, isolationOtherWorkflowVersionId, $"llmgw-it-isolation-other-{runSuffix}");

        IsolationSelfTenantId = await SeedTenantAsync(connection, $"LlmGateway IT IsolationSelf {runSuffix}", maxTokensPerDay: 100);
        var isolationSelfWorkflowVersionId = await SeedWorkflowVersionAsync(connection, IsolationSelfTenantId, $"LlmGateway IT IsolationSelf Workflow {runSuffix}");
        IsolationSelfRunId = await SeedRunHistoryAsync(connection, IsolationSelfTenantId, isolationSelfWorkflowVersionId, $"llmgw-it-isolation-self-{runSuffix}");

        WriteReadTenantId = await SeedTenantAsync(connection, $"LlmGateway IT WriteRead {runSuffix}", maxTokensPerDay: 5_000_000);
        var writeReadWorkflowVersionId = await SeedWorkflowVersionAsync(connection, WriteReadTenantId, $"LlmGateway IT WriteRead Workflow {runSuffix}");
        WriteReadRunId = await SeedRunHistoryAsync(connection, WriteReadTenantId, writeReadWorkflowVersionId, $"llmgw-it-writeread-{runSuffix}");

        NodeKeyTenantId = await SeedTenantAsync(connection, $"LlmGateway IT NodeKey {runSuffix}", maxTokensPerDay: 5_000_000);
        var nodeKeyWorkflowVersionId = await SeedWorkflowVersionAsync(connection, NodeKeyTenantId, $"LlmGateway IT NodeKey Workflow {runSuffix}");
        NodeKeyRunId = await SeedRunHistoryAsync(connection, NodeKeyTenantId, nodeKeyWorkflowVersionId, $"llmgw-it-nodekey-{runSuffix}");
    }

    /// <summary>Tenant for the node-key test.</summary>
    public Guid NodeKeyTenantId { get; private set; }

    /// <summary>Run for the node-key test.</summary>
    public Guid NodeKeyRunId { get; private set; }

    /// <summary>No cleanup - see this file's header for why the seeded rows are left in place permanently.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Inserts a real <c>tenancy.Tenants</c> row plus its matching <c>tenancy.TenantQuotas</c> row with the given daily token budget.</summary>
    private static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name, long maxTokensPerDay)
    {
        var tenantId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@TenantId, @Name, 'us-dev', SYSUTCDATETIME());
            INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@TenantId, 50, @MaxTokensPerDay, 500);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@MaxTokensPerDay", maxTokensPerDay);
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }

    /// <summary>Inserts a real <c>registry.WorkflowDefinitions</c> row (Status "Draft") plus its one <c>registry.WorkflowVersions</c> row.</summary>
    private static async Task<Guid> SeedWorkflowVersionAsync(SqlConnection connection, Guid tenantId, string workflowName)
    {
        var workflowId = Guid.NewGuid();
        var workflowVersionId = Guid.NewGuid();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by CostLedgerIntegrationFixture', @DevUserId, SYSUTCDATETIME());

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

    /// <summary>Inserts a real, "Running" <c>execution.RunHistory</c> row.</summary>
    private static async Task<Guid> SeedRunHistoryAsync(SqlConnection connection, Guid tenantId, Guid workflowVersionId, string dtfInstanceId)
    {
        var runId = Guid.NewGuid();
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
}
