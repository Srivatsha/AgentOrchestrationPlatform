// File: EfPlatformMetricsService.cs
// The concrete IPlatformMetricsService (Tier 4.5, build-platform-dashboard). Raw parameterized
// ADO.NET, not EF Core LINQ: this is a read-only aggregator reading across five tables spanning
// four different schemas/components (execution, hitl, queues, observability, security), none of
// which this Gateway has (or should have) an EF model for individually - a hand-written set of
// scalar/aggregate queries against the shared connection string is the honest shape for "reads
// across schemas this component does not own," rather than standing up five throwaway DbContexts.
// Every query is parameterized (OWASP A03) and explicitly scoped to the caller's tenantId.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using System.Data;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>ADO.NET-backed <see cref="IPlatformMetricsService"/>. See this file's header for why
/// raw SQL, not EF Core, is the right shape here.</summary>
public sealed class EfPlatformMetricsService : IPlatformMetricsService
{
    private readonly string _connectionString;

    /// <summary>Creates the service.</summary>
    /// <param name="connectionString">The same connection string this Gateway's own DbContext uses - every table read here lives in the same AgentPlatformDev database.</param>
    public EfPlatformMetricsService(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<DashboardSummary> GetDashboardSummaryAsync(Guid tenantId, DateTimeOffset windowStart)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        var runs = await GetRunSummaryAsync(connection, tenantId, windowStart).ConfigureAwait(false);
        var approvals = await GetApprovalSlaSummaryAsync(connection, tenantId).ConfigureAwait(false);
        var queues = await GetQueueThroughputSummaryAsync(connection, tenantId, windowStart).ConfigureAwait(false);
        var cost = await GetCostSummaryAsync(connection, tenantId, windowStart).ConfigureAwait(false);
        var agentActivity = await GetAgentActivitySummaryAsync(connection, tenantId, windowStart).ConfigureAwait(false);

        return new DashboardSummary(runs, approvals, queues, cost, agentActivity);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Count registry.WorkflowDefinitions under this project - a narrow, read-only cross-schema
    ///    query over the same physical database, the same established pattern
    ///    EfPromotedWorkflowVersionResolver.cs/EfWorkflowRunRepository.cs already use for reading
    ///    registry.* tables from this component.
    /// 2. Count all-time run-status rows via the same execution.RunHistory -> registry.WorkflowVersions
    ///    -> registry.WorkflowDefinitions join EfWorkflowRunRepository.ListAsync's own project filter
    ///    uses, grouped by Status instead of listing rows.
    /// 3. Count assets.Assets under this project.
    /// 4. Count queues.QueueItems under this project's own queues.
    /// Every query is additionally scoped by tenantId, never by projectId alone - a projectId that
    /// resolves to another tenant's project returns all-zero counts, the same safe "nothing visible"
    /// outcome as any other cross-tenant miss in this codebase.
    /// </remarks>
    public async Task<ProjectMetricsSummary> GetProjectMetricsAsync(Guid tenantId, Guid projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        var workflowCount = await GetWorkflowCountAsync(connection, tenantId, projectId).ConfigureAwait(false);
        var runs = await GetProjectRunSummaryAsync(connection, tenantId, projectId).ConfigureAwait(false);
        var assetCount = await GetAssetCountAsync(connection, tenantId, projectId).ConfigureAwait(false);
        var queueItems = await GetProjectQueueThroughputSummaryAsync(connection, tenantId, projectId).ConfigureAwait(false);

        return new ProjectMetricsSummary(workflowCount, runs, assetCount, queueItems);
    }

    /// <summary>Counts a project's live workflows. Deleted ones are excluded because nobody can see or open them.</summary>
    private static async Task<int> GetWorkflowCountAsync(SqlConnection connection, Guid tenantId, Guid projectId)
    {
        const string sql = "SELECT COUNT(*) FROM registry.WorkflowDefinitions WHERE TenantId = @TenantId AND ProjectId = @ProjectId AND DeletedAt IS NULL;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        return (int)await command.ExecuteScalarAsync().ConfigureAwait(false);
    }

    /// <summary>Summarizes runs of a project's workflows, including deleted ones, because those runs really happened.</summary>
    private static async Task<RunSummary> GetProjectRunSummaryAsync(SqlConnection connection, Guid tenantId, Guid projectId)
    {
        const string sql = @"
            SELECT rh.Status, COUNT(*) AS Cnt
            FROM execution.RunHistory rh
            JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = rh.WorkflowVersionId
            JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId
            WHERE rh.TenantId = @TenantId AND wd.ProjectId = @ProjectId
            GROUP BY rh.Status;";

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        int Count(string status) => counts.GetValueOrDefault(status);
        var running = Count("Running") + Count("Dispatched") + Count("Retrying");
        var completed = Count("Completed");
        var failed = Count("Failed");
        double? successRate = (completed + failed) > 0 ? 100.0 * completed / (completed + failed) : null;

        return new RunSummary(Count("Queued"), running, Count("Paused"), completed, failed, Count("Cancelled"), successRate);
    }

    /// <summary>Counts a project's assets.</summary>
    private static async Task<int> GetAssetCountAsync(SqlConnection connection, Guid tenantId, Guid projectId)
    {
        const string sql = "SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @TenantId AND ProjectId = @ProjectId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        return (int)await command.ExecuteScalarAsync().ConfigureAwait(false);
    }

    /// <summary>Summarizes queue item outcomes for a project's queues.</summary>
    private static async Task<QueueThroughputSummary> GetProjectQueueThroughputSummaryAsync(SqlConnection connection, Guid tenantId, Guid projectId)
    {
        const string sql = @"
            SELECT i.StatusId, COUNT(*) AS Cnt
            FROM queues.QueueItems i
            JOIN queues.WorkQueues q ON q.QueueId = i.QueueId
            WHERE q.TenantId = @TenantId AND q.ProjectId = @ProjectId
            GROUP BY i.StatusId;";

        var counts = new Dictionary<byte, int>();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            counts[reader.GetByte(0)] = reader.GetInt32(1);
        }

        int Count(byte statusId) => counts.GetValueOrDefault(statusId);
        // 1=New, 2=InProgress, 3=Successful, 4=Failed - ref.QueueItemStatusCodes, same as GetQueueThroughputSummaryAsync above.
        return new QueueThroughputSummary(Count(1), Count(2), Count(3), Count(4));
    }

