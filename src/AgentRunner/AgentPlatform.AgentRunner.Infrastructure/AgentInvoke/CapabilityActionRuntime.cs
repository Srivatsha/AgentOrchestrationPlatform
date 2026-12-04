// File: CapabilityActionRuntime.cs
// build-capabilities-17b. Serves ONE capability action call of an agent step (decision B). It runs inside the agent.invoke activity (never in orchestration code) and is the only path from a model's
// capability action to an engine. It adds NO new gate of its own: it turns the call into the very pinned call a tool would make and hands it to DefinitionToolRuntime, so every control tools
// already have applies unchanged and in the same order:
//   1. the PROJECT LINK GATE first (the run's project is linked to the connection, and a Selected link lists the operation; for sql the operation key is the manifest key of the approved query or
//      table, which is what a link's Selected list holds), with its plain refusals PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID (the step FAILS, the model is not told, no retry);
//   2. the engine's own rules (browser: outbound policy, revision binding, secure text origin check; relational: read-only validator, read-only login rules, Broker ProjectLinkPolicy lease).
// Before that, per call: the capability list is read again (cached) and a capability or operation that is switched off since the step started fails the step (CAPABILITY_OPERATION_DISABLED).
// The tenant is the run's (never from the model); the connection, definition version, credential pair and operation key come from the PLAN (the version's declaration), never from arguments.
//   * BROWSER: the model's arguments pass through to the engine binder, which refuses any key the operation does not declare (so no sessionId of another run, no host, no secureTextRef). Secure text:
//     only type_into with a model-chosen "field" (username or password) and no text, and only when the version fixed a Credential asset name. The asset is resolved AGAIN here for the run's tenant
//     and project (follow-up 3 of 17a): it must be a Credential asset of this connection's login (same target type and scope as the connection's Active revision), in the project's or the shared
//     scope; otherwise CAPABILITY_SECURE_TEXT_ASSET_UNUSABLE fails the step. The engine repeats its own asset check and types the value from the vault; the value never passes through here.
//   * SQL: describe_schema, read_table and query by NAME of a manifest operation the plan listed. The name picks the manifest operation (and is the link gate's operation key); the engine binds the
//     rest against the published declaration and re-validates an approved query with the read-only validator. The model never sees or sends SQL text.
//   * CALCULATE: the merged Expressions engine, no connection and no link gate; only the model's own text and values go in; failures name the line and reason, never a value.
// Results are untrusted data (the engines mark them): nothing in a result can add an action, widen one or change the connection, because the plan is fixed before the first call and the connection is
// never read from a result. Logs carry ids, the capability key and codes only: never an asset name, a query name, SQL text, a selector or a value.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.Expressions.Application;
using AgentPlatform.Expressions.Domain;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Serves capability action calls through the definition runtime.</summary>
public sealed class CapabilityActionRuntime
{
    /// <summary>The wall-clock deadline of one calculate evaluation (the same backstop the Calculate step uses).</summary>
    public static readonly TimeSpan CalculateDeadline = TimeSpan.FromSeconds(5);

    private const int MaxArgumentBytes = 64 * 1024;

    private readonly DefinitionToolRuntime _runtime;
    private readonly ICapabilityCatalogReader _catalog;
    private readonly IConnectionStore _connections;
    private readonly IRunAttributionReader _attribution;
    private readonly IExpressionCalculator _calculator;
    private readonly ICredentialAssetResolver? _assets;
    private readonly ILogger<CapabilityActionRuntime> _logger;

