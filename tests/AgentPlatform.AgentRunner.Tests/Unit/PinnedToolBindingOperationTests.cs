// File: PinnedToolBindingOperationTests.cs
// Run-time refusal of connector operations (build-connector-operations-catalog), tested on the real PinnedToolBinding
// with recording doubles for the connector registry and the session provider (so "nothing was executed" is a fact:
// zero connectors created, zero sessions opened, zero invocations):
//   * a tool whose operation is Planned (on a connector that has other Available operations) is refused with
//     OPERATION_NOT_AVAILABLE, and a tool whose connector has no Available operation at all with CONNECTOR_NOT_AVAILABLE
//     (which wins), before arguments, credentials or connectors;
//   * a connector with no runtime stays refused even if its status were Available (the refusal does not rest on Status alone);
//   * an HttpApi tool with a NULL operation key (every tool saved before the catalog) still invokes, as "request";
//   * an HttpApi tool naming any other operation is refused.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Unit tests for the pinned tool binding's operation rules; see the file header.</summary>
public sealed class PinnedToolBindingOperationTests
{
    private static ToolVersionDefinition Definition(string connector = "HttpApi", string? key = null, string? status = null, bool connectorAvailable = true) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, "lookup_items", "d", 1, DefinitionStatus.Published,
        connector, "{\"method\":\"GET\",\"url\":\"https://api.github.com/x\"}", QuerySchema, ToolSideEffect.ReadOnly,
        "HttpApi", "search", Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        ConnectorOperationKey: key, OperationStatus: status, ConnectorHasAvailableOperation: connectorAvailable);

    private static async Task<(ToolInvocationResult Result, RecordingConnectorRegistry Registry, RecordingSessionProvider Sessions)> InvokeAsync(ToolVersionDefinition definition)
    {
        var registry = new RecordingConnectorRegistry();
        var sessions = new RecordingSessionProvider();
        var binding = new PinnedToolBinding(new[] { new PinnedTool(definition) }, "node-1", registry, sessions, NullLogger.Instance);
        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "lookup_items", "{\"q\":\"x\"}"), CancellationToken.None);
        return (result, registry, sessions);
    }

    private static void AssertNothingExecuted(RecordingConnectorRegistry registry, RecordingSessionProvider sessions)
    {
        Assert.Empty(registry.Created);
        Assert.Empty(sessions.Opens);
        Assert.Equal(0, sessions.CloseCount);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>A Planned operation is a Refused result with the code OPERATION_NOT_AVAILABLE, and nothing is created, opened or invoked.</summary>
    [Theory]
    [InlineData("BrowserAutomation", "click")]
    [InlineData("Slack", "post_message")]
    [InlineData("HttpApi", "request")]
    public async Task PlannedOperation_IsRefused_AndNothingIsExecuted(string connector, string key)
    {
        var (result, registry, sessions) = await InvokeAsync(Definition(connector, key, "Planned"));

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A connector with no Available operation is refused with CONNECTOR_NOT_AVAILABLE, even where the operation row is Planned or missing, and nothing executes.</summary>
    [Theory]
    [InlineData("BrowserAutomation", "click", "Planned")]
    [InlineData("HttpApi", "request", null)]
    [InlineData("HttpApi", null, null)]
    public async Task ConnectorWithNoAvailableOperation_IsRefusedWithTheConnectorCode(string connector, string? key, string? status)
    {
        var (result, registry, sessions) = await InvokeAsync(Definition(connector, key, status, connectorAvailable: false));

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("CONNECTOR_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A Planned operation of a connector that has an Available one is refused with the operation code, not the connector code.</summary>
    [Fact]
    public async Task PlannedOperation_OfAConnectorWithAnAvailableOne_IsRefusedWithTheOperationCode()
    {
        var (result, registry, sessions) = await InvokeAsync(Definition("HttpApi", "later", "Planned", connectorAvailable: true));

        Assert.False(result.Succeeded);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        Assert.DoesNotContain("CONNECTOR_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>An operation whose status could not be resolved is refused with OPERATION_NOT_AVAILABLE and nothing executes (fail closed).</summary>
    [Theory]
    [InlineData("HttpApi", null)]
    [InlineData("HttpApi", "request")]
    [InlineData("BrowserAutomation", "click")]
    public async Task UnresolvedOperationStatus_IsRefused_FailClosed(string connector, string? key)
    {
        var (result, registry, sessions) = await InvokeAsync(Definition(connector, key, status: null));

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>A connector with no runtime in this process is refused and executes nothing even when its catalog status says Available.</summary>
    [Fact]
    public async Task ConnectorWithNoRuntime_IsRefused_EvenWithAnAvailableStatus()
    {
        // build-browser-engine: BrowserAutomation now has a runtime (in a Runner that composes the engine), so the example connector with none is Slack.
        var (result, registry, sessions) = await InvokeAsync(Definition("Slack", "post_message", "Available"));

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("unsupported_connector", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>
    /// A browser tool dispatched by a host that composes no browser runtime fails ENGINE_NOT_AVAILABLE as a platform fault (revision 2 of
    /// build-browser-connection-wizard: the step fails instead of the model improvising) and executes nothing, even when the catalog says Available.
    /// </summary>
    [Fact]
    public async Task BrowserTool_WithoutABrowserRuntime_IsAPlatformFault_NothingExecutes()
    {
        var (result, registry, sessions) = await InvokeAsync(Definition("BrowserAutomation", "click", "Available"));

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.PlatformFault, result.ErrorKind);
        Assert.Contains("ENGINE_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }

    /// <summary>An HttpApi tool with a NULL key (the shape of every tool saved before the catalog) still invokes when the catalog holds request as Available.</summary>
    [Fact]
    public async Task HttpApiToolWithNullKey_StillInvokes()
    {
        var (result, registry, sessions) = await InvokeAsync(Definition(key: null, status: "Available"));

        Assert.True(result.Succeeded);
        Assert.Single(registry.Connector.Invocations);
        Assert.Single(sessions.Opens);
        Assert.Equal(1, sessions.CloseCount);
    }

    /// <summary>An explicit "request" key invokes exactly like the NULL default.</summary>
    [Fact]
    public async Task HttpApiToolWithRequestKey_Invokes()
    {
        var (result, registry, _) = await InvokeAsync(Definition(key: "request", status: "Available"));

        Assert.True(result.Succeeded);
        Assert.Single(registry.Connector.Invocations);
    }

    /// <summary>An HttpApi tool naming an operation other than request has no runtime on this platform and is refused with the same code.</summary>
    [Fact]
    public async Task HttpApiToolWithAnotherOperation_IsRefused()
    {
        var (result, registry, sessions) = await InvokeAsync(Definition(key: "something_else", status: "Available"));

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        AssertNothingExecuted(registry, sessions);
    }
}
