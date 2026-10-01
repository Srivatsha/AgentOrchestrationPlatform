// File: ToolkitInvokerAdapter.cs
// Composes the Agent Harness's own port (IToolInvoker, Application/Interfaces/IToolInvoker.cs -
// "this component's own Application port... that hides which IConnectorRegistry/IToolConnector
// combination actually served the call") with the real, already-Approved Agent Toolkit
// IConnectorRegistry/IToolConnector - the second of the two adapters this chunk's own SKILL.md
// flags ("check whether Harness's mirrored ports need a thin adapter here too"), alongside
// LlmGatewayClientAdapter.cs for ILlmClient.
//
// SCOPE NOTE: the sample workflow (platform-flow-atlas.html §02) never has a Harness node invoke a
// tool mid-turn - "Validate"/"Fix / Transform" are pure reasoning turns. This adapter is still
// shipped for real (not stubbed) for completeness/composability, and is unit-tested against a real
// HttpApiConnector + real InMemoryConnectorRegistry the same way ToolkitActionNodeExecutorTests
// exercises the toolkit action node. One real limitation, disclosed rather than worked around:
// Harness's own ToolInvocationRequest (Application/Models/ToolInvocationRequest.cs) carries
// RunId/ToolCallId/ToolName/ArgumentsJson but no NodeId, while the Toolkit's
// ToolInvocationRequest requires one purely for log correlation - this adapter substitutes
// ToolCallId in that slot, since no NodeId is available at this call boundary and ToolCallId is
// still a real, stable per-call correlation identifier.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using HarnessInterfaces = AgentPlatform.AgentHarness.Application.Interfaces;
using HarnessModels = AgentPlatform.AgentHarness.Application.Models;
using ToolkitDtos = AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>Adapts the Agent Harness's own <see cref="HarnessInterfaces.IToolInvoker"/> port onto the real Agent Toolkit connector pipeline.</summary>
public sealed class ToolkitInvokerAdapter : HarnessInterfaces.IToolInvoker
{
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ISessionProvider _sessionProvider;

    /// <summary>Creates the adapter over the real Toolkit connector registry and this chunk's own real "HttpApi" session provider.</summary>
    /// <param name="connectorRegistry">Resolves a fresh <see cref="IToolConnector"/> instance per call.</param>
    /// <param name="sessionProvider">Opens/closes the real, credential-broker-backed session a connector rides.</param>
    public ToolkitInvokerAdapter(IConnectorRegistry connectorRegistry, ISessionProvider sessionProvider)
    {
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open a real session for this call's target type via <see cref="ISessionProvider"/>
    ///    (the same real Credential Broker checkout/revoke lifecycle
    ///    <see cref="NodeExecutors.ToolkitActionNodeExecutor"/> uses).
    /// 2. Resolve a fresh connector instance and connect it to that session via the
    ///    <see cref="ToolkitSessionHandleAdapter"/> seam.
    /// 3. Invoke the tool call and map the Toolkit's result shape onto the Harness's own.
    /// 4. Always disconnect the connector and close the session, in a <c>finally</c>, regardless
    ///    of outcome - a failed tool call must never leak an open session or an unrevoked credential.
    /// </remarks>
    public async Task<HarnessModels.ToolInvocationResult> InvokeAsync(HarnessModels.ToolInvocationRequest request, CancellationToken ct)
    {
        var connectorType = request.ToolName;
        var runtimeSession = await _sessionProvider.OpenAsync(
            new SessionRequest(
                RunId: new RunId(request.RunId),
                NodeId: request.ToolCallId,
                TargetType: connectorType,
                ScopeName: "invoke",
                RequestedCredentialTtl: null,
                RecordingRequired: false,
                Properties: new Dictionary<string, string>()),
            ct).ConfigureAwait(false);

        var connector = _connectorRegistry.CreateConnector(connectorType);
        try
        {
            await connector.ConnectAsync(new ToolkitSessionHandleAdapter(runtimeSession), ct).ConfigureAwait(false);

            var toolkitResult = await connector.InvokeAsync(
                new ToolkitDtos.ToolInvocationRequest(request.RunId, request.ToolCallId, request.ArgumentsJson),
                ct).ConfigureAwait(false);

            return toolkitResult.Success
                ? new HarnessModels.ToolInvocationResult(request.ToolCallId, true, toolkitResult.OutputJson ?? string.Empty, HarnessModels.ToolInvocationErrorKind.None)
                : new HarnessModels.ToolInvocationResult(request.ToolCallId, false, string.Empty, MapErrorKind(toolkitResult.ErrorCategory));
        }
        finally
        {
            await connector.DisconnectAsync().ConfigureAwait(false);
            await _sessionProvider.CloseAsync(runtimeSession).ConfigureAwait(false);
        }
    }

    /// <summary>Maps the Toolkit's <see cref="ConnectorErrorCategory"/> onto the Harness's own <see cref="HarnessModels.ToolInvocationErrorKind"/>.</summary>
    /// <param name="category">The Toolkit-reported category, or null on success.</param>
    /// <returns>The equivalent Harness-side classification.</returns>
    private static HarnessModels.ToolInvocationErrorKind MapErrorKind(ConnectorErrorCategory? category) => category switch
    {
        ConnectorErrorCategory.Transient => HarnessModels.ToolInvocationErrorKind.Transient,
        ConnectorErrorCategory.Timeout => HarnessModels.ToolInvocationErrorKind.Timeout,
        ConnectorErrorCategory.TargetRejected => HarnessModels.ToolInvocationErrorKind.TargetRejected,
        _ => HarnessModels.ToolInvocationErrorKind.TargetRejected
    };
}