    /// <summary>Creates the runtime.</summary>
    /// <param name="runtime">The definition runtime (link gate, engines, audit).</param>
    /// <param name="catalog">Reads the capability list (cached).</param>
    /// <param name="connections">Reads the connection and its Active revision for the secure text re-check.</param>
    /// <param name="attribution">Reads the run's own project (for the secure text asset scope).</param>
    /// <param name="calculator">The Expressions engine.</param>
    /// <param name="logger">Logger (ids, capability key and codes only).</param>
    /// <param name="assets">Resolves a Credential asset for the run's tenant and project; null means secure text fails the step.</param>
    public CapabilityActionRuntime(
        DefinitionToolRuntime runtime, ICapabilityCatalogReader catalog, IConnectionStore connections, IRunAttributionReader attribution,
        IExpressionCalculator calculator, ILogger<CapabilityActionRuntime> logger, ICredentialAssetResolver? assets = null)
    {
        _runtime = runtime;
        _catalog = catalog;
        _connections = connections;
        _attribution = attribution;
        _calculator = calculator;
        _assets = assets;
        _logger = logger;
    }

    /// <summary>Serves one call.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context).</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <param name="action">The action from this step's plan (the name was already matched against the plan).</param>
    /// <param name="request">The model's call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result JSON, a refusal the model may correct, a failure, or a step failure (LinkRefused kind) for a platform-side problem.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the capability list again; a capability or operation that is gone or switched off fails the step (the model is not told).
    /// 2. Dispatch by capability key to the Browser, Sql or Calculate adapter; an unknown key fails the step.
    /// 3. Browser and Sql build a pinned call from the plan and hand it to the definition runtime (link gate first), then map its outcome.
    /// </remarks>
    public async Task<ToolInvocationResult> InvokeAsync(Guid tenantId, string nodeId, CapabilityAction action, ToolInvocationRequest request, CancellationToken cancellationToken)
    {
        AgentPlatform.AgentCatalog.Domain.Rules.CapabilityCatalog catalog;
        try
        {
            catalog = await _catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: the capability list could not be read ({FailureType}); the action was not run.", nodeId, ex.GetType().Name);
            return StepFailure(request, CapabilityActionCodes.CatalogUnavailable, "The capability list could not be read, so the action was not run.");
        }

        var type = catalog.Find(action.CapabilityKey);
        if (type is null || !type.IsAvailable || !CapabilityRegistry.HasAdapter(type.Key))
        {
            return StepFailure(request, CapabilityActionCodes.NotAvailable, "This capability cannot be run on this platform, so the step was stopped.");
        }

        var operation = type.FindOperation(action.OperationKey);
        if (operation is null || !operation.IsEnabled)
        {
            _logger.LogWarning("Node {NodeId}: capability {Capability} operation {Operation} is switched off; the step was stopped.", nodeId, type.Key, action.OperationKey);
            return StepFailure(request, CapabilityActionCodes.OperationDisabled, $"The action {operation?.DisplayName ?? action.OperationKey} has been switched off by the platform, so the step was stopped.");
        }

        // N1: a browser or sql action always carries a connection and a definition version from the plan; without them the link gate would be skipped, so the step fails closed.
        if (action.CapabilityKey is CapabilityRegistry.Browser or CapabilityRegistry.Sql
            && (action.ConnectionId is null || action.ConnectionId == Guid.Empty || action.DefinitionVersionId is null || action.DefinitionVersionId == Guid.Empty))
        {
            _logger.LogWarning("Node {NodeId}: capability {Capability} has no connection or definition version in its plan; the step was stopped.", nodeId, type.Key);
            return StepFailure(request, CapabilityActionCodes.ConnectionUnavailable, "A connection this agent version uses is not available, so the step was stopped.");
        }

        return action.CapabilityKey switch
        {
            CapabilityRegistry.Calculate => RunCalculate(request, cancellationToken),
            CapabilityRegistry.Browser => await RunBrowserAsync(tenantId, nodeId, action, request, cancellationToken).ConfigureAwait(false),
            CapabilityRegistry.Sql => await RunSqlAsync(tenantId, nodeId, action, request, cancellationToken).ConfigureAwait(false),
            _ => StepFailure(request, CapabilityActionCodes.NotAvailable, "This capability cannot be run on this platform, so the step was stopped."),
        };
    }

