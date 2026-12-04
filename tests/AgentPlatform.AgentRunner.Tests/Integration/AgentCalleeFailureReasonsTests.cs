// File: AgentCalleeFailureReasonsTests.cs
// build-agents-as-tools (queue step 17.1b-1, revision 2: clear refusal reasons). Through the REAL composition (DelegationRig: real catalog on OwnerTest, real Harness, real Local transport, the real execution.RunAgentCalls
// writer and the real agent.delegated audit), with only the model scripted: when a delegated callee fails, the caller's model, the RunAgentCalls row and the audit all carry the SPECIFIC cause, not the generic
// AGENT_REPORTED_FAILED, and the closing audit record (outcome Error) names it.
//   * the callee hits its own model-turn limit -> CALLEE_ITERATION_LIMIT;
//   * the callee's submit_result fails its output contract after the one repair -> AGENT_OUTPUT_MISMATCH;
//   * the shared allowance runs out inside the callee -> BUDGET_EXHAUSTED;
//   * a credential checkout is refused inside the callee -> CALLEE_LOGIN_REFUSED, and the model-visible text holds no scope, exception or connection text (leak check);
//   * the step's recorded tool call names the called agent (calleeName) beside the generated tool name, and only for delegate calls.
// Fixed test data only (Test Main, tst- names).

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DelegationRig;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>Specific reasons for a failed delegated call; see the file header.</summary>
public sealed class AgentCalleeFailureReasonsTests
{
    private const string SecretText = "SECRET-SCOPE-TEXT-7731";

    /// <summary>A session provider whose checkout always fails with text that must never reach the model.</summary>
    private sealed class RefusingSessionProvider : ISessionProvider
    {
        public string TargetType => "HttpApi";

        public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct) => throw new InvalidOperationException(SecretText + " scope " + request.ScopeName);

