// File: DashboardDailyTests.cs
// Real-SQL tests for GET /api/v1/dashboard/daily (build-console-polish final round). Nothing is faked: the real
// Gateway host, real personas, the real EfProjectReader, project access policy and EfPlatformMetricsService run
// against the test database over rows each test seeds for its own unique tenant. Expected values are constants
// worked out by hand in each test's comments.
//
// Proven: correct buckets for seeded runs and LLM cost across days; zero-filled days and oldest-first order for
// 7 and 30 days; outcomes counted separately; non-terminal runs and rows outside the window excluded; the project
// filter; an unreachable project and an unknown project return the same 404; another tenant's rows never leak;
// a bad days value is 400; the route requires runs.view.

using System.Data;
using System.Net;
using System.Text.Json;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-SQL HTTP tests for the Dashboard daily buckets route.</summary>
public sealed class DashboardDailyTests : IClassFixture<DashboardDailyTests.GatewayFactory>
{
    private readonly GatewayFactory _factory;

    /// <summary>Creates the test class over the shared host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public DashboardDailyTests(GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Api host with its own task hub name so it never contends with other test classes' hosts.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                    ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                    ["DurableTask:TaskHubName"] = "AgentPlatformGatewayDashboardDailyTests",
                    ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                    ["Gateway:Environment"] = "Dev"
                });
            });

            builder.ConfigureTestServices(services =>
                services.AddTenantResolutionStrategy<TestSupport.FixedTenantResolutionStrategy>());
        }
    }

    /// <summary>Runs one parameterized statement against the test database; DateTime values are sent as exact DATETIME2.</summary>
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

    /// <summary>Inserts a project, a workflow in it and one Draft version; returns the project and version ids.</summary>
    private static async Task<(Guid ProjectId, Guid VersionId)> SeedProjectWorkflowAsync(Guid tenantId, Guid userId)
    {
        var projectId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) " +
            "SELECT @P, @T, @N, StatusId, @U FROM ref.ProjectStatusCodes WHERE Code = 'Active';",
            ("@P", projectId), ("@T", tenantId), ("@N", $"daily-{projectId:N}"), ("@U", userId));
        await ExecAsync(
            "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, ProjectId) VALUES (@W, @T, @N, @U, @P);",
            ("@W", workflowId), ("@T", tenantId), ("@N", $"daily-wf-{workflowId:N}"), ("@U", userId), ("@P", projectId));
        await ExecAsync(
            "INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) " +
            "VALUES (@V, @W, 1, '{}', @H, 'Draft', @U);",
            ("@V", versionId), ("@W", workflowId), ("@H", new byte[32]), ("@U", userId));
        return (projectId, versionId);
    }

    /// <summary>Inserts one run row.</summary>
    private static Task AddRunAsync(Guid tenantId, Guid versionId, string status, DateTime? completedAt)
    {
        var runId = Guid.NewGuid();
        return ExecAsync(
            "INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt, CompletedAt) VALUES (@R, @T, @V, @S, @D, @A, @C);",
            ("@R", runId), ("@T", tenantId), ("@V", versionId), ("@S", status), ("@D", $"daily-{runId:N}"),
            ("@A", (completedAt ?? DateTime.UtcNow).AddHours(-1)), ("@C", completedAt));
    }

    /// <summary>Inserts one cost ledger row, optionally attributed to a project.</summary>
    private static Task AddCostAsync(Guid tenantId, Guid? projectId, decimal costUsd, DateTime recordedAt) =>
        ExecAsync(
            "INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, ProjectId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt) VALUES (@I, NULL, @T, @P, 'p', 'm', 1, 1, @U, @R);",
            ("@I", Guid.NewGuid()), ("@T", tenantId), ("@P", projectId), ("@U", costUsd), ("@R", recordedAt));

    /// <summary>Noon UTC, the given number of days before today.</summary>
    private static DateTime NoonDaysAgo(int daysAgo) => DateTime.UtcNow.Date.AddDays(-daysAgo).AddHours(12);

    /// <summary>The UTC day label (yyyy-MM-dd) the given number of days before today.</summary>
    private static string Label(int daysAgo) => DateTime.UtcNow.Date.AddDays(-daysAgo).ToString("yyyy-MM-dd");

    /// <summary>Calls the route and returns the parsed days array.</summary>
    private static async Task<JsonElement[]> DaysAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync("/api/v1/dashboard/daily" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("days").EnumerateArray().ToArray();
    }

    /// <summary>Asserts one bucket's five fields.</summary>
    private static void AssertDay(JsonElement day, string date, int completed, int failed, int cancelled, decimal cost)
    {
        Assert.Equal(date, day.GetProperty("date").GetString());
        Assert.Equal(completed, day.GetProperty("completed").GetInt32());
        Assert.Equal(failed, day.GetProperty("failed").GetInt32());
        Assert.Equal(cancelled, day.GetProperty("cancelled").GetInt32());
        Assert.Equal(cost, day.GetProperty("llmCostUsd").GetDecimal());
    }

    /// <summary>
    /// Seeded runs and cost land in the right buckets. Seed (tenant-wide, default 7 days): today Completed x2, Failed x1;
    /// 3 days ago Cancelled x1, Completed x1; 6 days ago (oldest day) Failed x2; 7 days ago (outside) Completed x4 which
    /// must not count; a Running run and a Queued run (no CompletedAt) never count. Cost: today 1.25 + 0.5 = 1.75,
    /// 3 days ago 2.5, 7 days ago 9 (outside). Days 1, 2, 4 and 5 ago are zero. Seven buckets, oldest first.
    /// </summary>
    [Fact]
    public async Task Daily_SevenDays_BucketsRunsAndCostAndZeroFills()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: false);
        var tenant = pair.Tenant;
        var (_, version) = await SeedProjectWorkflowAsync(tenant.TenantId, tenant.Users["Admin"]);
        for (var i = 0; i < 2; i++) { await AddRunAsync(tenant.TenantId, version, "Completed", NoonDaysAgo(0)); }
        await AddRunAsync(tenant.TenantId, version, "Failed", NoonDaysAgo(0));
        await AddRunAsync(tenant.TenantId, version, "Cancelled", NoonDaysAgo(3));
        await AddRunAsync(tenant.TenantId, version, "Completed", NoonDaysAgo(3));
        for (var i = 0; i < 2; i++) { await AddRunAsync(tenant.TenantId, version, "Failed", NoonDaysAgo(6)); }
        for (var i = 0; i < 4; i++) { await AddRunAsync(tenant.TenantId, version, "Completed", NoonDaysAgo(7)); }
        await AddRunAsync(tenant.TenantId, version, "Running", null);
        await AddRunAsync(tenant.TenantId, version, "Queued", null);
        await AddCostAsync(tenant.TenantId, null, 1.25m, NoonDaysAgo(0));
        await AddCostAsync(tenant.TenantId, null, 0.5m, NoonDaysAgo(0).AddHours(-1));
        await AddCostAsync(tenant.TenantId, null, 2.5m, NoonDaysAgo(3));
        await AddCostAsync(tenant.TenantId, null, 9m, NoonDaysAgo(7));
        using var client = await tenant.ClientAsync(_factory, "Admin");

        var days = await DaysAsync(client, string.Empty);

        Assert.Equal(7, days.Length);
        AssertDay(days[0], Label(6), 0, 2, 0, 0m);
        AssertDay(days[1], Label(5), 0, 0, 0, 0m);
        AssertDay(days[2], Label(4), 0, 0, 0, 0m);
        AssertDay(days[3], Label(3), 1, 0, 1, 2.5m);
        AssertDay(days[4], Label(2), 0, 0, 0, 0m);
        AssertDay(days[5], Label(1), 0, 0, 0, 0m);
        AssertDay(days[6], Label(0), 2, 1, 0, 1.75m);
    }

    /// <summary>Thirty days: 30 buckets, oldest first; a run 20 days ago is included, one 30 days ago is outside; an empty tenant is all zeros.</summary>
    [Fact]
    public async Task Daily_ThirtyDays_IncludesOlderDaysAndEmptyTenantIsZeros()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: true);
        var tenant = pair.Tenant;
        var empty = pair.Other!;
        var (_, version) = await SeedProjectWorkflowAsync(tenant.TenantId, tenant.Users["Admin"]);
        await AddRunAsync(tenant.TenantId, version, "Completed", NoonDaysAgo(20));
        await AddRunAsync(tenant.TenantId, version, "Completed", NoonDaysAgo(30));
        await AddCostAsync(tenant.TenantId, null, 4m, NoonDaysAgo(29));
        using var client = await tenant.ClientAsync(_factory, "Admin");
        using var emptyClient = await empty.ClientAsync(_factory, "Admin");

        var days = await DaysAsync(client, "?days=30");
        var emptyDays = await DaysAsync(emptyClient, "?days=30");

        Assert.Equal(30, days.Length);
        AssertDay(days[0], Label(29), 0, 0, 0, 4m);
        AssertDay(days[9], Label(20), 1, 0, 0, 0m);
        Assert.Equal(1, days.Sum(d => d.GetProperty("completed").GetInt32()));
        Assert.Equal(30, emptyDays.Length);
        Assert.All(emptyDays, d => AssertDay(d, d.GetProperty("date").GetString()!, 0, 0, 0, 0m));
    }

    /// <summary>
    /// Project filter and tenant isolation. Project A: Completed today x1, cost today 1 (attributed to A). Project B:
    /// Failed today x2, cost today 3 (attributed to B). Tenant-wide cost with no project: 0.25 today. projectId=A shows
    /// Completed 1, cost 1; projectId=B shows Failed 2, cost 3; tenant-wide shows 1 / 2 / 4.25. A second tenant's rows
    /// (Completed x5, cost 100) appear in none of them.
    /// </summary>
    [Fact]
    public async Task Daily_ProjectFilter_ScopesRunsAndCost_AndOtherTenantIsIsolated()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: true);
        var tenant = pair.Tenant;
        var other = pair.Other!;
        var admin = tenant.Users["Admin"];
        var (projectA, versionA) = await SeedProjectWorkflowAsync(tenant.TenantId, admin);
        var (projectB, versionB) = await SeedProjectWorkflowAsync(tenant.TenantId, admin);
        var (_, otherVersion) = await SeedProjectWorkflowAsync(other.TenantId, other.Users["Admin"]);
        await AddRunAsync(tenant.TenantId, versionA, "Completed", NoonDaysAgo(0));
        for (var i = 0; i < 2; i++) { await AddRunAsync(tenant.TenantId, versionB, "Failed", NoonDaysAgo(0)); }
        await AddCostAsync(tenant.TenantId, projectA, 1m, NoonDaysAgo(0));
        await AddCostAsync(tenant.TenantId, projectB, 3m, NoonDaysAgo(0));
        await AddCostAsync(tenant.TenantId, null, 0.25m, NoonDaysAgo(0));
        for (var i = 0; i < 5; i++) { await AddRunAsync(other.TenantId, otherVersion, "Completed", NoonDaysAgo(0)); }
        await AddCostAsync(other.TenantId, null, 100m, NoonDaysAgo(0));
        using var client = await tenant.ClientAsync(_factory, "Admin");

        var forA = await DaysAsync(client, $"?projectId={projectA}");
        var forB = await DaysAsync(client, $"?days=7&projectId={projectB}");
        var wide = await DaysAsync(client, string.Empty);

        AssertDay(forA[6], Label(0), 1, 0, 0, 1m);
        AssertDay(forB[6], Label(0), 0, 2, 0, 3m);
        AssertDay(wide[6], Label(0), 1, 2, 0, 4.25m);
    }

    /// <summary>
    /// Access: a member of project A (Author) sees A's data and gets 404 for project B (which exists in the tenant but
    /// where they are not a member), identical to the 404 for an unknown project; without projectId they see only
    /// A's runs, not B's. Another tenant's project is also the same 404.
    /// </summary>
    [Fact]
    public async Task Daily_UnreachableProject_Is404SameAsUnknown_AndUnfilteredFollowsAccess()
    {
        await using var pair = await TenantPair.AcquireAsync(withOther: true);
        var tenant = pair.Tenant;
        var foreign = pair.Other!;
        var admin = tenant.Users["Admin"];
        var (projectA, versionA) = await SeedProjectWorkflowAsync(tenant.TenantId, admin);
        var (projectB, versionB) = await SeedProjectWorkflowAsync(tenant.TenantId, admin);
        var (foreignProject, _) = await SeedProjectWorkflowAsync(foreign.TenantId, foreign.Users["Admin"]);
        await ExecAsync(
            "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectA), ("@U", tenant.Users["Author"]), ("@T", tenant.TenantId));
        await AddRunAsync(tenant.TenantId, versionA, "Completed", NoonDaysAgo(0));
        for (var i = 0; i < 3; i++) { await AddRunAsync(tenant.TenantId, versionB, "Completed", NoonDaysAgo(0)); }
        using var author = await tenant.ClientAsync(_factory, "Author");

        var own = await DaysAsync(author, $"?projectId={projectA}");
        var unfiltered = await DaysAsync(author, string.Empty);
        var hidden = await author.GetAsync($"/api/v1/dashboard/daily?projectId={projectB}");
        var unknown = await author.GetAsync($"/api/v1/dashboard/daily?projectId={Guid.NewGuid()}");
        var foreignResponse = await author.GetAsync($"/api/v1/dashboard/daily?projectId={foreignProject}");

        AssertDay(own[6], Label(0), 1, 0, 0, 0m);
        AssertDay(unfiltered[6], Label(0), 1, 0, 0, 0m);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);
        var hiddenBody = await hidden.Content.ReadAsStringAsync();
        Assert.Equal(
            JsonDocument.Parse(hiddenBody).RootElement.GetProperty("title").GetString(),
            JsonDocument.Parse(await unknown.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        Assert.DoesNotContain(projectB.ToString(), hiddenBody, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Validation and authorization: days other than 7 or 30 is 400; a persona-less member gets 403; the default is 7 buckets.</summary>
    [Theory]
    [InlineData("?days=0")]
    [InlineData("?days=8")]
    [InlineData("?days=-7")]
    [InlineData("?days=90")]
    public async Task Daily_BadDays_Is400(string query)
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");

        var response = await client.GetAsync("/api/v1/dashboard/daily" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>The route requires runs.view, like the summary.</summary>
    [Fact]
    public async Task Daily_RequiresRunsView()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, PersonaTenant.None);

        var response = await client.GetAsync("/api/v1/dashboard/daily");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
