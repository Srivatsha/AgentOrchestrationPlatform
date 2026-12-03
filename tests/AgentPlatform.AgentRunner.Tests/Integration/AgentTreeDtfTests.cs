// File: AgentTreeDtfTests.cs
// build-agents-as-tools (queue step 17.1b-1). The agent tree on the REAL engine: the real WorkflowOrchestration and node-execution activity over a SQL-backed Durable Task store (OwnerTest), the real
// agent.invoke executor with the real catalog, Harness, Local transport adapter, call-row writer and audit, and only the model scripted (a counting provider) and the connector recorded.
//   * a lead that calls a callee that calls a tool runs as ONE activity: the model is called exactly as many times as the tree needs (four), although the orchestration is replayed by the engine after every
//     activity; the run's recorded history holds the step's result with its tree summary, and the rows are in execution.RunAgentCalls;
//   * a callee that times out gives the lead a tool error and the RUN continues and succeeds (the callee's row is failed with TIMED_OUT).
// The orchestration-level replay proof (a recorded tree result replayed from a worker restart schedules nothing and never reaches the model) is AgentTreeReplayTests.
// Fixed test data only (Test Main, tst- names); the seeded workflows and runs are removed with the rig's row set.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DelegationRig;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;

/// <summary>The agent tree under the real Durable Task engine; see the file header.</summary>
public sealed class AgentTreeDtfTests
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(120);

    /// <summary>Seeds a one-step workflow whose step is the lead agent (typed input from the run input) and a queued run of it.</summary>
    private static async Task<(Guid RunId, Guid VersionId)> SeedAsync(DelegationRig rig, (Guid AgentId, Guid VersionId) lead)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var nodes = new[]
        {
            N("lead", "agent.invoke", ("AgentId", lead.AgentId.ToString()), ("AgentVersionId", lead.VersionId.ToString()), ("InputBindings", "{\"q\":\"{{input.message}}\"}")),
            N("end", "terminal"),
        };
        var (_, versionId) = await SeedWorkflowAsync(connection, rig.World.TenantId, Guid.NewGuid(), "lead", nodes, new[] { E("lead", "end") }, rows: rig.World.Held);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, rig.World.TenantId, versionId);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        return (runId, versionId);
    }

    /// <summary>The whole tree is one activity: four model calls in total however often the orchestration replays, the step's result carries the tree summary, the rows are written, and a second run adds exactly four more calls.</summary>
    [Fact]
    public async Task ATreeRun_IsOneActivity_TheModelIsCalledOnlyAsOftenAsTheTreeNeeds()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion });
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) =>
        {
            var marker = MarkerOf(request);
            return !HasToolResult(request) && marker == "lead" ? Call(calleeTool, "{\"q\":\"x\"}")
                : !HasToolResult(request) && marker == "callee" ? Call(tool, "{\"q\":\"x\"}")
                : Submit(Envelope("answer of " + marker));
        };
        var (runId, versionId) = await SeedAsync(rig, lead);
        await using var host = await InProcessDtfHost.StartAsync(AllExecutors(new ExecutionLog()).Concat(new INodeExecutor[] { rig.Invoke }));

        var outcome = await host.RunAsync(runId, versionId, JsonSerializer.Serialize(new { message = "hello" }), RunTimeout, failureStopsRun: true);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal(4, rig.Model.CallCount);
        var history = System.Text.RegularExpressions.Regex.Unescape(System.Text.RegularExpressions.Regex.Unescape(await host.GetHistoryJsonAsync(runId)));
        Assert.Contains("\"agentTree\"", history, StringComparison.Ordinal);
        Assert.Contains("answer of callee", history, StringComparison.Ordinal);
        var rows = await RowsAsync(runId, "lead");
        Assert.Equal(new[] { 0, 1 }, rows.Select(r => r.Depth));
        Assert.All(rows, r => Assert.Equal("completed", r.State));
        Assert.Equal("Granted", Assert.Single(await AuditAsync(runId)).Outcome);

        // A second run costs exactly the same four calls: nothing is called on behalf of the first one again.
        var (secondRun, _) = await SeedAgainAsync(rig, versionId);
        var second = await host.RunAsync(secondRun, versionId, JsonSerializer.Serialize(new { message = "again" }), RunTimeout, failureStopsRun: true);
        Assert.True(second.Output!.Succeeded, second.RawOutput);
        Assert.Equal(8, rig.Model.CallCount);
    }

    /// <summary>Seeds another queued run of an existing workflow version.</summary>
    private static async Task<(Guid RunId, Guid VersionId)> SeedAgainAsync(DelegationRig rig, Guid versionId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, rig.World.TenantId, versionId);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        return (runId, versionId);
    }

    /// <summary>A callee that runs out of time gives the lead a tool error (TIMED_OUT) and the run still continues to the end and succeeds.</summary>
    [Fact]
    public async Task ACalleeTimeout_IsAToolError_AndTheRunContinues()
    {
        await using var rig = await DelegationRig.CreateAsync(
            calleeTimeoutSeconds: 1,
            beforeReply: async (request, _, ct) =>
            {
                if (MarkerOf(request) == "callee")
                {
                    await Task.Delay(TimeSpan.FromSeconds(60), ct);
                }
            });
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) => !HasToolResult(request) && MarkerOf(request) == "lead" ? Call(calleeTool, "{\"q\":\"x\"}") : Submit(Envelope());
        var (runId, versionId) = await SeedAsync(rig, lead);
        await using var host = await InProcessDtfHost.StartAsync(AllExecutors(new ExecutionLog()).Concat(new INodeExecutor[] { rig.Invoke }));

        var outcome = await host.RunAsync(runId, versionId, JsonSerializer.Serialize(new { message = "hello" }), RunTimeout, failureStopsRun: true);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var child = Assert.Single(await RowsAsync(runId, "lead"), r => r.Depth == 1);
        Assert.Equal(("failed", "TIMED_OUT"), (child.State, child.RefusalCode));
        var history = System.Text.RegularExpressions.Regex.Unescape(System.Text.RegularExpressions.Regex.Unescape(await host.GetHistoryJsonAsync(runId)));
        Assert.Contains("TIMED_OUT", history, StringComparison.Ordinal);
        Assert.Equal(3, rig.Model.CallCount); // the lead's two turns and the callee's one (cancelled) call
    }
}
