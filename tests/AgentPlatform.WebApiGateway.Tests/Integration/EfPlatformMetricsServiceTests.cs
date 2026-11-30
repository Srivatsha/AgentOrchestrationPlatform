// File: EfPlatformMetricsServiceTests.cs
// Real-SQL tests for the Platform Dashboard rollups (component-technical-specification.md section 19,
// build-platform-dashboard revision, gaps G1, G3-G6, G10, G11). Nothing is faked: the REAL
// EfPlatformMetricsService runs against the real SQL Server database TestSupport.ConnectionString points
// at, over rows each test seeds for its own unique tenant (so tests never see each other's data), and the
// HTTP tests drive the real Gateway host with real personas and the real EfProjectReader.
//
// Every expected value is a constant worked out by hand in the seed's comments (not re-derived with the
// query logic): the run mix, the approval durations (an even count, so the median differs from the
// average), the queue durations, the token totals above int.MaxValue, and the recorded-session counts.
//
// What is proven: run counts (current vs windowed, project scoping with zero leakage); a true approval
// median; queue counts, Abandoned and the exact average; 64-bit token sums and the inclusive window
// boundary; active sessions that began before the window; a second tenant's rows never leak into any
// family; a fresh tenant returns zeroes and null rates; the service source holds no write statements
// (the section 19 DIP exception guard); and the controller requires runs.view and 404s a foreign or
// unknown project.
// Queue step 16: the tests that count whole-tenant rows hold the fixed Test Isolation tenant (and Test Settings as the second tenant where two tenants are compared) through TenantPair and
// TestSupport.IsolationLock, which purge the runs, queues, approvals, cost ledger and sessions the test seeds; the one HTTP test that counts nothing works in Test Main.

using System.Data;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-SQL tests for <see cref="EfPlatformMetricsService"/> and the Dashboard summary route.</summary>
public sealed class EfPlatformMetricsServiceTests : IClassFixture<EfPlatformMetricsServiceTests.GatewayFactory>
{
    private readonly GatewayFactory _factory;

