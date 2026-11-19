// File: AgentInvokeNodeExecutor.cs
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
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Rules;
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
        ReadDocumentRuntime? documentRuntime = null)
    {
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
    /// 1. Parse the node options (literal AgentId and AgentVersionId); a bad pin is a Validation failure.
    /// 2. Load exactly that version and its tool versions for the run's tenant; any problem is a Validation failure.
    /// 3. Build the tool schemas, the pinned tool binding and the token budget from the version's own limits.
    /// 3b. Work out the tool-call caps: the pinned version's own per-response and per-node caps, each lowered to the tenant's current
    ///    maximum (read inside this activity). A run therefore keeps the caps of the version it pinned, never a newer version's, and a
    ///    tenant that lowers its maximum tightens every run from then on without editing any version.
    /// 4. Run the Harness with the agent options (allow-list, MaxIterations, model alias, the caps above); graph NodeId flows to the LLM request so cost is attributed to this node.
    /// 5. Map the outcome onto a categorized result, always including the recorded (capped, redacted) tool calls.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        AgentInvokeNodeOptions options;
        try
        {
            options = AgentInvokeNodeOptions.FromProperties(context.Properties);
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

        var reserved = Math.Clamp(version.MaxContextTokens / 4, 1, 1000);
        var budget = TokenBudget.Create(version.MaxContextTokens, reserved);
        var schemas = agent.Tools.Select(BuildSchema).ToList();

        // build-connector-framework (D9): read_artifact is offered ONLY when the agent pins at least one definition-backed tool (or, build-pdf-document-reading,
        // a Documents read_document tool, whose large results are stored as artifacts too), with a budget that
        // lives for this node visit (one binding per execution). The tenant is the run's.
        DefinitionRunContext? definitionContext = null;
        if (_definitionRuntime is not null)
        {
            var readArtifact = _artifactReader is not null && _runAttribution is not null && agent.Tools.Any(t => t.Definition.IsDefinitionBacked || ConnectorOperationRule.IsReadDocument(t.Definition.ConnectorType, t.Definition.EffectiveOperationKey))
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
        var binding = new PinnedToolBinding(agent.Tools, context.NodeId, _connectorRegistry, _sessionProvider, _logger, definitionContext, documentContext);
        var taskInput = options.TaskInput ?? context.PreviousOutputPayloadJson ?? string.Empty;
        if (AgentPlatform.WorkflowRegistry.Application.Validation.ArtifactBindingRule.IsArtifactRef(taskInput))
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

        var request = new HarnessRequest(
            RunId: context.RunId,
            NodeId: context.NodeId,
            TenantId: context.TenantId,
            SystemInstructions: version.SystemInstructions,
            TaskInput: taskInput,
            ToolSchemas: schemas,
            Budget: budget,
            Agent: new HarnessAgentOptions(
                binding, version.ModelAlias, version.MaxIterations,
                agent.EffectiveToolCallLimits.MaxToolCallsPerResponse, agent.EffectiveToolCallLimits.MaxToolCallsPerNode));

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

        var output = BuildOutput(options, version.AgentName, version.VersionNumber, result);
        switch (result.Outcome)
        {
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
            case HarnessOutcome.LlmCallFailed:
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Unknown, "The agent's model call failed: " + Cap(result.ErrorMessage ?? "unknown error"), output);
            default:
                _logger.LogInformation(
                    "Node {NodeId}: agent {AgentName} v{VersionNumber} finished in {Iterations} iteration(s) with {ToolCalls} tool call(s).",
                    context.NodeId, version.AgentName, version.VersionNumber, result.IterationsUsed, result.ToolCalls?.Count ?? 0);
                return NodeResult.Succeeded(context.NodeId, output, Cap(result.FinalAnswerText ?? string.Empty));
        }
    }

    /// <summary>Builds the schema document the model is offered for one pinned tool version.</summary>
    /// <param name="tool">The pinned tool.</param>
    /// <returns>JSON <c>{ name, description, input_schema }</c> built from the version's captured name, description and input schema.</returns>
    private static string BuildSchema(PinnedTool tool)
    {
        using var schema = JsonDocument.Parse(tool.Definition.InputSchemaJson);
        return JsonSerializer.Serialize(new
        {
            name = tool.Definition.ToolName,
            description = tool.Definition.ToolDescription,
            input_schema = schema.RootElement
        });
    }

    /// <summary>Builds the node output JSON: the answer and the capped, redacted tool call records.</summary>
    /// <param name="options">The node options.</param>
    /// <param name="agentName">The agent's name.</param>
    /// <param name="versionNumber">The pinned version number.</param>
    /// <param name="result">The Harness result.</param>
    /// <returns>The JSON text.</returns>
    private string BuildOutput(AgentInvokeNodeOptions options, string agentName, int versionNumber, HarnessResult result)
    {
        var calls = (result.ToolCalls ?? Array.Empty<HarnessToolCallRecord>())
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

        return JsonSerializer.Serialize(new
        {
            agentId = options.AgentId,
            agentVersionId = options.AgentVersionId,
            agentName,
            versionNumber,
            turnText = result.FinalAnswerText ?? string.Empty,
            iterationsUsed = result.IterationsUsed,
            toolCallCount = result.ToolCalls?.Count ?? 0,
            refusedToolCalls = result.ToolCalls?.Count(c => c.Refused) ?? 0,
            toolCalls = calls
        });
    }

    /// <summary>Caps recorded text so node output stays small.</summary>
    /// <param name="text">The text.</param>
    /// <returns>At most <see cref="MaxRecordedCharacters"/> characters.</returns>
    private static string Cap(string text) => text.Length <= MaxRecordedCharacters ? text : text[..MaxRecordedCharacters] + "...";
}
