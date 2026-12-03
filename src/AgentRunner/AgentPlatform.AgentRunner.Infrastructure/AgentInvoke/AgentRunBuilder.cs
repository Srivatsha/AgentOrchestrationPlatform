// File: AgentRunBuilder.cs
// build-agents-as-tools (queue step 17.1b-1). The ONE place that turns a loaded, pinned agent version into a Harness request: the tool schemas (pinned tools, capability actions, delegate agents, read_artifact, submit_result),
// the PinnedToolBinding allow-list and dispatcher, the typed-result contract and the limits. It was lifted out of AgentInvokeNodeExecutor so that the step's own agent (agent.invoke) and every nested callee (the Local
// agent-call adapter) are built by the SAME code with the run's project credentials, assets, model key and connection links (they ride the run id and node id, exactly as for agent.invoke): a callee gets only its own pins,
// its own capabilities and its own delegates, never the caller's extra scopes. Behaviour for a version with no delegates is unchanged: no shared allowance is set and no agent tool is offered.
//
// What differs for a callee is only the limits it is given (at most what is left of the step's shared allowance) and the position in the delegation tree (chain, depth, parent call).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Everything needed to build one agent's Harness request.</summary>
/// <param name="TenantId">The run's tenant (never a request value).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The step's node id (a nested callee uses the same one, so cost and sessions attribute to the step).</param>
/// <param name="Agent">The loaded, pinned agent version.</param>
/// <param name="TaskInput">The task input handed to the model as the first user message (already resolved).</param>
/// <param name="MaxIterations">The model turns this agent run may use.</param>
/// <param name="MaxToolCallsPerResponse">The most tool calls per model response.</param>
/// <param name="MaxToolCallsPerRun">The most tool calls for this agent run.</param>
/// <param name="Allowance">The step's shared allowance, or null when the version has no delegates (nothing is shared).</param>
/// <param name="Usage">The tally this run's model usage is added to, or null.</param>
/// <param name="Scope">What the step's delegation tree shares; null when the version has no delegates.</param>
/// <param name="Position">This agent's position in the tree; null when the version has no delegates.</param>
public sealed record AgentRunSpec(
    Guid TenantId,
    Guid RunId,
    string NodeId,
    PinnedAgent Agent,
    string TaskInput,
    int MaxIterations,
    int MaxToolCallsPerResponse,
    int MaxToolCallsPerRun,
    StepAllowance? Allowance = null,
    HarnessUsageTally? Usage = null,
    DelegationStepScope? Scope = null,
    DelegationPosition? Position = null);

/// <summary>The result of building: a request, or the plain reason the agent cannot run.</summary>
/// <param name="Request">The Harness request, or null on failure.</param>
/// <param name="CapabilityPlan">The capability plan that was built (empty when the version declares none).</param>
/// <param name="FailureMessage">The plain Validation failure message, or null on success.</param>
public sealed record AgentRunBuild(HarnessRequest? Request, CapabilityPlan CapabilityPlan, string? FailureMessage)
{
    /// <summary>A failed build.</summary>
    /// <param name="message">The reason.</param>
    /// <returns>The failure.</returns>
    public static AgentRunBuild Fail(string message) => new(null, CapabilityPlan.Empty, message);
}

/// <summary>Builds the Harness request of one pinned agent version.</summary>
public sealed class AgentRunBuilder
{
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ISessionProvider _sessionProvider;
    private readonly ILogger _logger;
    private readonly DefinitionToolRuntime? _definitionRuntime;
    private readonly AgentPlatform.Artifacts.Application.Interfaces.IArtifactContentReader? _artifactReader;
    private readonly IRunAttributionReader? _runAttribution;
    private readonly ReadDocumentRuntime? _documentRuntime;
    private readonly IJsonSchemaValidator _schemas;
    private readonly CapabilityActionPlanner? _capabilityPlanner;
    private readonly CapabilityActionRuntime? _capabilityRuntime;
    private readonly AgentCallTransportRegistry? _transports;

