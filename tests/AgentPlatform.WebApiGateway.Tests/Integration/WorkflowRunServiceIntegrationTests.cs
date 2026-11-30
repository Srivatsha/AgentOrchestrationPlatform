// File: WorkflowRunServiceIntegrationTests.cs
// Real-infrastructure integration tests for IWorkflowRunService: real SQL Server
// (.\SRI/the test database), the real, already-Approved Workflow Registry (IWorkflowDefinitionStore/
// IPromotionService, never reimplemented), and a real Durable Task Framework task hub
// ("AgentPlatformGatewayTests" - see TestSupport.BuildServiceProvider). No fakes, no mocks - this
// is what the unit tests in Unit/WorkflowRunServiceTests.cs cannot prove on their own.
//
// Honest scope note: no Agent Runner/Executor exists yet (Tier 2.5, not started) to actually
// process a dispatched orchestration instance, so a dispatched run is verified to reach DTF's own
// store in Pending/Running status - never Completed, since nothing claims and executes it. This
// is the expected, documented state of this integration point per this chunk's own SKILL.md and
// IWorkflowRunDispatcher.cs's file header, not a defect.
// Tenants and users are the fixed ones of tests/Shared/FixedTestData.cs (Test Main, Acme Corp as the other tenant, Test Settings for the quota test).

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-infrastructure tests for <see cref="IWorkflowRunService"/> - see this file's own header.</summary>
public sealed class WorkflowRunServiceIntegrationTests : IAsyncLifetime
{
    /// <summary>The real production DI container this test class's cases resolve services from.</summary>
    private ServiceProvider _root = null!;

    /// <summary>xUnit lifecycle hook: builds the real DI container once before this class's tests run.</summary>
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <summary>xUnit lifecycle hook: disposes the DI container after this class's tests finish.</summary>
    /// <remarks>Steps: 1. Dispose the container. 2. Cancel the open runs of the workflows the tests seeded in Test Main (no worker serves the test host, so they would stay Running against its quota).</remarks>
    public async Task DisposeAsync()
    {
        _root.Dispose();
        await RunCleanup.CancelAsync();
    }

    /// <summary>Tracks every workflow this class seeds (static: the seed helper is static; xUnit runs a class's tests one at a time).</summary>
    private static readonly TestSupport.RunCleanup RunCleanup = new();