    /// <summary>Runs a browser action.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="action">The planned action.</param>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The mapped result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the arguments as a bounded JSON object; refuse anything else (the model may correct it).
    /// 2. type_into with "field": only when the version fixed an asset, with no text beside it, field username or password; re-check the asset (type and scope) and fix the secure reference from the plan.
    ///    Without a field the arguments pass unchanged (a "secureTextRef" from the model is refused by the engine binder).
    /// 3. Build the pinned call (connection, definition version, pair, operation) from the plan and run it through the definition runtime.
    /// </remarks>
    private async Task<ToolInvocationResult> RunBrowserAsync(Guid tenantId, string nodeId, CapabilityAction action, ToolInvocationRequest request, CancellationToken cancellationToken)
    {
        if (!TryParseObject(request.ArgumentsJson, out var arguments))
        {
            return Refused(request, CapabilityActionCodes.InvalidArguments, "The arguments must be a JSON object.");
        }

        string? fixedJson = null;
        if (arguments.ContainsKey("field"))
        {
            if (!string.Equals(action.OperationKey, CapabilityRegistry.TypeIntoOperationKey, StringComparison.Ordinal) || action.SecureTextAssetName is null || arguments.ContainsKey("text")
                || arguments["field"] is not JsonValue fieldValue || !fieldValue.TryGetValue<string>(out var field) || field is not ("username" or "password"))
            {
                return Refused(request, CapabilityActionCodes.InvalidArguments, "To type the stored login give field (username or password) and no text; this action cannot do that otherwise.");
            }

            var unusable = await RecheckSecureTextAssetAsync(tenantId, request.RunId, action, cancellationToken).ConfigureAwait(false);
            if (unusable)
            {
                _logger.LogWarning("Node {NodeId}: the secure text Credential asset of capability {Capability} is not usable now; the step was stopped.", nodeId, action.CapabilityKey);
                return StepFailure(request, CapabilityActionCodes.SecureTextAssetUnusable, "The Credential asset this agent uses to type the login is missing, is not a Credential asset, does not belong to this connection's login, or is not available to this project, so the step was stopped.");
            }

            arguments.Remove("field");
            fixedJson = new JsonObject { ["secureTextRef"] = new JsonObject { ["credentialAsset"] = action.SecureTextAssetName, ["field"] = field } }.ToJsonString();
        }

        var tool = Synthesize(action, action.OperationKey, fixedJson);
        var outcome = await _runtime.RunAsync(new DefinitionToolCall(tenantId, request.RunId, nodeId, tool, arguments.ToJsonString(), action.CapabilityKey), cancellationToken).ConfigureAwait(false);
        return MapBrowser(request, outcome);
    }