    /// <summary>Creates the builder.</summary>
    /// <param name="connectorRegistry">Creates connectors by pinned type, for the tool binding.</param>
    /// <param name="sessionProvider">Opens credential-backed sessions, for the tool binding.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    /// <param name="definitionRuntime">The definition path for definition-backed tools (null: such tools are refused with DEFINITION_RUNTIME_UNAVAILABLE).</param>
    /// <param name="artifactReader">Reads artifacts for read_artifact (null: read_artifact is never offered).</param>
    /// <param name="runAttribution">The run's own project, for read_artifact's same-project rule.</param>
    /// <param name="documentRuntime">The built-in document reader (null: a Documents tool is refused with DOCUMENT_RUNTIME_UNAVAILABLE).</param>
    /// <param name="schemas">The JSON Schema validator (null: the shared BCL validator).</param>
    /// <param name="capabilityPlanner">Plans capability actions (null: a version that declares capabilities fails Validation).</param>
    /// <param name="capabilityRuntime">Serves capability action calls.</param>
    /// <param name="transports">The agent-call adapters by Kind (null: a version that calls other agents fails Validation, so a delegate is never silently dropped).</param>
    public AgentRunBuilder(
        IConnectorRegistry connectorRegistry,
        ISessionProvider sessionProvider,
        ILogger logger,
        DefinitionToolRuntime? definitionRuntime = null,
        AgentPlatform.Artifacts.Application.Interfaces.IArtifactContentReader? artifactReader = null,
        IRunAttributionReader? runAttribution = null,
        ReadDocumentRuntime? documentRuntime = null,
        IJsonSchemaValidator? schemas = null,
        CapabilityActionPlanner? capabilityPlanner = null,
        CapabilityActionRuntime? capabilityRuntime = null,
        AgentCallTransportRegistry? transports = null)
    {
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
        _logger = logger;
        _definitionRuntime = definitionRuntime;
        _artifactReader = artifactReader;
        _runAttribution = runAttribution;
        _documentRuntime = documentRuntime;
        _schemas = schemas ?? JsonSchemaValidator.Default;
        _capabilityPlanner = capabilityPlanner;
        _capabilityRuntime = capabilityRuntime;
        _transports = transports;
    }

    /// <summary>The transport adapters this builder hands to a delegating binding (null when none were composed).</summary>
    public AgentCallTransportRegistry? Transports => _transports;

    /// <summary>The JSON Schema validator in use (the callee's input is validated with the same one agent.invoke uses).</summary>
    public IJsonSchemaValidator Schemas => _schemas;

