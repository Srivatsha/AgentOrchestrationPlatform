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
using AgentCatalogInterfaces = AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Rules;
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
    private readonly AgentCatalogInterfaces.IConnectorAvailabilityReader _availability;

    /// <summary>Creates the adapter over the real Toolkit connector registry and this chunk's own real "HttpApi" session provider.</summary>
    /// <param name="connectorRegistry">Resolves a fresh <see cref="IToolConnector"/> instance per call.</param>
    /// <param name="sessionProvider">Opens/closes the real, credential-broker-backed session a connector rides.</param>
    /// <param name="availability">Reads connector and operation availability from the operations catalog; consulted before any session is opened.</param>
    public ToolkitInvokerAdapter(IConnectorRegistry connectorRegistry, ISessionProvider sessionProvider, AgentCatalogInterfaces.IConnectorAvailabilityReader availability)
    {
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
        _availability = availability;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Chosen design (build-connector-operations-catalog, closes finding N4): this path is catalog-checked AND restricted to the
    /// HttpApi "request" operation. The tool name is a connector type, there is no operation key, so only the connector's default
    /// operation can be meant, and only HttpApi has a runtime whose arguments this path can validate. Anything else is refused
    /// (Refused kind, JSON body with the code) before a session, credential or connector is touched.
    ///
    /// Steps:
    /// 0. Read the availability of (tool name, default operation) from the operations catalog; Planned, unknown or non-HttpApi is
    ///    refused with CONNECTOR_NOT_AVAILABLE / OPERATION_NOT_AVAILABLE; an unreadable catalog returns a Transient failure.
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

        AgentCatalogInterfaces.ConnectorAvailability availability;
        try
        {
            availability = await _availability.GetAsync(connectorType, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: nothing runs when the catalog cannot be read.
            return Refusal(request, "CATALOG_UNAVAILABLE", "The connector catalog could not be read, so nothing was run.", HarnessModels.ToolInvocationErrorKind.Transient);
        }

        if (availability.RefusalCode is { } refusal)
        {
            return Refusal(request, refusal, "This connector operation is not available on this platform, so nothing was run.", HarnessModels.ToolInvocationErrorKind.Refused);
        }

        if (!string.Equals(connectorType, ConnectorOperationRule.HttpApiConnectorType, StringComparison.Ordinal)
            || !string.Equals(availability.EffectiveOperationKey, ConnectorOperationRule.HttpApiDefaultOperationKey, StringComparison.Ordinal))
        {
            return Refusal(request, ConnectorOperationRule.NotAvailableCode, "This connector operation has no runtime on this path, so nothing was run.", HarnessModels.ToolInvocationErrorKind.Refused);
        }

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

    /// <summary>Builds a refusal result: nothing was sent to any connector and no session was opened.</summary>
    /// <param name="request">The call.</param>
    /// <param name="code">The machine-readable code.</param>
    /// <param name="message">A fixed, internals-free explanation.</param>
    /// <param name="kind">Refused for a catalog refusal; Transient when the catalog was unreachable.</param>
    /// <returns>A failed result with a structured JSON body.</returns>
    private static HarnessModels.ToolInvocationResult Refusal(HarnessModels.ToolInvocationRequest request, string code, string message, HarnessModels.ToolInvocationErrorKind kind) =>
        new(request.ToolCallId, false, System.Text.Json.JsonSerializer.Serialize(new { error = code, message }), kind);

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
