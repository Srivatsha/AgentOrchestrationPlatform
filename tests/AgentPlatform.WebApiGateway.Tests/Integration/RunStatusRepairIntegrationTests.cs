// File: RunStatusRepairIntegrationTests.cs
// The one-off run-status repair (build-run-status-sync) against real implementations: the real
// SqlRunStatusRepairStore over the real execution.RunHistory table, and the real
// DurableTaskWorkflowRunDispatcher over a REAL Durable Task engine (a private schema with a tiny worker
// that finishes, cancels, faults or waits, so the engine states being repaired are real, not scripted).
// Also pins the terminal guard of the Gateway's own status write against the real database.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence;
using DurableTask.Core;
using DurableTask.Core.Serializing;
using DurableTask.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>A tiny orchestration whose input chooses how it ends, registered under the Runner's real name and version.</summary>
public sealed class ScriptedRunOrchestration : TaskOrchestration<Dictionary<string, object>, string>
{
    /// <inheritdoc />
    public override async Task<Dictionary<string, object>> RunTask(OrchestrationContext context, string input)
    {
        switch (input)
        {
            case "ok": return new Dictionary<string, object> { ["Succeeded"] = true, ["FinalNodeId"] = "end" };
            case "cancel": return new Dictionary<string, object> { ["Succeeded"] = false, ["Cancelled"] = true };
            case "throw": throw new InvalidOperationException("scripted fault");
            default:
                await new TaskCompletionSource<string>().Task;
                return new Dictionary<string, object>();
        }
    }
}

