// File: EfPlatformMetricsService.cs
// The concrete IPlatformMetricsService (component-technical-specification.md section 19, Tier 4.5,
// build-platform-dashboard, revised 2026-11-07). It issues READ-ONLY, tenant-scoped, parameterized
// ADO.NET SQL across execution, registry, hitl, queues, observability, security and assets.
//
// Why raw SQL and not EF Core or a per-component reader: this is the recorded DIP exception in
// section 19 ("DIP - Amended 2026-11-07, recorded exception"). No per-component read abstraction
// exists for cross-schema aggregates, so this implementation may read those schemas itself. The
// exception is guarded by tests (EfPlatformMetricsServiceTests: a no-writes source guard and a
// two-tenant test), not by this comment. A per-component aggregate reader could remove it later.
//
// Rules every query here follows:
//   - Read-only. No write statement of any kind appears in this file (a test enforces it).
//   - Parameterized (OWASP A03); nothing from a caller is concatenated into SQL. The only text
//     appended to a statement is a fixed join constant chosen by whether a project filter exists.
//   - Tenant-scoped (OWASP A01). Tables with no TenantId resolve it through their owning parent:
//     ApprovalTasks and SessionRecordingIndex via execution.RunHistory; QueueItems via queues.WorkQueues.
//   - "Current" vs "windowed": in-flight and backlog counts are current whatever the window; terminal
//     counts, medians, averages, cost and started-in-window sessions use the window (windowStart to now).

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using System.Data;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>ADO.NET-backed <see cref="IPlatformMetricsService"/>. Read-only; see this file's header for the section 19 DIP exception that allows direct cross-schema SQL.</summary>
public sealed class EfPlatformMetricsService : IPlatformMetricsService
{
    // ref.QueueItemStatusCodes ids (data-model-specification.md section 4.1).
    private const byte QueueNew = 1;
    private const byte QueueInProgress = 2;
    private const byte QueueSuccessful = 3;
    private const byte QueueFailed = 4;
    private const byte QueueAbandoned = 5;

    /// <summary>Fixed join that resolves a run's project; appended only when a project filter is supplied. Never built from input.</summary>
    private const string RunProjectJoin =
        " LEFT JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = rh.WorkflowVersionId" +
        " LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId";

    private const string ApprovalProjectJoin =
        " LEFT JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = r.WorkflowVersionId" +
        " LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId";

    /// <summary>
    /// Project membership (build-admin-users): builds the fixed predicate that keeps rows of the caller's projects, or of
    /// resources with no project. Null ids means unrestricted (a tenant Admin) and adds nothing. Only parameter names are
    /// appended to the statement; the ids themselves are bound as parameters.
    /// </summary>
    /// <param name="projectColumn">The project column to test, e.g. wd.ProjectId.</param>
    /// <param name="ids">The accessible project ids, or null for unrestricted.</param>
    /// <returns>An empty string, or " AND (col IS NULL OR col IN (@acc0, ...))".</returns>
    private static string ScopePredicate(string projectColumn, IReadOnlyCollection<Guid>? ids)
    {
        if (ids is null)
        {
            return string.Empty;
        }

        return ids.Count == 0
            ? " AND " + projectColumn + " IS NULL"
            : " AND (" + projectColumn + " IS NULL OR " + projectColumn + " IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON(@accJson)))";
    }

    /// <summary>Binds the accessible project ids as ONE JSON array parameter @accJson read by OPENJSON (a no-op for unrestricted); never one parameter per id, so the 2,100-parameter ceiling cannot be reached.</summary>
    /// <param name="command">The command carrying a <see cref="ScopePredicate"/>.</param>
    /// <param name="ids">The accessible project ids, or null.</param>
    private static void AddScopeParameters(SqlCommand command, IReadOnlyCollection<Guid>? ids)
    {
        if (ids is null)
        {
            return;
        }

        command.Parameters.Add("@accJson", SqlDbType.NVarChar, -1).Value = System.Text.Json.JsonSerializer.Serialize(ids);
    }

    private readonly string _connectionString;

