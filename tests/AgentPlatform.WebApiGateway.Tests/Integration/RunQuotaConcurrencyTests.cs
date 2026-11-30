// File: RunQuotaConcurrencyTests.cs
// Real-database races that fakes cannot show: concurrent starts against one tenant's quota, and two
// readers reconciling the same just-finished run. Both run through the production DI wiring and
// separate DI scopes, which is how real concurrent requests reach these classes.
// Both tests run in the fixed Test Settings tenant under FixedTestData.LockAsync (they change the quota and leave runs behind); the fixed Settings
// Author and Approver author and promote the workflow, and each test cancels the runs it made before the lock resets the tenant.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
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
using RegistryEnvironment = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName;
using RegistryUserId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId;
using RegistryWorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Concurrency tests for the run-start quota check and for status reconciliation.</summary>
public sealed class RunQuotaConcurrencyTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;

    /// <summary>Builds the real DI container.</summary>
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <summary>Disposes the DI container.</summary>
    public Task DisposeAsync()
    {
        _root.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Runs one raw statement against the shared test database.</summary>
    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Marks every still-active run of a workflow Cancelled, so the quota-sensitive fixed tenant is left with none of this test's runs counting.</summary>
    /// <param name="workflowId">The test's workflow.</param>
    /// <remarks>Steps: 1. Find the workflow's versions. 2. Set every non-terminal run of them to Cancelled (runs and their rows stay, no child row is deleted).</remarks>
    private static Task CancelRunsOfAsync(Guid workflowId) => ExecuteAsync(
        @"UPDATE execution.RunHistory SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME()
          WHERE WorkflowVersionId IN (SELECT WorkflowVersionId FROM registry.WorkflowVersions WHERE WorkflowId = @W)
            AND Status NOT IN ('Completed', 'Failed', 'Cancelled');",
        ("@W", workflowId));

    /// <summary>Creates one promoted workflow in the fixed Test Settings tenant (the caller holds its lock) and returns its ids.</summary>
    /// <remarks>Steps: 1. Use the fixed Settings Author as author and the fixed Settings Approver as the maker-checker approver. 2. Save and promote a workflow.</remarks>
    private async Task<(Guid TenantId, Guid WorkflowId, Guid VersionId)> SeedAsync()
    {
        var tenantId = FixedTestData.TestSettings;
        var authorId = FixedTestData.Users.SettingsAuthor;
        var workflowId = TestSupport.RegisterWorkflow(Guid.NewGuid()); // the stale-run janitor may cancel this process's own runs only
        var approverId = FixedTestData.Users.SettingsApprover;
        Guid versionId = default;

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var db = scoped.GetRequiredService<WorkflowRegistryDbContext>();
            db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
            {
                WorkflowId = workflowId,
                TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId),
                Name = $"QuotaConcurrency {workflowId:N}",
                CreatedBy = authorId,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var graph = new WorkflowGraphDocument(
                "start",
                new[] { new GraphNode("start", "terminal", "Start", new Dictionary<string, string>()) },
                Array.Empty<GraphEdge>());
            var version = await scoped.GetRequiredService<IWorkflowDefinitionStore>()
                .SaveDraftAsync(new RegistryWorkflowId(workflowId), graph, new RegistryUserId(authorId));
            await scoped.GetRequiredService<IPromotionService>()
                .PromoteAsync(version, RegistryEnvironment.Dev, new RegistryUserId(approverId));
            versionId = version.Value;
        });

        return (tenantId, workflowId, versionId);
    }

    /// <summary>
    /// Concurrent starts cannot overshoot the quota. Counting then inserting without holding
    /// anything lets every request see the same free slot and all of them insert.
    /// </summary>
    [Fact]
    public async Task ConcurrentStarts_AtAQuotaOfOne_StartExactlyOneRun()
    {
        await using var settings = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);
        var (tenantId, workflowId, _) = await SeedAsync();
        try
        {
            await ExecuteAsync("UPDATE tenancy.TenantQuotas SET MaxActiveRuns = 1 WHERE TenantId = @T;", ("@T", tenantId));

            var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                var started = false;
                await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
                {
                    try
                    {
                        await scoped.GetRequiredService<IWorkflowRunService>()
                            .StartRunAsync(new StartRunRequest(new WorkflowId(workflowId), "{}"), new TenantId(tenantId));
                        started = true;
                    }
                    catch (RunQuotaExceededException)
                    {
                    }
                });
                return started;
            })));

            Assert.Equal(1, outcomes.Count(started => started));
        }
        finally
        {
            await CancelRunsOfAsync(workflowId);
        }
    }

    /// <summary>
    /// Two readers reconciling the same finished run must both succeed. The loser of an output
    /// insert used to leave a failed entity tracked, so the next save on its request retried the
    /// duplicate, which is what turned a quota check into a 500.
    /// </summary>
    [Fact]
    public async Task ConcurrentReconciles_OfTheSameFinishedRun_BothSucceed_AndTheContextStaysUsable()
    {
        // The follow-up inserts leave non-terminal runs behind, which would count against a shared tenant's quota, so this runs in Test Settings under its
        // lock and cancels every run it made when it ends.
        await using var settings = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);
        var (tenantId, workflowId, versionId) = await SeedAsync();
        try
        {
            for (var attempt = 0; attempt < 25; attempt++)
            {
                var runId = RunId.New();
                var tenant = new TenantId(tenantId);
                await TestSupport.RunAsTenantAsync(_root, tenantId, scoped =>
                    scoped.GetRequiredService<IWorkflowRunRepository>().InsertAsync(new WorkflowRun(runId, tenant, new WorkflowVersionId(versionId), triggerId: null), "{}"));

                var reconcile = () => Task.Run(() => TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
                {
                    var repository = scoped.GetRequiredService<IWorkflowRunRepository>();
                    var run = (await repository.GetByIdAsync(runId, tenant))!;
                    run.ReconcileObservedStatus(RunStatus.Completed, DateTime.UtcNow);
                    await repository.UpdateStatusAsync(run, "{\"Succeeded\":true}");

                    // A later write on the same request must not trip over anything left behind.
                    await repository.InsertAsync(new WorkflowRun(RunId.New(), tenant, new WorkflowVersionId(versionId), triggerId: null), "{}");
                }));

                await Task.WhenAll(reconcile(), reconcile());
            }
        }
        finally
        {
            await CancelRunsOfAsync(workflowId);
        }
    }
}