        public Task CloseAsync(IRuntimeSessionHandle handle) => Task.CompletedTask;
    }

    /// <summary>Reads the lead's recorded call to the callee from the step output.</summary>
    private static JsonElement DelegatedCall(JsonDocument output, string calleeTool) =>
        output.RootElement.GetProperty("toolCalls").EnumerateArray().Single(c => c.GetProperty("toolName").GetString() == calleeTool);

    /// <summary>Asserts the three places that carry the cause: the tool result the lead's model read, the callee's row, and the audit (Granted, then Error with the code).</summary>
    private static async Task AssertCauseAsync(Guid runId, JsonDocument output, string calleeTool, string code)
    {
        var call = DelegatedCall(output, calleeTool);
        Assert.Contains($"\"error\":\"{code}\"", call.GetProperty("result").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("AGENT_REPORTED_FAILED", call.GetProperty("result").GetString(), StringComparison.Ordinal);
        var child = Assert.Single(await RowsAsync(runId), r => r.Depth == 1);
        Assert.Equal(("failed", code), (child.State, child.RefusalCode));
        var audit = await AuditAsync(runId);
        Assert.Equal(new (string, string?)[] { ("Granted", null), ("Error", code) }, audit.Select(a => (a.Outcome, a.ReasonCode)).ToArray());
        var node = output.RootElement.GetProperty("agentTree").GetProperty("calls")[0];
        Assert.Equal(code, node.GetProperty("refusalCode").GetString());
    }

    /// <summary>A callee that uses all its own model turns without finishing is CALLEE_ITERATION_LIMIT, and the lead (which has turns left) carries on and finishes.</summary>
    [Fact]
    public async Task ACalleeAtItsTurnLimit_IsCalleeIterationLimit_InTheToolResult_TheRow_AndTheAudit()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion }, maxIterations: 2);
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId }, maxIterations: 6);
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) => MarkerOf(request) == "lead" ? (HasToolResult(request) ? Submit(Envelope()) : Call(calleeTool, "{\"q\":\"x\"}")) : Call(tool, "{\"q\":\"x\"}");
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = OutputOf(result);
        await AssertCauseAsync(runId, output, calleeTool, "CALLEE_ITERATION_LIMIT");
    }

    /// <summary>A callee whose submit_result breaks its output contract twice (the one repair) is AGENT_OUTPUT_MISMATCH.</summary>
    [Fact]
    public async Task ACalleeWithAnInvalidResult_IsAgentOutputMismatch_InTheToolResult_TheRow_AndTheAudit()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        var wrong = JsonSerializer.Serialize(new { status = "succeeded", summary = "Answered.", result = new { answer = 5 } }); // answer must be a string
        rig.Script = (request, _) => MarkerOf(request) == "lead" ? (HasToolResult(request) ? Submit(Envelope()) : Call(calleeTool, "{\"q\":\"x\"}")) : Submit(wrong);
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = OutputOf(result);
        await AssertCauseAsync(runId, output, calleeTool, "AGENT_OUTPUT_MISMATCH");
    }

    /// <summary>The shared allowance running out inside the callee is BUDGET_EXHAUSTED in the tool result, the row and the audit (the step then cannot finish: the lead has no turn left).</summary>
    [Fact]
    public async Task AnExhaustedSharedAllowance_IsBudgetExhausted_InTheToolResult_TheRow_AndTheAudit()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion }, maxIterations: 5);
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId }, maxIterations: 3);
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) => MarkerOf(request) == "lead" && !HasToolResult(request) ? Call(calleeTool, "{\"q\":\"x\"}") : MarkerOf(request) == "callee" ? Call(tool, "{\"q\":\"x\"}") : Submit(Envelope());
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        using var output = OutputOf(result);
        await AssertCauseAsync(runId, output, calleeTool, "BUDGET_EXHAUSTED");
    }

    /// <summary>A credential checkout refused inside the callee is CALLEE_LOGIN_REFUSED (even though the callee then ran out of turns), and the text the lead's model reads holds no scope, exception or connection text.</summary>
    [Fact]
    public async Task ARefusedLoginInsideTheCallee_IsCalleeLoginRefused_AndTheMessageLeaksNothing()
    {
        await using var rig = await DelegationRig.CreateAsync(configure: services => services.AddSingleton<ISessionProvider>(new RefusingSessionProvider()));
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion }, maxIterations: 2);
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId }, maxIterations: 6);
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) => MarkerOf(request) == "lead" ? (HasToolResult(request) ? Submit(Envelope()) : Call(calleeTool, "{\"q\":\"x\"}")) : Call(tool, "{\"q\":\"x\"}");
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = OutputOf(result);
        await AssertCauseAsync(runId, output, calleeTool, "CALLEE_LOGIN_REFUSED");
        var visible = DelegatedCall(output, calleeTool).GetProperty("result").GetString()!;
        Assert.Contains("could not sign in to its data source", visible, StringComparison.Ordinal);
        foreach (var leak in new[] { SecretText, "invoke", "scope", "HttpApi", "api.github.com", "credential" })
        {
            Assert.DoesNotContain(leak, visible, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(SecretText, JsonSerializer.Serialize(await AuditAsync(runId)), StringComparison.Ordinal);
    }

    /// <summary>The step's recorded call to a delegate names the called agent (calleeName), next to the generated tool name; a call to an ordinary tool has no such member.</summary>
    [Fact]
    public async Task ADelegateCall_RecordsTheCalledAgentsName_AndAnOrdinaryToolCallDoesNot()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", tools: new[] { toolVersion }, delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, index) => HasToolResult(request)
            ? (request.Messages.Count(m => m.Role == "tool") == 1 && MarkerOf(request) == "lead" ? Call(tool, "{\"q\":\"x\"}") : Submit(Envelope()))
            : MarkerOf(request) == "lead" ? Call(calleeTool, "{\"q\":\"x\"}") : Submit(Envelope());
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = OutputOf(result);
        var calls = output.RootElement.GetProperty("toolCalls").EnumerateArray().ToList();
        var delegated = Assert.Single(calls, c => c.GetProperty("toolName").GetString() == calleeTool);
        var name = delegated.GetProperty("calleeName").GetString();
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.StartsWith("tst-agent", name, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(calleeTool, name);
        var ordinary = Assert.Single(calls, c => c.GetProperty("toolName").GetString() == tool);
        Assert.False(ordinary.TryGetProperty("calleeName", out _));
    }
}
