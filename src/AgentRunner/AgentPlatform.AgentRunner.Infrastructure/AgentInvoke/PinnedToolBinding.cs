// File: PinnedToolBinding.cs
// The Runner-side dispatcher for an agent run: the per-request allow-list and the only path from a
// model's tool call to a connector. It is NOT ToolkitInvokerAdapter. That adapter treats the model's
// tool name as the connector type and hard-codes scope "invoke"; this binding does neither.
//
// Rules, each enforced here:
//   * The model's tool name is only ever LOOKED UP in the pinned tool set. No match means refused
//     before any connector or session is touched.
//   * Connector type, operation (method and URL), credential target type and credential scope all come
//     from the pinned ToolVersion. Model arguments fill only input-schema slots (see HttpApiToolMapper).
//   * A tool whose connector has no Available operation in connectors.ConnectorOperations is refused with CONNECTOR_NOT_AVAILABLE,
//     and one whose operation is Planned with OPERATION_NOT_AVAILABLE (both read from the catalog data, see ConnectorOperationRule);
//     an HttpApi tool whose operation is not "request" is also refused with OPERATION_NOT_AVAILABLE, before arguments, credentials, a session or
//     a connector are touched. A NULL operation key means the connector's default ("request" for HttpApi), so tools saved
//     before the operations catalog keep working. A connector type with no runtime stays refused as unsupported_connector.
//   * Arguments are validated (bounded JSON object, conforming to the schema's top level) BEFORE any
//     connector or session is created; failures are returned as a Refused result.
//   * A tool with no credential pointer, or whose credential target type is not the one this Runner's
//     session provider serves, is refused rather than defaulted to some scope.
//   * build-capabilities-17b: a call whose name is an ACTION OF THIS STEP'S CAPABILITY PLAN (browser_click, sql_read_table, calculate_evaluate ...) goes to CapabilityActionRuntime, which runs the same
//     project link gate and engine rules a tool call does; a name in neither the pinned tools nor the plan is refused tool_not_allowed. The plan is fixed before the first call: nothing a result says can add to it.
//   * A Documents tool with operation read_document (build-pdf-document-reading) never opens a session or a connector: it runs ReadDocumentRuntime, which
//     reads an artifact of this run with the run's tenant, after the availability refusal and before any argument mapping. No credential pointer is needed.
// build-project-connections D4: the first thing the definition runtime does is the project link gate; a link refusal comes back as ToolInvocationErrorKind.LinkRefused (the Harness stops the agent loop
// without telling the model, like a platform fault, but the node then fails Validation: never retried). The pin's OperationKey rides in the run lease. This binding runs inside the node-execution activity;
// no orchestration step changes.
// build-agents-as-tools: the binding for a version is pinned tools + declared capabilities + DELEGATE AGENTS. A delegate entry is an Agent Card turned into a tool whose name is generated from the card (never model-supplied);
//   a call to it goes to DelegatedCallRunner (depth, cycle, kind adapter, shared allowance and input gates, then the transport adapter chosen by the callee's Kind). It is the same allow-list and the same dispatcher as a tool: a name
//   not offered is refused by the Harness before this binding is reached.
// The result handed back to the model is structured JSON data and never contains session handles,
// credential material, resolved headers or a full URL.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Microsoft.Extensions.Logging;
using ToolkitDtos = AgentPlatform.AgentToolkit.Application.Dtos;
using CatalogModels = AgentPlatform.AgentCatalog.Application.Models;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>The allow-list and dispatcher for one agent.invoke execution, built from a pinned tool set.</summary>
public sealed class PinnedToolBinding : IToolBinding
{
    private const string HttpApiConnectorType = "HttpApi";

    private readonly IReadOnlyDictionary<string, PinnedTool> _tools;
    private readonly string _nodeId;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ISessionProvider _sessionProvider;
    private readonly ILogger _logger;
    private readonly DefinitionRunContext? _definition;
    private readonly DocumentRunContext? _documents;
    private readonly CapabilityRunContext? _capabilities;
    private readonly DelegationRunContext? _delegation;

    /// <summary>Code: this binding was built without the document runtime.</summary>
    public const string DocumentRuntimeUnavailableCode = "DOCUMENT_RUNTIME_UNAVAILABLE";