    /// <summary>Creates the service.</summary>
    /// <param name="connectionString">The same connection string this Gateway's own DbContext uses; every table read here lives in the same database.</param>
    public EfPlatformMetricsService(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Open one connection for the whole summary.
    /// 2. Run each family's own private query in turn (runs, approvals, queues, cost, recorded
    ///    sessions). Only the run family receives projectId; the other four stay tenant-wide.
    /// 3. Combine the five results into one <see cref="DashboardSummary"/>.
    /// The caller (DashboardController) has already validated projectId through IProjectReader.
    /// </remarks>
    public async Task<DashboardSummary> GetDashboardSummaryAsync(Guid tenantId, Guid? projectId, DateTimeOffset windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        var runs = await GetRunSummaryAsync(connection, tenantId, projectId, windowStart, accessibleProjectIds).ConfigureAwait(false);
        var approvals = await GetApprovalSlaSummaryAsync(connection, tenantId, windowStart, accessibleProjectIds).ConfigureAwait(false);
        var queues = await GetQueueThroughputSummaryAsync(connection, tenantId, null, windowStart, accessibleProjectIds).ConfigureAwait(false);
        var cost = await GetCostSummaryAsync(connection, tenantId, windowStart, accessibleProjectIds).ConfigureAwait(false);
        var agentActivity = await GetRecordedSessionSummaryAsync(connection, tenantId, windowStart, accessibleProjectIds).ConfigureAwait(false);

        return new DashboardSummary(runs, approvals, queues, cost, agentActivity);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Count the project's live workflows (registry.WorkflowDefinitions, DeletedAt IS NULL).
    /// 2. Count all-time run statuses through RunHistory -> WorkflowVersions -> WorkflowDefinitions.
    /// 3. Count the project's assets (assets.Assets).
    /// 4. Count the project's queue items by status, all-time (the queue query with no window).
    /// Every query is scoped by tenantId as well as projectId, never by projectId alone, so a project
    /// id belonging to another tenant yields all-zero counts (the controller also returns 404 first).
    /// </remarks>
    public async Task<ProjectMetricsSummary> GetProjectMetricsAsync(Guid tenantId, Guid projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        var workflowCount = await GetWorkflowCountAsync(connection, tenantId, projectId).ConfigureAwait(false);
        var runs = await GetProjectRunSummaryAsync(connection, tenantId, projectId).ConfigureAwait(false);
        var assetCount = await GetAssetCountAsync(connection, tenantId, projectId).ConfigureAwait(false);
        var queueItems = await GetQueueThroughputSummaryAsync(connection, tenantId, projectId, null).ConfigureAwait(false);

        return new ProjectMetricsSummary(workflowCount, runs, assetCount, queueItems);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. windowStart = UTC midnight of (today - (days - 1)); the window is days whole UTC days ending today.
    /// 2. Query one: terminal runs (Completed, Failed, Cancelled) grouped by CAST(CompletedAt AS date) and status,
    ///    with the summary's tenant, project and access scope.
    /// 3. Query two: CostLedger grouped by CAST(RecordedAt AS date), tenant and access scoped as the summary's cost
    ///    tile; when projectId is supplied it also filters CostLedger.ProjectId.
    /// 4. Build one bucket per day in memory so days with no rows are zeros.
    /// </remarks>
    public async Task<DashboardDaily> GetDailyBucketsAsync(Guid tenantId, int days, Guid? projectId, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        var firstDay = DateTime.UtcNow.Date.AddDays(-(days - 1));
        var windowStart = new DateTimeOffset(firstDay, TimeSpan.Zero);
        var scoped = accessibleProjectIds is not null;

        var runSql = @"
            SELECT CAST(rh.CompletedAt AS date) AS Day, rh.Status, COUNT(*) AS Cnt
            FROM execution.RunHistory rh" + (projectId is null && !scoped ? string.Empty : RunProjectJoin) + @"
            WHERE rh.TenantId = @TenantId AND rh.Status IN ('Completed', 'Failed', 'Cancelled') AND rh.CompletedAt >= @WindowStart" +
            (projectId is null ? string.Empty : " AND wd.ProjectId = @ProjectId") + ScopePredicate("wd.ProjectId", accessibleProjectIds) + @"
            GROUP BY CAST(rh.CompletedAt AS date), rh.Status;";

        var costSql = @"
            SELECT CAST(RecordedAt AS date) AS Day, ISNULL(SUM(CostUsd), 0) AS Cost
            FROM observability.CostLedger
            WHERE TenantId = @TenantId AND RecordedAt >= @WindowStart" +
            (projectId is null ? string.Empty : " AND ProjectId = @ProjectId") + ScopePredicate("ProjectId", accessibleProjectIds) + @"
            GROUP BY CAST(RecordedAt AS date);";

        var completed = new Dictionary<DateTime, int>();
        var failed = new Dictionary<DateTime, int>();
        var cancelled = new Dictionary<DateTime, int>();
        var cost = new Dictionary<DateTime, decimal>();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        await using (var command = CreateCommand(connection, runSql, tenantId))
        {
            AddWindowStart(command, windowStart);
            AddScopeParameters(command, accessibleProjectIds);
            if (projectId is not null)
            {
                command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId.Value;
            }

            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var day = reader.GetDateTime(0).Date;
                var target = reader.GetString(1) switch { "Completed" => completed, "Failed" => failed, _ => cancelled };
                target[day] = reader.GetInt32(2);
            }
        }

        await using (var command = CreateCommand(connection, costSql, tenantId))
        {
            AddWindowStart(command, windowStart);
            AddScopeParameters(command, accessibleProjectIds);
            if (projectId is not null)
            {
                command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId.Value;
            }

            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                cost[reader.GetDateTime(0).Date] = reader.GetDecimal(1);
            }
        }

        var buckets = new List<DailyBucket>(days);
        for (var i = 0; i < days; i++)
        {
            var day = firstDay.AddDays(i);
            buckets.Add(new DailyBucket(
                day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                completed.GetValueOrDefault(day), failed.GetValueOrDefault(day), cancelled.GetValueOrDefault(day), cost.GetValueOrDefault(day)));
        }

        return new DashboardDaily(buckets);
    }

    /// <summary>Creates a command on the connection with the tenant parameter already added.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="sql">A fixed, parameterized statement.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <returns>The command; the caller disposes it.</returns>
    private static SqlCommand CreateCommand(SqlConnection connection, string sql, Guid tenantId)
    {
        var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = tenantId;
        return command;
    }

    /// <summary>Adds the window start as an exact DATETIME2 (UTC) parameter, avoiding the legacy DATETIME rounding AddWithValue would infer.</summary>
    /// <param name="command">The command to add to.</param>
    /// <param name="windowStart">The window start.</param>
    private static void AddWindowStart(SqlCommand command, DateTimeOffset windowStart)
    {
        command.Parameters.Add("@WindowStart", SqlDbType.DateTime2).Value = windowStart.UtcDateTime;
    }

    /// <summary>Counts a project's live workflows. Deleted ones are excluded because nobody can see or open them.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <returns>The workflow count.</returns>
    private static async Task<int> GetWorkflowCountAsync(SqlConnection connection, Guid tenantId, Guid projectId)
    {
        const string sql = "SELECT COUNT(*) FROM registry.WorkflowDefinitions WHERE TenantId = @TenantId AND ProjectId = @ProjectId AND DeletedAt IS NULL;";
        await using var command = CreateCommand(connection, sql, tenantId);
        command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId;
        return (int)(await command.ExecuteScalarAsync().ConfigureAwait(false))!;
    }

    /// <summary>
    /// All-time run-status counts for a project's workflows, including deleted workflows because those
    /// runs really happened. Used only by <see cref="GetProjectMetricsAsync"/>; the dashboard's own
    /// run family is <see cref="GetRunSummaryAsync"/>.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Group execution.RunHistory by Status, joined to the project through WorkflowVersions and
    ///    WorkflowDefinitions, scoped by tenant and project.
    /// 2. Map the groups to a <see cref="RunSummary"/> (Running = Running + Dispatched + Retrying).
    /// </remarks>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <returns>All-time run counts for the project.</returns>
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
        await using var command = CreateCommand(connection, sql, tenantId);
        command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId;
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        /// <summary>Returns the count for one status, zero when absent.</summary>
        int Count(string status) => counts.GetValueOrDefault(status);
        var running = Count("Running") + Count("Dispatched") + Count("Retrying");
        var completed = Count("Completed");
        var failed = Count("Failed");
        double? successRate = (completed + failed) > 0 ? 100.0 * completed / (completed + failed) : null;

        return new RunSummary(Count("Queued"), running, Count("Paused"), completed, failed, Count("Cancelled"), successRate);
    }