    /// <summary>Re-checks, at run time, that the version's secure text Credential asset can still be used for this connection and project (17a follow-up 3).</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run (its project is read from the platform's rows).</param>
    /// <param name="action">The planned action (the asset name and connection).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the asset is NOT usable (fail closed on every error).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse when this host composes no asset resolver.
    /// 2. Read the run's project; resolve the asset by name for the run's tenant and project (the project's own asset wins over the shared one; a missing, foreign or non-Credential asset is one answer).
    /// 3. Read the connection's Active revision now and compare the asset's target type (ordinal) and scope (ignoring case, as the engine does) with the revision's pair.
    /// </remarks>
    private async Task<bool> RecheckSecureTextAssetAsync(Guid tenantId, Guid runId, CapabilityAction action, CancellationToken cancellationToken)
    {
        if (_assets is null || action.ConnectionId is not { } connectionId || action.SecureTextAssetName is null)
        {
            return true;
        }

        try
        {
            // N2: fail closed when the run's project cannot be read (no fallback to an empty project id).
            Guid projectId;
            try
            {
                if ((await _attribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false)).ProjectId is not { } runProject || runProject == Guid.Empty)
                {
                    return true;
                }

                projectId = runProject;
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            var asset = await _assets.ResolveAsync(tenantId, projectId, action.SecureTextAssetName, cancellationToken).ConfigureAwait(false);
            if (asset is null)
            {
                return true;
            }

            var detail = await _connections.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
            var revision = detail is not null && !detail.Connection.IsArchived && detail.Connection.ActiveRevisionId is { } activeId
                ? detail.Revisions.FirstOrDefault(r => r.RevisionId == activeId && r.Status == "Active")
                : null;
            return revision?.CredentialTargetType is null || revision.CredentialScopeName is null
                || !string.Equals(asset.TargetType, revision.CredentialTargetType, StringComparison.Ordinal)
                || !string.Equals(asset.ScopeName, revision.CredentialScopeName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The secure text asset check failed ({FailureType}); treated as not usable.", ex.GetType().Name);
            return true;
        }
    }

    /// <summary>Runs a sql action by the name of a manifest operation.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="action">The planned action (its listed names).</param>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The mapped result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the arguments as a bounded JSON object with a string "name"; the name must be one the plan listed (ordinal), else a correctable refusal and nothing is run.
    /// 2. Take the engine arguments: query gives the "parameters" object; read_table gives everything but the name; describe_schema gives none.
    /// 3. Build the pinned call with the manifest key as the pinned operation (which is what the link gate compares) and run it through the definition runtime.
    /// </remarks>
    private async Task<ToolInvocationResult> RunSqlAsync(Guid tenantId, string nodeId, CapabilityAction action, ToolInvocationRequest request, CancellationToken cancellationToken)
    {
        if (!TryParseObject(request.ArgumentsJson, out var arguments) || arguments["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name))
        {
            return Refused(request, CapabilityActionCodes.InvalidArguments, "Give name: the name of an approved item to run.");
        }

        if (action.SqlNames is null || !action.SqlNames.Contains(name, StringComparer.Ordinal))
        {
            return Refused(request, CapabilityActionCodes.SqlNameUnknown, "That name is not one of the approved items. Use one of the names listed in the action's description.");
        }

        arguments.Remove("name");
        string engineArguments;
        if (string.Equals(action.OperationKey, RelationalConstants.QueryOperationKey, StringComparison.Ordinal))
        {
            if (arguments.Any(p => p.Key != "parameters") || (arguments["parameters"] is not null and not JsonObject))
            {
                return Refused(request, CapabilityActionCodes.InvalidArguments, "A query takes only name and parameters (an object).");
            }

            engineArguments = (arguments["parameters"] as JsonObject)?.ToJsonString() ?? "{}";
        }
        else if (string.Equals(action.OperationKey, RelationalConstants.ReadTableOperationKey, StringComparison.Ordinal))
        {
            engineArguments = arguments.ToJsonString();
        }
        else
        {
            if (arguments.Count > 0)
            {
                return Refused(request, CapabilityActionCodes.InvalidArguments, "Describing the schema takes only name.");
            }

            engineArguments = "{}";
        }

        var tool = Synthesize(action, name, null);
        var outcome = await _runtime.RunAsync(new DefinitionToolCall(tenantId, request.RunId, nodeId, tool, engineArguments, action.CapabilityKey), cancellationToken).ConfigureAwait(false);
        return MapDefinition(request, outcome);
    }

    /// <summary>Runs a calculate action in the Expressions engine (no connection, no link gate).</summary>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>{ result: {named values} }, or a correctable refusal naming the line and reason only.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse a bounded object with a string "expressions" and an optional "values" object; each value's raw JSON becomes a binding by its key.
    /// 2. Evaluate under a wall-clock deadline linked to the activity's token; a timeout while the activity is cancelled is rethrown as a cancellation.
    /// 3. A failure is a correctable refusal with the engine's line and reason (never a value); a success is the named values.
    /// </remarks>
    private ToolInvocationResult RunCalculate(ToolInvocationRequest request, CancellationToken cancellationToken)
    {
        if (!TryParseObject(request.ArgumentsJson, out var arguments) || arguments["expressions"] is not JsonValue expressionValue || !expressionValue.TryGetValue<string>(out var expressions)
            || arguments.Any(p => p.Key is not ("expressions" or "values")) || (arguments["values"] is not null and not JsonObject))
        {
            return Refused(request, CapabilityActionCodes.InvalidArguments, "Give expressions (text) and, optionally, values (an object).");
        }

        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in (arguments["values"] as JsonObject) ?? new JsonObject())
        {
            bindings[key] = value is null ? "null" : value.ToJsonString();
        }

        CalculationOutcome outcome;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(CalculateDeadline);
            outcome = _calculator.Calculate(expressions, bindings, deadline.Token);
        }

        if (!outcome.Succeeded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failure = outcome.Failure!;
            return Refused(request, CapabilityActionCodes.CalculateFailed, failure.Message);
        }

        var result = new JsonObject { ["result"] = JsonNode.Parse(outcome.OutputJson ?? "{}") };
        return new ToolInvocationResult(request.ToolCallId, true, result.ToJsonString(), ToolInvocationErrorKind.None);
    }

    /// <summary>Builds the pinned tool version a capability call runs as: never stored, never published, carrying only what the plan fixed.</summary>
    /// <param name="action">The planned action (connection, definition version, credential pair).</param>
    /// <param name="pinnedOperationKey">The operation key the link gate and the engine see: the browser operation key, or the sql manifest name.</param>
    /// <param name="fixedParametersJson">The fixed parameters (the secure text reference for a browser type_into), or null.</param>
    /// <returns>The synthesized tool version (Guid.Empty ids: an artifact it produces records no tool version, and audit writes the tool version as absent). Public so the live engine proofs build the very same shape.</returns>
    public static ToolVersionDefinition Synthesize(CapabilityAction action, string pinnedOperationKey, string? fixedParametersJson)
    {
        var connectorType = string.Equals(action.CapabilityKey, CapabilityRegistry.Browser, StringComparison.Ordinal) ? ConnectorOperationRule.BrowserConnectorType : CapabilityRegistry.RelationalConnectorType;
        return new ToolVersionDefinition(
            Guid.Empty, Guid.Empty, null, action.Name, action.Description, 1, DefinitionStatus.Published, connectorType, "{}", "{}",
            action.IsWrite ? ToolSideEffect.Write : ToolSideEffect.ReadOnly, action.CredentialTargetType, action.CredentialScopeName, Guid.Empty, null, DateTime.UtcNow, null, string.Empty,
            ConnectorOperationKey: action.OperationKey, OperationStatus: "Available", ConnectorHasAvailableOperation: true,
            ConnectorDefinitionVersionId: action.DefinitionVersionId, ConnectionId: action.ConnectionId, DefinitionOperationKey: pinnedOperationKey, MaxRecordsPerCall: null, FixedParametersJson: fixedParametersJson);
    }

    /// <summary>Maps a definition outcome of a browser action the way a browser tool's is mapped.</summary>
    /// <param name="request">The call.</param>
    /// <param name="outcome">The definition runtime's outcome.</param>
    /// <returns>The result: success; a link refusal that fails the step; a platform fault (the model is not told); a transient failure; or a refusal or rejection the model may read.</returns>
    private static ToolInvocationResult MapBrowser(ToolInvocationRequest request, DefinitionToolOutcome outcome)
    {
        if (outcome.IsOk)
        {
            return new ToolInvocationResult(request.ToolCallId, true, outcome.ResultJson!, ToolInvocationErrorKind.None);
        }

        if (outcome.LinkRefused)
        {
            return LinkRefused(request, outcome.ErrorCode!, outcome.ErrorMessage!);
        }

        if (outcome.PlatformFault)
        {
            return Failed(request, outcome.ErrorCode!, "PlatformFault", outcome.ErrorMessage!, ToolInvocationErrorKind.PlatformFault);
        }

        if (outcome.Retryable)
        {
            return Failed(request, outcome.ErrorCode!, "Transient", outcome.ErrorMessage!, ToolInvocationErrorKind.Transient);
        }

        return outcome.Refused
            ? Refused(request, outcome.ErrorCode!, outcome.ErrorMessage!)
            : Failed(request, outcome.ErrorCode!, "TargetRejected", outcome.ErrorMessage!, ToolInvocationErrorKind.TargetRejected);
    }

    /// <summary>Maps a definition outcome of a sql action the way a definition tool's is mapped.</summary>
    /// <param name="request">The call.</param>
    /// <param name="outcome">The definition runtime's outcome.</param>
    /// <returns>The result.</returns>
    private static ToolInvocationResult MapDefinition(ToolInvocationRequest request, DefinitionToolOutcome outcome)
    {
        if (outcome.IsOk)
        {
            return new ToolInvocationResult(request.ToolCallId, true, outcome.ResultJson!, ToolInvocationErrorKind.None);
        }

        if (outcome.LinkRefused)
        {
            return LinkRefused(request, outcome.ErrorCode!, outcome.ErrorMessage!);
        }

        if (outcome.Refused)
        {
            return Refused(request, outcome.ErrorCode!, outcome.ErrorMessage!);
        }

        var timeout = outcome.ErrorCode is "TIMEOUT";
        return Failed(request, outcome.ErrorCode!, timeout ? "Timeout" : "TargetRejected", outcome.ErrorMessage!, timeout ? ToolInvocationErrorKind.Timeout : ToolInvocationErrorKind.TargetRejected);
    }

    /// <summary>Parses a bounded JSON object (depth 8, at most 64 KiB); an empty text is an empty object.</summary>
    /// <param name="json">The model's arguments.</param>
    /// <param name="result">The parsed object, or an empty one.</param>
    /// <returns>True when the text is an object within the bounds.</returns>
    private static bool TryParseObject(string? json, out JsonObject result)
    {
        result = new JsonObject();
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        if (json.Length > MaxArgumentBytes)
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(json, null, new JsonDocumentOptions { MaxDepth = 8 }) is JsonObject parsed)
            {
                result = parsed;
                return true;
            }
        }
        catch (JsonException)
        {
            // not an object: refused by the caller
        }