    /// <summary>Summarizes the tenant's runs for the dashboard.</summary>
    private static async Task<RunSummary> GetRunSummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart)
    {
        const string sql = @"
            SELECT Status, COUNT(*) AS Cnt
            FROM execution.RunHistory
            WHERE TenantId = @TenantId AND StartedAt >= @WindowStart
            GROUP BY Status;";

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WindowStart", windowStart.UtcDateTime);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        int Count(string status) => counts.GetValueOrDefault(status);
        var running = Count("Running") + Count("Dispatched") + Count("Retrying");
        var completed = Count("Completed");
        var failed = Count("Failed");
        double? successRate = (completed + failed) > 0 ? 100.0 * completed / (completed + failed) : null;

        return new RunSummary(Count("Queued"), running, Count("Paused"), completed, failed, Count("Cancelled"), successRate);
    }

    /// <summary>Summarizes pending approvals and how many are past their SLA.</summary>
    private static async Task<ApprovalSlaSummary> GetApprovalSlaSummaryAsync(SqlConnection connection, Guid tenantId)
    {
        const string sql = @"
            SELECT
                SUM(CASE WHEN t.Status = 'Pending' THEN 1 ELSE 0 END) AS PendingCount,
                SUM(CASE WHEN t.Status = 'Pending' AND t.SlaDeadline < SYSUTCDATETIME() THEN 1 ELSE 0 END) AS BreachedCount,
                (SELECT AVG(CAST(DATEDIFF(MINUTE, t2.CreatedAt, t2.ResolvedAt) AS FLOAT))
                 FROM hitl.ApprovalTasks t2
                 JOIN execution.RunHistory r2 ON r2.RunId = t2.RunId
                 WHERE r2.TenantId = @TenantId AND t2.ResolvedAt IS NOT NULL) AS MedianResolutionMinutes
            FROM hitl.ApprovalTasks t
            JOIN execution.RunHistory r ON r.RunId = t.RunId
            WHERE r.TenantId = @TenantId;";

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
        {
            return new ApprovalSlaSummary(0, 0, null);
        }

        var pending = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
        var breached = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
        double? median = reader.IsDBNull(2) ? null : reader.GetDouble(2);
        return new ApprovalSlaSummary(pending, breached, median);
    }

    /// <summary>Summarizes queue item outcomes across the tenant.</summary>
    private static async Task<QueueThroughputSummary> GetQueueThroughputSummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart)
    {
        const string sql = @"
            SELECT i.StatusId, COUNT(*) AS Cnt
            FROM queues.QueueItems i
            JOIN queues.WorkQueues q ON q.QueueId = i.QueueId
            WHERE q.TenantId = @TenantId AND i.CreatedAt >= @WindowStart
            GROUP BY i.StatusId;";

        var counts = new Dictionary<byte, int>();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WindowStart", windowStart.UtcDateTime);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            counts[reader.GetByte(0)] = reader.GetInt32(1);
        }

        int Count(byte statusId) => counts.GetValueOrDefault(statusId);
        // 1=New, 2=InProgress, 3=Successful, 4=Failed - ref.QueueItemStatusCodes (data-model-specification.md §4.1).
        return new QueueThroughputSummary(Count(1), Count(2), Count(3), Count(4));
    }

    /// <summary>Summarizes LLM spend from the cost ledger.</summary>
    private static async Task<CostSummary> GetCostSummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart)
    {
        const string sql = @"
            SELECT
                ISNULL(SUM(CostUsd), 0) AS TotalCostUsd,
                ISNULL(SUM(PromptTokens), 0) AS TotalPromptTokens,
                ISNULL(SUM(CompletionTokens), 0) AS TotalCompletionTokens,
                COUNT(*) AS CallCount
            FROM observability.CostLedger
            WHERE TenantId = @TenantId AND RecordedAt >= @WindowStart;";

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WindowStart", windowStart.UtcDateTime);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await reader.ReadAsync().ConfigureAwait(false);

        return new CostSummary(
            reader.GetDecimal(0),
            Convert.ToInt64(reader.GetValue(1)),
            Convert.ToInt64(reader.GetValue(2)),
            reader.GetInt32(3));
    }

    /// <summary>Counts the tenant's recorded agent sessions in the window, and how many are still active.</summary>
    private static async Task<AgentActivitySummary> GetAgentActivitySummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart)
    {
        const string sql = @"
            SELECT
                SUM(CASE WHEN s.EndedAt IS NULL THEN 1 ELSE 0 END) AS ActiveCount,
                COUNT(*) AS TotalCount
            FROM security.SessionRecordingIndex s
            JOIN execution.RunHistory r ON r.RunId = s.RunId
            WHERE r.TenantId = @TenantId AND s.StartedAt >= @WindowStart;";

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WindowStart", windowStart.UtcDateTime);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await reader.ReadAsync().ConfigureAwait(false);

        var active = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
        var total = reader.GetInt32(1);
        return new AgentActivitySummary(active, total);
    }
}
