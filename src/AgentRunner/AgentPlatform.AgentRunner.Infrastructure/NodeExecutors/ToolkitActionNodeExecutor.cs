// File: ToolkitActionNodeExecutor.cs
// The "toolkit.http" node type - binds the sample workflow's "Extract Data"/"Submit" action nodes
// (platform-flow-atlas.html §02 labels them "Toolkit: mainframe connector", but build-agent-toolkit
// shipped only the real HttpApiConnector, mainframe/Playwright/thick-client explicitly deferred
// and approved as deferred - this substitution is expected, per this chunk's own pre-start
// review) to the real Agent Toolkit pipeline: open a real, credential-broker-backed session via
// this chunk's own HttpApiSessionProvider, adapt it onto the Toolkit's own ISessionHandle shape via
// ToolkitSessionHandleAdapter, connect the real HttpApiConnector, invoke it, and always tear both
// down - the real side-effecting boundary §7's INodeExecutor contract describes ("this method IS
// the side-effecting boundary the orchestrator itself must never cross directly").
//
// IDEMPOTENCY: NOT idempotent, and this is documented rather than silently assumed (this chunk's
// own Definition of Done: "every INodeExecutor is idempotent, or explicitly documents why it's
// safe not to be"). A DTF activity's recorded result is what gets replayed after a process
// restart, never the activity body itself re-running for an already-completed step (see
// WorkflowOrchestration.cs's own header) - so an in-flight HTTP call that crashes mid-invocation,
// before DTF ever records a result, WILL be re-attempted from scratch on restart. For an
// idempotent target (the common real-world case for a GET-style "Extract Data" read) this is
// harmless; for a non-idempotent write (a POST-style "Submit"), this component leaves
// exactly-once delivery to the target system's own idempotency-key support if it has one - the
// same limitation every real workflow engine's activity-retry model shares, not something this
// chunk can solve generically without a target-specific idempotency contract to build against.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;

