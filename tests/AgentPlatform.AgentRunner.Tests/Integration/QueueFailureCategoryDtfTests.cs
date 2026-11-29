// File: QueueFailureCategoryDtfTests.cs
// Owner fix B (2026-11-28) against the real thing: a performer run is run by the REAL WorkflowOrchestration over a real SQL-backed task hub (as RunFailureStatusDtfTests does), the recorded
// execution.RunHistory / execution.RunOutputs row is read back exactly as the queue consumer reads it, and the REAL QueueOutcomeMapper says what the queue item becomes:
//   a broken step (a binding that cannot resolve) in the middle of the run          -> System, the error category as reason code, retried (AllowRetry)
//   the End step itself failing (a reporting field of the wrong type, an unresolved Result binding) -> System, retried
//   an End step deliberately set to Failed, with or without a reason code           -> Business, never retried
//   a run started WITHOUT the FailureStopsRun flag (one already in flight from before step 15), a broken step then a broken End step: Completed with Succeeded=false and no declared failure
//   -> System, retried (this was the Business BUSINESS_FAILED misclassification the owner observed).
// Only the leaf test executors are doubles.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Application.Models;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>What a queue item becomes for each way a performer run can end badly.</summary>
public sealed class QueueFailureCategoryDtfTests : IClassFixture<CancellationHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly CancellationHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    /// <param name="fixture">The shared in-process host.</param>
    public QueueFailureCategoryDtfTests(CancellationHostFixture fixture) => _fx = fixture;

    /// <summary>Seeds a promoted workflow and a Queued run row for it.</summary>
    /// <param name="start">The start node id.</param>
    /// <param name="nodes">The nodes.</param>
    /// <param name="edges">The edges.</param>
    /// <returns>The run id and the workflow version id.</returns>
    private async Task<(Guid RunId, Guid VersionId)> SeedAsync(string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _fx.TenantId, ver);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        return (runId, ver);
    }

    /// <summary>Waits for the run, then reads the row the way the consumer's run-facts reader does and maps it.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="ver">The version.</param>
    /// <param name="flagged">True to start the run with FailureStopsRun (as the Gateway does).</param>
    /// <returns>The recorded status and the mapped queue outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Start the run and wait for the engine to finish it.
    /// 2. Wait until the end-of-run record shows a final status (the record is a separate activity).
    /// 3. Read Status, OutputPayloadJson, ErrorCategory and ErrorDetail from the tables and build the FinishedItemRun.
    /// 4. Map it with the real mapper.
    /// </remarks>
    private async Task<(string Status, QueueOutcome Outcome)> RunAndMapAsync(Guid runId, Guid ver, bool flagged)
    {
        await _fx.Host.StartAsync(runId, ver, "{}", failureStopsRun: flagged);
        await _fx.Host.WaitAsync(runId, RunTimeout);

        var deadline = DateTime.UtcNow + LoadedMachine.Bound(TimeSpan.FromSeconds(45));
        while (true)
        {
            var (status, output, category, detail) = await ReadRowAsync(runId);
            if (status is "Completed" or "Failed" or "Cancelled")
            {
                var run = new FinishedItemRun(Guid.NewGuid(), Guid.NewGuid(), _fx.TenantId, null, Guid.NewGuid(), Guid.NewGuid(), 1, runId, status, output, category, detail, DateTime.UtcNow);
                return (status, QueueOutcomeMapper.Map(run));
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Run {runId} never reached a final status; it shows {status}.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>Reads the recorded status and output columns of a run.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>Status, output JSON, error category and error detail.</returns>
    private static async Task<(string Status, string? Output, string? ErrorCategory, string? ErrorDetail)> ReadRowAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.Status, o.OutputPayloadJson, o.ErrorCategory, o.ErrorDetail FROM execution.RunHistory r " +
            "LEFT JOIN execution.RunOutputs o ON o.RunId = r.RunId WHERE r.RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    /// <summary>A binding that cannot resolve in a middle step stops the run Failed; the item is System with the category as reason code and is retried, never Business.</summary>
    [Fact]
    public async Task BrokenBindingInAMiddleStep_ItemIsSystem_Retried()
    {
        var (runId, ver) = await SeedAsync("first",
            new[] { N("first", "test.echo"), N("shape", "transform.set", ("Fields", "k = {{input.missing}}")), N("end", "terminal") },
            new[] { E("first", "shape"), E("shape", "end") });

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: true);

        Assert.Equal("Failed", status);
        Assert.False(outcome.Succeeded);
        Assert.Equal("System", outcome.Category);
        Assert.Equal("VALIDATION", outcome.ReasonCode);
        Assert.True(outcome.AllowRetry);
    }

    /// <summary>A step that fails with a tool failure and has an Always edge to the End step: the run stops at the failing step, the item is System TOOL_FAILURE and retried.</summary>
    [Fact]
    public async Task ToolFailureBeforeTheEndStep_ItemIsSystemToolFailure_Retried()
    {
        var (runId, ver) = await SeedAsync("read",
            new[] { N("read", "test.fail"), N("end", "terminal") },
            new[] { E("read", "end", "Always") });

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: true);

        Assert.Equal("Failed", status);
        Assert.Equal("System", outcome.Category);
        Assert.Equal("TOOL_FAILURE", outcome.ReasonCode);
        Assert.True(outcome.AllowRetry);
    }

    /// <summary>The End step itself failing on a reporting field of the wrong type (text where a number is declared) is a broken step: the run is Failed and the item is System VALIDATION, retried.</summary>
    [Fact]
    public async Task EndStepReportingFieldTypeError_ItemIsSystem_Retried()
    {
        var (runId, ver) = await SeedAsync("end",
            new[] { N("end", "terminal", ("ReportingFields", "[{\"name\":\"amount\",\"value\":\"not a number\",\"type\":\"number\"}]")) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: true);

        Assert.Equal("Failed", status);
        Assert.Equal("System", outcome.Category);
        Assert.Equal("VALIDATION", outcome.ReasonCode);
        Assert.True(outcome.AllowRetry);
        Assert.Contains("amount", outcome.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>The End step's Result binding that does not resolve fails the End step: System, retried.</summary>
    [Fact]
    public async Task EndStepResultBindingDoesNotResolve_ItemIsSystem_Retried()
    {
        var (runId, ver) = await SeedAsync("end",
            new[] { N("end", "terminal", ("Result", "{\"vendor\":\"{{input.missing}}\"}")) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: true);

        Assert.Equal("Failed", status);
        Assert.Equal("System", outcome.Category);
        Assert.True(outcome.AllowRetry);
        Assert.NotEqual("BUSINESS_FAILED", outcome.ReasonCode);
    }

    /// <summary>An End step deliberately set to Failed with a reason code and message: the run stays Completed with Succeeded=false and the item is Business with that code, never retried.</summary>
    [Fact]
    public async Task EndStepDeliberatelyFailed_WithReasonCode_ItemIsBusiness_NotRetried()
    {
        var (runId, ver) = await SeedAsync("end",
            new[] { N("end", "terminal", ("Outcome", "Failed"), ("ReasonCode", "NO_PO"), ("ErrorMessage", "No purchase order")) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: true);

        Assert.Equal("Completed", status);
        Assert.False(outcome.Succeeded);
        Assert.Equal("Business", outcome.Category);
        Assert.Equal("NO_PO", outcome.ReasonCode);
        Assert.Equal("No purchase order", outcome.ErrorMessage);
        Assert.False(outcome.AllowRetry);
    }

    /// <summary>An End step set to Failed with no reason code at all is still a declared failure: Business BUSINESS_FAILED, never retried.</summary>
    [Fact]
    public async Task EndStepDeliberatelyFailed_WithoutReasonCode_ItemIsBusinessDefault_NotRetried()
    {
        var (runId, ver) = await SeedAsync("end",
            new[] { N("end", "terminal", ("Outcome", "Failed")) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: true);

        Assert.Equal("Completed", status);
        Assert.Equal("Business", outcome.Category);
        Assert.Equal("BUSINESS_FAILED", outcome.ReasonCode);
        Assert.False(outcome.AllowRetry);
    }

    /// <summary>
    /// The owner's observed case, on a run started WITHOUT the flag (one in flight from before step 15): a broken transform, an Always edge on to an End step whose Result binding also fails. The old
    /// walk records Completed with Succeeded=false and no declared failure; the item must be System and retried, not Business BUSINESS_FAILED.
    /// </summary>
    [Fact]
    public async Task OldWalk_BrokenTransformThenBrokenEnd_CompletedNotSucceeded_ItemIsSystem_Retried()
    {
        var (runId, ver) = await SeedAsync("shape",
            new[] { N("shape", "transform.set", ("Fields", "k = {{input.missing}}")), N("end", "terminal", ("Result", "{\"v\":\"{{input.alsoMissing}}\"}")) },
            new[] { E("shape", "end", "Always") });

        var (status, outcome) = await RunAndMapAsync(runId, ver, flagged: false);

        Assert.Equal("Completed", status);
        Assert.False(outcome.Succeeded);
        Assert.Equal("System", outcome.Category);
        Assert.True(outcome.AllowRetry);
        Assert.NotEqual("BUSINESS_FAILED", outcome.ReasonCode);
    }
}