    /// <summary>Creates the test class over the shared host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public EfPlatformMetricsServiceTests(GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Api host with its own task hub name so it never contends with other test classes' hosts.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // The host reads its connection strings eagerly in Program, before test-supplied configuration is
            // applied, and its Development appsettings name the shared development database; environment
            // variables are added after that file, so this is what points the host at the test database.
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                    ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                    ["DurableTask:TaskHubName"] = "AgentPlatformGatewayDashboardMetricsTests",
                    ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                    ["Gateway:Environment"] = "Dev"
                });
            });

            builder.ConfigureTestServices(services =>
                services.AddTenantResolutionStrategy<TestSupport.FixedTenantResolutionStrategy>());
        }
    }

    /// <summary>The ids and clock of one seeded tenant. See <see cref="SeedFullMixAsync"/> for the hand-computed contents.</summary>
    private sealed record Seeded(Guid TenantId, Guid UserId, Guid ProjectOne, Guid ProjectTwo, Guid AnyRunId, DateTimeOffset WindowStart);

    /// <summary>Seeds the full mix into the Test Isolation tenant (the caller holds its lock).</summary>
    /// <returns>The seeded ids.</returns>
    private static async Task<Seeded> SeedIsolationMixAsync()
    {
        var isolated = await PersonaTenant.CreateIsolationAsync();
        return await SeedFullMixAsync(isolated.TenantId, isolated.Users["Admin"]);
    }

    /// <summary>Creates the real service under test.</summary>
    private static EfPlatformMetricsService Service() => new(TestSupport.ConnectionString);

    /// <summary>Runs one parameterized statement against the test database; DateTime values are sent as exact DATETIME2.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = value is DateTime
                ? command.Parameters.Add(name, SqlDbType.DateTime2)
                : command.Parameters.Add(new SqlParameter { ParameterName = name });
            parameter.Value = value ?? DBNull.Value;
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a project, a workflow in it and one Draft version of that workflow; returns the project and version ids.</summary>
    private static async Task<(Guid ProjectId, Guid VersionId)> SeedProjectWorkflowAsync(Guid tenantId, Guid userId)
    {
        var projectId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) " +
            "SELECT @P, @T, @N, StatusId, @U FROM ref.ProjectStatusCodes WHERE Code = 'Active';",
            ("@P", projectId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("dash")), ("@U", userId));
        await ExecAsync(
            "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, ProjectId) VALUES (@W, @T, @N, @U, @P);",
            ("@W", workflowId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("dash-wf")), ("@U", userId), ("@P", projectId));
        await ExecAsync(
            "INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) " +
            "VALUES (@V, @W, 1, '{}', @H, 'Draft', @U);",
            ("@V", versionId), ("@W", workflowId), ("@H", new byte[32]), ("@U", userId));
        return (projectId, versionId);
    }

    /// <summary>Inserts one run row and returns its id. startedAt and completedAt may be null.</summary>
    private static async Task<Guid> AddRunAsync(Guid tenantId, Guid versionId, string status, DateTime? startedAt, DateTime? completedAt)
    {
        var runId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt, CompletedAt) VALUES (@R, @T, @V, @S, @D, @A, @C);",
            ("@R", runId), ("@T", tenantId), ("@V", versionId), ("@S", status), ("@D", $"dash-{runId:N}"), ("@A", startedAt), ("@C", completedAt));
        return runId;
    }

    /// <summary>Inserts one approval task.</summary>
    private static Task AddApprovalAsync(Guid runId, string status, DateTime slaDeadline, DateTime createdAt, DateTime? resolvedAt) =>
        ExecAsync(
            "INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedAt, CreatedAt) VALUES (@I, @R, 'n1', @S, 'any', @Sla, @Res, @Cr);",
            ("@I", Guid.NewGuid()), ("@R", runId), ("@S", status), ("@Sla", slaDeadline), ("@Res", resolvedAt), ("@Cr", createdAt));

    /// <summary>Inserts a work queue (optionally in a project) and returns its id.</summary>
    private static async Task<Guid> AddQueueAsync(Guid tenantId, Guid? projectId)
    {
        var queueId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);",
            ("@Q", queueId), ("@T", tenantId), ("@P", projectId), ("@N", FixedTestData.UniqueName("dash-q")));
        return queueId;
    }

    /// <summary>Inserts one queue item with the given status id (1 New, 2 InProgress, 3 Successful, 4 Failed, 5 Abandoned).</summary>
    private static Task AddItemAsync(Guid queueId, byte statusId, DateTime createdAt, DateTime? startedAt, DateTime? endedAt) =>
        ExecAsync(
            "INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, SpecificContent, CreatedAt, StartedAt, EndedAt) VALUES (@I, @Q, @S, '{}', @Cr, @St, @En);",
            ("@I", Guid.NewGuid()), ("@Q", queueId), ("@S", statusId), ("@Cr", createdAt), ("@St", startedAt), ("@En", endedAt));

    /// <summary>Inserts one cost ledger row with no run (RunId is nullable since migration 0019).</summary>
    private static Task AddCostAsync(Guid tenantId, int promptTokens, int completionTokens, decimal costUsd, DateTime recordedAt) =>
        ExecAsync(
            "INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt) VALUES (@I, NULL, @T, 'p', 'm', @P, @C, @U, @R);",
            ("@I", Guid.NewGuid()), ("@T", tenantId), ("@P", promptTokens), ("@C", completionTokens), ("@U", costUsd), ("@R", recordedAt));

    /// <summary>Inserts one recorded-session index row.</summary>
    private static Task AddSessionAsync(Guid runId, DateTime startedAt, DateTime? endedAt) =>
        ExecAsync(
            "INSERT INTO security.SessionRecordingIndex (SessionRecordingId, RunId, NodeId, TargetType, StoragePath, StartedAt, EndedAt) VALUES (@I, @R, 'n1', 'browser', 'x/y', @S, @E);",
            ("@I", Guid.NewGuid()), ("@R", runId), ("@S", startedAt), ("@E", endedAt));

    /// <summary>
    /// Seeds a brand-new tenant with the representative mix every test asserts against. The window is the
    /// last 7 days (windowStart = now - 7d). "In" = inside the window (1 day ago), "old" = 30 days ago.
    ///
    /// Runs, project ONE: Completed in x3, Completed old x1, Failed in x1, Cancelled in x1, Running x1,
    ///   Dispatched x1, Retrying x1, old Running (started 60d ago) x1, Queued x1 (NULL StartedAt), Paused x1.
    /// Runs, project TWO: Completed in x2, Failed in x2, Running x1, Queued x1.
    ///
    /// Approvals: Pending x3 (2 past SLA, 1 in the future); Resolved in window with durations 10, 20, 30 and
    ///   100 minutes (median = (20+30)/2 = 25, average would be 40); Resolved old (1000 min, ResolvedAt 30d ago);
    ///   one Cancelled-status task resolved in window (5000 min) which must not count.
    ///
    /// Queues: queue A (project ONE): New x2 (one created 40d ago), InProgress x1, Abandoned x1, Successful in
    ///   10s and 30s, Failed in 80s. Queue B (no project): New x1, InProgress x1, Abandoned x1, Successful in
    ///   with NULL StartedAt, Successful old (1000s, EndedAt 30d ago), Failed old (EndedAt 30d ago).
    ///
    /// Cost: rows in window of 2,000,000,000 prompt / 1,500,000,000 completion at 1.25 and 2.5 USD, a row
    ///   exactly at windowStart of 7 / 3 at 0.0042 USD, a row 1 second before windowStart (excluded) and an
    ///   old huge row (excluded).
    ///
    /// Sessions: active started 30d ago (counts as active, not in window), active started in window, two ended
    ///   in window, one ended old.
    /// </summary>
    /// <param name="tenantId">The held fixed tenant to seed (Test Isolation, or Test Settings as the second tenant); the caller holds its lock, so the mix is the only data in it.</param>
    /// <param name="userId">An Admin user of that tenant (the creator of the rows).</param>
    private static async Task<Seeded> SeedFullMixAsync(Guid tenantId, Guid userId)
    {
        var now = DateTime.UtcNow;
        var windowStart = new DateTimeOffset(now.AddDays(-7), TimeSpan.Zero);
        var inWindow = now.AddDays(-1);
        var old = now.AddDays(-30);

        var (projectOne, versionOne) = await SeedProjectWorkflowAsync(tenantId, userId);
        var (projectTwo, versionTwo) = await SeedProjectWorkflowAsync(tenantId, userId);

        for (var i = 0; i < 3; i++) { await AddRunAsync(tenantId, versionOne, "Completed", inWindow.AddHours(-2), inWindow); }
        await AddRunAsync(tenantId, versionOne, "Completed", old.AddHours(-2), old);
        await AddRunAsync(tenantId, versionOne, "Failed", inWindow.AddHours(-2), inWindow);
        await AddRunAsync(tenantId, versionOne, "Cancelled", inWindow.AddHours(-2), inWindow);
        var runningRun = await AddRunAsync(tenantId, versionOne, "Running", inWindow, null);
        await AddRunAsync(tenantId, versionOne, "Dispatched", inWindow, null);
        await AddRunAsync(tenantId, versionOne, "Retrying", inWindow, null);
        await AddRunAsync(tenantId, versionOne, "Running", now.AddDays(-60), null);
        await AddRunAsync(tenantId, versionOne, "Queued", null, null);
        await AddRunAsync(tenantId, versionOne, "Paused", inWindow, null);

        for (var i = 0; i < 2; i++) { await AddRunAsync(tenantId, versionTwo, "Completed", inWindow.AddHours(-2), inWindow); }
        for (var i = 0; i < 2; i++) { await AddRunAsync(tenantId, versionTwo, "Failed", inWindow.AddHours(-2), inWindow); }
        await AddRunAsync(tenantId, versionTwo, "Running", inWindow, null);
        await AddRunAsync(tenantId, versionTwo, "Queued", null, null);

        var future = now.AddHours(1);
        var past = now.AddHours(-1);
        await AddApprovalAsync(runningRun, "Pending", past, now.AddHours(-3), null);
        await AddApprovalAsync(runningRun, "Pending", past, now.AddHours(-4), null);
        await AddApprovalAsync(runningRun, "Pending", future, now.AddHours(-1), null);
        foreach (var minutes in new[] { 10, 20, 30, 100 })
        {
            await AddApprovalAsync(runningRun, "Resolved", future, inWindow.AddMinutes(-minutes), inWindow);
        }

        await AddApprovalAsync(runningRun, "Resolved", future, old.AddMinutes(-1000), old);
        await AddApprovalAsync(runningRun, "Cancelled", future, inWindow.AddMinutes(-5000), inWindow);

        var queueA = await AddQueueAsync(tenantId, projectOne);
        await AddItemAsync(queueA, 1, now.AddDays(-40), null, null);
        await AddItemAsync(queueA, 1, inWindow, null, null);
        await AddItemAsync(queueA, 2, inWindow, inWindow, null);
        await AddItemAsync(queueA, 5, inWindow, inWindow, null);
        await AddItemAsync(queueA, 3, inWindow, inWindow, inWindow.AddSeconds(10));
        await AddItemAsync(queueA, 3, inWindow, inWindow, inWindow.AddSeconds(30));
        await AddItemAsync(queueA, 4, inWindow, inWindow, inWindow.AddSeconds(80));
        var queueB = await AddQueueAsync(tenantId, null);
        await AddItemAsync(queueB, 1, inWindow, null, null);
        await AddItemAsync(queueB, 2, inWindow, inWindow, null);
        await AddItemAsync(queueB, 5, inWindow, inWindow, null);
        await AddItemAsync(queueB, 3, inWindow, null, inWindow);
        await AddItemAsync(queueB, 3, old, old, old.AddSeconds(1000));
        await AddItemAsync(queueB, 4, old, old, old.AddSeconds(5));

        await AddCostAsync(tenantId, 2_000_000_000, 1_500_000_000, 1.25m, inWindow);
        await AddCostAsync(tenantId, 2_000_000_000, 1_500_000_000, 2.5m, inWindow);
        await AddCostAsync(tenantId, 7, 3, 0.0042m, windowStart.UtcDateTime);
        await AddCostAsync(tenantId, 2_000_000_000, 2_000_000_000, 9m, windowStart.UtcDateTime.AddSeconds(-1));
        await AddCostAsync(tenantId, 2_000_000_000, 2_000_000_000, 9m, old);

        await AddSessionAsync(runningRun, old, null);
        await AddSessionAsync(runningRun, inWindow, null);
        await AddSessionAsync(runningRun, inWindow, inWindow.AddMinutes(5));
        await AddSessionAsync(runningRun, inWindow, inWindow.AddMinutes(9));
        await AddSessionAsync(runningRun, old, old.AddMinutes(5));

        return new Seeded(tenantId, userId, projectOne, projectTwo, runningRun, windowStart);
    }

    /// <summary>Asserts the tenant-wide run counts of <see cref="SeedFullMixAsync"/>: Queued 2, Running 5, Paused 1, Completed 5, Failed 3, Cancelled 1, 62.5 percent.</summary>
    private static void AssertTenantWideRuns(RunSummary runs)
    {
        Assert.Equal(new RunSummary(2, 5, 1, 5, 3, 1, 62.5), runs);
    }

    /// <summary>Asserts every non-run family of <see cref="SeedFullMixAsync"/> with hand-computed constants.</summary>
    private static void AssertTenantWideOtherFamilies(DashboardSummary summary)
    {
        // Approvals: 3 pending, 2 breached; median of {10,20,30,100} minutes = 25.
        Assert.Equal(3, summary.Approvals.PendingCount);
        Assert.Equal(2, summary.Approvals.BreachedCount);
        Assert.Equal(25.0, summary.Approvals.MedianResolutionMinutes!.Value, 6);

        // Queues: New 3, InProgress 2, Abandoned 2, Successful in window 3, Failed in window 1; average (10+30+80)/3 = 40s.
        Assert.Equal(3, summary.Queues.NewCount);
        Assert.Equal(2, summary.Queues.InProgressCount);
        Assert.Equal(2, summary.Queues.AbandonedCount);
        Assert.Equal(3, summary.Queues.SuccessfulCount);
        Assert.Equal(1, summary.Queues.FailedCount);
        Assert.Equal(40.0, summary.Queues.AverageProcessingSeconds!.Value, 6);

        // Cost: prompt 2e9 + 2e9 + 7, completion 1.5e9 + 1.5e9 + 3, cost 1.25 + 2.5 + 0.0042, 3 calls.
        Assert.Equal(new CostSummary(3.7542m, 4_000_000_007L, 3_000_000_003L, 3), summary.Cost);

        // Recorded sessions: 2 active (one began 30 days ago), 3 began in the window.
        Assert.Equal(new AgentActivitySummary(2, 3), summary.AgentActivity);
    }

    /// <summary>Runs: every field matches the hand-computed mix, including current-vs-windowed behaviour.</summary>
    [Fact]
    public async Task Runs_CurrentAndWindowedCounts_MatchHandComputedMix()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync();
        var seed = await SeedIsolationMixAsync();

        var summary = await Service().GetDashboardSummaryAsync(seed.TenantId, null, seed.WindowStart);

        AssertTenantWideRuns(summary.Runs);
    }

    /// <summary>Approvals, queues, cost and sessions all match their hand-computed constants (median 25 not average 40, 64-bit tokens, boundary row included, Abandoned separate).</summary>
    [Fact]
    public async Task OtherFamilies_MatchHandComputedConstants()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync();
        var seed = await SeedIsolationMixAsync();

        var summary = await Service().GetDashboardSummaryAsync(seed.TenantId, null, seed.WindowStart);

        AssertTenantWideOtherFamilies(summary);
    }

    /// <summary>Project scoping: only the run family follows projectId, with zero leakage between projects; other families stay tenant-wide.</summary>
    [Fact]
    public async Task ProjectScope_RunsOnly_NoLeakage()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync();
        var seed = await SeedIsolationMixAsync();

        var one = await Service().GetDashboardSummaryAsync(seed.TenantId, seed.ProjectOne, seed.WindowStart);
        var two = await Service().GetDashboardSummaryAsync(seed.TenantId, seed.ProjectTwo, seed.WindowStart);

        // Project one: Queued 1, Running 4 (Running + Dispatched + Retrying + old Running), Paused 1, Completed 3, Failed 1, Cancelled 1, 75 percent.
        Assert.Equal(new RunSummary(1, 4, 1, 3, 1, 1, 75.0), one.Runs);
        // Project two: Queued 1, Running 1, Paused 0, Completed 2, Failed 2, Cancelled 0, 50 percent.
        Assert.Equal(new RunSummary(1, 1, 0, 2, 2, 0, 50.0), two.Runs);
        AssertTenantWideOtherFamilies(one);
        AssertTenantWideOtherFamilies(two);
    }

    /// <summary>A project id from another tenant yields no runs even if passed straight to the service (the controller 404s first).</summary>
    [Fact]
    public async Task ProjectScope_ForeignProjectId_CountsNothing()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: true);
        var mine = await SeedFullMixAsync(pair.Tenant.TenantId, pair.Tenant.Users["Admin"]);
        var other = await SeedFullMixAsync(pair.Other!.TenantId, pair.Other.Users["Admin"]);

        var summary = await Service().GetDashboardSummaryAsync(mine.TenantId, other.ProjectOne, mine.WindowStart);

        Assert.Equal(new RunSummary(0, 0, 0, 0, 0, 0, null), summary.Runs);
    }

    /// <summary>Two-tenant guard: with a second tenant holding the same mix in every family, each tenant sees exactly its own constants.</summary>
    [Fact]
    public async Task TwoTenants_EachFamilyExcludesTheOtherTenant()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: true);
        var a = await SeedFullMixAsync(pair.Tenant.TenantId, pair.Tenant.Users["Admin"]);
        var b = await SeedFullMixAsync(pair.Other!.TenantId, pair.Other.Users["Admin"]);

        foreach (var seed in new[] { a, b })
        {
            var summary = await Service().GetDashboardSummaryAsync(seed.TenantId, null, seed.WindowStart);
            AssertTenantWideRuns(summary.Runs);
            AssertTenantWideOtherFamilies(summary);
        }
    }

    /// <summary>Project metrics (all-time): runs include the old Completed run, queue items are project A's only, and the new fields are filled all-time.</summary>
    [Fact]
    public async Task ProjectMetrics_AllTime_UsesProjectScopeAndNewQueueFields()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync();
        var seed = await SeedIsolationMixAsync();

        var metrics = await Service().GetProjectMetricsAsync(seed.TenantId, seed.ProjectOne);

        Assert.Equal(1, metrics.WorkflowCount);
        // All-time: Completed 4 (3 in window + 1 old), Failed 1: 4/5 = 80 percent.
        Assert.Equal(new RunSummary(1, 4, 1, 4, 1, 1, 80.0), metrics.Runs);
        // Queue A only: New 2, InProgress 1, Abandoned 1, Successful 2, Failed 1, average (10+30+80)/3 = 40s over all completed items.
        Assert.Equal(2, metrics.QueueItems.NewCount);
        Assert.Equal(1, metrics.QueueItems.InProgressCount);
        Assert.Equal(1, metrics.QueueItems.AbandonedCount);
        Assert.Equal(2, metrics.QueueItems.SuccessfulCount);
        Assert.Equal(1, metrics.QueueItems.FailedCount);
        Assert.Equal(40.0, metrics.QueueItems.AverageProcessingSeconds!.Value, 6);
    }

    /// <summary>Zero rows: a fresh tenant gets zeroes and null rates from both calls, without an exception.</summary>
    [Fact]
    public async Task FreshTenant_ReturnsZeroesAndNulls()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync();
        var isolated = await PersonaTenant.CreateIsolationAsync();
        var (tenantId, userId) = (isolated.TenantId, isolated.Users["Admin"]);
        var (projectId, _) = await SeedProjectWorkflowAsync(tenantId, userId);

        var summary = await Service().GetDashboardSummaryAsync(tenantId, null, DateTimeOffset.UtcNow.AddDays(-7));
        var scoped = await Service().GetDashboardSummaryAsync(tenantId, projectId, DateTimeOffset.UtcNow.AddDays(-7));
        var metrics = await Service().GetProjectMetricsAsync(tenantId, projectId);

        var empty = new DashboardSummary(
            new RunSummary(0, 0, 0, 0, 0, 0, null),
            new ApprovalSlaSummary(0, 0, null),
            new QueueThroughputSummary(0, 0, 0, 0, 0, null),
            new CostSummary(0m, 0L, 0L, 0),
            new AgentActivitySummary(0, 0));
        Assert.Equal(empty, summary);
        Assert.Equal(empty, scoped);
        Assert.Equal(new ProjectMetricsSummary(1, new RunSummary(0, 0, 0, 0, 0, 0, null), 0, new QueueThroughputSummary(0, 0, 0, 0, 0, null)), metrics);
    }

    /// <summary>No-writes guard (section 19 DIP exception): the metrics service source contains no write-statement word.</summary>
    [Fact]
    public void ServiceSource_ContainsNoWriteStatements()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        string? path = null;
        while (directory is not null && path is null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "WebApiGateway", "AgentPlatform.WebApiGateway.Infrastructure", "ExternalServices", "EfPlatformMetricsService.cs");
            path = File.Exists(candidate) ? candidate : null;
            directory = directory.Parent;
        }

        Assert.NotNull(path);
        var source = File.ReadAllText(path!);
        var match = Regex.Match(source, @"\b(INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase);
        Assert.False(match.Success, $"EfPlatformMetricsService.cs must stay read-only but contains '{match.Value}'.");
    }

    /// <summary>HTTP: the summary requires runs.view (a tenant member with no persona gets 403), an Admin gets 200.</summary>
    [Fact]
    public async Task Http_Summary_RequiresRunsView()
    {
        var tenant = await PersonaTenant.CreateAsync(); // no state is counted here: the Test Main tenant serves

        var denied = await (await tenant.ClientAsync(_factory, PersonaTenant.None)).GetAsync("/api/v1/dashboard/summary");
        var allowed = await (await tenant.ClientAsync(_factory, "Admin")).GetAsync("/api/v1/dashboard/summary");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    /// <summary>HTTP: a foreign project and an unknown project get the identical 404; the caller's own project returns 200 with only that project's runs.</summary>
    [Fact]
    public async Task Http_Summary_ProjectIdValidatedAndScoped()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: true);
        var tenant = pair.Tenant;
        var admin = tenant.Users["Admin"];
        var (projectId, versionId) = await SeedProjectWorkflowAsync(tenant.TenantId, admin);
        var (_, otherVersion) = await SeedProjectWorkflowAsync(tenant.TenantId, admin);
        var completedAt = DateTime.UtcNow.AddDays(-1);
        await AddRunAsync(tenant.TenantId, versionId, "Completed", completedAt.AddHours(-1), completedAt);
        for (var i = 0; i < 2; i++) { await AddRunAsync(tenant.TenantId, otherVersion, "Failed", completedAt.AddHours(-1), completedAt); }
        var foreign = await SeedFullMixAsync(pair.Other!.TenantId, pair.Other.Users["Admin"]);
        var client = await tenant.ClientAsync(_factory, "Admin");

        var foreignResponse = await client.GetAsync($"/api/v1/dashboard/summary?projectId={foreign.ProjectOne}");
        var unknownResponse = await client.GetAsync($"/api/v1/dashboard/summary?projectId={Guid.NewGuid()}");
        var scopedResponse = await client.GetAsync($"/api/v1/dashboard/summary?projectId={projectId}");
        var tenantWide = await client.GetAsync("/api/v1/dashboard/summary");

        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownResponse.StatusCode);
        var foreignBody = await foreignResponse.Content.ReadAsStringAsync();
        var unknownBody = await unknownResponse.Content.ReadAsStringAsync();
        Assert.Equal(
            JsonDocument.Parse(foreignBody).RootElement.GetProperty("title").GetString(),
            JsonDocument.Parse(unknownBody).RootElement.GetProperty("title").GetString());
        Assert.DoesNotContain(foreign.ProjectOne.ToString(), foreignBody, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.OK, scopedResponse.StatusCode);
        var scoped = JsonDocument.Parse(await scopedResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("runs");
        Assert.Equal(1, scoped.GetProperty("completed").GetInt32());
        Assert.Equal(0, scoped.GetProperty("failed").GetInt32());
        Assert.Equal(100.0, scoped.GetProperty("successRatePercent").GetDouble());

        var wide = JsonDocument.Parse(await tenantWide.Content.ReadAsStringAsync()).RootElement.GetProperty("runs");
        Assert.Equal(1, wide.GetProperty("completed").GetInt32());
        Assert.Equal(2, wide.GetProperty("failed").GetInt32());
    }
}