    /// <summary>Creates a binding over a pinned tool set.</summary>
    /// <param name="tools">The pinned tools; the only names the model may call.</param>
    /// <param name="nodeId">The graph node id, used to correlate the session request.</param>
    /// <param name="connectorRegistry">Creates a fresh connector per call, by the pinned connector type only.</param>
    /// <param name="sessionProvider">Opens the credential-backed session, with the pinned scope only.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    /// <param name="definition">The definition path (build-connector-framework): the runtime for definition-backed tools and the read_artifact tool of this node visit. Null means definition tools are refused with DEFINITION_RUNTIME_UNAVAILABLE.</param>
    /// <param name="documents">The document path (build-pdf-document-reading): the runtime for Documents/read_document tools and the run's tenant. Null means such tools are refused with DOCUMENT_RUNTIME_UNAVAILABLE.</param>
    /// <param name="capabilities">build-capabilities-17b: this step's capability plan and runtime; null offers no capability action.</param>
    /// <param name="delegation">build-agents-as-tools: the delegate agents this agent may call and the tree's shared scope; null offers no agent tool.</param>
    public PinnedToolBinding(
        IReadOnlyList<PinnedTool> tools,
        string nodeId,
        IConnectorRegistry connectorRegistry,
        ISessionProvider sessionProvider,
        ILogger logger,
        DefinitionRunContext? definition = null,
        DocumentRunContext? documents = null,
        CapabilityRunContext? capabilities = null,
        DelegationRunContext? delegation = null)
    {
        _delegation = delegation;
        _capabilities = capabilities;
        _documents = documents;
        _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _nodeId = nodeId;
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
        _logger = logger;
        _definition = definition;
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<string> AllowedToolNames =>
        (_definition?.ReadArtifact is null ? _tools.Keys : _tools.Keys.Append(ReadArtifactTool.ToolName))
            .Concat(_capabilities?.Plan.Actions.Select(a => a.Name) ?? Enumerable.Empty<string>())
            .Concat(_delegation?.Cards.Keys ?? Enumerable.Empty<string>()).ToArray();

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 0a. (build-agents-as-tools) A name that is the generated tool name of a delegate agent goes to DelegatedCallRunner (gates, record, audit, transport); nothing below runs.
    /// 0. A name in this step's capability plan is served by CapabilityActionRuntime (link gate, engine rules, audit), and nothing below runs.
    /// 1. Look the name up in the pinned set only (defence in depth: the Harness already checked it).
    /// 1b. Refuse a Planned operation (OPERATION_NOT_AVAILABLE) before anything else runs; nothing is executed.
    /// 2. Validate the arguments against the pinned input schema; refuse on failure, before any connector or session.
    /// 3. Map the arguments onto the connector call from the pinned operation config; refuse on failure.
    /// 4. Refuse a tool without a usable pinned credential pointer.
    /// 5. Open a session for the pinned target type and scope, create the pinned connector type, invoke, and always disconnect and close.
    /// 6. Return the connector output as the tool result, or a structured error body.
    /// </remarks>
    public async Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
    {
        if (_definition?.ReadArtifact is { } readArtifact && string.Equals(request.ToolName, ReadArtifactTool.ToolName, StringComparison.Ordinal))
        {
            // The built-in tool (C42, C43): offered only when the agent pins a definition-backed tool; same tenant, project and run only.
            var read = await readArtifact.ReadAsync(_definition.TenantId, request.RunId, request.ArgumentsJson, ct).ConfigureAwait(false);
            return new ToolInvocationResult(request.ToolCallId, read.Succeeded, read.Json, read.Succeeded ? ToolInvocationErrorKind.None : ToolInvocationErrorKind.Refused);
        }

        if (_delegation is not null && _delegation.Cards.TryGetValue(request.ToolName, out var delegateCard))
        {
            // build-agents-as-tools: a delegate agent. The name is looked up in the cards generated for THIS version only; the model cannot reach any other agent.
            return await DelegatedCallRunner.InvokeAsync(_delegation, delegateCard, request, _logger, ct).ConfigureAwait(false);
        }

        if (_capabilities?.Plan.Find(request.ToolName) is { } capabilityAction)
        {
            // build-capabilities-17b: a capability action of this step's plan (the Harness already checked the name against AllowedToolNames).
            return await _capabilities.Runtime.InvokeAsync(_capabilities.TenantId, _nodeId, capabilityAction, request, ct).ConfigureAwait(false);
        }

        if (!_tools.TryGetValue(request.ToolName, out var tool))
        {
            return Refused(request, "tool_not_allowed", "This tool is not available to this agent.");
        }

        var definition = tool.Definition;
        if (definition.AvailabilityRefusalCode is { } availabilityCode)
        {
            _logger.LogWarning(
                "Node {NodeId}: pinned tool {ToolName} (operation {OperationKey} of connector {ConnectorType}) was refused with {Code}; nothing was executed.",
                _nodeId, definition.ToolName, definition.EffectiveOperationKey, definition.ConnectorType, availabilityCode);
            return Refused(
                request,
                availabilityCode,
                availabilityCode == ConnectorOperationRule.ConnectorNotAvailableCode
                    ? "This tool's connector has no available operation on this platform, so it cannot run."
                    : "This tool's connector operation is not available (planned, internal, or not found in the catalog), so it cannot run.");
        }

        if (ConnectorOperationRule.IsReadDocument(definition.ConnectorType, definition.EffectiveOperationKey))
        {
            // build-pdf-document-reading: the built-in Documents/read_document operation. No connector, no session, no credential: it reads an artifact
            // of this run through ReadDocumentRuntime, with the run's tenant, and never takes the HttpApi paths below.
            return await InvokeReadDocumentAsync(request, definition, ct).ConfigureAwait(false);
        }

        if (DefinitionToolRuntime.IsBrowserTool(definition))
        {
            // build-browser-engine: a BrowserAutomation tool never takes the HttpApi paths; the engine runtime loads the pinned connection and runs ONE command. Only BROWSER_BUSY (nothing was
            // launched) is retryable (BE-C17); a refusal or any other failure is final.
            if (_definition is null)
            {
                return Failed(request, DefinitionToolRuntime.EngineNotAvailable, "PlatformFault", "This tool's connector engine is not available on this runner, so nothing was run.", ToolInvocationErrorKind.PlatformFault);
            }

            var browserOutcome = await _definition.Runtime.RunAsync(new DefinitionToolCall(_definition.TenantId, request.RunId, _nodeId, definition, request.ArgumentsJson), ct).ConfigureAwait(false);
            if (browserOutcome.IsOk)
            {
                return new ToolInvocationResult(request.ToolCallId, true, browserOutcome.ResultJson!, ToolInvocationErrorKind.None);
            }

            if (browserOutcome.LinkRefused)
            {
                return LinkRefused(request, browserOutcome.ErrorCode!, browserOutcome.ErrorMessage!);
            }

            if (browserOutcome.PlatformFault)
            {
                // Revision cycle 2: the platform could not provide a browser (low memory, launch failure, engine off, lost session). The harness ends the agent step with a node failure;
                // the model never sees this error, so it cannot guess URLs or report needs_review around it. The tool call is still recorded (failed, with the code).
                return Failed(request, browserOutcome.ErrorCode!, "PlatformFault", browserOutcome.ErrorMessage!, ToolInvocationErrorKind.PlatformFault);
            }

            if (browserOutcome.Retryable)
            {
                return Failed(request, browserOutcome.ErrorCode, "Transient", browserOutcome.ErrorMessage!, ToolInvocationErrorKind.Transient);
            }

            return browserOutcome.Refused
                ? Refused(request, browserOutcome.ErrorCode!, browserOutcome.ErrorMessage!)
                : Failed(request, browserOutcome.ErrorCode!, "TargetRejected", browserOutcome.ErrorMessage!, ToolInvocationErrorKind.TargetRejected);
        }

        if (definition.IsDefinitionBacked || ConnectorOperationRule.IsDefinition(definition.ConnectorType, definition.EffectiveOperationKey) || ConnectorOperationRule.IsRelational(definition.ConnectorType, definition.EffectiveOperationKey))
        {
            // C25: a definition tool never takes the legacy request path; the three pin columns choose the definition path and nothing else does.
            if (_definition is null)
            {
                return Refused(request, ConnectorOperationRule.DefinitionRuntimeUnavailableCode, "This tool runs a connector definition, which this runner cannot execute yet, so nothing was run.");
            }

            if (definition.Pin is null || !(ConnectorOperationRule.IsDefinition(definition.ConnectorType, definition.EffectiveOperationKey) || ConnectorOperationRule.IsRelational(definition.ConnectorType, definition.EffectiveOperationKey)))
            {
                // A 'definition' key without its three columns, or columns without the 'definition' key: never run as anything else.
                return Refused(request, DefinitionToolRuntime.DefinitionInvalidCode, "This tool's definition pin is incomplete, so nothing was run.");
            }

            var outcome = await _definition.Runtime.RunAsync(new DefinitionToolCall(_definition.TenantId, request.RunId, _nodeId, definition, request.ArgumentsJson), ct).ConfigureAwait(false);
            if (outcome.IsOk)
            {
                return new ToolInvocationResult(request.ToolCallId, true, outcome.ResultJson!, ToolInvocationErrorKind.None);
            }

            if (outcome.LinkRefused)
            {
                // build-project-connections D4: the project has no usable link: the step fails with the plain message; the model is never told and the node is not retried.
                return LinkRefused(request, outcome.ErrorCode!, outcome.ErrorMessage!);
            }

            return outcome.Refused
                ? Refused(request, outcome.ErrorCode!, outcome.ErrorMessage!)
                : Failed(request, outcome.ErrorCode!, outcome.ErrorCode is "TIMEOUT" ? "Timeout" : "TargetRejected", outcome.ErrorMessage!, outcome.ErrorCode is "TIMEOUT" ? ToolInvocationErrorKind.Timeout : ToolInvocationErrorKind.TargetRejected);
        }

        if (!ToolArgumentValidator.TryValidate(request.ArgumentsJson, definition.InputSchemaJson, out var arguments, out var argumentError))
        {
            return Refused(request, "invalid_arguments", argumentError);
        }

        if (!string.Equals(definition.ConnectorType, HttpApiConnectorType, StringComparison.Ordinal))
        {
            return Refused(request, "unsupported_connector", "This tool's connector type has no argument mapping on this platform yet.");
        }

        if (!ConnectorOperationRule.IsLegacyRequest(definition.ConnectorType, definition.EffectiveOperationKey))
        {
            return Refused(request, ConnectorOperationRule.NotAvailableCode, "This tool's connector operation has no runtime on this platform.");
        }

        var mapped = HttpApiToolMapper.Map(definition.OperationConfigJson, arguments);
        if (mapped.ConnectorArgumentsJson is null)
        {
            return Refused(request, "invalid_tool_configuration", mapped.Error ?? "The tool is misconfigured.");
        }

        if (definition.CredentialTargetType is null || definition.CredentialScopeName is null)
        {
            return Refused(request, "no_credential_scope", "This tool has no credential scope configured, so it cannot be dispatched.");
        }

        if (!string.Equals(definition.CredentialTargetType, _sessionProvider.TargetType, StringComparison.Ordinal))
        {
            return Refused(request, "unsupported_credential_target", "This tool's credential target type is not served by this runner.");
        }

        IRuntimeSessionHandle runtimeSession;
        try
        {
            runtimeSession = await _sessionProvider.OpenAsync(
                new SessionRequest(
                    RunId: new RunId(request.RunId),
                    NodeId: _nodeId,
                    TargetType: definition.CredentialTargetType,
                    ScopeName: definition.CredentialScopeName,
                    RequestedCredentialTtl: null,
                    RecordingRequired: false,
                    Properties: new Dictionary<string, string>()),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Node {NodeId}: session for pinned tool {ToolName} could not be opened.", _nodeId, definition.ToolName);
            return Failed(request, "credential_unavailable", "TargetRejected", "The credential for this tool could not be checked out.");
        }

        IToolConnector connector;
        try
        {
            connector = _connectorRegistry.CreateConnector(definition.ConnectorType);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await _sessionProvider.CloseAsync(runtimeSession).ConfigureAwait(false);
            _logger.LogWarning(ex, "Node {NodeId}: connector {ConnectorType} for pinned tool {ToolName} is unavailable.", _nodeId, definition.ConnectorType, definition.ToolName);
            return Failed(request, "connector_unavailable", "TargetRejected", "The connector for this tool is not available.");
        }

        try
        {
            await connector.ConnectAsync(new ToolkitSessionHandleAdapter(runtimeSession), ct).ConfigureAwait(false);
            var result = await connector.InvokeAsync(
                new ToolkitDtos.ToolInvocationRequest(request.RunId, request.ToolCallId, mapped.ConnectorArgumentsJson),
                ct).ConfigureAwait(false);

            // Host only: a URL can carry a secret in its path or query.
            _logger.LogInformation("Node {NodeId}: pinned tool {ToolName} called host {Host}, success={Success}.", _nodeId, definition.ToolName, mapped.Host, result.Success);

            return result.Success
                ? new ToolInvocationResult(request.ToolCallId, true, result.OutputJson ?? "{}", ToolInvocationErrorKind.None)
                : Failed(request, "tool_failed", result.ErrorCategory?.ToString() ?? "Unknown", result.ErrorMessage ?? "The tool call failed.", MapKind(result.ErrorCategory));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Node {NodeId}: pinned tool {ToolName} raised an unhandled exception.", _nodeId, definition.ToolName);
            return Failed(request, "tool_failed", "Unknown", "The tool call failed.");
        }
        finally
        {
            // Nested so the credential-backed session is closed even when the connector's own disconnect throws;
            // a failed disconnect is logged (no secrets) and does not replace the tool result.
            try
            {
                await connector.DisconnectAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Node {NodeId}: connector for pinned tool {ToolName} failed to disconnect.", _nodeId, definition.ToolName);
            }
            finally
            {
                await _sessionProvider.CloseAsync(runtimeSession).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Runs the built-in read_document operation for a pinned Documents tool.</summary>
    /// <param name="request">The call.</param>
    /// <param name="definition">The pinned tool version (already known to be Documents + read_document and Available).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The result JSON, or a refused or failed result with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse with DOCUMENT_RUNTIME_UNAVAILABLE when this binding was built without the document runtime.
    /// 2. Validate the arguments against the pinned input schema (bounded JSON object, declared keys only); refuse on failure.
    /// 3. Run the runtime with the run's tenant from the run context (never from the arguments).
    /// 4. Map the outcome: success as is; a refusal as Refused (never retried); a timeout or storage failure as a failed result (TargetRejected, or Transient for a momentary store outage).
    /// </remarks>
    private async Task<ToolInvocationResult> InvokeReadDocumentAsync(ToolInvocationRequest request, CatalogModels.ToolVersionDefinition definition, CancellationToken ct)
    {
        if (_documents is null)
        {
            return Refused(request, DocumentRuntimeUnavailableCode, "This runner cannot read documents, so nothing was run.");
        }

        if (!ToolArgumentValidator.TryValidate(request.ArgumentsJson, definition.InputSchemaJson, out _, out var argumentError))
        {
            return Refused(request, "invalid_arguments", argumentError);
        }

        var outcome = await _documents.Runtime.ReadAsync(new ReadDocumentCall(_documents.TenantId, request.RunId, _nodeId, definition.ToolVersionId, request.ArgumentsJson), ct).ConfigureAwait(false);
        if (outcome.IsOk)
        {
            return new ToolInvocationResult(request.ToolCallId, true, outcome.ResultJson!, ToolInvocationErrorKind.None);
        }

        return outcome.Kind switch
        {
            ReadDocumentFailureKind.Transient => Failed(request, outcome.ErrorCode!, "Transient", outcome.ErrorMessage!, ToolInvocationErrorKind.Transient),
            ReadDocumentFailureKind.Failed => Failed(request, outcome.ErrorCode!, "ToolFailure", outcome.ErrorMessage!, ToolInvocationErrorKind.TargetRejected),
            _ => Refused(request, outcome.ErrorCode!, outcome.ErrorMessage!)
        };
    }

    /// <summary>Builds a refused result: nothing was sent to any connector.</summary>
    /// <param name="request">The call.</param>
    /// <param name="code">A short machine-readable reason.</param>
    /// <param name="message">A model-safe explanation.</param>
    /// <returns>A failed, Refused result with a structured JSON body.</returns>
    private static ToolInvocationResult Refused(ToolInvocationRequest request, string code, string message) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, message }), ToolInvocationErrorKind.Refused, code);

    /// <summary>Builds the result of a project link refusal (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID): nothing was sent and no lease was requested.</summary>
    /// <param name="request">The call.</param>
    /// <param name="code">The stable refusal code.</param>
    /// <param name="message">The plain message shown as the step error.</param>
    /// <returns>A failed result of kind LinkRefused: the Harness records the call and stops the agent loop (the model never sees it), and the node fails Validation (never retried).</returns>
    private static ToolInvocationResult LinkRefused(ToolInvocationRequest request, string code, string message) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, category = "LinkRefused", message }), ToolInvocationErrorKind.LinkRefused, code);

    /// <summary>Builds a failed (dispatched or attempted) result with a structured body.</summary>
    /// <param name="request">The call.</param>
    /// <param name="code">A short machine-readable reason.</param>
    /// <param name="category">The error category text.</param>
    /// <param name="message">A model-safe explanation.</param>
    /// <param name="kind">The Harness-side error kind.</param>
    /// <returns>A failed result.</returns>
    private static ToolInvocationResult Failed(ToolInvocationRequest request, string code, string category, string message, ToolInvocationErrorKind kind = ToolInvocationErrorKind.TargetRejected) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, category, message }), kind, code);

    /// <summary>Maps the Toolkit's error category onto the Harness's error kind.</summary>
    /// <param name="category">The Toolkit category.</param>
    /// <returns>The Harness kind.</returns>
    private static ToolInvocationErrorKind MapKind(ConnectorErrorCategory? category) => category switch
    {
        ConnectorErrorCategory.Transient => ToolInvocationErrorKind.Transient,
        ConnectorErrorCategory.Timeout => ToolInvocationErrorKind.Timeout,
        _ => ToolInvocationErrorKind.TargetRejected
    };
}