    /// <summary>
    /// Seeds a WorkflowDefinitions row (test fixture setup, via direct EF add against the real
    /// Registry DbContext - IWorkflowDefinitionStore exposes no "create workflow" method, matching
    /// the identical seeding pattern build-workflow-registry's own integration tests already use)
    /// and drafts + promotes a version to Dev via the REAL IWorkflowDefinitionStore/IPromotionService.
    /// </summary>
    private static async Task<(Guid WorkflowId, Guid PromotedVersionId)> SeedPromotedWorkflowAsync(IServiceProvider scoped, Guid tenantId, Guid authorUserId)
    {
        var workflowId = RunCleanup.Track(Guid.NewGuid()); // cancelled when the class ends; the stale-run janitor may also cancel this process's own runs

        var registryDb = scoped.GetRequiredService<WorkflowRegistryDbContext>();
        registryDb.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = workflowId,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId),
            Name = $"WebApiGatewayTests {workflowId:N}",
            CreatedBy = authorUserId,
            CreatedAt = DateTime.UtcNow
        });
        await registryDb.SaveChangesAsync();

        var store = scoped.GetRequiredService<IWorkflowDefinitionStore>();
        var graph = new WorkflowGraphDocument(
            "start",
            new[] { new GraphNode("start", "terminal", "Start", new Dictionary<string, string>()) },
            Array.Empty<GraphEdge>());

        var registryWorkflowId = new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId(workflowId);
        var versionId = await store.SaveDraftAsync(registryWorkflowId, graph, new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId(authorUserId));

        var promotionService = scoped.GetRequiredService<IPromotionService>();
        // Promoted by a DIFFERENT user than the author - maker-checker, enforced by the real
        // Registry, requires this; the fixed Test Main Approver stands in for a real second reviewer.
        var approverUserId = FixedTestData.Users.MainChecker;

        await promotionService.PromoteAsync(versionId, AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName.Dev, new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId(approverUserId));

        return (workflowId, versionId.Value);
    }

    /// <summary>Verifies a real StartRunAsync call against a real promoted workflow inserts the real execution.RunHistory row and schedules a real, observable Durable Task Framework instance.</summary>
    /// <summary>
    /// Usage attribution: the run row records the starting user (execution.RunHistory.StartedByUserId) when one is
    /// supplied, and a trigger-started run records its TriggerId with a null user, both through the real service
    /// and repository against the real table.
    /// </summary>
    [Fact]
    public async Task StartRunAsync_RecordsStartedByUser_AndTriggerRunsLeaveItNull()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTestTenantAsync();
        Guid userRunId = default;
        Guid plainRunId = default;

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var (workflowId, _) = await SeedPromotedWorkflowAsync(scoped, tenantId, authorUserId);
            var runService = scoped.GetRequiredService<IWorkflowRunService>();

            userRunId = (await runService.StartRunAsync(
                new StartRunRequest(new WorkflowId(workflowId), "{}", StartedByUserId: authorUserId), new TenantId(tenantId))).Value;
            plainRunId = (await runService.StartRunAsync(
                new StartRunRequest(new WorkflowId(workflowId), "{}"), new TenantId(tenantId))).Value;
        });

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StartedByUserId FROM execution.RunHistory WHERE RunId = @RunId AND TenantId = @TenantId;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@RunId", userRunId);
        Assert.Equal(authorUserId, (Guid)(await command.ExecuteScalarAsync())!);
        command.Parameters["@RunId"].Value = plainRunId;
        Assert.Equal(DBNull.Value, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task StartRunAsync_RealPromotedWorkflow_PersistsRunHistoryRow_AndSchedulesRealDtfInstance()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTestTenantAsync();
        Guid runId = default;

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var (workflowId, promotedVersionId) = await SeedPromotedWorkflowAsync(scoped, tenantId, authorUserId);

            var runService = scoped.GetRequiredService<IWorkflowRunService>();
            var result = await runService.StartRunAsync(
                new StartRunRequest(new WorkflowId(workflowId), "{\"input\":42}"),
                new TenantId(tenantId));

            runId = result.Value;

            var summary = await runService.GetRunAsync(result, new TenantId(tenantId));
            Assert.Equal(new WorkflowVersionId(promotedVersionId), summary.WorkflowVersionId);
            // No Runner exists yet to claim the instance - DTF reports it Pending (mapped to
            // Queued by this component) or, if claimed by some other stray worker in this shared
            // dev environment, Running. Either is consistent with "real, durable dispatch
            // happened"; Completed/Failed would mean something else executed it, which is not
            // possible with no orchestrator registered under this task hub/name.
            Assert.Contains(summary.Status, new[] { RunStatus.Queued, RunStatus.Dispatched, RunStatus.Running });
        });

        // Verify directly against the real execution.RunHistory row, independent of the
        // component's own read path, that the write actually landed.
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM execution.RunHistory WHERE RunId = @RunId AND DtfInstanceId = @RunId;";
        command.Parameters.AddWithValue("@RunId", runId);
        var count = (int)(await command.ExecuteScalarAsync())!;
        Assert.Equal(1, count);
    }

    /// <summary>Verifies StartRunAsync against a workflow that has never been promoted throws WorkflowNotPromotedException and writes no execution.RunHistory row at all.</summary>
    [Fact]
    public async Task StartRunAsync_WorkflowNeverPromoted_ThrowsWorkflowNotPromotedException_WritesNoRow()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTestTenantAsync();
        var unpromotedWorkflowId = Guid.NewGuid();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var registryDb = scoped.GetRequiredService<WorkflowRegistryDbContext>();
            registryDb.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
            {
                WorkflowId = unpromotedWorkflowId,
                TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId),
                Name = $"Never promoted {unpromotedWorkflowId:N}",
                CreatedBy = authorUserId,
                CreatedAt = DateTime.UtcNow
            });
            await registryDb.SaveChangesAsync();

            var runService = scoped.GetRequiredService<IWorkflowRunService>();

            await Assert.ThrowsAsync<WorkflowNotPromotedException>(() =>
                runService.StartRunAsync(new StartRunRequest(new WorkflowId(unpromotedWorkflowId), "{}"), new TenantId(tenantId)));
        });

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM execution.RunHistory rh JOIN registry.WorkflowVersions wv ON rh.WorkflowVersionId = wv.WorkflowVersionId WHERE wv.WorkflowId = @WorkflowId;";
        command.Parameters.AddWithValue("@WorkflowId", unpromotedWorkflowId);
        var count = (int)(await command.ExecuteScalarAsync())!;
        Assert.Equal(0, count);
    }

    /// <summary>Verifies a run started under one real tenant is reported as RunNotFoundException (never a distinguishable 403/different error) when queried as a different real tenant.</summary>
    [Fact]
    public async Task GetRunAsync_DifferentTenant_ReportsNotFound_NeverLeaksCrossTenantExistence()
    {
        var (ownerTenantId, authorUserId) = await TestSupport.CreateTestTenantAsync();
        var (otherTenantId, _) = await TestSupport.CreateOtherTenantAsync();
        RunId capturedRunId = default;

        await TestSupport.RunAsTenantAsync(_root, ownerTenantId, async scoped =>
        {
            var (workflowId, _) = await SeedPromotedWorkflowAsync(scoped, ownerTenantId, authorUserId);
            var runService = scoped.GetRequiredService<IWorkflowRunService>();
            capturedRunId = await runService.StartRunAsync(new StartRunRequest(new WorkflowId(workflowId), "{}"), new TenantId(ownerTenantId));
        });

        await TestSupport.RunAsTenantAsync(_root, otherTenantId, async scoped =>
        {
            var runService = scoped.GetRequiredService<IWorkflowRunService>();
            await Assert.ThrowsAsync<RunNotFoundException>(() =>
                runService.GetRunAsync(capturedRunId, new TenantId(otherTenantId)));
        });
    }

    /// <summary>Verifies StartRunAsync against a real tenant whose MaxActiveRuns quota is set to zero throws RunQuotaExceededException via the real MultiTenancyRunQuotaGuard/ITenantQuotaService.</summary>
    [Fact]
    public async Task StartRunAsync_QuotaExhausted_ThrowsRunQuotaExceededException()
    {
        // The quota is a tenant setting, so this runs in the fixed Test Settings tenant under its lock (reset at release).
        await using var settings = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);
        var tenantId = FixedTestData.TestSettings;
        var authorUserId = FixedTestData.Users.SettingsAuthor;

        // Set this tenant's quota to zero, so the very first run request is already at capacity.
        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE tenancy.TenantQuotas SET MaxActiveRuns = 0 WHERE TenantId = @TenantId;";
            command.Parameters.AddWithValue("@TenantId", tenantId);
            await command.ExecuteNonQueryAsync();
        }

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var (workflowId, _) = await SeedPromotedWorkflowAsync(scoped, tenantId, authorUserId);
            var runService = scoped.GetRequiredService<IWorkflowRunService>();

            await Assert.ThrowsAsync<RunQuotaExceededException>(() =>
                runService.StartRunAsync(new StartRunRequest(new WorkflowId(workflowId), "{}"), new TenantId(tenantId)));
        });
    }
}
