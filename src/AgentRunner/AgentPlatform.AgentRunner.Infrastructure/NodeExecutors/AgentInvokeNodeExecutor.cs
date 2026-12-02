// File: AgentInvokeNodeExecutor.cs
// build-project-connections D4: a tool refused by the project link gate (HarnessOutcome.ToolPlatformFault whose tool error carries PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID) fails the node
// as Validation (never retried) with the tool's plain message, unlike a browser platform fault (Transient). This runs inside the activity; no orchestration step changed.
// build-capabilities-17b: an agent version that DECLARES capabilities (Browser or Sql on a fixed connection, Calculate) also offers the model one action per allowed, enabled operation ({capability}_{operation}),
// planned here by CapabilityActionPlanner and served by CapabilityActionRuntime through the same project link gate and engine rules as tools. A plan that cannot be built fails the node Validation before any model call;
// a capability refusal that is the platform's to fix (CAPABILITY_* step codes) fails the node like a link refusal. No orchestration step changed: all of this runs inside this activity.
// The "agent.invoke" node type: runs one pinned, published agent version inside a workflow.
//
// It runs as a DTF activity (like every executor), so reading the agent definition here is replay-safe:
// the activity's recorded result is what replay uses. It loads EXACTLY the AgentVersionId the node pins
// (never "latest"), for the run's tenant, through the Agent Catalog read contracts, then hands the
// Harness the version's instructions, limits, optional model alias, tool schemas, and a PinnedToolBinding
// that is the allow-list and the only dispatch path. Tool results go back to the model as tool-result
// turns (data), never into the system instructions.
//
// FAILURE CATEGORIES
//   pin cannot run (missing, draft, archived, other tenant, unpublished or archived tool, tool name no provider accepts) ... Validation
//   iteration ceiling (MaxIterations) reached ................................. ToolFailure
//   context limit (MaxContextTokens) cannot be met ............................ Validation
//   run token budget exceeded at the LLM Gateway .............................. Transient
//   the LLM call failed (e.g. unknown model alias) ............................ Unknown
//
// NODE OUTPUT (shown in the run step drawer after redaction): the answer, the iterations used, and one
// capped, redacted record per requested tool call (name, arguments, result, outcome: succeeded, failed
// or refused). It never contains session handles, credentials, resolved headers or a URL; the pinned tool
// binding only ever returns the connector's output body or a structured error.
//
// IDEMPOTENCY: not idempotent, for the same reason harness.turn and toolkit.http are not: a crash before
// DTF records this activity's result re-runs the agent (and its tool calls) on replay.
//
// AGENT CONTRACTS (ADR 0002). A version may carry an input schema and an output schema (both immutable once published, read from the pinned version row, so a
// resumed or replayed run keeps the schemas it was pinned to and never a later draft's):
//   INPUT   an agent with an input schema takes its input from the node's InputBindings (a JSON mapping of field name to binding or literal; the orchestrator
//           resolves the bindings), or from a TaskInput that is a JSON object. It is validated against the schema BEFORE the model is called: a mismatch is a
//           Validation failure (never retried) with zero model calls. The model then receives the validated JSON as the user message and nothing else changes.
//   OUTPUT  an agent with an output schema gets a final built-in submit_result tool (the shared envelope with the output schema inside "result"). Its turn ends
//           only on submit_result: the Harness validates the envelope (and that each artifact reference names one of this run's artifacts), gives the model ONE repair
//           attempt with the problems, then ends the run Validation (not retried). submit_result counts toward the tool-call caps and the iteration limit.
//   The node output exposes the envelope as output.status, result, summary, artifacts, evidence, issues and confidence (model-reported, not calibrated), so a
//   binding like {{nodes.x.output.result.total}} works. needs_review is a SUCCESSFUL step with output.status = needs_review (authors branch on it explicitly; there
//   is no automatic routing). status = failed maps to the ToolFailure category. Artifacts travel by reference only; their contents never reach the model.
//   An agent WITHOUT an output schema keeps the free-text ending exactly; its output gains status = succeeded, text and result = { text } (fields are added, none renamed).
//   The result is never logged here; the Gateway redacts the node output in step details like any output.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.Observability.Application.Interfaces;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>Executor for an <c>"agent.invoke"</c> node: one run of a pinned agent version.</summary>
public sealed class AgentInvokeNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "agent.invoke";

    private const int MaxRecordedCalls = 50;

    private const int MaxRecordedCharacters = 2000;

    private readonly PinnedAgentLoader _loader;
    private readonly IAgentHarness _harness;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ISessionProvider _sessionProvider;
    private readonly IRedactionFilter _redaction;
    private readonly ILogger<AgentInvokeNodeExecutor> _logger;
    private readonly DefinitionToolRuntime? _definitionRuntime;
    private readonly AgentPlatform.Artifacts.Application.Interfaces.IArtifactContentReader? _artifactReader;
    private readonly IRunAttributionReader? _runAttribution;
    private readonly ReadDocumentRuntime? _documentRuntime;
    private readonly IJsonSchemaValidator _schemas;
    private readonly CapabilityActionPlanner? _capabilityPlanner;
    private readonly CapabilityActionRuntime? _capabilityRuntime;

    /// <summary>Creates the executor.</summary>
    /// <param name="loader">Loads the pinned agent version through the catalog read contracts.</param>
    /// <param name="harness">The real Agent Harness.</param>
    /// <param name="connectorRegistry">Creates connectors by pinned type, for the tool binding.</param>
    /// <param name="sessionProvider">Opens credential-backed sessions, for the tool binding.</param>
    /// <param name="redaction">Redacts recorded tool arguments and results.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    /// <param name="definitionRuntime">The definition path for definition-backed tools (null: such tools are refused with DEFINITION_RUNTIME_UNAVAILABLE).</param>
    /// <param name="artifactReader">Reads artifacts for read_artifact (null: read_artifact is never offered).</param>
    /// <param name="runAttribution">The run's own project, for read_artifact's same-project rule.</param>
    /// <param name="documentRuntime">The built-in document reader (null: a Documents tool is refused with DOCUMENT_RUNTIME_UNAVAILABLE).</param>
    /// <param name="schemas">The JSON Schema validator for contract schemas (null: the shared BCL validator).</param>
    /// <param name="capabilityPlanner">Plans the capability actions of a version that declares capabilities (null: such a version fails Validation, so a capability is never silently dropped).</param>
    /// <param name="capabilityRuntime">Serves capability action calls (null with a planner is refused the same way).</param>
    public AgentInvokeNodeExecutor(
        PinnedAgentLoader loader,
        IAgentHarness harness,
        IConnectorRegistry connectorRegistry,
        ISessionProvider sessionProvider,
        IRedactionFilter redaction,
        ILogger<AgentInvokeNodeExecutor> logger,
        DefinitionToolRuntime? definitionRuntime = null,
        AgentPlatform.Artifacts.Application.Interfaces.IArtifactContentReader? artifactReader = null,
        IRunAttributionReader? runAttribution = null,
        ReadDocumentRuntime? documentRuntime = null,
        IJsonSchemaValidator? schemas = null,
        CapabilityActionPlanner? capabilityPlanner = null,
        CapabilityActionRuntime? capabilityRuntime = null)
    {
        _capabilityPlanner = capabilityPlanner;
        _capabilityRuntime = capabilityRuntime;
        _schemas = schemas ?? JsonSchemaValidator.Default;
        _documentRuntime = documentRuntime;
        _definitionRuntime = definitionRuntime;
        _artifactReader = artifactReader;
        _runAttribution = runAttribution;
        _loader = loader;
        _harness = harness;
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
        _redaction = redaction;
        _logger = logger;
    }

    /// <summary>The names a capability action may not take: the pinned tools' names and the two built-in tool names (read_artifact and submit_result).</summary>
    /// <param name="pinnedToolNames">The names of the agent version's pinned tools.</param>
    /// <returns>The reserved names the planner checks every action name against (ordinal, ignoring case).</returns>
    public static IReadOnlyList<string> ReservedActionNames(IEnumerable<string> pinnedToolNames) =>
        pinnedToolNames.Append(ReadArtifactTool.ToolName).Append(ResultEnvelopeSchema.ToolName).ToList();

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Runs the pinned agent version for this node.
    /// </summary>
    /// <param name="context">The node's context; its TenantId is the only tenant used.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The node result, with the recorded tool calls in its output.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the node options (literal AgentId and AgentVersionId) and the optional RetryAfterBrowserCrash choice; a bad pin or a bad value is a Validation failure.
    /// 2. Load exactly that version and its tool versions for the run's tenant; any problem is a Validation failure.
    /// 3. Build the tool schemas, the pinned tool binding and the token budget from the version's own limits.
    /// 3b. Work out the tool-call caps: the pinned version's own per-response and per-node caps, each lowered to the tenant's current
    ///    maximum (read inside this activity). A run therefore keeps the caps of the version it pinned, never a newer version's, and a
    ///    tenant that lowers its maximum tightens every run from then on without editing any version.
    /// 4. Run the Harness with the agent options (allow-list, MaxIterations, model alias, the caps above); graph NodeId flows to the LLM request so cost is attributed to this node.
    /// 5. Map the outcome onto a categorized result, always including the recorded (capped, redacted) tool calls. A browser lost under a live session is decided by
    ///    <see cref="BrowserCrashPolicy"/> (Transient and retried, or Validation when the attempt already submitted and the author did not opt in).
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        AgentInvokeNodeOptions options;
        bool retryAfterBrowserCrash;
        try
        {
            options = AgentInvokeNodeOptions.FromProperties(context.Properties);
            retryAfterBrowserCrash = BrowserCrashPolicy.ReadOptIn(context.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, ex.Message);
        }

        var loaded = await _loader.LoadAsync(context.TenantId, options.AgentId, options.AgentVersionId, cancellationToken).ConfigureAwait(false);
        if (loaded.Agent is null)
        {
            _logger.LogWarning("Node {NodeId}: pinned agent version {AgentVersionId} cannot run: {Reason}", context.NodeId, options.AgentVersionId, loaded.FailureMessage);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, loaded.FailureMessage!);
        }

        var agent = loaded.Agent;
        var version = agent.Version;
        if (version.MaxContextTokens < 2)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "The agent's MaxContextTokens is too small to run.");
        }

        // Agent contracts: the typed input is validated against the pinned input schema BEFORE anything else happens, so a mismatch costs no model call.
        string? structuredInput = null;
        if (agent.InputSchemaJson is not null)
        {
            var inputFailure = TryBuildStructuredInput(options, agent.InputSchemaJson, out structuredInput);
            if (inputFailure is not null)
            {
                _logger.LogWarning("Node {NodeId}: the bound input does not satisfy agent version {AgentVersionId}'s input schema; no model call was made.", context.NodeId, options.AgentVersionId);
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, inputFailure);
            }
        }
        else if (options.InputBindings is not null || options.InputBindingsResolved is not null)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                "InputBindings can only be used with an agent version that has an input schema; this version has none. Use TaskInput.");
        }

        var reserved = Math.Clamp(version.MaxContextTokens / 4, 1, 1000);
        var budget = TokenBudget.Create(version.MaxContextTokens, reserved);
        var schemas = agent.Tools.Select(BuildSchema).ToList();

        // build-capabilities-17b: the capability actions of this step (decision B). A version that declares capabilities needs the planner and the runtime; one without them cannot run (never silently without its capability).
        var capabilityPlan = CapabilityPlan.Empty;
        if (version.Capabilities is { Count: > 0 } declaredCapabilities)
        {
            if (_capabilityPlanner is null || _capabilityRuntime is null)
            {
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "This agent version uses capabilities, which this runner cannot run, so the step was not started.");
            }

            var reservedNames = ReservedActionNames(agent.Tools.Select(t => t.Name));
            var planned = await _capabilityPlanner.PlanAsync(context.TenantId, declaredCapabilities, reservedNames, cancellationToken).ConfigureAwait(false);
            if (planned.Plan is null)
            {
                _logger.LogWarning("Node {NodeId}: the capabilities of agent version {AgentVersionId} cannot be planned ({Code}); no model call was made.", context.NodeId, options.AgentVersionId, planned.FailureCode);
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, planned.FailureMessage!);
            }

            capabilityPlan = planned.Plan;
            schemas.AddRange(capabilityPlan.Actions.Select(BuildCapabilitySchema));
        }

        // build-connector-framework (D9): read_artifact is offered ONLY when the agent pins at least one definition-backed tool (or, build-pdf-document-reading,
        // a Documents read_document tool, whose large results are stored as artifacts too), with a budget that
        // lives for this node visit (one binding per execution). The tenant is the run's.
        DefinitionRunContext? definitionContext = null;
        if (_definitionRuntime is not null)
        {
            var readArtifact = _artifactReader is not null && _runAttribution is not null
                && (agent.Tools.Any(t => t.Definition.IsDefinitionBacked || ConnectorOperationRule.IsReadDocument(t.Definition.ConnectorType, t.Definition.EffectiveOperationKey)) || capabilityPlan.Actions.Any(a => a.ConnectionId is not null))
                ? new ReadArtifactTool(_artifactReader, _runAttribution, _logger)
                : null;
            definitionContext = new DefinitionRunContext(context.TenantId, _definitionRuntime, readArtifact);
            if (readArtifact is not null)
            {
                schemas.Add(JsonSerializer.Serialize(new
                {
                    name = ReadArtifactTool.ToolName,
                    description = ReadArtifactTool.Description,
                    input_schema = JsonDocument.Parse(ReadArtifactTool.InputSchemaJson).RootElement
                }));
            }
        }

        var documentContext = _documentRuntime is null ? null : new DocumentRunContext(context.TenantId, _documentRuntime);
        var capabilityContext = capabilityPlan.Actions.Count == 0 || _capabilityRuntime is null ? null : new CapabilityRunContext(context.TenantId, capabilityPlan, _capabilityRuntime);
        var binding = new PinnedToolBinding(agent.Tools, context.NodeId, _connectorRegistry, _sessionProvider, _logger, definitionContext, documentContext, capabilityContext);
        var taskInput = structuredInput ?? options.TaskInput ?? context.PreviousOutputPayloadJson ?? string.Empty;
        if (structuredInput is null && AgentPlatform.WorkflowRegistry.Application.Validation.ArtifactBindingRule.IsArtifactRef(taskInput))
        {
            // The artifactRef input binding (D9, C44): resolved here, inside the activity, to the summary only. The content never enters history.
            string? summary = null;
            if (_artifactReader is not null && _runAttribution is not null && ArtifactRefResolver.TryReadId(taskInput, out var referenced))
            {
                summary = await ArtifactRefResolver.ResolveSummaryAsync(_artifactReader, _runAttribution, context.TenantId, context.RunId, referenced, cancellationToken).ConfigureAwait(false);
            }

            if (summary is null)
            {
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "The artifact reference could not be resolved: it does not name a readable artifact of this run.");
            }

            taskInput = summary;
        }

        // Agent contracts: an agent with an output schema ends its turn only on the built-in submit_result tool (always the last tool offered).
        var systemInstructions = version.SystemInstructions;
        HarnessResultSubmission? submission = null;
        if (agent.OutputSchemaJson is { } outputSchema)
        {
            if (agent.Tools.Any(t => string.Equals(t.Definition.ToolName, ResultEnvelopeSchema.ToolName, StringComparison.Ordinal)))
            {
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                    $"The agent pins a tool named '{ResultEnvelopeSchema.ToolName}', which is reserved for the built-in result tool of an agent with an output schema.");
            }

            using var submitSchema = JsonDocument.Parse(ResultEnvelopeSchema.BuildSubmitInputSchema(outputSchema));
            schemas.Add(JsonSerializer.Serialize(new
            {
                name = ResultEnvelopeSchema.ToolName,
                description = ResultEnvelopeSchema.ToolDescription,
                input_schema = submitSchema.RootElement
            }));
            systemInstructions += "\n\nOutput contract: when you have finished, call the " + ResultEnvelopeSchema.ToolName
                + " tool exactly once with your result, and never answer in plain text. Use other tools first if you need them. "
                + "Refer to files or data sets only by artifact reference, never by pasting their contents.";
            submission = new HarnessResultSubmission(
                ResultEnvelopeSchema.ToolName,
                (json, token) => ValidateSubmissionAsync(context, outputSchema, json, token));
        }

        var request = new HarnessRequest(
            RunId: context.RunId,
            NodeId: context.NodeId,
            TenantId: context.TenantId,
            SystemInstructions: systemInstructions,
            TaskInput: taskInput,
            ToolSchemas: schemas,
            Budget: budget,
            Agent: new HarnessAgentOptions(
                binding, version.ModelAlias, version.MaxIterations,
                agent.EffectiveToolCallLimits.MaxToolCallsPerResponse, agent.EffectiveToolCallLimits.MaxToolCallsPerNode, submission,
                agent.EffectiveToolResultWindow));

        HarnessResult result;
        try
        {
            result = await _harness.RunTurnAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Node {NodeId}: agent run raised an unhandled exception.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Unknown, "The agent run failed unexpectedly.");
        }

        // Agent contracts: the envelope the node exposes. A submitted (already validated) envelope for an agent with an output schema; a synthesized
        // succeeded { text } envelope for a free-text agent that answered; none when the run did not produce an answer.
        AgentResultEnvelope? envelope = null;
        if (result.Outcome == HarnessOutcome.ResultSubmitted && result.SubmittedResultJson is not null)
        {
            envelope = AgentResultEnvelope.Parse(result.SubmittedResultJson);
        }
        else if (result.Outcome == HarnessOutcome.FinalAnswer && agent.OutputSchemaJson is null)
        {
            envelope = AgentResultEnvelope.FromText(result.FinalAnswerText ?? string.Empty);
        }

        var output = BuildOutput(options, version.AgentName, version.VersionNumber, result, envelope, result.Outcome == HarnessOutcome.ResultInvalid ? result.ResultErrors : null);
        switch (result.Outcome)
        {
            case HarnessOutcome.ResultInvalid:
                // The same Validation category as an exhausted loop: running the agent again would bill the model again for the same contract breach.
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                    $"The agent's result did not satisfy its output contract after one repair attempt ({result.ResultErrors?.Count ?? 0} problem(s); see validationErrors in the step output); the node was not retried.", output);
            case HarnessOutcome.ResultSubmitted when envelope is not null && envelope.Status == AgentResultEnvelope.Statuses.Failed:
                _logger.LogInformation("Node {NodeId}: agent {AgentName} v{VersionNumber} reported status failed ({IssueCount} issue(s)).", context.NodeId, version.AgentName, version.VersionNumber, envelope.Issues.Count);
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.ToolFailure,
                    "The agent reported that it could not complete its task (status failed); its summary and issues are in the step output.", output);
            case HarnessOutcome.ResultSubmitted:
                _logger.LogInformation(
                    "Node {NodeId}: agent {AgentName} v{VersionNumber} submitted a result with status {ResultStatus} in {Iterations} iteration(s).",
                    context.NodeId, version.AgentName, version.VersionNumber, envelope?.Status, result.IterationsUsed);
                return NodeResult.Succeeded(context.NodeId, output, Cap(envelope?.Summary ?? string.Empty));
            case HarnessOutcome.MaxIterationsExceeded:
                // Validation is never retried (ExecuteWithPolicyAsync and NodeExecutionActivity): running the same loop
                // again would exhaust the same iterations or tool-call caps and bill the model again.
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                    $"The agent reached its iteration limit of {version.MaxIterations} without a final answer (its iterations or tool-call caps ran out); the node was not retried.", output);
            case HarnessOutcome.ContextLimitExceeded:
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                    $"The agent's prompt does not fit its context limit of {version.MaxContextTokens} tokens.", output);
            case HarnessOutcome.LlmBudgetExceeded:
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Transient, "The run's LLM token budget was exceeded during this agent run.", output);
            case HarnessOutcome.ToolPlatformFault when DefinitionToolRuntime.IsLinkRefusalCode(PlatformFaultCode(result.ErrorMessage)) || CapabilityActionCodes.IsStepFailureCode(PlatformFaultCode(result.ErrorMessage)):
                // build-project-connections D4: the run's project has no usable link to the tool's connection (or the link does not allow the operation, or its login was replaced). Neither the model nor a
                // retry can fix it, so the node fails Validation (never retried, like an exhausted loop) with the plain message; the call is in the step output's tool records and the model was not told.
                _logger.LogWarning("Node {NodeId}: agent {AgentName} v{VersionNumber} stopped by a project link refusal ({Code}); the node is not retried.", context.NodeId, version.AgentName, version.VersionNumber, PlatformFaultCode(result.ErrorMessage));
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, LinkRefusalMessage(result.ErrorMessage), output);
            case HarnessOutcome.ToolPlatformFault when PlatformFaultCode(result.ErrorMessage) == BrowserSessionLostCode:
            {
                // Browser crash retry (owner 2026-11-26): the engine already closed what was left and did nothing else. Whether the node retries is the node's own retry policy; the only
                // decision here is the safe default for a step that already acted (see BrowserCrashPolicy). Transient is retried with a fresh browser and a fresh sign-in; Validation is not.
                var decision = DecideBrowserCrash(context, result, agent.Tools, retryAfterBrowserCrash, capabilityPlan);
                _logger.LogWarning("Node {NodeId}: agent {AgentName} v{VersionNumber} lost its browser ({Code}); outcome {Category}.", context.NodeId, version.AgentName, version.VersionNumber, BrowserSessionLostCode, decision.Category);
                return NodeResult.Failed(context.NodeId, decision.Category, decision.Message, output);
            }

            case HarnessOutcome.ToolPlatformFault:
                // Revision cycle 2: a tool could not get a browser for platform reasons. A node failure the retry policy may retry (Transient: the same category the Runner uses for other
                // momentary platform trouble; each retry runs the whole agent again and so opens a fresh browser). The model was not told, so it could not submit needs_review around it.
                _logger.LogWarning("Node {NodeId}: agent {AgentName} v{VersionNumber} stopped by a tool platform fault ({Code}).", context.NodeId, version.AgentName, version.VersionNumber, PlatformFaultCode(result.ErrorMessage));
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Transient, PlatformFaultMessage(result.ErrorMessage), output);
            case HarnessOutcome.LlmCallFailed:
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Unknown, "The agent's model call failed: " + Cap(result.ErrorMessage ?? "unknown error"), output);
            default:
                _logger.LogInformation(
                    "Node {NodeId}: agent {AgentName} v{VersionNumber} finished in {Iterations} iteration(s) with {ToolCalls} tool call(s).",
                    context.NodeId, version.AgentName, version.VersionNumber, result.IterationsUsed, result.ToolCalls?.Count ?? 0);
                return NodeResult.Succeeded(context.NodeId, output, Cap(result.FinalAnswerText ?? string.Empty));
        }
    }

    /// <summary>The code of a browser that was lost under a live session (the engine's BROWSER_SESSION_LOST).</summary>
    internal const string BrowserSessionLostCode = "BROWSER_SESSION_LOST";

    /// <summary>Decides the category and message of a browser crash for this attempt.</summary>
    /// <param name="context">The node context (attempt and attempt limit).</param>
    /// <param name="result">The Harness result, whose recorded tool calls say what the attempt tried.</param>
    /// <param name="tools">The agent's pinned tools (tool name to operation key).</param>
    /// <param name="optedIn">The RetryAfterBrowserCrash choice.</param>
    /// <param name="capabilities">build-capabilities-17b: this step's capability plan; its browser actions count like browser tools (a click may have acted before the crash).</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the recorded calls the Runner actually performed (not refused) and map each tool name to its browser operation key through the pinned tools; a name that maps to no browser tool is ignored.
    /// 2. Classify them with <see cref="BrowserSubmitClassifier"/>; the call that met the crash is among them, because it may have acted before the browser died.
    /// 3. Hand attempt, limit, the classification and the opt-in to <see cref="BrowserCrashPolicy.Decide"/>.
    /// </remarks>
    internal static BrowserCrashDecision DecideBrowserCrash(NodeContext context, HarnessResult result, IReadOnlyList<PinnedTool> tools, bool optedIn, CapabilityPlan? capabilities = null)
    {
        var operationByTool = tools
            .Where(t => DefinitionToolRuntime.IsBrowserTool(t.Definition))
            .GroupBy(t => t.Definition.ToolName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Definition.EffectiveOperationKey, StringComparer.Ordinal);
        foreach (var action in capabilities?.Actions.Where(a => a.CapabilityKey == CapabilityRegistry.Browser) ?? Enumerable.Empty<CapabilityAction>())
        {
            operationByTool[action.Name] = action.OperationKey; // a capability browser action may have acted before the browser died, exactly like a browser tool
        }

        var keys = (result.ToolCalls ?? Array.Empty<HarnessToolCallRecord>())
            .Where(c => !c.Refused)
            .Select(c => operationByTool.TryGetValue(c.ToolName, out var key) ? key : null);
        return BrowserCrashPolicy.Decide(context.Attempt, context.MaxAttempts, BrowserSubmitClassifier.AttemptSubmits(keys), optedIn);
    }

    /// <summary>Reads the plain step error from a tool's link refusal error JSON.</summary>
    /// <param name="errorJson">The tool's error JSON (<c>{ error, category, message }</c>).</param>
    /// <returns>The tool's fixed plain message (the runtime wrote it: it names the connection, never a pair, a login or a project), capped like every node error; a generic text when it cannot be read.</returns>
    /// <remarks>Steps: parse the JSON, take the text "message"; any failure or an empty text gives a generic sentence naming the code.</remarks>
    internal static string LinkRefusalMessage(string? errorJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(errorJson ?? string.Empty);
            if (document.RootElement.TryGetProperty("message", out var message) && message.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(message.GetString()))
            {
                return Cap(message.GetString()!);
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // fall through to the generic text
        }

        return $"This project cannot use the connection this tool needs ({PlatformFaultCode(errorJson)}). A project admin can link it on the connection's Projects tab.";
    }

    /// <summary>Reads the stable code from a tool's platform-fault error JSON.</summary>
    /// <param name="errorJson">The tool's error JSON (<c>{ error, category, message }</c>), or null.</param>
    /// <returns>The code, or UNKNOWN when it cannot be read.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the JSON; any parse failure or a missing or non-text "error" property gives UNKNOWN.
    /// 2. Otherwise return the code text as the tool wrote it (a fixed code, never exception or page text).
    /// </remarks>
    internal static string PlatformFaultCode(string? errorJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(errorJson ?? string.Empty);
            return document.RootElement.TryGetProperty("error", out var code) && code.ValueKind == System.Text.Json.JsonValueKind.String ? code.GetString() ?? "UNKNOWN" : "UNKNOWN";
        }
        catch (System.Text.Json.JsonException)
        {
            return "UNKNOWN";
        }
    }

    /// <summary>Builds the plain step error shown on the Run page for a tool platform fault.</summary>
    /// <param name="errorJson">The tool's error JSON.</param>
    /// <returns>For BROWSER_LOW_MEMORY a sentence naming low memory; for any other code "The browser could not be used: " plus the code's fixed text and the code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the code with <see cref="PlatformFaultCode"/>.
    /// 2. BROWSER_LOW_MEMORY and BROWSER_LAUNCH_FAILED get a dedicated plain sentence; every other code uses the tool's fixed message text (no URL, selector or page text can be in it).
    /// 3. The message is capped like every node error.
    /// </remarks>
    internal static string PlatformFaultMessage(string? errorJson)
    {
        var code = PlatformFaultCode(errorJson);
        if (code == "BROWSER_LOW_MEMORY")
        {
            return "The browser could not be started: the Runner is low on memory (BROWSER_LOW_MEMORY). The step failed; retry it later or free memory on the Runner.";
        }

        if (code == "BROWSER_LAUNCH_FAILED")
        {
            return "The browser could not be started (BROWSER_LAUNCH_FAILED). The step failed; retry it, and ask your platform team if it keeps happening.";
        }

        var detail = "the platform could not provide a browser";
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(errorJson ?? string.Empty);
            if (document.RootElement.TryGetProperty("message", out var message) && message.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(message.GetString()))
            {
                detail = message.GetString()!.TrimEnd('.');
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // keep the generic detail
        }

        return Cap($"The browser could not be used: {detail} ({code}). The step failed.");
    }

    /// <summary>Builds the schema document the model is offered for one capability action (build-capabilities-17b).</summary>
    /// <param name="action">The planned action.</param>
    /// <returns>JSON <c>{ name, description, input_schema }</c> from the capability list's name and description and the closed input schema; it holds no connection, host, login, vault name or SQL text.</returns>
    /// <remarks>Steps: parse the plan's schema text and serialize it with the action's name and description.</remarks>
    internal static string BuildCapabilitySchema(CapabilityAction action)
    {
        using var schema = JsonDocument.Parse(action.InputSchemaJson);
        return JsonSerializer.Serialize(new
        {
            name = action.Name,
            description = action.Description,
            input_schema = schema.RootElement
        });
    }

    /// <summary>Builds the schema document the model is offered for one pinned tool version.</summary>
    /// <param name="tool">The pinned tool.</param>
    /// <returns>JSON <c>{ name, description, input_schema }</c> built from the version's captured name, description and input schema (browser tools: narrowed target kinds and a steering hint, send time only).</returns>
    internal static string BuildSchema(PinnedTool tool)
    {
        // build-agent-execution-performance: a browser-engine tool is offered only the target kind the engine supports, with a steering sentence on get_text and
        // extract_table. This is send-time only: the stored schema, the catalog version and the argument binder (which still refuses the other kinds) are unchanged.
        var isBrowser = DefinitionToolRuntime.IsBrowserTool(tool.Definition);
        var inputSchemaJson = isBrowser ? BrowserToolRules.NarrowTargetKinds(tool.Definition.InputSchemaJson) : tool.Definition.InputSchemaJson;
        var description = isBrowser ? BrowserToolRules.WithModelHint(tool.Definition.ToolDescription, tool.Definition.EffectiveOperationKey) : tool.Definition.ToolDescription;
        using var schema = JsonDocument.Parse(inputSchemaJson);
        return JsonSerializer.Serialize(new
        {
            name = tool.Definition.ToolName,
            description,
            input_schema = schema.RootElement
        });
    }

    /// <summary>Builds the node output JSON: the answer and the capped, redacted tool call records.</summary>
    /// <param name="options">The node options.</param>
    /// <param name="agentName">The agent's name.</param>
    /// <param name="versionNumber">The pinned version number.</param>
    /// <param name="result">The Harness result.</param>
    /// <returns>The JSON text.</returns>
    /// <param name="envelope">The agent's envelope (submitted, or synthesized for a free-text answer), or null when the run produced no answer.</param>
    /// <param name="validationErrors">The problems of the last rejected submission (a contract failure), or null.</param>
    /// <remarks>
    /// Steps:
    /// 1. Record the tool calls as before (capped and redacted); the built-in submit_result call is left out, because its arguments ARE the result and are exposed below.
    /// 2. Write the existing members unchanged: agent identity, turnText (the summary for an envelope that was submitted), iteration and call counts.
    /// 3. Add, only when there is an envelope: status, result, summary, artifacts, evidence, issues and confidence (and text for a free-text answer), so a
    ///    binding like {{nodes.x.output.result.total}} resolves. Members are added, never renamed.
    /// 4. Add validationErrors (capped lines) for a contract failure.
    /// </remarks>
    private string BuildOutput(
        AgentInvokeNodeOptions options, string agentName, int versionNumber, HarnessResult result, AgentResultEnvelope? envelope = null, IReadOnlyList<string>? validationErrors = null)
    {
        var records = (result.ToolCalls ?? Array.Empty<HarnessToolCallRecord>())
            .Where(c => !string.Equals(c.ToolName, ResultEnvelopeSchema.ToolName, StringComparison.Ordinal) || result.Outcome is HarnessOutcome.FinalAnswer)
            .ToList();
        var calls = records
            .Take(MaxRecordedCalls)
            .Select(c => new
            {
                iteration = c.Iteration,
                toolName = Cap(_redaction.Redact(c.ToolName)),
                arguments = Cap(_redaction.Redact(c.ArgumentsJson)),
                outcome = c.Refused ? "refused" : c.Succeeded ? "succeeded" : "failed",
                result = Cap(_redaction.Redact(c.ResultJson))
            })
            .ToList();

        var output = JsonSerializer.SerializeToNode(new
        {
            agentId = options.AgentId,
            agentVersionId = options.AgentVersionId,
            agentName,
            versionNumber,
            turnText = result.Outcome == HarnessOutcome.ResultSubmitted ? envelope?.Summary ?? string.Empty : result.FinalAnswerText ?? string.Empty,
            iterationsUsed = result.IterationsUsed,
            toolCallCount = records.Count,
            refusedToolCalls = records.Count(c => c.Refused),
            toolCalls = calls
        })!.AsObject();

        if (envelope is not null)
        {
            if (result.Outcome == HarnessOutcome.FinalAnswer)
            {
                output["text"] = result.FinalAnswerText ?? string.Empty;
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                envelope.WriteMembers(writer);
                writer.WriteEndObject();
            }

            foreach (var member in JsonNode.Parse(stream.ToArray())!.AsObject().ToList())
            {
                var value = member.Value;
                member.Value?.Parent?.AsObject().Remove(member.Key);
                output[member.Key] = value;
            }
        }

        if (validationErrors is { Count: > 0 })
        {
            output["validationErrors"] = new JsonArray(validationErrors.Take(10).Select(e => (JsonNode?)JsonValue.Create(Cap(e))).ToArray());
        }

        return output.ToJsonString();
    }

    /// <summary>Builds and validates the typed input of an agent that has an input schema.</summary>
    /// <param name="options">The node options.</param>
    /// <param name="inputSchemaJson">The pinned version's input schema.</param>
    /// <param name="inputJson">The validated input as compact JSON, handed to the model as the user message; null on failure.</param>
    /// <returns>Null on success, otherwise the failure message (paths and fixed text only, never an input value).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the input object: the orchestrator's resolved InputBindings; the literal InputBindings when it held no bindings (evaluated with an empty scope);
    ///    otherwise a TaskInput that is a JSON object. A mapping that holds bindings but arrives unresolved is refused, never evaluated here, so resolved data is never scanned again.
    /// 2. Validate it against the input schema; any problem is a Validation failure and no model call is made.
    /// </remarks>
    private string? TryBuildStructuredInput(AgentInvokeNodeOptions options, string inputSchemaJson, out string? inputJson)
    {
        inputJson = null;
        string candidate;
        if (options.InputBindingsResolved is not null)
        {
            candidate = options.InputBindingsResolved;
        }
        else if (options.InputBindings is not null)
        {
            if (AgentPlatform.AgentRunner.Application.Bindings.BindingTemplate.ContainsBinding(options.InputBindings))
            {
                return "The node's InputBindings were not resolved before the agent ran.";
            }

            var empty = new AgentPlatform.AgentRunner.Application.Bindings.BindingScope(
                null,
                new Dictionary<string, AgentPlatform.AgentRunner.Application.Bindings.RetainedOutput>(),
                new Dictionary<string, AgentPlatform.AgentRunner.Application.Bindings.AssetBindingValue>(),
                null);
            if (!AgentPlatform.AgentRunner.Application.Bindings.MappingEvaluator.TryEvaluate(options.InputBindings, empty, out candidate, out var mappingError))
            {
                return "The node's InputBindings are not valid: " + mappingError;
            }
        }
        else if (options.TaskInput is { } task && TryReadObject(task, out var taskObject))
        {
            candidate = taskObject;
        }
        else
        {
            return "This agent has an input schema, so the node needs InputBindings (a JSON object of the input's fields) or a TaskInput that is a JSON object.";
        }

        var problems = _schemas.Validate(inputSchemaJson, candidate);
        if (problems.Count > 0)
        {
            return $"The bound input does not match the agent's input schema ({problems.Count} problem(s)): "
                + string.Join("; ", ResultEnvelopeSchema.ToLines(problems).Take(5)) + ". The agent was not run.";
        }

        inputJson = candidate;
        return null;
    }

    /// <summary>True when the text is a JSON object (returned compact).</summary>
    private static bool TryReadObject(string text, out string compact)
    {
        compact = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            compact = document.RootElement.GetRawText();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Validates one submit_result call for the Harness: the envelope and result against the schemas, then each artifact reference against this run's artifacts.</summary>
    /// <param name="context">The node's context (tenant and run).</param>
    /// <param name="outputSchemaJson">The pinned output schema.</param>
    /// <param name="submittedJson">The arguments the model sent.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The problems as short lines; empty accepts the result. Lines hold paths and fixed text, never a submitted value.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Validate the envelope and the result (ResultEnvelopeSchema.Validate).
    /// 2. When that passes, require every artifacts[].ref to name a readable artifact of this run in the run's project (metadata only; the content is never read). A guessed or
    ///    foreign id is refused with the same message as a missing one. If the artifact reader or run attribution is not available the check cannot be made, so every
    ///    reference is refused (fail closed); a disabled store reads nothing, so it refuses them too.
    /// </remarks>
    private async Task<IReadOnlyList<string>> ValidateSubmissionAsync(NodeContext context, string outputSchemaJson, string submittedJson, CancellationToken cancellationToken)
    {
        var errors = ResultEnvelopeSchema.Validate(_schemas, outputSchemaJson, submittedJson).ToList();
        if (errors.Count == 0)
        {
            using var document = JsonDocument.Parse(submittedJson);
            if (document.RootElement.TryGetProperty("artifacts", out var artifacts) && artifacts.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var artifact in artifacts.EnumerateArray())
                {
                    var reference = artifact.GetProperty("ref").GetString();
                    var reachable = _artifactReader is not null && _runAttribution is not null
                        && ResultEnvelopeSchema.TryReadArtifactId(reference, out var artifactId)
                        && await ArtifactRefResolver.IsRunArtifactAsync(_artifactReader, _runAttribution, context.TenantId, context.RunId, artifactId, cancellationToken).ConfigureAwait(false);
                    if (!reachable)
                    {
                        errors.Add(new SchemaError($"$.artifacts[{index}].ref", "This does not name an artifact of this run. Use an artifact id taken from a tool result."));
                    }

                    index++;
                }
            }
        }

        return ResultEnvelopeSchema.ToLines(errors);
    }

    /// <summary>Caps recorded text so node output stays small.</summary>
    /// <param name="text">The text.</param>
    /// <returns>At most <see cref="MaxRecordedCharacters"/> characters.</returns>
    private static string Cap(string text) => text.Length <= MaxRecordedCharacters ? text : text[..MaxRecordedCharacters] + "...";
}