/// <summary>Executor for a <c>"toolkit.http"</c> node - a real HTTP call through the Agent Toolkit's connector pipeline.</summary>
public sealed class ToolkitActionNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "toolkit.http";

    private readonly ISessionProvider _sessionProvider;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly IConnectorAvailabilityReader _availability;
    private readonly ILogger<ToolkitActionNodeExecutor> _logger;

    /// <summary>Creates the executor over the real session provider and connector registry it composes.</summary>
    /// <param name="sessionProvider">Resolves the "HttpApi"-targeted <see cref="ISessionProvider"/> - this chunk's own <see cref="HttpApiSessionProvider"/>.</param>
    /// <param name="connectorRegistry">The real Agent Toolkit connector registry.</param>
    /// <param name="availability">Reads connector and operation availability from the operations catalog; consulted before any session is opened.</param>
    /// <param name="logger">Structured logger for this node's real HTTP calls.</param>
    public ToolkitActionNodeExecutor(
        ISessionProvider sessionProvider,
        IConnectorRegistry connectorRegistry,
        IConnectorAvailabilityReader availability,
        ILogger<ToolkitActionNodeExecutor> logger)
    {
        _sessionProvider = sessionProvider;
        _connectorRegistry = connectorRegistry;
        _availability = availability;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Parse this node's Properties into ToolkitActionNodeOptions.
    /// 1b. Read the connector and operation availability from the operations catalog (platform built-ins, fail closed) BEFORE any
    ///    session, credential or connector: Planned or unknown refuses with CONNECTOR_NOT_AVAILABLE / OPERATION_NOT_AVAILABLE
    ///    (Validation, fixed message); an unreadable catalog is a Transient failure. Only HttpApi request has a runtime here.
    /// 2. Open a real session via ISessionProvider, scoped to this run/node/target/credential
    ///    scope - the real Credential Broker checkout happens here, audited under this run's id.
    /// 3. Resolve a fresh connector instance and connect it via the ToolkitSessionHandleAdapter
    ///    seam (the resolution to this chunk's own headline ISessionHandle integration gap).
    /// 4. Invoke the call and classify the result - never let an exception escape uncategorized.
    /// 5. Always disconnect the connector and close the session (in `finally`), so a failed call
    ///    never leaks an open session or an unrevoked credential lease.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        // build-connector-credentials: the session's Broker calls mint their token for the run's tenant (from the validated run context, never a client value).
        using var tenantScope = ServiceCallScope.ForTenant(context.TenantId);
        return await ExecuteCoreAsync(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the node inside the run's tenant scope (the original body of <see cref="ExecuteAsync"/>).</summary>
    /// <param name="context">The node context.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The node result.</returns>
    private async Task<NodeResult> ExecuteCoreAsync(NodeContext context, CancellationToken cancellationToken)
    {
        ToolkitActionNodeOptions options;
        try
        {
            options = ToolkitActionNodeOptions.FromProperties(context.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, ex.Message);
        }

        ConnectorAvailability availability;
        try
        {
            availability = await _availability.GetAsync(options.ConnectorType, options.ConnectorOperationKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: an unreadable catalog is a transient error the retry policy may react to, never an execution.
            _logger.LogWarning(ex, "Node {NodeId}: the connector operations catalog could not be read; nothing was executed.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Transient, "The connector catalog could not be read, so the node was not run. Try again shortly.");
        }

        if (availability.RefusalCode is { } refusal)
        {
            _logger.LogWarning(
                "Node {NodeId}: toolkit node refused with {Code} (connector {ConnectorType}, operation {OperationKey}); nothing was executed.",
                context.NodeId, refusal, options.ConnectorType, availability.EffectiveOperationKey);
            return NodeResult.Failed(
                context.NodeId,
                NodeErrorCategory.Validation,
                refusal == ConnectorOperationRule.ConnectorNotAvailableCode
                    ? $"{refusal}: this node's connector has no available operation on this platform, so it cannot run."
                    : $"{refusal}: this node's connector operation is not available (planned, internal, or not found in the catalog), so it cannot run.");
        }

        if (!ConnectorOperationRule.IsLegacyRequest(options.ConnectorType, availability.EffectiveOperationKey))
        {
            // Available in the catalog but this executor only knows how to run HttpApi request (arguments are Method/Url/Body).
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, $"{ConnectorOperationRule.NotAvailableCode}: this node's connector operation has no runtime in this executor.");
        }

        IRuntimeSessionHandle runtimeSession;
        try
        {
            runtimeSession = await _sessionProvider.OpenAsync(
                new SessionRequest(
                    RunId: new RunId(context.RunId),
                    NodeId: context.NodeId,
                    TargetType: options.ConnectorType,
                    ScopeName: options.ScopeName,
                    RequestedCredentialTtl: null,
                    RecordingRequired: false,
                    Properties: context.Properties),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Node {NodeId}: failed to open a session for target type {TargetType}.", context.NodeId, options.ConnectorType);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.CredentialFailure, $"Failed to open session: {ex.Message}");
        }

        var connector = _connectorRegistry.CreateConnector(options.ConnectorType);
        try
        {
            await connector.ConnectAsync(new ToolkitSessionHandleAdapter(runtimeSession), cancellationToken).ConfigureAwait(false);

            var argumentsJson = JsonSerializer.Serialize(new HttpApiInvocationArguments(options.Method, options.Url, Headers: null, options.Body));
            var toolkitResult = await connector.InvokeAsync(
                new ToolInvocationRequest(context.RunId, context.NodeId, argumentsJson),
                cancellationToken).ConfigureAwait(false);

            // Host only: a bound URL can carry a secret in its path or query. Same rule as HttpApiConnector.
            var targetHost = Uri.TryCreate(options.Url, UriKind.Absolute, out var targetUri) ? targetUri.Host : "(non-absolute URL)";
            _logger.LogInformation("Node {NodeId}: toolkit call to {Host} succeeded={Success}.", context.NodeId, targetHost, toolkitResult.Success);

            if (!toolkitResult.Success)
            {
                return NodeResult.Failed(context.NodeId, MapErrorCategory(toolkitResult.ErrorCategory), toolkitResult.ErrorMessage ?? "Toolkit call failed.");
            }

            var outputSummary = toolkitResult.WasTruncated ? "Toolkit call succeeded (output truncated)." : "Toolkit call succeeded.";
            return NodeResult.Succeeded(context.NodeId, toolkitResult.OutputJson, outputSummary);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Node {NodeId}: toolkit call raised an unhandled exception.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Unknown, ex.Message);
        }
        finally
        {
            await connector.DisconnectAsync().ConfigureAwait(false);
            await _sessionProvider.CloseAsync(runtimeSession).ConfigureAwait(false);
        }
    }

    /// <summary>Maps the Toolkit's <see cref="ConnectorErrorCategory"/> onto this component's own <see cref="NodeErrorCategory"/>.</summary>
    /// <param name="category">The Toolkit-reported category, or null.</param>
    /// <returns>The equivalent <see cref="NodeErrorCategory"/>.</returns>
    private static NodeErrorCategory MapErrorCategory(ConnectorErrorCategory? category) => category switch
    {
        ConnectorErrorCategory.Transient => NodeErrorCategory.Transient,
        ConnectorErrorCategory.Timeout => NodeErrorCategory.Transient,
        ConnectorErrorCategory.TargetRejected => NodeErrorCategory.ToolFailure,
        _ => NodeErrorCategory.Unknown
    };
}
