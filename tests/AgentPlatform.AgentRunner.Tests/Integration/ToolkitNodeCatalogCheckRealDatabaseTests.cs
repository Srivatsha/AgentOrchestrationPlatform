// File: ToolkitNodeCatalogCheckRealDatabaseTests.cs
// The toolkit.http node and the harness tool path against the REAL operations catalog (SQL Server), through the REAL
// SqlConnectorAvailabilityReader, the REAL ToolkitActionNodeExecutor / ToolkitInvokerAdapter and the REAL Workflow Registry
// promotion gate (build-connector-operations-catalog, owner-found bug follow-on; closes Security finding N4):
//   * run time: a node on a Planned connector (Slack), on an unknown or Planned operation of a partly available
//     connector, or on a connector with no default operation and no key is refused with the right code and NOTHING executes
//     (no session opened, no connector created, no call made);
//   * a legacy HttpApi node with no ConnectorOperationKey (and with the key "request") still reaches the connector;
//   * an unreachable catalog fails closed (a Transient failure, still nothing executed);
//   * the harness tool path (ToolkitInvokerAdapter) is catalog-checked and restricted to HttpApi request;
//   * promotion: a workflow with a Planned-connector toolkit node is refused with the codes in both the panel check and the
//     enforced promote, an unknown operation likewise, and a normal HttpApi workflow still promotes.
// The recording session provider and connector registry are observers that prove "nothing executed"; the catalog read, the
// refusal rule and the Registry gate under test are the real ones. The end-to-end broker path for HttpApi is covered by
// ToolkitActionNodeExecutorRealIntegrationTests and ToolkitInvokerAdapterRealIntegrationTests.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>The toolkit node and tool path refuse unavailable connectors and operations on real implementations; see the file header.</summary>
public sealed class ToolkitNodeCatalogCheckRealDatabaseTests
{
    private static ToolkitActionNodeExecutor Executor(out RecordingConnectorRegistry registry, out RecordingSessionProvider sessions, string? connectionString = null)
    {
        registry = new RecordingConnectorRegistry();
        sessions = new RecordingSessionProvider();
        return new ToolkitActionNodeExecutor(
            sessions, registry, new SqlConnectorAvailabilityReader(connectionString ?? SqlTestSupport.ConnectionString), NullLogger<ToolkitActionNodeExecutor>.Instance);
    }