    /// <summary>Counts a project's assets.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <returns>The asset count.</returns>
    private static async Task<int> GetAssetCountAsync(SqlConnection connection, Guid tenantId, Guid projectId)
    {
        const string sql = "SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @TenantId AND ProjectId = @ProjectId;";
        await using var command = CreateCommand(connection, sql, tenantId);
        command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId;
        return (int)(await command.ExecuteScalarAsync().ConfigureAwait(false))!;
    }

    /// <summary>
    /// The dashboard's run family (section 19 Steps 2 and 3). In-flight statuses are CURRENT counts;
    /// terminal statuses are counted by CompletedAt inside the window.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Scope execution.RunHistory to the tenant; when projectId is supplied, additionally join
    ///    WorkflowVersions -> WorkflowDefinitions and filter on ProjectId (run family only).
    /// 2. Count Queued, Running (Running + Dispatched + Retrying) and Paused with no time filter.
    /// 3. Count Completed, Failed and Cancelled only where CompletedAt >= windowStart. RunHistory has
    ///    no EndedAt column; CompletedAt is set on every final status (section 19's "EndedAt" means it).
    /// 4. Success rate = Completed / (Completed + Failed) * 100 over those windowed terminal rows,
    ///    null when the denominator is zero.
    /// </remarks>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">Optional project filter, already validated by the caller.</param>
    /// <param name="windowStart">Start of the window for terminal statuses.</param>
    /// <returns>The run counts and success rate.</returns>
    private static async Task<RunSummary> GetRunSummaryAsync(SqlConnection connection, Guid tenantId, Guid? projectId, DateTimeOffset windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds)
    {
        var scoped = accessibleProjectIds is not null;
        var sql = @"
            SELECT
                COUNT(CASE WHEN rh.Status = 'Queued' THEN 1 END) AS QueuedCount,
                COUNT(CASE WHEN rh.Status IN ('Running', 'Dispatched', 'Retrying') THEN 1 END) AS RunningCount,
                COUNT(CASE WHEN rh.Status = 'Paused' THEN 1 END) AS PausedCount,
                COUNT(CASE WHEN rh.Status = 'Completed' AND rh.CompletedAt >= @WindowStart THEN 1 END) AS CompletedCount,
                COUNT(CASE WHEN rh.Status = 'Failed' AND rh.CompletedAt >= @WindowStart THEN 1 END) AS FailedCount,
                COUNT(CASE WHEN rh.Status = 'Cancelled' AND rh.CompletedAt >= @WindowStart THEN 1 END) AS CancelledCount
            FROM execution.RunHistory rh" + (projectId is null && !scoped ? string.Empty : RunProjectJoin) + @"
            WHERE rh.TenantId = @TenantId" + (projectId is null ? string.Empty : " AND wd.ProjectId = @ProjectId") + ScopePredicate("wd.ProjectId", accessibleProjectIds) + ";";

        await using var command = CreateCommand(connection, sql, tenantId);
        AddWindowStart(command, windowStart);
        AddScopeParameters(command, accessibleProjectIds);
        if (projectId is not null)
        {
            command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId.Value;
        }

        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await reader.ReadAsync().ConfigureAwait(false);

        var queued = reader.GetInt32(0);
        var running = reader.GetInt32(1);
        var paused = reader.GetInt32(2);
        var completed = reader.GetInt32(3);
        var failed = reader.GetInt32(4);
        var cancelled = reader.GetInt32(5);
        double? successRate = (completed + failed) > 0 ? 100.0 * completed / (completed + failed) : null;

        return new RunSummary(queued, running, paused, completed, failed, cancelled, successRate);
    }