    /// <summary>Builds the Harness request for one agent version.</summary>
    /// <param name="spec">What to build.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The request, or a plain Validation failure that names why the agent cannot run (before any model call).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Work out the token budget and the pinned tool schemas.
    /// 2. A version that declares capabilities needs the planner and the runtime; plan the actions (names may not clash with the pinned tools, the built-ins or the delegate tool names) and offer one schema per action.
    /// 3. A version that pins delegate agents needs the step's scope, position and the adapters; offer one tool per Agent Card (the name is generated from the card; a clash with another tool name fails the build).
    /// 4. Offer read_artifact when a definition-backed or document tool or a connection-backed capability is pinned; build the definition and document contexts.
    /// 5. Build the PinnedToolBinding over the three entry kinds, and the submit_result contract when the version has an output schema (a pinned tool with that name fails the build).
    /// 6. Assemble the request with the limits of the spec, the shared allowance and the usage tally.
    /// </remarks>
    public async Task<AgentRunBuild> BuildAsync(AgentRunSpec spec, CancellationToken cancellationToken)
    {
        var agent = spec.Agent;
        var version = agent.Version;
        var reserved = Math.Clamp(version.MaxContextTokens / 4, 1, 1000);
        var budget = TokenBudget.Create(version.MaxContextTokens, reserved);
        var schemas = agent.Tools.Select(AgentInvokeNodeExecutor.BuildSchema).ToList();
        var delegateCards = agent.Delegates;
        var delegateSchemas = delegateCards.Select(c => c.ToToolSchema()).ToList();

        // build-capabilities-17b: the capability actions of this step (decision B). A version that declares capabilities needs the planner and the runtime; one without them cannot run (never silently without its capability).
        var capabilityPlan = CapabilityPlan.Empty;
        if (version.Capabilities is { Count: > 0 } declaredCapabilities)
        {
            if (_capabilityPlanner is null || _capabilityRuntime is null)
            {
                return AgentRunBuild.Fail("This agent version uses capabilities, which this runner cannot run, so the step was not started.");
            }

            var reservedNames = AgentInvokeNodeExecutor.ReservedActionNames(agent.Tools.Select(t => t.Name)).Concat(delegateSchemas.Select(s => s.ToolName)).ToList();
            var planned = await _capabilityPlanner.PlanAsync(spec.TenantId, declaredCapabilities, reservedNames, cancellationToken).ConfigureAwait(false);
            if (planned.Plan is null)
            {
                _logger.LogWarning("Node {NodeId}: the capabilities of agent version {AgentVersionId} cannot be planned ({Code}); no model call was made.", spec.NodeId, version.AgentVersionId, planned.FailureCode);
                return AgentRunBuild.Fail(planned.FailureMessage!);
            }

            capabilityPlan = planned.Plan;
            schemas.AddRange(capabilityPlan.Actions.Select(AgentInvokeNodeExecutor.BuildCapabilitySchema));
        }

        // build-agents-as-tools: one tool per pinned delegate agent, built from its Agent Card.
        DelegationRunContext? delegation = null;
        if (delegateCards.Count > 0)
        {
            if (spec.Scope is null || spec.Position is null || _transports is null)
            {
                return AgentRunBuild.Fail("This agent version calls other agents, which this runner cannot do here, so the step was not started.");
            }

            var taken = new HashSet<string>(agent.Tools.Select(t => t.Name).Concat(capabilityPlan.Actions.Select(a => a.Name)), StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, AgentPlatform.AgentCatalog.Application.Delegation.AgentCard>(StringComparer.Ordinal);
            for (var i = 0; i < delegateCards.Count; i++)
            {
                var toolSchema = delegateSchemas[i];
                if (!taken.Add(toolSchema.ToolName) || byName.ContainsKey(toolSchema.ToolName))
                {
                    return AgentRunBuild.Fail("An agent pinned as a delegate would be offered under a tool name another tool already uses, so the step was not started.");
                }

                byName[toolSchema.ToolName] = delegateCards[i];
                using var inputSchema = JsonDocument.Parse(toolSchema.InputSchemaJson);
                schemas.Add(JsonSerializer.Serialize(new { name = toolSchema.ToolName, description = toolSchema.Description, input_schema = inputSchema.RootElement }));
            }

            delegation = new DelegationRunContext(byName, spec.Scope, spec.Position, _transports, _schemas);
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
            definitionContext = new DefinitionRunContext(spec.TenantId, _definitionRuntime, readArtifact);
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

        var documentContext = _documentRuntime is null ? null : new DocumentRunContext(spec.TenantId, _documentRuntime);
        var capabilityContext = capabilityPlan.Actions.Count == 0 || _capabilityRuntime is null ? null : new CapabilityRunContext(spec.TenantId, capabilityPlan, _capabilityRuntime);
        var binding = new PinnedToolBinding(agent.Tools, spec.NodeId, _connectorRegistry, _sessionProvider, _logger, definitionContext, documentContext, capabilityContext, delegation);

        // Agent contracts: an agent with an output schema ends its turn only on the built-in submit_result tool (always the last tool offered).
        var systemInstructions = version.SystemInstructions;
        HarnessResultSubmission? submission = null;
        if (agent.OutputSchemaJson is { } outputSchema)
        {
            if (agent.Tools.Any(t => string.Equals(t.Definition.ToolName, ResultEnvelopeSchema.ToolName, StringComparison.Ordinal)))
            {
                return AgentRunBuild.Fail(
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
            var tenantId = spec.TenantId;
            var runId = spec.RunId;
            submission = new HarnessResultSubmission(
                ResultEnvelopeSchema.ToolName,
                (json, token) => ValidateSubmissionAsync(tenantId, runId, outputSchema, json, token));
        }

        var request = new HarnessRequest(
            RunId: spec.RunId,
            NodeId: spec.NodeId,
            TenantId: spec.TenantId,
            SystemInstructions: systemInstructions,
            TaskInput: spec.TaskInput,
            ToolSchemas: schemas,
            Budget: budget,
            Agent: new HarnessAgentOptions(
                binding, version.ModelAlias, spec.MaxIterations,
                spec.MaxToolCallsPerResponse, spec.MaxToolCallsPerRun, submission,
                agent.EffectiveToolResultWindow, spec.Allowance, spec.Usage));
        return new AgentRunBuild(request, capabilityPlan, null);
    }

    /// <summary>Validates one submit_result call for the Harness: the envelope and result against the schemas, then each artifact reference against this run's artifacts.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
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
    public async Task<IReadOnlyList<string>> ValidateSubmissionAsync(Guid tenantId, Guid runId, string outputSchemaJson, string submittedJson, CancellationToken cancellationToken)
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
                        && await ArtifactRefResolver.IsRunArtifactAsync(_artifactReader, _runAttribution, tenantId, runId, artifactId, cancellationToken).ConfigureAwait(false);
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
}