    private static NodeContext Context(Dictionary<string, string> properties) => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: "node1",
        NodeType: ToolkitActionNodeExecutor.NodeType,
        Properties: properties,
        NodeVisitCount: 1,
        PreviousOutputPayloadJson: null,
        ExternalEventPayloadJson: null);

    private static void AssertNothingExecuted(RecordingConnectorRegistry registry, RecordingSessionProvider sessions)
    {
        Assert.Empty(sessions.Opens);
        Assert.Empty(registry.Created);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>A node on a Planned connector is refused with CONNECTOR_NOT_AVAILABLE and nothing executes.</summary>
    [Theory]
    [InlineData("Slack", "post_message")]
    public async Task NodeOnAPlannedConnector_IsRefusedAtRun_AndNothingExecutes(string connector, string operation)
    {
        var sut = Executor(out var registry, out var sessions);

        var result = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = connector, ["ConnectorOperationKey"] = operation }), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith("CONNECTOR_NOT_AVAILABLE", result.ErrorMessage);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A Planned connector chosen with no operation key (no default exists) is still refused, before any Url check, and nothing executes.</summary>
    [Fact]
    public async Task PlannedConnectorWithNoKey_IsRefusedAtRun()
    {
        var sut = Executor(out var registry, out var sessions);

        var result = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = "Slack" }), CancellationToken.None);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith("CONNECTOR_NOT_AVAILABLE", result.ErrorMessage);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>An HttpApi node naming an unknown operation, or a connector that is not in the catalog, is refused with OPERATION_NOT_AVAILABLE / CONNECTOR_NOT_AVAILABLE and nothing executes.</summary>
    [Fact]
    public async Task UnknownOperationAndUnknownConnector_AreRefusedAtRun()
    {
        var sut = Executor(out var registry, out var sessions);

        var unknownOperation = await sut.ExecuteAsync(Context(new() { ["ConnectorOperationKey"] = "nope", ["Url"] = "https://api.github.com/zen" }), CancellationToken.None);
        var unknownConnector = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = "NoSuchConnector" + Guid.NewGuid().ToString("N")[..6], ["ConnectorOperationKey"] = "x" }), CancellationToken.None);

        Assert.StartsWith("OPERATION_NOT_AVAILABLE", unknownOperation.ErrorMessage);
        Assert.StartsWith("CONNECTOR_NOT_AVAILABLE", unknownConnector.ErrorMessage);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>On a partly available connector, a Planned operation gets the operation-level code and an Available one with a runtime-less connector is still refused by this executor, with nothing executed.</summary>
    [Fact]
    public async Task PartlyAvailableConnector_PlannedOperationAndNoDefault_AreRefused_NothingExecutes()
    {
        await using var throwaway = await ThrowawayConnector.CreateAsync();
        var sut = Executor(out var registry, out var sessions);

        var planned = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = throwaway.Type, ["ConnectorOperationKey"] = "later" }), CancellationToken.None);
        var noKey = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = throwaway.Type }), CancellationToken.None);
        var availableButNoRuntime = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = throwaway.Type, ["ConnectorOperationKey"] = "fetch" }), CancellationToken.None);

        Assert.StartsWith("OPERATION_NOT_AVAILABLE", planned.ErrorMessage);
        Assert.StartsWith("OPERATION_NOT_AVAILABLE", noKey.ErrorMessage);
        Assert.StartsWith("OPERATION_NOT_AVAILABLE", availableButNoRuntime.ErrorMessage);
        Assert.All(new[] { planned, noKey, availableButNoRuntime }, r => Assert.Equal(NodeErrorCategory.Validation, r.ErrorCategory));
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A legacy HttpApi node with no key, and the same node with the key "request", still reach the connector exactly as before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpApiNode_WithNoKeyOrRequestKey_StillRuns(bool withKey)
    {
        var sut = Executor(out var registry, out var sessions);
        var properties = new Dictionary<string, string> { ["Url"] = "https://api.github.com/zen", ["Method"] = "GET" };
        if (withKey)
        {
            properties["ConnectorOperationKey"] = "request";
        }

        var result = await sut.ExecuteAsync(Context(properties), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Single(sessions.Opens);
        Assert.Equal("HttpApi", sessions.Opens[0].TargetType);
        Assert.Single(registry.Connector.Invocations);
    }

    /// <summary>
    /// Spelling variants of the connector type or operation key are refused at run with OPERATION_NOT_AVAILABLE and nothing executes: the
    /// SQL catalog is case-insensitive (so it may call them Available), but only the exact, ordinal HttpApi + request has a runtime.
    /// </summary>
    [Theory]
    [InlineData("httpapi", null)]
    [InlineData("HttpApi ", null)]
    [InlineData("HTTPAPI", null)]
    [InlineData("HttpApi", "Request")]
    [InlineData("HttpApi", "REQUEST")]
    [InlineData("HttpApi", " request ")]
    public async Task SpellingVariants_AreRefusedAtRun_AndNothingExecutes(string connectorType, string? key)
    {
        var sut = Executor(out var registry, out var sessions);
        var properties = new Dictionary<string, string> { ["ConnectorType"] = connectorType, ["Url"] = "https://api.github.com/zen" };
        if (key is not null)
        {
            properties["ConnectorOperationKey"] = key;
        }

        var result = await sut.ExecuteAsync(Context(properties), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith("OPERATION_NOT_AVAILABLE", result.ErrorMessage);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A blank key on the exact HttpApi connector stays valid (it means request) and still runs.</summary>
    [Fact]
    public async Task BlankKeyOnExactHttpApi_StillRuns()
    {
        var sut = Executor(out var registry, out var sessions);

        var result = await sut.ExecuteAsync(Context(new() { ["ConnectorType"] = "HttpApi", ["ConnectorOperationKey"] = "  ", ["Url"] = "https://api.github.com/zen" }), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Single(registry.Connector.Invocations);
    }

    /// <summary>An HttpApi request node with no Url keeps its Validation failure and executes nothing.</summary>
    [Fact]
    public async Task HttpApiRequestNode_WithNoUrl_StillFailsValidation()
    {
        var sut = Executor(out var registry, out var sessions);

        var result = await sut.ExecuteAsync(Context(new()), CancellationToken.None);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("Url", result.ErrorMessage);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>Options parse the optional key, apply the HttpApi default, and do not demand a Url for another connector.</summary>
    [Fact]
    public void Options_ParseTheKey_AndRequireUrlOnlyForHttpApiRequest()
    {
        var legacy = ToolkitActionNodeOptions.FromProperties(new Dictionary<string, string> { ["Url"] = "https://a.example/x" });
        Assert.Null(legacy.ConnectorOperationKey);
        Assert.Equal("request", legacy.EffectiveOperationKey);

        var other = ToolkitActionNodeOptions.FromProperties(new Dictionary<string, string> { ["ConnectorType"] = "Slack" });
        Assert.Null(other.EffectiveOperationKey);

        var named = ToolkitActionNodeOptions.FromProperties(new Dictionary<string, string> { ["ConnectorType"] = "Slack", ["ConnectorOperationKey"] = " click " });
        Assert.Equal(" click ", named.EffectiveOperationKey);

        Assert.Throws<InvalidOperationException>(() => ToolkitActionNodeOptions.FromProperties(new Dictionary<string, string> { ["ConnectorOperationKey"] = "request" }));
    }

    /// <summary>An unreachable catalog fails closed: a Transient failure, and nothing executes.</summary>
    [Fact]
    public async Task UnreachableCatalog_FailsClosed_WithATransientFailure()
    {
        var unreachable = "Server=127.0.0.1,1;Database=NoSuchDatabase;User Id=nobody;Password=x;Connect Timeout=2;TrustServerCertificate=True;Encrypt=False;";
        var sut = Executor(out var registry, out var sessions, unreachable);

        var result = await sut.ExecuteAsync(Context(new() { ["Url"] = "https://api.github.com/zen" }), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
        AssertNothingExecuted(registry, sessions);
    }

    private static ToolkitInvokerAdapter Adapter(out RecordingConnectorRegistry registry, out RecordingSessionProvider sessions, string? connectionString = null)
    {
        registry = new RecordingConnectorRegistry();
        sessions = new RecordingSessionProvider();
        return new ToolkitInvokerAdapter(registry, sessions, new SqlConnectorAvailabilityReader(connectionString ?? SqlTestSupport.ConnectionString));
    }

    /// <summary>The harness tool path refuses a Planned connector and a name that is no connector, with a Refused result and nothing executed.</summary>
    [Theory]
    [InlineData("Slack", "CONNECTOR_NOT_AVAILABLE")]
    [InlineData("NotAConnectorAtAll", "CONNECTOR_NOT_AVAILABLE")]
    public async Task ToolPath_RefusesUnavailableConnectors_AndNothingExecutes(string toolName, string code)
    {
        var sut = Adapter(out var registry, out var sessions);

        var result = await sut.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", toolName, "{}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains(code, result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>The tool path refuses spelling variants of the HttpApi tool name (the catalog is case-insensitive) with nothing executed.</summary>
    [Theory]
    [InlineData("httpapi")]
    [InlineData("HttpApi ")]
    [InlineData("HTTPAPI")]
    public async Task ToolPath_RefusesSpellingVariantsOfHttpApi_AndNothingExecutes(string toolName)
    {
        var sut = Adapter(out var registry, out var sessions);

        var result = await sut.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", toolName, "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A partly available connector has no default operation, so the tool path (which names no operation) refuses it and executes nothing.</summary>
    [Fact]
    public async Task ToolPath_RefusesAConnectorWithNoDefaultOperation()
    {
        await using var throwaway = await ThrowawayConnector.CreateAsync();
        var sut = Adapter(out var registry, out var sessions);

        var result = await sut.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", throwaway.Type, "{}"), CancellationToken.None);

        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>The tool path for HttpApi (default operation request) still reaches the connector.</summary>
    [Fact]
    public async Task ToolPath_HttpApi_StillRuns()
    {
        var sut = Adapter(out var registry, out var sessions);

        var result = await sut.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "HttpApi", "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Single(sessions.Opens);
        Assert.Single(registry.Connector.Invocations);
    }

    /// <summary>The tool path fails closed (Transient, nothing executed) when the catalog cannot be read.</summary>
    [Fact]
    public async Task ToolPath_UnreachableCatalog_FailsClosed()
    {
        var unreachable = "Server=127.0.0.1,1;Database=NoSuchDatabase;User Id=nobody;Password=x;Connect Timeout=2;TrustServerCertificate=True;Encrypt=False;";
        var sut = Adapter(out var registry, out var sessions, unreachable);

        var result = await sut.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "HttpApi", "{}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Transient, result.ErrorKind);
        AssertNothingExecuted(registry, sessions);
    }

    private static async Task<(RegistryPromotionKit Registry, World World)> KitAsync()
    {
        var world = await CreateWorldAsync();
        return (new RegistryPromotionKit(world.TenantId, world.Held), world);
    }

    /// <summary>A workflow whose toolkit node uses a Planned connector is refused at promotion; the panel check and the enforced promote agree.</summary>
    [Fact]
    public async Task WorkflowWithAPlannedConnectorToolkitNode_IsRefusedAtPromotion()
    {
        var (kit, world) = await KitAsync();
        await using var _ = kit;
        var (workflowId, versionId) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new Dictionary<string, string>
        {
            ["ConnectorType"] = "Slack",
            ["ConnectorOperationKey"] = "post_message"
        });

        var check = await kit.GetCheckAsync(workflowId, versionId);
        var thrown = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => kit.PromoteAsync(versionId, world.Approver.UserId));

        Assert.Contains(check.Issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE" && i.NodeId == "tk1");
        Assert.DoesNotContain(check.Issues, i => i.Code == "MISSING_REQUIRED_PROPERTY");
        Assert.Contains(thrown.Issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE" && i.NodeId == "tk1");
    }

    /// <summary>An HttpApi node with an unknown operation, and a partly available connector's Planned operation, are refused with OPERATION_NOT_AVAILABLE.</summary>
    [Fact]
    public async Task WorkflowWithAnUnknownOrPlannedOperation_IsRefusedAtPromotion_WithTheOperationCode()
    {
        await using var throwaway = await ThrowawayConnector.CreateAsync();
        var (kit, world) = await KitAsync();
        await using var _ = kit;
        var (unknownWorkflow, unknownVersion) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new() { ["Url"] = "https://api.github.com/zen", ["ConnectorOperationKey"] = "nope" });
        var (laterWorkflow, laterVersion) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new() { ["ConnectorType"] = throwaway.Type, ["ConnectorOperationKey"] = "later" });

        var unknownCheck = await kit.GetCheckAsync(unknownWorkflow, unknownVersion);
        var laterCheck = await kit.GetCheckAsync(laterWorkflow, laterVersion);
        var thrown = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => kit.PromoteAsync(laterVersion, world.Approver.UserId));

        Assert.Contains(unknownCheck.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
        Assert.Contains(laterCheck.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
        Assert.DoesNotContain(laterCheck.Issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE");
        Assert.Contains(thrown.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
    }

    /// <summary>
    /// Spelling variants (and an Available operation of another connector) are refused by BOTH the check panel and the enforced promote
    /// with OPERATION_NOT_AVAILABLE, because the run has no runtime for them. Nothing is promoted.
    /// </summary>
    [Theory]
    [InlineData("httpapi", null)]
    [InlineData("HttpApi ", null)]
    [InlineData("HTTPAPI", null)]
    [InlineData("HttpApi", "Request")]
    [InlineData("HttpApi", "REQUEST")]
    [InlineData("HttpApi", " request ")]
    [InlineData("THROWAWAY", "fetch")]
    public async Task SpellingVariantsAndOtherConnectorOperations_AreRefusedAtPromotion(string connectorType, string? key)
    {
        await using var throwaway = await ThrowawayConnector.CreateAsync();
        var (kit, world) = await KitAsync();
        await using var _ = kit;
        var properties = new Dictionary<string, string> { ["ConnectorType"] = connectorType == "THROWAWAY" ? throwaway.Type : connectorType, ["Url"] = "https://api.github.com/zen" };
        if (key is not null)
        {
            properties["ConnectorOperationKey"] = key;
        }

        var (workflowId, versionId) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, properties);

        var check = await kit.GetCheckAsync(workflowId, versionId);
        var thrown = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => kit.PromoteAsync(versionId, world.Approver.UserId));

        Assert.Contains(check.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE" && i.NodeId == "tk1");
        Assert.Contains(thrown.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE" && i.NodeId == "tk1");
        Assert.Empty(await kit.DeclaredScopesAsync(versionId));
    }

    /// <summary>A blank key on the exact HttpApi connector promotes: it means request.</summary>
    [Fact]
    public async Task BlankKeyOnExactHttpApi_StillPromotes()
    {
        var (kit, world) = await KitAsync();
        await using var _ = kit;
        var (workflowId, versionId) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new() { ["ConnectorType"] = "HttpApi", ["ConnectorOperationKey"] = " ", ["Url"] = "https://api.github.com/zen" });

        var check = await kit.GetCheckAsync(workflowId, versionId);

        Assert.DoesNotContain(check.Issues, i => i.Code is "CONNECTOR_NOT_AVAILABLE" or "OPERATION_NOT_AVAILABLE" or "MISSING_REQUIRED_PROPERTY");
        await kit.PromoteAsync(versionId, world.Approver.UserId);
    }

    /// <summary>A normal HttpApi toolkit workflow (no key, and with the key request) has no catalog issue, and an HttpApi request node without a Url is still refused for the missing Url.</summary>
    [Fact]
    public async Task HttpApiWorkflow_HasNoCatalogIssue_AndStillNeedsAUrl()
    {
        var (kit, world) = await KitAsync();
        await using var _ = kit;
        var (legacyWorkflow, legacyVersion) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new() { ["Url"] = "https://api.github.com/zen" });
        var (keyedWorkflow, keyedVersion) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new() { ["Url"] = "https://api.github.com/zen", ["ConnectorOperationKey"] = "request" });
        var (noUrlWorkflow, noUrlVersion) = await kit.SaveToolkitWorkflowAsync(world.Author.UserId, new() { ["Method"] = "GET" });

        var legacy = await kit.GetCheckAsync(legacyWorkflow, legacyVersion);
        var keyed = await kit.GetCheckAsync(keyedWorkflow, keyedVersion);
        var noUrl = await kit.GetCheckAsync(noUrlWorkflow, noUrlVersion);

        Assert.DoesNotContain(legacy.Issues, i => i.Code is "CONNECTOR_NOT_AVAILABLE" or "OPERATION_NOT_AVAILABLE" or "MISSING_REQUIRED_PROPERTY");
        Assert.DoesNotContain(keyed.Issues, i => i.Code is "CONNECTOR_NOT_AVAILABLE" or "OPERATION_NOT_AVAILABLE" or "MISSING_REQUIRED_PROPERTY");
        Assert.Contains(noUrl.Issues, i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "tk1");

        await kit.PromoteAsync(legacyVersion, world.Approver.UserId);
        Assert.Equal(new[] { "HttpApi/invoke" }, await kit.DeclaredScopesAsync(legacyVersion));
    }
}
