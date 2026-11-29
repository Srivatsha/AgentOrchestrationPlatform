// File: ToolRunNodeTests.cs
// The tool.run node (build-run-tool-step) over the REAL implementations, using the connector framework's DefinitionRig: a real SQL Server
// database (AGENTPLATFORM_TEST_DATABASE), the real catalog writer and reader, the real definition runtime and HTTP engine against a real loopback
// server, the real Local artifact store with encryption, and the real ToolRunNodeExecutor taken from the composed container. The recording
// session provider is the only double (it lets a refusal prove "no session was opened"). Covered here:
//   * the result envelope (inline, truncated, artifact hand-off) and the 1,000-record cap with MaxRecords only ever lowering it;
//   * fixed parameters cannot be overridden by the node's arguments;
//   * every refusal code at run time (TOOL_VERSION_NOT_PUBLISHED, TOOL_ARCHIVED, OPERATION_NOT_AVAILABLE, CONNECTION_CHANGED, plus not found
//     across projects) with category Validation and nothing sent;
//   * the same refusals at promotion through the real Workflow Registry (panel check and enforced path agree);
//   * the real orchestration and the real node execution policy over DTF: bound arguments reach the tool, and a refusal is not retried.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Collections.Concurrent;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

/// <summary>Run, refusal, promotion and orchestration behaviour of the tool.run node.</summary>
public sealed class ToolRunNodeTests
{
    private static Task Json(System.Net.HttpListenerContext c, string body) => LoopbackServer.WriteAsync(c, 200, "application/json", body);

    private static ToolRunNodeExecutor ExecutorOf(DefinitionRig rig) => rig.Provider.GetServices<INodeExecutor>().OfType<ToolRunNodeExecutor>().Single();

    /// <summary>A node context for the rig's run, as the orchestrator hands it over (Arguments already evaluated to a JSON object).</summary>
    private static NodeContext Ctx(DefinitionRig rig, string arguments = "{}", Guid? toolVersionId = null, Guid? toolId = null, string? maxRecords = null, string nodeId = "run1", Guid? runId = null)
    {
        var properties = new Dictionary<string, string>
        {
            ["ToolId"] = (toolId ?? rig.ToolId).ToString(),
            ["ToolVersionId"] = (toolVersionId ?? rig.ToolVersionId).ToString(),
            ["Arguments"] = arguments,
        };
        if (maxRecords is not null)
        {
            properties["MaxRecords"] = maxRecords;
        }

        return new NodeContext(runId ?? rig.RunId, rig.World.TenantId, nodeId, "tool.run", properties, NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);
    }

    private static JsonElement Output(NodeResult result)
    {
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        return JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
    }

    private static void AssertRefused(NodeResult result, string code)
    {
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith(code + ":", result.ErrorMessage);
        Assert.Equal(code, JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString());
    }