        return false;
    }

    /// <summary>Builds a refused result: nothing reached an engine and the model may correct the call.</summary>
    private static ToolInvocationResult Refused(ToolInvocationRequest request, string code, string message) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, message }), ToolInvocationErrorKind.Refused, code);

    /// <summary>Builds a project link refusal: the step FAILS with the plain message, the model is not told, nothing is retried.</summary>
    private static ToolInvocationResult LinkRefused(ToolInvocationRequest request, string code, string message) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, category = "LinkRefused", message }), ToolInvocationErrorKind.LinkRefused, code);

    /// <summary>Builds a capability step failure (a platform-side problem the model cannot fix): same kind as a link refusal, so the step fails Validation with the plain message.</summary>
    private static ToolInvocationResult StepFailure(ToolInvocationRequest request, string code, string message) => LinkRefused(request, code, message);

    /// <summary>Builds a failed (attempted) result.</summary>
    private static ToolInvocationResult Failed(ToolInvocationRequest request, string code, string category, string message, ToolInvocationErrorKind kind) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, category, message }), kind, code);
}

/// <summary>What a tool binding needs to serve capability actions for one agent step.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="Plan">This step's plan: the only action names that may be called.</param>
/// <param name="Runtime">The runtime that serves the calls.</param>
public sealed record CapabilityRunContext(Guid TenantId, CapabilityPlan Plan, CapabilityActionRuntime Runtime);
