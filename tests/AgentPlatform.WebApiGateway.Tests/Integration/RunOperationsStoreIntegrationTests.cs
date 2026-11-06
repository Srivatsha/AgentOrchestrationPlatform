// File: RunOperationsStoreIntegrationTests.cs
// The real persistence added for run operations (component-technical-specification.md section 22),
// against the real database: SqlRunListStore (filters, enriched rows, soft-deleted workflows) and the
// new EfWorkflowRunRepository operations (dispatch claim, queued cancel, cancellation requests, stored
// input). These are the same queries the live stack runs; the unit tests use hand-written fakes of them.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-database tests of the run list store and the new run repository operations.</summary>
public sealed class RunOperationsStoreIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private Guid _tenantId;
    private Guid _userId;

    /// <summary>Builds the production container and a throwaway tenant and user.</summary>
    public async Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        (_tenantId, _userId) = await TestSupport.CreateTestTenantAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _root.DisposeAsync();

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

    private sealed record Seeded(Guid WorkflowId, Guid VersionId);

    private async Task<Seeded> SeedWorkflowAsync(string name, bool deleted = false)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, DeletedAt)
            VALUES (@W, @T, @N, 'store test', @U, SYSUTCDATETIME(), CASE WHEN @Del = 1 THEN SYSUTCDATETIME() ELSE NULL END);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 3, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", _tenantId), ("@N", $"{name} {workflowId:N}"), ("@U", _userId), ("@V", versionId), ("@Del", deleted ? 1 : 0));
        return new Seeded(workflowId, versionId);
    }

    private async Task<Guid> SeedRunAsync(Seeded wf, string status, string? input = "{\"a\":1}", Guid? rerunOf = null, DateTime? startedAt = null)
    {
        var runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt, RerunOfRunId)
            VALUES (@R, @T, @V, NULL, @S, @R_s, @Started, NULL, @Rerun);
            IF @I IS NOT NULL INSERT INTO execution.RunInputs (RunId, InputPayloadJson) VALUES (@R, @I);",
            ("@R", runId), ("@R_s", runId.ToString()), ("@T", _tenantId), ("@V", wf.VersionId), ("@S", status), ("@I", input),
            ("@Started", (object?)startedAt ?? DateTime.UtcNow), ("@Rerun", rerunOf));
        return runId;
    }

    // ------------------------------------------------------------------ SqlRunListStore

    /// <summary>The list returns enriched rows (names, version number, trigger, rerun link) and honours the status, workflow and time filters.</summary>
    [Fact]
    public async Task List_EnrichesRows_AndFilters()
    {
        var store = new SqlRunListStore(TestSupport.ConnectionString);
        var tenant = new TenantId(_tenantId);
        var wf = await SeedWorkflowAsync("Listed");
        var other = await SeedWorkflowAsync("Other");
        var source = await SeedRunAsync(wf, "Completed", startedAt: DateTime.UtcNow.AddHours(-3));
        var rerun = await SeedRunAsync(wf, "Cancelled", rerunOf: source, startedAt: DateTime.UtcNow.AddHours(-1));
        await SeedRunAsync(other, "Running", startedAt: DateTime.UtcNow.AddMinutes(-5));

        var byWorkflow = await store.ListAsync(tenant, new RunListFilter(WorkflowId: wf.WorkflowId), 50, 0);
        var cancelled = await store.ListAsync(tenant, new RunListFilter(WorkflowId: wf.WorkflowId, Status: RunStatus.Cancelled), 50, 0);
        var recent = await store.ListAsync(tenant, new RunListFilter(WorkflowId: wf.WorkflowId, FromUtc: DateTime.UtcNow.AddHours(-2)), 50, 0);

        Assert.Equal(2, byWorkflow.Count);
        var row = Assert.Single(cancelled);
        Assert.Equal(new RunId(rerun), row.RunId);
        Assert.StartsWith("Listed", row.Details!.WorkflowName, StringComparison.Ordinal);
        Assert.Equal(3, row.Details.WorkflowVersionNumber);
        Assert.Equal("Manual", row.Details.TriggerType);
        Assert.Equal(source, row.Details.RerunOfRunId);
        Assert.False(row.Details.WorkflowDeleted);
        Assert.Single(recent);
    }

    /// <summary>Another tenant sees none of this tenant's rows, details or non-final ids.</summary>
    [Fact]
    public async Task List_IsTenantScoped()
    {
        var store = new SqlRunListStore(TestSupport.ConnectionString);
        var wf = await SeedWorkflowAsync("Scoped");
        var runId = await SeedRunAsync(wf, "Running");
        var stranger = new TenantId(Guid.NewGuid());

        Assert.Empty(await store.ListAsync(stranger, new RunListFilter(), 50, 0));
        Assert.Null(await store.GetDetailsAsync(new RunId(runId), stranger));
        Assert.DoesNotContain(new RunId(runId), await store.ListNonTerminalRunIdsAsync(stranger, new RunListFilter(), 500));
        Assert.Contains(new RunId(runId), await store.ListNonTerminalRunIdsAsync(new TenantId(_tenantId), new RunListFilter(WorkflowId: wf.WorkflowId), 500));
    }

    /// <summary>Details carry the stored input and the cancellation fact once a request is recorded.</summary>
    [Fact]
    public async Task Details_CarryInput_AndCancellationRequested()
    {
        var store = new SqlRunListStore(TestSupport.ConnectionString);
        var wf = await SeedWorkflowAsync("Detailed");
        var runId = await SeedRunAsync(wf, "Running", input: "{\"hello\":\"world\"}");
        await ExecAsync("INSERT INTO execution.RunCancellationRequests (RunId, RequestedBy, Reason) VALUES (@R, @U, 'because');", ("@R", runId), ("@U", _userId));

        var details = await store.GetDetailsAsync(new RunId(runId), new TenantId(_tenantId));

        Assert.NotNull(details);
        Assert.Equal("{\"hello\":\"world\"}", details!.InputPayloadJson);
        Assert.True(details.CancellationRequested);
        Assert.NotNull(details.CancellationRequestedAt);
    }

    /// <summary>
    /// Soft delete decision: a run of a deleted workflow stays listed, still shows the workflow's name, and is
    /// marked deleted so run-again can refuse it with a clear error.
    /// </summary>
    [Fact]
    public async Task Rows_OfASoftDeletedWorkflow_StillShowItsName_AndAreMarkedDeleted()
    {
        var store = new SqlRunListStore(TestSupport.ConnectionString);
        var wf = await SeedWorkflowAsync("Gone", deleted: true);
        var runId = await SeedRunAsync(wf, "Completed");

        var rows = await store.ListAsync(new TenantId(_tenantId), new RunListFilter(WorkflowId: wf.WorkflowId), 50, 0);
        var details = await store.GetDetailsAsync(new RunId(runId), new TenantId(_tenantId));

        Assert.StartsWith("Gone", Assert.Single(rows).Details!.WorkflowName, StringComparison.Ordinal);
        Assert.True(details!.WorkflowDeleted);
    }

    // ------------------------------------------------------------------ EfWorkflowRunRepository

    private async Task WithRepositoryAsync(Func<IWorkflowRunRepository, Task> body) =>
        await TestSupport.RunAsTenantAsync(_root, _tenantId, scoped => body(scoped.GetRequiredService<IWorkflowRunRepository>()));

    /// <summary>Dispatch claims a Queued run once; a second claim, or a claim after a cancel request, gets nothing.</summary>
    [Fact]
    public async Task TryClaimForDispatch_ClaimsOnce_AndNeverAfterACancelRequest()
    {
        var wf = await SeedWorkflowAsync("Claim");
        var claimable = await SeedRunAsync(wf, "Queued");
        var cancelled = await SeedRunAsync(wf, "Queued");

        await WithRepositoryAsync(async repo =>
        {
            Assert.True(await repo.TryClaimForDispatchAsync(new RunId(claimable)));
            Assert.False(await repo.TryClaimForDispatchAsync(new RunId(claimable)));

            Assert.True(await repo.RecordCancellationRequestAsync(new RunId(cancelled), new UserId(_userId), "stop"));
            Assert.False(await repo.TryClaimForDispatchAsync(new RunId(cancelled)));
        });
    }

    /// <summary>A still-Queued run is cancelled directly; a run already past Queued is not touched.</summary>
    [Fact]
    public async Task TryCancelQueued_OnlyCancelsAQueuedRun()
    {
        var wf = await SeedWorkflowAsync("CancelQueued");
        var queued = await SeedRunAsync(wf, "Queued");
        var running = await SeedRunAsync(wf, "Running");

        await WithRepositoryAsync(async repo =>
        {
            Assert.True(await repo.TryCancelQueuedAsync(new RunId(queued), DateTime.UtcNow));
            Assert.False(await repo.TryCancelQueuedAsync(new RunId(queued), DateTime.UtcNow));
            Assert.False(await repo.TryCancelQueuedAsync(new RunId(running), DateTime.UtcNow));
            Assert.Equal(RunStatus.Cancelled, (await repo.GetByIdAsync(new RunId(queued), new TenantId(_tenantId)))!.Status);
            Assert.Equal(RunStatus.Running, (await repo.GetByIdAsync(new RunId(running), new TenantId(_tenantId)))!.Status);
        });
    }

    /// <summary>A cancellation request is recorded once (a repeat is a no-op) and then reads back as requested.</summary>
    [Fact]
    public async Task RecordCancellationRequest_IsOnce_AndReadsBack()
    {
        var wf = await SeedWorkflowAsync("Requested");
        var runId = new RunId(await SeedRunAsync(wf, "Running"));

        await WithRepositoryAsync(async repo =>
        {
            Assert.False(await repo.IsCancellationRequestedAsync(runId));
            Assert.True(await repo.RecordCancellationRequestAsync(runId, new UserId(_userId), "first"));
            Assert.False(await repo.RecordCancellationRequestAsync(runId, new UserId(_userId), "second"));
            Assert.True(await repo.IsCancellationRequestedAsync(runId));
        });
    }

    /// <summary>The stored input is returned for the owning tenant only.</summary>
    [Fact]
    public async Task GetInputPayload_IsTenantScoped()
    {
        var wf = await SeedWorkflowAsync("Input");
        var runId = new RunId(await SeedRunAsync(wf, "Completed", input: "{\"stored\":true}"));
        var withoutInput = new RunId(await SeedRunAsync(wf, "Completed", input: null));

        await WithRepositoryAsync(async repo =>
        {
            Assert.Equal("{\"stored\":true}", await repo.GetInputPayloadAsync(runId, new TenantId(_tenantId)));
            Assert.Null(await repo.GetInputPayloadAsync(runId, new TenantId(Guid.NewGuid())));
            Assert.Null(await repo.GetInputPayloadAsync(withoutInput, new TenantId(_tenantId)));
        });
    }

    /// <summary>A rerun row written through the repository links back to its source.</summary>
    [Fact]
    public async Task Insert_PersistsTheRerunLink()
    {
        var wf = await SeedWorkflowAsync("Linked");
        var source = await SeedRunAsync(wf, "Completed");
        var run = new WorkflowRun(RunId.New(), new TenantId(_tenantId), new WorkflowVersionId(wf.VersionId), triggerId: null, rerunOfRunId: source);

        await WithRepositoryAsync(async repo =>
        {
            await repo.InsertAsync(run, "{\"again\":1}");
            var stored = await repo.GetByIdAsync(run.RunId, new TenantId(_tenantId));
            Assert.Equal(source, stored!.RerunOfRunId);
            Assert.Equal("{\"again\":1}", await repo.GetInputPayloadAsync(run.RunId, new TenantId(_tenantId)));
        });
    }
}
