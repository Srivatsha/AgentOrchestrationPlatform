// File: AgentsAsToolsRunTests.cs
// build-agents-as-tools (queue step 17.1b-1). The agent tree at run time, through the REAL composition (real catalog on OwnerTest, real loader, real agent.invoke executor, real Harness and LLM Gateway pipeline, the
// real Local transport adapter, the REAL execution.RunAgentCalls writer and the REAL agent.delegated audit), with only the model scripted and the connector and session provider recorded. Fixed test data only
// (Test Main, or Test Settings under its lock for the tests that change the tenant's depth setting); every agent and tool name carries the tst- prefix.
//   * a lead calls a callee, the callee calls a tool, the result returns to the lead; the rows, the tree summary, the audit and the credentials (the run's, the step's node) are checked;
//   * a retried attempt does not duplicate or conflict with the first attempt's rows;
//   * refusals are recorded and audited and come back as tool errors: input mismatch, depth (tenant setting 1, 2, and the hard maximum 3), the shared allowance running out inside a callee;
//   * a callee gets only its own pins (it cannot reach the lead's tool);
//   * defence in depth: a callee that is Write at run time is refused DELEGATE_NOT_READ_ONLY (row, Granted then Denied audit, no callee model call); an invented agent tool name is refused; a second visit of a node replaces its rows;
//   * a callee that times out gives the caller a tool error and the step still succeeds;
//   * a Router whose agent has delegates is refused before any model call.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DelegationRig;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;

/// <summary>The agent tree through the real composition; see the file header.</summary>
public sealed class AgentsAsToolsRunTests
{
    /// <summary>The standard script: an agent with a delegate calls it first (once), an agent with a tool calls it first, everyone else (and everyone after a result) submits.</summary>
    private static Func<AgentPlatform.LlmGateway.Application.Dtos.LlmRequest, int, Reply> Standard(IReadOnlyDictionary<string, string> firstCall)
    {
        return (request, _) =>
        {
            var marker = MarkerOf(request);
            if (!HasToolResult(request) && firstCall.TryGetValue(marker, out var tool))
            {
                return Call(tool, JsonSerializer.Serialize(new { q = "from " + marker }));
            }

            return Submit(Envelope("answer of " + marker));
        };
    }

