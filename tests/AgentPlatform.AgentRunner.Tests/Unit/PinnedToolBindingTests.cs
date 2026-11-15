// File: PinnedToolBindingTests.cs
// Direct tests of PinnedToolBinding.InvokeAsync with recording doubles for the connector registry and the
// session provider, no database. They prove the binding's OWN rules independently of the Harness (whose
// allow-list check would otherwise mask them): an unlisted name is refused with zero registry or session
// calls, and the credential-backed session is always closed, even when the connector's disconnect throws.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Unit tests for the pinned tool binding's own dispatch rules.</summary>
public sealed class PinnedToolBindingTests
{
    /// <summary>Builds a pinned tool with a pinned GET operation, the query schema and an HttpApi credential scope.</summary>
    /// <param name="name">The tool name.</param>
    /// <returns>The pinned tool.</returns>
    private static PinnedTool Tool(string name) => new(new ToolVersionDefinition(
        Guid.NewGuid(), Guid.NewGuid(), null, name, "d", 1, DefinitionStatus.Published,
        "HttpApi", "{\"method\":\"GET\",\"url\":\"https://api.github.com/x\"}", QuerySchema, ToolSideEffect.ReadOnly,
        "HttpApi", "search", Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        OperationStatus: "Available", ConnectorHasAvailableOperation: true));

    /// <summary>Builds the binding over one pinned tool with fresh recording doubles.</summary>
    /// <param name="registry">Receives the registry double.</param>
    /// <param name="sessions">Receives the session provider double.</param>
    /// <returns>The binding.</returns>
    private static PinnedToolBinding Build(out RecordingConnectorRegistry registry, out RecordingSessionProvider sessions)
    {
        registry = new RecordingConnectorRegistry();
        sessions = new RecordingSessionProvider();
        return new PinnedToolBinding(new[] { Tool("lookup_items") }, "node-1", registry, sessions, NullLogger.Instance);
    }

    /// <summary>A name that is not in the pinned set is refused by the binding itself, touching neither the registry nor the session provider.</summary>
    [Fact]
    public async Task UnlistedToolName_IsRefusedByTheBinding_WithZeroRegistryOrSessionCalls()
    {
        var binding = Build(out var registry, out var sessions);

        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "not_pinned", "{\"q\":\"x\"}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("tool_not_allowed", result.ResultJson);
        Assert.Empty(registry.Created);
        Assert.Empty(sessions.Opens);
        Assert.Equal(0, sessions.CloseCount);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>If the connector's disconnect throws, the session is still closed and the tool result is still returned.</summary>
    [Fact]
    public async Task ConnectorDisconnectThrows_SessionIsStillClosed()
    {
        var binding = Build(out var registry, out var sessions);
        registry.Connector.ThrowOnDisconnect = true;

        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "lookup_items", "{\"q\":\"x\"}"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Single(sessions.Opens);
        Assert.Equal(1, sessions.CloseCount);
        Assert.Single(registry.Connector.Invocations);
    }
}