    /// <summary>A small result is the envelope: summary rowCount, the records as the sample, no artifact, not truncated; the call used the tool version's scope and the session was closed.</summary>
    [Fact]
    public async Task SmallResult_IsTheEnvelope_AndUsesTheToolsScope()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(3)));

        var output = Output(await ExecutorOf(rig).ExecuteAsync(Ctx(rig, "{\"q\":\"a b\"}"), default));

        Assert.Equal(3, output.GetProperty("summary").GetProperty("rowCount").GetInt32());
        Assert.Equal(3, output.GetProperty("rowCount").GetInt32());
        Assert.Equal(3, output.GetProperty("sample").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, output.GetProperty("artifactRef").ValueKind);
        Assert.False(output.GetProperty("truncated").GetBoolean());
        Assert.Equal("/v1/items?q=a%20b", Assert.Single(rig.Server.Requests).PathAndQuery);
        Assert.Equal("invoke", Assert.Single(rig.Sessions.Opens).ScopeName);
        Assert.Equal(1, rig.Sessions.CloseCount);
        Assert.DoesNotContain("static-value", output.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>The 1,000-record cap sets truncated; MaxRecords lowers a cap and never raises it (connection cap 10 stays 10 under MaxRecords 500); the tool's cap also applies.</summary>
    [Fact]
    public async Task Cap_Truncation_AndMaxRecords()
    {
        await using var big = await CreateAsync((c, _) => Json(c, Items(1500)));
        var capped = Output(await ExecutorOf(big).ExecuteAsync(Ctx(big), default));
        Assert.Equal(1000, capped.GetProperty("rowCount").GetInt32());
        Assert.True(capped.GetProperty("truncated").GetBoolean());

        var lowered = Output(await ExecutorOf(big).ExecuteAsync(Ctx(big, maxRecords: "7"), default));
        Assert.Equal(7, lowered.GetProperty("rowCount").GetInt32());
        Assert.True(lowered.GetProperty("truncated").GetBoolean());

        await using var connectionCap = await CreateAsync((c, _) => Json(c, Items(40)), connectionCap: 10);
        var notRaised = Output(await ExecutorOf(connectionCap).ExecuteAsync(Ctx(connectionCap, maxRecords: "500"), default));
        Assert.Equal(10, notRaised.GetProperty("rowCount").GetInt32());
        Assert.True(notRaised.GetProperty("truncated").GetBoolean());

        await using var toolCap = await CreateAsync((c, _) => Json(c, Items(40)), connectionCap: 10, toolCap: 5);
        var five = Output(await ExecutorOf(toolCap).ExecuteAsync(Ctx(toolCap, maxRecords: "9"), default));
        Assert.Equal(5, five.GetProperty("rowCount").GetInt32());

        await using var exact = await CreateAsync((c, _) => Json(c, Items(1000)));
        Assert.False(Output(await ExecutorOf(exact).ExecuteAsync(Ctx(exact), default)).GetProperty("truncated").GetBoolean());
    }

    /// <summary>A large result is stored as an encrypted artifact of the run (tenant, project, run and node from the run context) and the envelope carries the reference, a 50-record sample and the columns, never the full result.</summary>
    [Fact]
    public async Task LargeResult_HandsOffToAnArtifact()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(800, "RECORD-799", 799)));

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default);

        var output = Output(result);
        Assert.Equal(800, output.GetProperty("summary").GetProperty("rowCount").GetInt32());
        Assert.True(output.GetProperty("summary").TryGetProperty("columns", out _));
        Assert.Equal(50, output.GetProperty("sample").GetArrayLength());
        Assert.False(output.GetProperty("truncated").GetBoolean());
        Assert.DoesNotContain("RECORD-799", result.OutputPayloadJson, StringComparison.Ordinal);
        var artifactId = output.GetProperty("artifactRef").GetGuid();
        Assert.Equal("Committed", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Equal(rig.World.TenantId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), TenantId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);
        Assert.Equal(rig.RunId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), RunId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);
        Assert.Equal(rig.ProjectId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), ProjectId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);
        Assert.Contains("800 record(s)", result.OutputSummary, StringComparison.Ordinal);
        Assert.Contains("artifact", result.OutputSummary, StringComparison.Ordinal);
    }

    /// <summary>When the artifact store refuses the write the envelope still carries the summary with artifactRef null and the code, never the full result.</summary>
    [Fact]
    public async Task WhenTheArtifactCannotBeWritten_TheEnvelopeCarriesTheCode()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(300, "HIDDEN-299", 299)), configure: new Dictionary<string, string?> { ["Artifacts:MaxBytesPerTenant"] = "100" });

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default);

        var output = Output(result);
        Assert.Equal(JsonValueKind.Null, output.GetProperty("artifactRef").ValueKind);
        Assert.Equal("ARTIFACT_TENANT_QUOTA", output.GetProperty("summary").GetProperty("artifactUnavailable").GetString());
        Assert.DoesNotContain("HIDDEN-299", result.OutputPayloadJson, StringComparison.Ordinal);
    }

    /// <summary>A parameter the tool fixed cannot be set by the node: naming it (even with another value) is refused before any socket, and a call without it sends the fixed value.</summary>
    [Fact]
    public async Task FixedParameters_CannotBeOverriddenByTheNodesArguments()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)), fixedParametersJson: "{\"q\":\"fixed-value\"}");

        var overridden = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, "{\"q\":\"attacker\"}"), default);
        Assert.Equal(NodeExecutionStatus.Failed, overridden.Status);
        Assert.Equal(NodeErrorCategory.Validation, overridden.ErrorCategory);
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(rig.Sessions.Opens);

        var allowed = await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, allowed.Status);
        Assert.Equal("/v1/items?q=fixed-value", Assert.Single(rig.Server.Requests).PathAndQuery);
    }

    /// <summary>Name tricks against a fixed parameter (case variant, padded name, duplicate name, object or array value) are all refused before any socket, and the fixed value is never replaced.</summary>
    [Theory]
    [InlineData("{\"Q\":\"attacker\"}")]
    [InlineData("{\" q\":\"attacker\"}")]
    [InlineData("{\"q \":\"attacker\"}")]
    [InlineData("{\"q\":\"attacker\",\"q\":\"attacker2\"}")]
    [InlineData("{\"q\":{\"x\":\"attacker\"}}")]
    [InlineData("{\"q\":[\"attacker\"]}")]
    public async Task FixedParameters_NameTricksAndNonScalarValues_AreRefused(string arguments)
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)), fixedParametersJson: "{\"q\":\"fixed-value\"}");

        var tricked = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, arguments), default);

        Assert.Equal(NodeExecutionStatus.Failed, tricked.Status);
        Assert.Equal(NodeErrorCategory.Validation, tricked.ErrorCategory);
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(rig.Sessions.Opens);

        var clean = await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, clean.Status);
        Assert.Equal("/v1/items?q=fixed-value", Assert.Single(rig.Server.Requests).PathAndQuery);
    }

    /// <summary>A rate-limited legacy GET tool is Transient (retried); the same failure on a legacy POST tool is a ToolFailure so a write is never repeated automatically.</summary>
    [Fact]
    public async Task LegacyWriteTool_NeverMapsToTransient_ButLegacyGetStill_Does()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 429, "application/json", "{}"));
        var url = $"{rig.Server.Origin}/v1/items";
        var schema = "{\"type\":\"object\",\"properties\":{}}";
        var (getTool, getVersion) = await CreateToolAsync(rig.World, "lget_" + Guid.NewGuid().ToString("N")[..8], "{\"method\":\"GET\",\"url\":\"" + url + "\"}", schema);
        var (postTool, postVersion) = await CreateToolAsync(rig.World, "lpost_" + Guid.NewGuid().ToString("N")[..8], "{\"method\":\"POST\",\"url\":\"" + url + "\"}", schema);

        var read = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: getVersion, toolId: getTool), default);
        var write = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: postVersion, toolId: postTool), default);

        Assert.Equal(NodeErrorCategory.Transient, read.ErrorCategory);
        Assert.Equal(NodeExecutionStatus.Failed, write.Status);
        Assert.Equal(NodeErrorCategory.ToolFailure, write.ErrorCategory);
    }

    /// <summary>Arguments the tool does not declare (including tenant, run and project look-alikes) are refused and nothing is sent.</summary>
    [Fact]
    public async Task UndeclaredArguments_AreRefused_AndNothingIsSent()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, "{\"tenantId\":\"" + Guid.NewGuid() + "\",\"projectId\":\"" + Guid.NewGuid() + "\"}"), default);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(rig.Sessions.Opens);
    }

    /// <summary>CONNECTION_CHANGED: a new active revision with another credential scope refuses the run before any session and any socket.</summary>
    [Fact]
    public async Task ConnectionChanged_IsRefusedAtRun()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)));
        await InsertActiveRevisionAsync(rig.World, rig.ConnectionId, Guid.NewGuid(), 2, $"{rig.Server.Origin}/v1", "HttpApi", "another-scope", 1000, rig.RevisionId);
        await RelinkAsync(rig, "another-scope"); // the project's link follows the new login (a replaced login would stop it first, LINK_LOGIN_INVALID, see ProjectLinkRunnerTests)

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default);

        AssertRefused(result, "CONNECTION_CHANGED");
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>A connection that is archived is refused at run with CONNECTION_ARCHIVED; one with no active revision with CONNECTION_NOT_ACTIVE.</summary>
    [Fact]
    public async Task ArchivedOrInactiveConnection_IsRefusedAtRun()
    {
        await using var inactive = await CreateAsync((c, _) => Json(c, Items(1)));
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;", ("@C", inactive.ConnectionId));
        AssertRefused(await ExecutorOf(inactive).ExecuteAsync(Ctx(inactive), default), "CONNECTION_NOT_ACTIVE");

        await using var archived = await CreateAsync((c, _) => Json(c, Items(1)));
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", archived.Checker), ("@C", archived.ConnectionId));
        AssertRefused(await ExecutorOf(archived).ExecuteAsync(Ctx(archived), default), "CONNECTION_ARCHIVED");
        Assert.Empty(archived.Sessions.Opens);
        Assert.Empty(archived.Server.Requests);
    }

    /// <summary>TOOL_VERSION_NOT_PUBLISHED: a Draft version cannot run; TOOL_ARCHIVED: a tool archived after publish stops the step; neither opens a session.</summary>
    [Fact]
    public async Task DraftAndArchivedTools_AreRefusedAtRun()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var (draftTool, draftVersion) = await CreateToolAsync(rig.World, "draft_" + Guid.NewGuid().ToString("N")[..8], "{\"method\":\"GET\",\"url\":\"https://example.test/x\"}", "{\"type\":\"object\",\"properties\":{}}", publish: false);

        AssertRefused(await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: draftVersion, toolId: draftTool), default), "TOOL_VERSION_NOT_PUBLISHED");

        await ArchiveToolAsync(rig.World, rig.ToolId);
        AssertRefused(await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default), "TOOL_ARCHIVED");
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>A pin that is missing, belongs to another tenant, names a different tool, or is not a literal GUID is refused with the same not-found answer (or a Validation failure for a bad pin).</summary>
    [Fact]
    public async Task MissingForeignAndMismatchedPins_AreRefused()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var other = await CreateWorldAsync();

        AssertRefused(await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: Guid.NewGuid()), default), "TOOL_VERSION_NOT_FOUND");
        AssertRefused(await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolId: Guid.NewGuid()), default), "TOOL_VERSION_NOT_FOUND");
        var foreign = await ExecutorOf(rig).ExecuteAsync(Ctx(rig) with { TenantId = other.TenantId }, default);
        AssertRefused(foreign, "TOOL_VERSION_NOT_FOUND");

        var latest = await ExecutorOf(rig).ExecuteAsync(Ctx(rig) with { Properties = new Dictionary<string, string> { ["ToolId"] = rig.ToolId.ToString(), ["ToolVersionId"] = "latest" } }, default);
        Assert.Equal(NodeErrorCategory.Validation, latest.ErrorCategory);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>Project scope: a tool of the run's own project runs; a tool of another project gets the same not-found answer as a missing one.</summary>
    [Fact]
    public async Task ProjectTool_IsReachableOnlyFromItsOwnProject()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)));
        var (otherProject, _) = await SeedRunAsync(rig.World, null);
        var own = await ProjectToolAsync(rig, rig.ProjectId);
        var foreign = await ProjectToolAsync(rig, otherProject);

        var ran = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: own.VersionId, toolId: own.ToolId), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, ran.Status);

        var refused = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: foreign.VersionId, toolId: foreign.ToolId), default);
        AssertRefused(refused, "TOOL_VERSION_NOT_FOUND");
        Assert.Single(rig.Server.Requests);
    }

    /// <summary>MaxRecords on a tool with no record cap to lower (a legacy request tool) is refused, nothing runs.</summary>
    [Fact]
    public async Task MaxRecords_OnALegacyTool_IsRefused()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var (toolId, versionId) = await CreateToolAsync(rig.World, "legacy_" + Guid.NewGuid().ToString("N")[..8], "{\"method\":\"GET\",\"url\":\"https://example.test/x\"}", "{\"type\":\"object\",\"properties\":{}}");

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: versionId, toolId: toolId, maxRecords: "5"), default);

        AssertRefused(result, ToolRunNodeExecutor.MaxRecordsNotSupportedCode);
        Assert.Empty(rig.Sessions.Opens);
    }

    /// <summary>OPERATION_NOT_AVAILABLE at run: a tool on a Planned operation of a mixed connector (read from SQL) is refused by the agent path's own availability rule and nothing executes.</summary>
    [Fact]
    public async Task PlannedOperation_IsRefusedAtRun()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var (toolId, versionId) = await PublishedLaterToolAsync(rig.World, connector, "later_" + Guid.NewGuid().ToString("N")[..8]);

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig, toolVersionId: versionId, toolId: toolId), default);

        AssertRefused(result, "OPERATION_NOT_AVAILABLE");
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>An upstream error status is a ToolFailure (not Validation, so the node's retry policy decides); the message carries the stable code only.</summary>
    [Fact]
    public async Task UpstreamError_IsAToolFailure()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 500, "application/json", "{\"secret\":\"UPSTREAM-BODY\"}"));

        var result = await ExecutorOf(rig).ExecuteAsync(Ctx(rig), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.ToolFailure, result.ErrorCategory);
        Assert.DoesNotContain("UPSTREAM-BODY", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, rig.Sessions.CloseCount);
    }

    /// <summary>Nothing in a log carries a record value or a URL query value from a run.</summary>
    [Fact]
    public async Task Logs_HoldNoRecordOrQueryValue()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(5, "LOGMARKER-RECORD", 2)));

        await ExecutorOf(rig).ExecuteAsync(Ctx(rig, "{\"q\":\"QUERYMARKER\"}"), default);

        Assert.DoesNotContain(rig.Logs.Lines, l => l.Contains("LOGMARKER-RECORD", StringComparison.Ordinal) || l.Contains("QUERYMARKER", StringComparison.Ordinal));
    }

    // ---- promotion (the real Workflow Registry) ----

    private static async Task<string[]> PromotionIssuesAsync(RegistryPromotionKit registry, Guid workflowId, Guid versionId, World world)
    {
        var check = await registry.GetCheckAsync(workflowId, versionId);
        var ex = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(versionId, world.Approver.UserId));
        var enforced = ex.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        Assert.Equal(check.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal), enforced); // the panel and the enforced path agree
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
        return enforced;
    }

    private static Dictionary<string, string> NodeProps(Guid toolId, Guid versionId, string? maxRecords = null)
    {
        var props = new Dictionary<string, string> { ["ToolId"] = toolId.ToString(), ["ToolVersionId"] = versionId.ToString(), ["Arguments"] = "q = {{input.q}}" };
        if (maxRecords is not null)
        {
            props["MaxRecords"] = maxRecords;
        }

        return props;
    }

    /// <summary>A healthy Published tool passes the gate for a tool.run node and its scope is derived from the tool version and declared at promotion.</summary>
    [Fact]
    public async Task Promotion_AcceptsAHealthyTool_AndDeclaresItsScope()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        await using var registry = new RegistryPromotionKit(rig.World.TenantId, rig.World.Held);
        var (workflowId, versionId) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(rig.ToolId, rig.ToolVersionId, "100"));

        Assert.Empty((await registry.GetCheckAsync(workflowId, versionId)).Issues);
        await registry.PromoteAsync(versionId, rig.World.Approver.UserId);
        Assert.Equal(new[] { "HttpApi/invoke" }, await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>TOOL_VERSION_NOT_PUBLISHED, TOOL_ARCHIVED, CONNECTION_CHANGED, CONNECTION_NOT_ACTIVE and CONNECTION_ARCHIVED each block promotion, in the panel and the enforced path alike.</summary>
    [Fact]
    public async Task Promotion_RefusesEachCode()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        await using var registry = new RegistryPromotionKit(rig.World.TenantId, rig.World.Held);

        var (draftTool, draftVersion) = await CreateToolAsync(rig.World, "pdraft_" + Guid.NewGuid().ToString("N")[..8], "{\"method\":\"GET\",\"url\":\"https://example.test/x\"}", "{\"type\":\"object\",\"properties\":{}}", publish: false);
        var (wf1, v1) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(draftTool, draftVersion));
        Assert.Contains("TOOL_VERSION_NOT_PUBLISHED", await PromotionIssuesAsync(registry, wf1, v1, rig.World));

        var (wf2, v2) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(rig.ToolId, rig.ToolVersionId));
        await InsertActiveRevisionAsync(rig.World, rig.ConnectionId, Guid.NewGuid(), 2, $"{rig.Server.Origin}/v1", "HttpApi", "another-scope", 1000, rig.RevisionId);
        Assert.Contains("CONNECTION_CHANGED", await PromotionIssuesAsync(registry, wf2, v2, rig.World));

        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;", ("@C", rig.ConnectionId));
        Assert.Contains("CONNECTION_NOT_ACTIVE", await PromotionIssuesAsync(registry, wf2, v2, rig.World));

        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", rig.Checker), ("@C", rig.ConnectionId));
        Assert.Contains("CONNECTION_ARCHIVED", await PromotionIssuesAsync(registry, wf2, v2, rig.World));

        await using var archivedRig = await CreateAsync((c, _) => Json(c, Items(1)));
        await using var registry2 = new RegistryPromotionKit(archivedRig.World.TenantId, archivedRig.World.Held);
        var (wf4, v4) = await registry2.SaveToolRunWorkflowAsync(archivedRig.World.Author.UserId, NodeProps(archivedRig.ToolId, archivedRig.ToolVersionId));
        await ArchiveToolAsync(archivedRig.World, archivedRig.ToolId);
        Assert.Contains("TOOL_ARCHIVED", await PromotionIssuesAsync(registry2, wf4, v4, archivedRig.World));
    }

    /// <summary>OPERATION_NOT_AVAILABLE at promotion for a Planned operation of a mixed connector; a tool of another project (or a missing, foreign or non-GUID pin) is TOOL_VERSION_NOT_FOUND or TOOL_PIN_INVALID; a bad MaxRecords is MAX_RECORDS_INVALID.</summary>
    [Fact]
    public async Task Promotion_RefusesPlannedOperation_ForeignProject_BadPins_AndBadMaxRecords()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        await using var registry = new RegistryPromotionKit(rig.World.TenantId, rig.World.Held);

        var (laterTool, laterVersion) = await PublishedLaterToolAsync(rig.World, connector, "plater_" + Guid.NewGuid().ToString("N")[..8]);
        var (wf1, v1) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(laterTool, laterVersion));
        Assert.Contains("OPERATION_NOT_AVAILABLE", await PromotionIssuesAsync(registry, wf1, v1, rig.World));

        var (otherProject, _) = await SeedRunAsync(rig.World, null);
        var foreignTool = await ProjectToolAsync(rig, otherProject);
        var (wf2, v2) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(foreignTool.ToolId, foreignTool.VersionId), rig.ProjectId);
        Assert.Contains("TOOL_VERSION_NOT_FOUND", await PromotionIssuesAsync(registry, wf2, v2, rig.World));

        var ownTool = await ProjectToolAsync(rig, rig.ProjectId);
        var (wf3, v3) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(ownTool.ToolId, ownTool.VersionId), rig.ProjectId);
        Assert.Empty((await registry.GetCheckAsync(wf3, v3)).Issues);
        var (wf3b, v3b) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(ownTool.ToolId, ownTool.VersionId), null);
        Assert.Contains("TOOL_VERSION_NOT_FOUND", await PromotionIssuesAsync(registry, wf3b, v3b, rig.World));

        var (wf4, v4) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, new Dictionary<string, string> { ["ToolId"] = rig.ToolId.ToString(), ["ToolVersionId"] = "latest" });
        Assert.Contains("TOOL_PIN_INVALID", await PromotionIssuesAsync(registry, wf4, v4, rig.World));

        var (wf5, v5) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(rig.ToolId, Guid.NewGuid()));
        Assert.Contains("TOOL_VERSION_NOT_FOUND", await PromotionIssuesAsync(registry, wf5, v5, rig.World));

        var (wf6, v6) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(rig.ToolId, rig.ToolVersionId, "5000"));
        Assert.Contains("MAX_RECORDS_INVALID", await PromotionIssuesAsync(registry, wf6, v6, rig.World));

        var (wf7, v7) = await registry.SaveToolRunWorkflowAsync(rig.World.Author.UserId, NodeProps(Guid.NewGuid(), rig.ToolVersionId));
        Assert.Contains("TOOL_PIN_INVALID", await PromotionIssuesAsync(registry, wf7, v7, rig.World));
    }

    // ---- the real orchestration and node execution policy over DTF ----

    /// <summary>Wraps the real executor and records every context it receives, every result it returns and the attempt numbers.</summary>
    private sealed class RecordingExecutor : INodeExecutor
    {
        private readonly INodeExecutor _inner;

        public ConcurrentQueue<NodeContext> Contexts { get; } = new();

        public ConcurrentQueue<NodeResult> Results { get; } = new();

        public RecordingExecutor(INodeExecutor inner) => _inner = inner;

        public bool CanHandle(string nodeType) => _inner.CanHandle(nodeType);

        public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
        {
            Contexts.Enqueue(context);
            var result = await _inner.ExecuteAsync(context, cancellationToken);
            Results.Enqueue(result);
            return result;
        }
    }

    private static async Task<(Guid RunId, Guid VersionId)> SeedToolRunWorkflowAsync(Guid tenantId, SqlTestSupport.GraphNodeSeed node)
    {
        var runId = Guid.NewGuid();
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, versionId) = await SeedWorkflowAsync(connection, tenantId, Guid.NewGuid(), node.NodeId, new[] { node, N("end", "terminal") }, new[] { E(node.NodeId, "end") });
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, versionId);
        return (runId, versionId);
    }

    /// <summary>Through the real orchestration and the real executor: the bound argument reaches the tool, the envelope is the node's output, and a downstream node can read it.</summary>
    [Fact]
    public async Task Dtf_BoundArgumentsReachTheTool_AndTheEnvelopeIsTheNodesOutput()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(4)));
        // build-project-connections D4: this workflow is seeded outside any project, so it is served only by the NULL-project link (the rig seeds the link of its own project).
        await SeedLinkAsync(rig.World, rig.ConnectionId, null, "HttpApi", "invoke");
        var recording = new RecordingExecutor(ExecutorOf(rig));
        var node = N("run1", "tool.run", ("ToolId", rig.ToolId.ToString()), ("ToolVersionId", rig.ToolVersionId.ToString()), ("Arguments", "q = {{input.q}}"));
        var (runId, versionId) = await SeedToolRunWorkflowAsync(rig.World.TenantId, node);
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { recording });

        var outcome = await host.RunAsync(runId, versionId, "{\"q\":\"from-input\"}", TimeSpan.FromSeconds(90));

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        Assert.Equal("/v1/items?q=from-input", Assert.Single(rig.Server.Requests).PathAndQuery);
        var context = Assert.Single(recording.Contexts);
        Assert.Equal("{\"q\":\"from-input\"}", context.Properties["Arguments"]);
        Assert.Equal(4, JsonDocument.Parse(Assert.Single(recording.Results).OutputPayloadJson!).RootElement.GetProperty("rowCount").GetInt32());
    }

    /// <summary>A refused pin fails with Validation on the FIRST attempt even when the node allows three: a Validation failure is never retried.</summary>
    [Fact]
    public async Task Dtf_ARefusedCall_IsNotRetried()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var (draftTool, draftVersion) = await CreateToolAsync(rig.World, "dtfdraft_" + Guid.NewGuid().ToString("N")[..8], "{\"method\":\"GET\",\"url\":\"https://example.test/x\"}", "{\"type\":\"object\",\"properties\":{}}", publish: false);
        var recording = new RecordingExecutor(ExecutorOf(rig));
        var node = N("run1", "tool.run", ("ToolId", draftTool.ToString()), ("ToolVersionId", draftVersion.ToString()), ("MaxAttempts", "3"), ("BackoffSeconds", "0"));
        var (runId, versionId) = await SeedToolRunWorkflowAsync(rig.World.TenantId, node);
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { recording });

        var outcome = await host.RunAsync(runId, versionId, "{}", TimeSpan.FromSeconds(90));

        Assert.NotNull(outcome.Output);
        var failed = Assert.Single(recording.Results);
        Assert.Equal(NodeErrorCategory.Validation, failed.ErrorCategory);
        Assert.Equal(new[] { 1 }, recording.Contexts.Select(c => c.Attempt).ToArray());
        Assert.Empty(rig.Server.Requests);
    }

    // ---- arrange helpers ----

    private static async Task<(Guid ToolId, Guid VersionId)> ProjectToolAsync(DefinitionRig rig, Guid projectId)
    {
        var toolId = await rig.World.Author.Tools.CreateToolAsync(new CreateToolRequest(projectId, "proj_" + Guid.NewGuid().ToString("N")[..8], "A project tool."), default);
        var versionId = await rig.World.Author.Tools.SaveDraftVersionAsync(
            toolId,
            new ToolDraft("HttpApi", "{}", "{}", ToolSideEffect.ReadOnly, "HttpApi", "invoke", "definition", new DefinitionPin(rig.DefinitionVersionId, rig.ConnectionId, "list", null)),
            default);
        var rowVersion = (await rig.World.Approver.ToolReader.GetVersionsAsync(rig.World.TenantId, new[] { versionId }, default)).Single().RowVersion;
        await rig.World.Approver.Tools.PublishToolVersionAsync(versionId, rowVersion);
        return (toolId, versionId);
    }

    /// <summary>Creates a Published tool version on the throwaway connector's Planned "later" operation: saved on "fetch", switched and published with SQL.</summary>
    private static async Task<(Guid ToolId, Guid VersionId)> PublishedLaterToolAsync(World world, ThrowawayConnector connector, string name)
    {
        var (toolId, versionId) = await CreateConnectorToolAsync(world, connector.Type, "fetch", name, publish: false);
        await ExecAsync("UPDATE agents.ToolVersions SET ConnectorOperationKey = 'later' WHERE ToolVersionId = @V;", ("@V", versionId));
        await ExecAsync(
            @"UPDATE tv SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description
              FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@P", world.Approver.UserId), ("@V", versionId));
        return (toolId, versionId);
    }
}