/// <summary>Repair behaviour against a real database and a real task hub.</summary>
public sealed class RunStatusRepairIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private Guid _tenantId;
    private Guid _userId;
    private SqlOrchestrationService _service = null!;
    private TaskHubWorker _worker = null!;
    private TaskHubClient _client = null!;
    private DurableTaskWorkflowRunDispatcher _engine = null!;
    private Guid _versionId;
    private TestSupport.IsolationLock _lock = null!;

    /// <summary>
    /// Takes the fixed Test Settings tenant (its runs sit Running or Queued on purpose, which the shared-tenant janitor would cancel, and the repair counts stuck
    /// rows), then starts the private task hub and its scripted worker, and seeds a workflow version.
    /// </summary>
    public async Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        _lock = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);
        (_tenantId, _userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAuthor);

        var schema = "rs" + Guid.NewGuid().ToString("N")[..10];
        _service = new SqlOrchestrationService(new SqlOrchestrationServiceSettings(TestSupport.ConnectionString, schema, schema));
        // Up to three tries: creating the schema is a long run of DDL that can time out or deadlock on the loaded shared database (idempotent).
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DtfSchemaGate.RunAsync(() => _service.CreateIfNotExistsAsync());
                break;
            }
            catch (Exception) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }
        }

        _worker = new TaskHubWorker(_service);
        _worker.AddTaskOrchestrations(new ObjectCreator<TaskOrchestration>[]
        {
            new NameValueObjectCreator<TaskOrchestration>(IWorkflowRunDispatcher.OrchestrationName, IWorkflowRunDispatcher.OrchestrationVersion, new ScriptedRunOrchestration())
        });
        await _worker.StartAsync();
        _client = new TaskHubClient(_service, new JsonDataConverter(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }));
        _engine = new DurableTaskWorkflowRunDispatcher(_client);

        var workflowId = Guid.NewGuid();
        _versionId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@W, @T, @N, 'repair test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", _tenantId), ("@N", $"repair {workflowId:N}"), ("@U", _userId), ("@V", _versionId));
    }

    /// <summary>Stops the worker and removes the private task hub.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Stop the worker.
    /// 2. Drop this test's own private schema (random "rs" name, never shared) with up to three tries, and never fail the test on it:
    ///    the schema drop is a long run of DDL that timed out on the loaded shared database after the test had already passed, and a
    ///    leftover private schema harms nothing.
    /// 3. Dispose the service provider.
    /// </remarks>
    public async Task DisposeAsync()
    {
        await _worker.StopAsync(true);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await DtfSchemaGate.RunAsync(() => _service.DeleteAsync());
                break;
            }
            catch (Exception) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }
            catch (Exception)
            {
                // Cleanup only.
            }
        }

        await _root.DisposeAsync();
        await _lock.DisposeAsync();
    }

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<Guid> SeedRunAsync(string status, DateTime? startedAt = null)
    {
        var runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, @S, @R_s, COALESCE(@Started, SYSUTCDATETIME()), CASE WHEN @S IN ('Completed','Failed','Cancelled') THEN SYSUTCDATETIME() ELSE NULL END);",
            ("@R", runId), ("@R_s", runId.ToString()), ("@T", _tenantId), ("@V", _versionId), ("@S", status), ("@Started", startedAt));
        return runId;
    }

    private async Task StartInstanceAsync(Guid runId, string script) =>
        await _client.CreateOrchestrationInstanceAsync(IWorkflowRunDispatcher.OrchestrationName, IWorkflowRunDispatcher.OrchestrationVersion, runId.ToString(), script);

    private async Task WaitForEngineAsync(Guid runId)
    {
        var state = await _client.WaitForOrchestrationAsync(new OrchestrationInstance { InstanceId = runId.ToString() }, TimeSpan.FromSeconds(180), CancellationToken.None);
        Assert.NotNull(state);
    }

    private static async Task<(string Status, DateTime? CompletedAt, int Outputs, DateTime? StartedAt)> ReadAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.Status, r.CompletedAt, (SELECT COUNT(*) FROM execution.RunOutputs o WHERE o.RunId = r.RunId), r.StartedAt FROM execution.RunHistory r WHERE r.RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1), reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3));
    }

    private RunStatusRepairService NewService()
    {
        var store = new SqlRunStatusRepairStore(TestSupport.ConnectionString);
        return new RunStatusRepairService(store, _engine, store, NullLogger<RunStatusRepairService>.Instance);
    }

    /// <summary>
    /// Rows stuck non-final while the engine finished: a dry run reports and changes nothing; applying moves exactly those
    /// rows to the engine's final status with the engine's completion time; a second pass changes nothing; rows that
    /// are still running, have no instance, or were already final are never touched.
    /// </summary>
    [Fact]
    public async Task Repair_DryRunReports_ApplyFixesOnlyStuckRows_AndIsSafeToRunTwice()
    {
        var completed = await SeedRunAsync("Running");
        var cancelled = await SeedRunAsync("Paused");
        var faulted = await SeedRunAsync("Queued");
        var terminated = await SeedRunAsync("Running");
        var stillGoing = await SeedRunAsync("Running");
        var noInstance = await SeedRunAsync("Running");
        var alreadyFinal = await SeedRunAsync("Failed");

        await StartInstanceAsync(completed, "ok");
        await StartInstanceAsync(cancelled, "cancel");
        await StartInstanceAsync(faulted, "throw");
        await StartInstanceAsync(terminated, "wait");
        await StartInstanceAsync(stillGoing, "wait");
        await StartInstanceAsync(alreadyFinal, "ok");
        await WaitForEngineAsync(completed);
        await WaitForEngineAsync(cancelled);
        await WaitForEngineAsync(faulted);
        await _client.TerminateInstanceAsync(new OrchestrationInstance { InstanceId = terminated.ToString() }, "operator");
        await WaitForEngineAsync(terminated);
        var engineDone = (await _client.GetOrchestrationStateAsync(completed.ToString()))!.CompletedTime;

        var dry = await NewService().RunAsync(apply: false, max: 100_000);

        Assert.False(dry.Applied);
        Assert.Equal(RepairAction.WouldUpdate, dry.Entries.Single(e => e.RunId.Value == completed).Action);
        Assert.Equal("Running", (await ReadAsync(completed)).Status);
        Assert.Equal("Paused", (await ReadAsync(cancelled)).Status);

        var applied = await NewService().RunAsync(apply: true, max: 100_000);

        var completedRow = await ReadAsync(completed);
        Assert.Equal(("Completed", 1), (completedRow.Status, completedRow.Outputs));
        Assert.Equal("Cancelled", (await ReadAsync(cancelled)).Status);
        Assert.Equal("Failed", (await ReadAsync(faulted)).Status);
        Assert.Equal("Failed", (await ReadAsync(terminated)).Status);
        Assert.Equal("Running", (await ReadAsync(stillGoing)).Status);
        Assert.Equal("Running", (await ReadAsync(noInstance)).Status);
        Assert.Equal("Failed", (await ReadAsync(alreadyFinal)).Status);
        Assert.Equal(RepairAction.Updated, applied.Entries.Single(e => e.RunId.Value == completed).Action);
        Assert.Equal(RepairAction.StillRunning, applied.Entries.Single(e => e.RunId.Value == stillGoing).Action);
        Assert.Equal(RepairAction.NoEngineInstance, applied.Entries.Single(e => e.RunId.Value == noInstance).Action);
        Assert.DoesNotContain(applied.Entries, e => e.RunId.Value == alreadyFinal);

        // The row carries the time the engine finished the run, not the time of the repair.
        var recorded = (await ReadAsync(completed)).CompletedAt!.Value;
        Assert.True(Math.Abs((recorded - engineDone).TotalSeconds) < 2, $"CompletedAt {recorded:O} is not the engine's {engineDone:O}.");

        var again = await NewService().RunAsync(apply: true, max: 100_000);
        Assert.Equal(0, again.Entries.Count(e => e.Action == RepairAction.Updated && new[] { completed, cancelled, faulted, terminated }.Contains(e.RunId.Value)));
        Assert.DoesNotContain(again.Entries, e => e.RunId.Value == completed);
        Assert.Equal("Completed", (await ReadAsync(completed)).Status);
    }

    /// <summary>The Gateway's own status write refuses a row that is already final, so a stale observation cannot move it back.</summary>
    [Fact]
    public async Task GatewayStatusWrite_NeverOverwritesAFinalRow()
    {
        var runId = await SeedRunAsync("Completed");
        var tenant = new TenantId(_tenantId);

        await TestSupport.RunAsTenantAsync(_root, _tenantId, async scoped =>
        {
            var repository = scoped.GetRequiredService<IWorkflowRunRepository>();
            var stale = new WorkflowRun(new RunId(runId), tenant, new WorkflowVersionId(_versionId), null, RunStatus.Running, DateTime.UtcNow, null);
            await repository.UpdateStatusAsync(stale, null);
            var asFailed = new WorkflowRun(new RunId(runId), tenant, new WorkflowVersionId(_versionId), null, RunStatus.Failed, DateTime.UtcNow, DateTime.UtcNow);
            await repository.UpdateStatusAsync(asFailed, "{\"late\":true}");
        });

        var row = await ReadAsync(runId);
        Assert.Equal("Completed", row.Status);
        Assert.Equal(0, row.Outputs);
    }

    /// <summary>
    /// Genuinely concurrent: writers parked on one gate and released together race on one Running row - two final
    /// writes through the Gateway repository (Completed, Failed), a repair-store final write (Cancelled), and stale
    /// unfinished writes. Exactly one final status wins, with exactly its own output, and nothing moves it afterwards.
    /// </summary>
    [Fact]
    public async Task GatewayStatusWrites_RacingEachOther_LeaveOneFinalStatusWithItsOwnOutput()
    {
        var tenant = new TenantId(_tenantId);
        var repairStore = new SqlRunStatusRepairStore(TestSupport.ConnectionString);

        for (var round = 0; round < 10; round++)
        {
            var runId = await SeedRunAsync("Running");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            Task Gateway(RunStatus status, string? output) => Task.Run(async () =>
            {
                await gate.Task;
                await TestSupport.RunAsTenantAsync(_root, _tenantId, scoped =>
                    scoped.GetRequiredService<IWorkflowRunRepository>().UpdateStatusAsync(
                        new WorkflowRun(new RunId(runId), tenant, new WorkflowVersionId(_versionId), null, status, DateTime.UtcNow, WorkflowRun.IsTerminalStatus(status) ? DateTime.UtcNow : null),
                        output));
            });

            var writers = new List<Task>
            {
                Gateway(RunStatus.Completed, "{\"who\":\"Completed\"}"),
                Gateway(RunStatus.Failed, "{\"who\":\"Failed\"}"),
                Task.Run(async () =>
                {
                    await gate.Task;
                    await repairStore.ApplyFinalAsync(new StuckRun(new RunId(runId), tenant, RunStatus.Running),
                        new EngineRunObservation(RunStatus.Cancelled, "{\"who\":\"Cancelled\"}", null, DateTime.UtcNow), CancellationToken.None);
                }),
                Gateway(RunStatus.Running, null),
                Gateway(RunStatus.Paused, null),
                Gateway(RunStatus.Retrying, null),
            };

            await Task.Delay(50);
            gate.SetResult();
            await Task.WhenAll(writers);

            var row = await ReadAsync(runId);
            Assert.Contains(row.Status, new[] { "Completed", "Failed", "Cancelled" });
            Assert.Equal(1, row.Outputs);
            Assert.NotNull(row.CompletedAt);
            Assert.Equal("{\"who\":\"" + row.Status + "\"}", await ReadOutputAsync(runId));
        }
    }

    private static async Task<string?> ReadOutputAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT OutputPayloadJson FROM execution.RunOutputs WHERE RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        return (string?)await command.ExecuteScalarAsync();
    }

    /// <summary>
    /// A Gateway final write keeps the Runner's true StartedAt (COALESCE: never overwritten, never NULL),
    /// and fills a CompletedAt the row never had.
    /// </summary>
    [Fact]
    public async Task GatewayStatusWrite_KeepsTheRunnersTimes_AndFillsMissingOnes()
    {
        var runnerStart = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var runId = await SeedRunAsync("Running", startedAt: runnerStart);
        var tenant = new TenantId(_tenantId);
        var gatewayCompleted = DateTime.UtcNow;

        await TestSupport.RunAsTenantAsync(_root, _tenantId, scoped =>
            scoped.GetRequiredService<IWorkflowRunRepository>().UpdateStatusAsync(
                new WorkflowRun(new RunId(runId), tenant, new WorkflowVersionId(_versionId), null, RunStatus.Completed, DateTime.UtcNow.AddHours(5), gatewayCompleted), null));

        var row = await ReadAsync(runId);
        Assert.Equal("Completed", row.Status);
        Assert.Equal(runnerStart, row.StartedAt);
        Assert.NotNull(row.CompletedAt);
        Assert.True(Math.Abs((row.CompletedAt!.Value - gatewayCompleted).TotalSeconds) < 2);

        // A final write carrying NULL times must not blank the row's.
        var other = await SeedRunAsync("Running", startedAt: runnerStart);
        await TestSupport.RunAsTenantAsync(_root, _tenantId, scoped =>
            scoped.GetRequiredService<IWorkflowRunRepository>().UpdateStatusAsync(
                new WorkflowRun(new RunId(other), tenant, new WorkflowVersionId(_versionId), null, RunStatus.Failed, null, null), null));
        var otherRow = await ReadAsync(other);
        Assert.Equal("Failed", otherRow.Status);
        Assert.Equal(runnerStart, otherRow.StartedAt);
    }

    /// <summary>Both Gateway-side writers refuse a non-final status in SQL itself: the row is left exactly as it was.</summary>
    [Theory]
    [InlineData(RunStatus.Queued)]
    [InlineData(RunStatus.Dispatched)]
    [InlineData(RunStatus.Running)]
    [InlineData(RunStatus.Paused)]
    [InlineData(RunStatus.Retrying)]
    public async Task GatewayWriters_RefuseANonFinalStatus_InSql(RunStatus nonFinal)
    {
        var runId = await SeedRunAsync("Paused");
        var tenant = new TenantId(_tenantId);

        await TestSupport.RunAsTenantAsync(_root, _tenantId, scoped =>
            scoped.GetRequiredService<IWorkflowRunRepository>().UpdateStatusAsync(
                new WorkflowRun(new RunId(runId), tenant, new WorkflowVersionId(_versionId), null, nonFinal, DateTime.UtcNow, null), "{\"x\":1}"));
        var changed = await new SqlRunStatusRepairStore(TestSupport.ConnectionString).ApplyFinalAsync(
            new StuckRun(new RunId(runId), tenant, RunStatus.Paused), new EngineRunObservation(nonFinal, "{\"x\":1}", null, null));

        Assert.False(changed);
        var row = await ReadAsync(runId);
        Assert.Equal("Paused", row.Status);
        Assert.Null(row.CompletedAt);
        Assert.Equal(0, row.Outputs);
    }

    /// <summary>
    /// --max counts only actionable rows: head rows that are still running (or have no engine instance) are skipped
    /// without using the budget, so repeated max=1 passes still reach and repair the rows behind them.
    /// </summary>
    [Fact]
    public async Task Repair_Max_ProgressesPastStillRunningAndNoInstanceHeadRows()
    {
        var oldest = DateTime.UtcNow.AddYears(-30);
        var headRunning1 = await SeedRunAsync("Running", oldest);
        var headRunning2 = await SeedRunAsync("Running", oldest.AddMinutes(1));
        var headNoInstance = await SeedRunAsync("Running", oldest.AddMinutes(2));
        var behind1 = await SeedRunAsync("Running", oldest.AddMinutes(3));
        var behind2 = await SeedRunAsync("Running", oldest.AddMinutes(4));
        await StartInstanceAsync(headRunning1, "wait");
        await StartInstanceAsync(headRunning2, "wait");
        await StartInstanceAsync(behind1, "ok");
        await StartInstanceAsync(behind2, "ok");
        await WaitForEngineAsync(behind1);
        await WaitForEngineAsync(behind2);

        var first = await NewService().RunAsync(apply: true, max: 1);
        Assert.Equal(1, first.Count(RepairAction.Updated));
        Assert.Equal("Completed", (await ReadAsync(behind1)).Status);
        Assert.Equal("Running", (await ReadAsync(behind2)).Status);

        var second = await NewService().RunAsync(apply: true, max: 1);
        Assert.Equal(1, second.Count(RepairAction.Updated));
        Assert.Equal("Completed", (await ReadAsync(behind2)).Status);

        Assert.Equal("Running", (await ReadAsync(headRunning1)).Status);
        Assert.Equal("Running", (await ReadAsync(headRunning2)).Status);
        Assert.Equal("Running", (await ReadAsync(headNoInstance)).Status);
    }

    /// <summary>The same write still moves a non-final row to a final status and records its output, as before.</summary>
    [Fact]
    public async Task GatewayStatusWrite_StillFinalizesANonFinalRow()
    {
        var runId = await SeedRunAsync("Running");
        var tenant = new TenantId(_tenantId);

        await TestSupport.RunAsTenantAsync(_root, _tenantId, async scoped =>
        {
            var repository = scoped.GetRequiredService<IWorkflowRunRepository>();
            var done = new WorkflowRun(new RunId(runId), tenant, new WorkflowVersionId(_versionId), null, RunStatus.Completed, DateTime.UtcNow, DateTime.UtcNow);
            await repository.UpdateStatusAsync(done, "{\"ok\":true}");
        });

        var row = await ReadAsync(runId);
        Assert.Equal("Completed", row.Status);
        Assert.Equal(1, row.Outputs);
    }
}