    /// <summary>Lead calls the callee, the callee calls a tool, the result returns: rows, tree summary, audit and credentials are right, and a retried attempt leaves the same rows.</summary>
    [Fact]
    public async Task LeadCallsCallee_CalleeCallsATool_ResultReturns_AndEverythingIsRecorded()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion });
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = Standard(new Dictionary<string, string> { ["lead"] = calleeTool, ["callee"] = tool });
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(4, rig.Model.CallCount); // lead turn 1, callee turn 1 (tool), callee turn 2 (submit), lead turn 2 (submit)
        Assert.Single(rig.Registry.Connector.Invocations);
        // The callee's tool ran with the run and the step's node, on the pinned scope: the run's credentials, never anything the lead added.
        var open = Assert.Single(rig.Sessions.Opens);
        Assert.Equal(runId, open.RunId.Value);
        Assert.Equal("agent1", open.NodeId);
        Assert.Equal("invoke", open.ScopeName);

        using var output = OutputOf(result);
        var leadCalls = output.RootElement.GetProperty("toolCalls").EnumerateArray().ToList();
        var delegated = Assert.Single(leadCalls, c => c.GetProperty("toolName").GetString() == calleeTool);
        Assert.Equal("succeeded", delegated.GetProperty("outcome").GetString());
        Assert.Contains("answer of callee", delegated.GetProperty("result").GetString(), StringComparison.Ordinal);
        var tree = output.RootElement.GetProperty("agentTree");
        var node = Assert.Single(tree.GetProperty("calls").EnumerateArray());
        Assert.Equal("completed", node.GetProperty("state").GetString());
        Assert.Equal(1, node.GetProperty("depth").GetInt32());
        Assert.Equal("Reasoning", node.GetProperty("kind").GetString());
        Assert.False(tree.GetProperty("truncated").GetBoolean());

        var rows = await RowsAsync(runId);
        Assert.Equal(2, rows.Count);
        var root = rows[0];
        var child = rows[1];
        Assert.Null(root.ParentCallId);
        Assert.Equal(0, root.Depth);
        Assert.Equal(lead.VersionId, root.AgentVersionId);
        Assert.Equal("completed", root.State);
        Assert.Equal(root.CallId, child.ParentCallId);
        Assert.Equal(1, child.Depth);
        Assert.Equal(callee.VersionId, child.AgentVersionId);
        Assert.Equal("completed", child.State);
        Assert.Null(child.RefusalCode);
        Assert.All(rows, r => Assert.True(r.HasEnded));
        Assert.Equal((40, 20), (root.InputTokens, root.OutputTokens)); // two scripted model calls each: 20 in, 10 out per call
        Assert.Equal((40, 20), (child.InputTokens, child.OutputTokens));
        Assert.True(child.Cost > 0m);

        var audit = Assert.Single(await AuditAsync(runId));
        Assert.Equal("Granted", audit.Outcome);
        Assert.Null(audit.ReasonCode);
        Assert.Contains(callee.VersionId.ToString(), audit.Attributes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("from lead", audit.Attributes, StringComparison.Ordinal); // never an input

        // A retried attempt of the same activity (same run and node) clears and rewrites its own rows: no duplicates, no conflict.
        var retry = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);
        Assert.Equal(NodeExecutionStatus.Succeeded, retry.Status);
        Assert.Equal(2, (await RowsAsync(runId)).Count);
    }

    /// <summary>An input that does not match the callee's contract is refused before the callee runs: recorded as a refused row, audited Denied, no callee model call, the lead still finishes.</summary>
    [Fact]
    public async Task InputMismatch_IsRefused_Recorded_AndAudited_WithoutRunningTheCallee()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) => MarkerOf(request) == "lead" && !HasToolResult(request) ? Call(calleeTool, "{\"limit\":\"x\"}") : Submit(Envelope());
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, rig.Model.CallCount); // the callee never ran
        var rows = await RowsAsync(runId);
        var refused = Assert.Single(rows, r => r.Depth == 1);
        Assert.Equal(("refused", "AGENT_INPUT_MISMATCH"), (refused.State, refused.RefusalCode));
        Assert.Equal((0, 0, 0m), (refused.InputTokens, refused.OutputTokens, refused.Cost));
        var audit = Assert.Single(await AuditAsync(runId));
        Assert.Equal(("Denied", "AGENT_INPUT_MISMATCH"), (audit.Outcome, audit.ReasonCode));
        using var output = OutputOf(result);
        var call = Assert.Single(output.RootElement.GetProperty("toolCalls").EnumerateArray(), c => c.GetProperty("toolName").GetString() == calleeTool);
        Assert.Equal("refused", call.GetProperty("outcome").GetString());
        Assert.Contains("AGENT_INPUT_MISMATCH", call.GetProperty("result").GetString(), StringComparison.Ordinal);
        Assert.Equal("refused", output.RootElement.GetProperty("agentTree").GetProperty("calls")[0].GetProperty("state").GetString());
    }

    /// <summary>A chain of four agents (the step's agent and three levels below it) under the default limit of 3: every level runs and completes. The catalog refuses to save a longer chain, so the fourth level is covered by the unit tests.</summary>
    [Fact]
    public async Task DefaultDepthLimit_IsThree_AndAllThreeLevelsRun()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var chain = await BuildChainAsync(rig, 4);
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, chain[0].AgentId, chain[0].VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var rows = await RowsAsync(runId);
        Assert.Equal(new[] { 0, 1, 2, 3 }, rows.Select(r => r.Depth));
        Assert.All(rows, r => Assert.Equal("completed", r.State));
        Assert.Equal(new[] { chain[0].VersionId, chain[1].VersionId, chain[2].VersionId, chain[3].VersionId }, rows.Select(r => r.AgentVersionId));
        Assert.Equal(rows.Select(r => r.CallId).Take(3), rows.Skip(1).Select(r => r.ParentCallId!.Value)); // each call's parent is the row above it
        Assert.Equal(new[] { "Granted", "Granted", "Granted" }, (await AuditAsync(runId)).Select(a => a.Outcome));
        using var output = OutputOf(result);
        Assert.Equal(3, output.RootElement.GetProperty("agentTree").GetProperty("calls").GetArrayLength());
    }

    /// <summary>The tenant lowers the limit to 1 or 2 AFTER the agents were published (the catalog checks the setting only when a pin is saved): the first call past the new limit is refused DELEGATION_DEPTH at run time, recorded and audited, and the levels before it complete.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TenantSetting_LowersTheDepthLimit_ForAgentsAlreadyPublished(int limit)
    {
        await using var rig = await DelegationRig.CreateAsync(settingsLock: true);
        var chain = await BuildChainAsync(rig, 4);
        await SettingsService().SetMaxDelegationDepthAsync(rig.World.TenantId, limit, rig.World.Author.UserId, default);
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, chain[0].AgentId, chain[0].VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var rows = await RowsAsync(runId);
        Assert.Equal(limit + 2, rows.Count); // the root, one completed row per allowed level, then the refused call
        Assert.All(rows.Take(limit + 1), r => Assert.Equal("completed", r.State));
        Assert.Equal(("refused", "DELEGATION_DEPTH", limit + 1), (rows[^1].State, rows[^1].RefusalCode, rows[^1].Depth));
        var audits = await AuditAsync(runId);
        Assert.Equal(limit + 1, audits.Count);
        Assert.Equal("DELEGATION_DEPTH", audits[^1].ReasonCode);
    }

    /// <summary>Builds a chain of agents A0 to A(n-1) where each pins the next; each calls its delegate first and then submits.</summary>
    private static async Task<List<(Guid AgentId, Guid VersionId)>> BuildChainAsync(DelegationRig rig, int length)
    {
        var chain = new List<(Guid AgentId, Guid VersionId)>();
        var firstCall = new Dictionary<string, string>();
        (Guid AgentId, Guid VersionId)? next = null;
        for (var i = length - 1; i >= 0; i--)
        {
            // The step's allowance is its own agent's model turns, shared by the whole tree: a four-agent chain needs seven turns, so the agents get a generous ceiling.
            var created = await rig.CreateAgentAsync("a" + i, delegates: next is null ? null : new[] { next.Value.VersionId }, maxIterations: 12);
            if (next is not null)
            {
                firstCall["a" + i] = await rig.ToolNameOfAsync(next.Value.VersionId);
            }

            chain.Insert(0, created);
            next = created;
        }

        rig.Script = Standard(firstCall);
        return chain;
    }

    /// <summary>The shared allowance runs out across the tree: a callee is given at most what is left (never its own larger ceiling), ends BUDGET_EXHAUSTED, the caller gets a tool error, and the step cannot go on.</summary>
    [Fact]
    public async Task SharedAllowance_RunsOutInsideTheCallee_AndTheCalleeGetsOnlyWhatIsLeft()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion }, maxIterations: 5);
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId }, maxIterations: 3);
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        // The callee never submits: it calls its tool on every turn, so only the allowance can stop it.
        rig.Script = (request, _) => MarkerOf(request) == "lead" && !HasToolResult(request) ? Call(calleeTool, "{\"q\":\"x\"}") : MarkerOf(request) == "callee" ? Call(tool, "{\"q\":\"x\"}") : Submit(Envelope());
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        // Lead MaxIterations is 3: turn 1 is the lead's, leaving 2; the callee (own ceiling 5) is given 2, makes 2 model calls, and the tree has no turn left for the lead to answer.
        Assert.Equal(3, rig.Model.CallCount);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        var rows = await RowsAsync(runId);
        var child = Assert.Single(rows, r => r.Depth == 1);
        Assert.Equal(("failed", "BUDGET_EXHAUSTED"), (child.State, child.RefusalCode));
        Assert.Equal("failed", rows[0].State);
        Assert.Equal(2, rig.Registry.Connector.Invocations.Count); // the callee's two turns each called the tool once
        var audit = await AuditAsync(runId); // the callee was admitted (Granted) before it ran out of allowance, then closed with outcome Error and the cause
        Assert.Equal(new (string, string?)[] { ("Granted", null), ("Error", "BUDGET_EXHAUSTED") }, audit.Select(a => (a.Outcome, a.ReasonCode)).ToArray());
    }

    /// <summary>A callee gets only its own pins: when its model calls the lead's tool, that name is refused and no connector or credential session is touched.</summary>
    [Fact]
    public async Task CalleeCannotReachTheLeadsTools()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (leadTool, leadToolVersion) = await rig.CreateToolAsync("lead_only_tool");
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", tools: new[] { leadToolVersion }, delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) => MarkerOf(request) switch
        {
            "lead" when !HasToolResult(request) => Call(calleeTool, "{\"q\":\"x\"}"),
            "callee" when !HasToolResult(request) => Call(leadTool, "{\"q\":\"x\"}"), // the callee tries the lead's tool
            _ => Submit(Envelope()),
        };
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Empty(rig.Registry.Connector.Invocations);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Contains(rig.Model.Received, r => MarkerOf(r) == "callee" && r.Messages.Any(m => m.Role == "tool" && m.Content.Contains("tool_not_allowed", StringComparison.Ordinal)));
    }

    /// <summary>A callee that runs out of time returns a tool error (failed, TIMED_OUT) to the caller, and the step still succeeds.</summary>
    [Fact]
    public async Task CalleeTimeout_IsAToolError_AndTheStepContinues()
    {
        await using var rig = await DelegationRig.CreateAsync(
            calleeTimeoutSeconds: 1,
            beforeReply: async (request, _, ct) =>
            {
                if (MarkerOf(request) == "callee")
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
            });
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = Standard(new Dictionary<string, string> { ["lead"] = calleeTool });
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var child = Assert.Single(await RowsAsync(runId), r => r.Depth == 1);
        Assert.Equal(("failed", "TIMED_OUT"), (child.State, child.RefusalCode));
        var audit = await AuditAsync(runId); // admitted (Granted), then ran out of time (closing record, outcome Error, with the cause)
        Assert.Equal(new (string, string?)[] { ("Granted", null), ("Error", "TIMED_OUT") }, audit.Select(a => (a.Outcome, a.ReasonCode)).ToArray());
        using var output = OutputOf(result);
        var call = Assert.Single(output.RootElement.GetProperty("toolCalls").EnumerateArray(), c => c.GetProperty("toolName").GetString() == calleeTool);
        Assert.Equal("failed", call.GetProperty("outcome").GetString());
        Assert.Contains("TIMED_OUT", call.GetProperty("result").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Defence in depth (Security review R1): a callee published read-only whose pinned tool is a Write tool at run time (forged or changed catalog row) is refused DELEGATE_NOT_READ_ONLY: refused row, Granted then Denied audit, a tool error to the lead, no model call for the callee and no tool call.</summary>
    [Fact]
    public async Task ACalleeThatIsWriteAtRunTime_IsRefusedNotReadOnly_AndNeverRuns()
    {
        var tools = new List<Guid>();
        await using var rig = await DelegationRig.CreateAsync(configure: WriteAtRunTimeToolReader.Install(tools));
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        tools.Add(toolVersion); // flips AFTER publish, so the publish-time check passed on real data
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion });
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = Standard(new Dictionary<string, string> { ["lead"] = calleeTool, ["callee"] = tool });
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status); // the lead goes on after the tool error
        Assert.Equal(2, rig.Model.CallCount); // lead turn 1 and lead turn 2: the callee never made a model call
        Assert.Empty(rig.Registry.Connector.Invocations);
        Assert.Empty(rig.Sessions.Opens);
        var child = Assert.Single(await RowsAsync(runId), r => r.Depth == 1);
        Assert.Equal(("refused", "DELEGATE_NOT_READ_ONLY"), (child.State, child.RefusalCode));
        Assert.True(child.HasEnded);
        Assert.Equal((0, 0, 0m), (child.InputTokens, child.OutputTokens, child.Cost));
        var audit = await AuditAsync(runId);
        Assert.Equal(2, audit.Count);
        Assert.Equal(("Granted", null), (audit[0].Outcome, audit[0].ReasonCode)); // the admission
        Assert.Equal(("Denied", "DELEGATE_NOT_READ_ONLY"), (audit[1].Outcome, audit[1].ReasonCode)); // the final decision
        using var output = OutputOf(result);
        var call = Assert.Single(output.RootElement.GetProperty("toolCalls").EnumerateArray(), c => c.GetProperty("toolName").GetString() == calleeTool);
        Assert.Equal("refused", call.GetProperty("outcome").GetString());
        Assert.Contains("DELEGATE_NOT_READ_ONLY", call.GetProperty("result").GetString(), StringComparison.Ordinal);
        Assert.Equal("refused", output.RootElement.GetProperty("agentTree").GetProperty("calls")[0].GetProperty("state").GetString());
    }

    /// <summary>A lead whose model invents an agent tool name it never pinned: refused as tool_not_allowed, nothing is recorded or audited, no callee runs.</summary>
    [Fact]
    public async Task AnInventedAgentToolName_IsRefused_AndNothingRuns()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var callee = await rig.CreateAgentAsync("callee");
        var other = await rig.CreateAgentAsync("other"); // exists and is published, but the lead did not pin it
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var notPinned = await rig.ToolNameOfAsync(other.VersionId);
        rig.Script = (request, _) => MarkerOf(request) == "lead" && !HasToolResult(request) ? Call(notPinned, "{\"q\":\"x\"}") : Submit(Envelope());
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, rig.Model.CallCount); // lead twice, nobody else
        Assert.Equal(lead.VersionId, Assert.Single(await RowsAsync(runId)).AgentVersionId); // the root row only
        Assert.Empty(await AuditAsync(runId));
        using var output = OutputOf(result);
        var call = Assert.Single(output.RootElement.GetProperty("toolCalls").EnumerateArray(), c => c.GetProperty("toolName").GetString() == notPinned);
        Assert.Equal("refused", call.GetProperty("outcome").GetString());
        Assert.Contains("tool_not_allowed", call.GetProperty("result").GetString(), StringComparison.Ordinal);
    }

    /// <summary>A second visit of the same node (NodeVisitCount 2, a loop-back) replaces the rows of the first: the rows describe the latest execution of the node.</summary>
    [Fact]
    public async Task ASecondVisitOfTheNode_ReplacesTheEarlierRows()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var callee = await rig.CreateAgentAsync("callee");
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        var visit = 1;
        rig.Script = (request, _) => visit == 1 ? Standard(new Dictionary<string, string> { ["lead"] = calleeTool })(request, 0) : Submit(Envelope("second visit")); // the second visit calls nobody
        var runId = await rig.NewRunAsync();

        var first = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId);
        Assert.Equal(NodeExecutionStatus.Succeeded, first.Status);
        Assert.Equal(2, (await RowsAsync(runId)).Count);

        visit = 2;
        var second = await rig.Invoke.ExecuteAsync(rig.Node(runId, lead.AgentId, lead.VersionId) with { NodeVisitCount = 2 }, default);

        Assert.Equal(NodeExecutionStatus.Succeeded, second.Status);
        var rows = await RowsAsync(runId);
        Assert.Equal(lead.VersionId, Assert.Single(rows).AgentVersionId); // the first visit's callee row is gone
    }

    /// <summary>A Router whose chosen agent has delegates is refused (ROUTER_AGENT_HAS_DELEGATES) before any model call, and writes no call row.</summary>
    [Fact]
    public async Task RouterWithDelegates_IsRefused_BeforeAnyModelCall()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var callee = await rig.CreateAgentAsync("callee");
        var (input, output) = RouterTestFixtures.TemplateSchemas();
        var agentId = await rig.World.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("router"), "A router that wrongly can call an agent."), default);
        var versionId = await rig.World.Author.Agents.SaveDraftVersionAsync(
            agentId, new AgentDraft(RouterTestFixtures.Instructions, null, 3, 16000, Array.Empty<Guid>(), InputSchemaJson: input, OutputSchemaJson: output, DelegateVersionIds: new[] { callee.VersionId }), default);
        await PublishAgentVersionAsync(rig.World, versionId);
        var runId = await rig.NewRunAsync();
        var lines = RouterTestFixtures.LinesProperty(RouterTestFixtures.ThreeLines, l => "route->hit-" + l);
        var context = new NodeContext(
            runId, rig.World.TenantId, "route", "agent.router",
            new Dictionary<string, string>
            {
                ["AgentId"] = agentId.ToString(), ["AgentVersionId"] = versionId.ToString(), ["TaskInput"] = "an invoice", ["Lines"] = lines, ["FallbackLine"] = "other",
            },
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

        var result = await rig.Router.ExecuteAsync(context, default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("ROUTER_AGENT_HAS_DELEGATES", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Model.CallCount);
        Assert.Empty(await RowsAsync(runId, "route"));
    }

    /// <summary>A Router without delegates still writes its root row (depth 0) and no tree summary, and its output keeps the members it always had.</summary>
    [Fact]
    public async Task RouterWithoutDelegates_WritesARootRow_AndNoTree()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var router = await RouterTestFixtures.CreateRouterAgentAsync(rig.World);
        rig.Script = (_, _) => Submit(RouterTestFixtures.Choice("invoice"));
        var runId = await rig.NewRunAsync();
        var lines = RouterTestFixtures.LinesProperty(RouterTestFixtures.ThreeLines, l => "route->hit-" + l);
        var context = new NodeContext(
            runId, rig.World.TenantId, "route", "agent.router",
            new Dictionary<string, string>
            {
                ["AgentId"] = router.AgentId.ToString(), ["AgentVersionId"] = router.VersionId.ToString(), ["TaskInput"] = "an invoice", ["Lines"] = lines, ["FallbackLine"] = "other",
            },
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

        var result = await rig.Router.ExecuteAsync(context, default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = OutputOf(result);
        Assert.False(output.RootElement.TryGetProperty("agentTree", out _));
        var root = Assert.Single(await RowsAsync(runId, "route"));
        Assert.Equal((0, "completed", router.VersionId), (root.Depth, root.State, root.AgentVersionId));
        Assert.Equal(20, root.InputTokens);
    }

    /// <summary>A step whose agent has no delegates writes a root row and gets no agentTree member: its output is what it always was.</summary>
    [Fact]
    public async Task AgentWithoutDelegates_WritesARootRow_AndItsOutputGainsNoMember()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var plain = await rig.CreateAgentAsync("plain");
        rig.Script = (_, _) => Submit(Envelope());
        var runId = await rig.NewRunAsync();

        var result = await rig.RunLeadAsync(runId, plain.AgentId, plain.VersionId);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = OutputOf(result);
        Assert.False(output.RootElement.TryGetProperty("agentTree", out _));
        var root = Assert.Single(await RowsAsync(runId));
        Assert.Equal(("completed", 0), (root.State, root.Depth));
        Assert.Empty(await AuditAsync(runId));
    }
}