    /// <summary>
    /// The dashboard's approvals family (section 19 Step 4): current pending and breached counts, and
    /// a true median resolution time over tasks resolved inside the window.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Count Pending tasks and Pending tasks whose SlaDeadline is already past (current, no window),
    ///    resolving the tenant through execution.RunHistory because ApprovalTasks has no TenantId.
    /// 2. Compute the median of (ResolvedAt - CreatedAt) with PERCENTILE_CONT(0.5) over tasks with
    ///    Status 'Resolved' and ResolvedAt >= windowStart (tasks closed because their run was
    ///    cancelled are not human resolutions and are excluded). The duration is taken in whole
    ///    milliseconds, so it does not truncate to minutes, and is expressed as fractional minutes.
    /// 3. A median with no qualifying rows is null.
    /// </remarks>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="windowStart">Start of the window for the median.</param>
    /// <returns>The approvals summary.</returns>
    private static async Task<ApprovalSlaSummary> GetApprovalSlaSummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds)
    {
        var countSql = @"
            SELECT
                COUNT(CASE WHEN t.Status = 'Pending' THEN 1 END) AS PendingCount,
                COUNT(CASE WHEN t.Status = 'Pending' AND t.SlaDeadline < SYSUTCDATETIME() THEN 1 END) AS BreachedCount
            FROM hitl.ApprovalTasks t
            JOIN execution.RunHistory r ON r.RunId = t.RunId" + ApprovalProjectJoin + @"
            WHERE r.TenantId = @TenantId" + ScopePredicate("wd.ProjectId", accessibleProjectIds) + ";";

        int pending;
        int breached;
        await using (var command = CreateCommand(connection, countSql, tenantId))
        {
            AddScopeParameters(command, accessibleProjectIds);
        await using (var reader = await command.ExecuteReaderAsync().ConfigureAwait(false))
        {
            await reader.ReadAsync().ConfigureAwait(false);
            pending = reader.GetInt32(0);
            breached = reader.GetInt32(1);
        }
        }

        // OVER () repeats the one median on every row, so TOP 1 returns it; no qualifying row returns no row.
        var medianSql = @"
            SELECT TOP 1 PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY CAST(DATEDIFF_BIG(MILLISECOND, t.CreatedAt, t.ResolvedAt) AS FLOAT)) OVER () AS MedianMs
            FROM hitl.ApprovalTasks t
            JOIN execution.RunHistory r ON r.RunId = t.RunId" + ApprovalProjectJoin + @"
            WHERE r.TenantId = @TenantId AND t.Status = 'Resolved' AND t.ResolvedAt IS NOT NULL AND t.ResolvedAt >= @WindowStart" + ScopePredicate("wd.ProjectId", accessibleProjectIds) + ";";

        double? medianMinutes = null;
        await using (var command = CreateCommand(connection, medianSql, tenantId))
        {
            AddWindowStart(command, windowStart);
            AddScopeParameters(command, accessibleProjectIds);
            var scalar = await command.ExecuteScalarAsync().ConfigureAwait(false);
            if (scalar is double medianMs)
            {
                medianMinutes = medianMs / 60000.0;
            }
        }

        return new ApprovalSlaSummary(pending, breached, medianMinutes);
    }

    /// <summary>
    /// The queue family (section 19 Step 5), used both by the dashboard (windowed, tenant-wide) and by
    /// <see cref="GetProjectMetricsAsync"/> (all-time, one project).
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Join queues.QueueItems to queues.WorkQueues and scope by WorkQueues.TenantId (QueueItems has no
    ///    TenantId); when projectId is supplied also filter WorkQueues.ProjectId.
    /// 2. New, InProgress and Abandoned are CURRENT counts, never windowed. Abandoned (status 5, set by the
    ///    stale-claim sweep, awaiting manual re-queue) is its own count and is never folded into New,
    ///    InProgress or Failed.
    /// 3. Successful and Failed count items by EndedAt >= windowStart; with no window (project metrics)
    ///    they count all-time.
    /// 4. Average processing time is the mean of (EndedAt - StartedAt) in whole milliseconds, expressed in
    ///    fractional seconds, over Successful or Failed items in the same window (all-time when no
    ///    window), ignoring rows with NULL StartedAt or EndedAt; null when none.
    /// </remarks>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">Optional project filter (project metrics only; the dashboard passes null).</param>
    /// <param name="windowStart">Start of the window for completed items, or null for all-time.</param>
    /// <returns>The queue throughput summary.</returns>
    private static async Task<QueueThroughputSummary> GetQueueThroughputSummaryAsync(SqlConnection connection, Guid tenantId, Guid? projectId, DateTimeOffset? windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        var sql = $@"
            SELECT
                COUNT(CASE WHEN i.StatusId = {QueueNew} THEN 1 END) AS NewCount,
                COUNT(CASE WHEN i.StatusId = {QueueInProgress} THEN 1 END) AS InProgressCount,
                COUNT(CASE WHEN i.StatusId = {QueueSuccessful} AND (@WindowStart IS NULL OR i.EndedAt >= @WindowStart) THEN 1 END) AS SuccessfulCount,
                COUNT(CASE WHEN i.StatusId = {QueueFailed} AND (@WindowStart IS NULL OR i.EndedAt >= @WindowStart) THEN 1 END) AS FailedCount,
                COUNT(CASE WHEN i.StatusId = {QueueAbandoned} THEN 1 END) AS AbandonedCount,
                AVG(CASE WHEN i.StatusId IN ({QueueSuccessful}, {QueueFailed}) AND i.StartedAt IS NOT NULL AND i.EndedAt IS NOT NULL
                              AND (@WindowStart IS NULL OR i.EndedAt >= @WindowStart)
                         THEN CAST(DATEDIFF_BIG(MILLISECOND, i.StartedAt, i.EndedAt) AS FLOAT) END) AS AvgProcessingMs
            FROM queues.QueueItems i
            JOIN queues.WorkQueues q ON q.QueueId = i.QueueId
            WHERE q.TenantId = @TenantId" + (projectId is null ? string.Empty : " AND q.ProjectId = @ProjectId") + ScopePredicate("q.ProjectId", accessibleProjectIds) + ";";

        await using var command = CreateCommand(connection, sql, tenantId);
        AddScopeParameters(command, accessibleProjectIds);
        var windowParameter = command.Parameters.Add("@WindowStart", SqlDbType.DateTime2);
        windowParameter.Value = windowStart is null ? DBNull.Value : windowStart.Value.UtcDateTime;
        if (projectId is not null)
        {
            command.Parameters.Add("@ProjectId", SqlDbType.UniqueIdentifier).Value = projectId.Value;
        }

        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await reader.ReadAsync().ConfigureAwait(false);

        double? averageSeconds = reader.IsDBNull(5) ? null : reader.GetDouble(5) / 1000.0;
        return new QueueThroughputSummary(
            reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), averageSeconds);
    }

    /// <summary>The cost family (section 19 Step 6): a windowed, tenant-scoped rollup of observability.CostLedger, adding no cost logic.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Filter CostLedger to the tenant (it carries TenantId itself) and RecordedAt >= windowStart.
    /// 2. Sum CostUsd; sum both token columns as BIGINT, because a 32-bit SUM overflows past int.MaxValue
    ///    and would fail the whole dashboard. Read the token sums with GetInt64.
    /// 3. Count the rows (LLM calls). No rows gives zeroes.
    /// </remarks>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="windowStart">Start of the window.</param>
    /// <returns>The cost summary.</returns>
    private static async Task<CostSummary> GetCostSummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds)
    {
        var sql = @"
            SELECT
                ISNULL(SUM(CostUsd), 0) AS TotalCostUsd,
                ISNULL(SUM(CAST(PromptTokens AS BIGINT)), 0) AS TotalPromptTokens,
                ISNULL(SUM(CAST(CompletionTokens AS BIGINT)), 0) AS TotalCompletionTokens,
                COUNT(*) AS CallCount
            FROM observability.CostLedger
            WHERE TenantId = @TenantId AND RecordedAt >= @WindowStart" + ScopePredicate("ProjectId", accessibleProjectIds) + ";";

        await using var command = CreateCommand(connection, sql, tenantId);
        AddWindowStart(command, windowStart);
        AddScopeParameters(command, accessibleProjectIds);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await reader.ReadAsync().ConfigureAwait(false);

        return new CostSummary(reader.GetDecimal(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt32(3));
    }

    /// <summary>The recorded-sessions family (section 19 Step 7): counts security.SessionRecordingIndex rows. Only sessions with recording on are indexed, so this is recorded sessions, not total agent activity.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the tenant through execution.RunHistory (SessionRecordingIndex has no TenantId).
    /// 2. Active = rows with no EndedAt. This is a CURRENT count, not limited to the window, so a session
    ///    that started before the window and is still open counts.
    /// 3. Started in window = rows with StartedAt >= windowStart, active or ended.
    /// There is no status breakdown because the table has no status column.
    /// </remarks>
    /// <param name="connection">The open connection.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="windowStart">Start of the window for the started-in-window count.</param>
    /// <returns>The recorded-session counts.</returns>
    private static async Task<AgentActivitySummary> GetRecordedSessionSummaryAsync(SqlConnection connection, Guid tenantId, DateTimeOffset windowStart, IReadOnlyCollection<Guid>? accessibleProjectIds)
    {
        var sql = @"
            SELECT
                COUNT(CASE WHEN s.EndedAt IS NULL THEN 1 END) AS ActiveCount,
                COUNT(CASE WHEN s.StartedAt >= @WindowStart THEN 1 END) AS StartedInWindowCount
            FROM security.SessionRecordingIndex s
            JOIN execution.RunHistory r ON r.RunId = s.RunId" + ApprovalProjectJoin + @"
            WHERE r.TenantId = @TenantId" + ScopePredicate("wd.ProjectId", accessibleProjectIds) + ";";

        await using var command = CreateCommand(connection, sql, tenantId);
        AddWindowStart(command, windowStart);
        AddScopeParameters(command, accessibleProjectIds);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        await reader.ReadAsync().ConfigureAwait(false);

        return new AgentActivitySummary(reader.GetInt32(0), reader.GetInt32(1));
    }
}
