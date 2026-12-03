// File: AgentRouterNodeExecutor.cs
// The "agent.router" node type (queue step 17.1a, ADR 0007 section 6): a pinned agent chooses EXACTLY ONE of the lines the author drew, and says why.
//
// WHERE IT RUNS. Like every executor this runs as a DTF activity, so the model call happens here and only here; DTF records the NodeResult (the chosen line, the
// reason, the fallback flag and cause) in history. The orchestrator then reads that recorded result to pick the outgoing edge (WorkflowOrchestration.ExecuteRouterAsync)
// and never calls the model, so a replay takes the same line without a second call. No orchestration decision changes for any graph that has no Router, so every
// existing history replays unchanged.
//
// HOW THE CHOICE IS FORCED. The output schema the model must submit is BUILT from the node's drawn lines (RouterContract.BuildOutputSchema): category is an enum of the
// line names, reason is bounded text. It replaces the agent's own output schema for this step only. The Harness validates every submit_result call against it and allows
// ONE repair attempt (ADR 0002); a line that was never drawn can therefore never be taken. The agent receives the Classifier / Router input shape: { item, categories }.
//
// THE FALLBACK. The author must set a fallback line (publish refuses a Router without one). It is taken, with reason "fallback" and a plain cause, when the model call
// fails, times out, throws, stays invalid after the repair, reports status failed, or the token budget or the agent's step allowance is used up. A Router never fails
// because the model could not decide. It does fail (Validation) when it cannot be run at all: a bad pin, lines that do not parse, an agent that does not fit the shape.
//
// NODE OUTPUT (shown in the run step drawer after redaction; bindable as {{nodes.<id>.output.line}}):
//   line, reason, fallback (true or false), cause (plain text when fallback, else empty), fallbackLine, status (succeeded, needs_review or fallback),
//   lines [{ name, description, taken }], agentId, agentVersionId, agentName, versionNumber, iterationsUsed, toolCallCount (always 0), refusedToolCalls (always 0), toolCalls (empty), turnText.
// The reason is untrusted model output: it is cleaned and bounded (RouterContract.Sanitize) and passed through the redaction filter before it is recorded. It is
// never written to a log or a span; logs carry only the node id and the agent version.
//
// build-agents-as-tools (17.1b-1): a Router's agent may NOT call other agents (the Router stays one quick decision and keeps only submit_result): a version that pins delegates is refused with
// ROUTER_AGENT_HAS_DELEGATES (Validation, before any model call). The step still writes its root row of execution.RunAgentCalls (depth 0) like every agent step; it has no delegated calls and no tree summary.
//
// IDEMPOTENCY: not idempotent (a crash before DTF records the result runs the model again), the same as agent.invoke; the cost of that is one extra classification.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.Observability.Application.Interfaces;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>Executor for an <c>"agent.router"</c> node: one pinned agent picks one drawn line, with a fallback on any failure to decide.</summary>
public sealed class AgentRouterNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = RouterContract.NodeType;

    /// <summary>The longest cause text recorded.</summary>
    private const int MaxCauseLength = 300;

    private readonly PinnedAgentLoader _loader;
    private readonly IAgentHarness _harness;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ISessionProvider _sessionProvider;
    private readonly IRedactionFilter _redaction;
    private readonly ILogger<AgentRouterNodeExecutor> _logger;
    private readonly IJsonSchemaValidator _schemas;
    private readonly AgentDelegationServices? _delegationServices;
    private readonly IRunAttributionReader? _runAttribution;

    /// <summary>The code of the Validation failure for a Router whose agent pins delegate agents.</summary>
    public const string AgentHasDelegatesCode = "ROUTER_AGENT_HAS_DELEGATES";

    /// <summary>Creates the executor.</summary>
    /// <param name="loader">Loads the pinned agent version through the catalog read contracts.</param>
    /// <param name="harness">The real Agent Harness.</param>
    /// <param name="connectorRegistry">Required by the Harness's tool binding (a Router offers no tool, so it is never used to call one).</param>
    /// <param name="sessionProvider">Required by the Harness's tool binding (never used by a Router).</param>
    /// <param name="redaction">Redacts the recorded reason.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    /// <param name="schemas">The JSON Schema validator (null: the shared BCL validator).</param>
    /// <param name="delegationServices">build-agents-as-tools: the call-row writer (null: the step records no agent call row).</param>
    /// <param name="runAttribution">The run's own project, for the call row (null: the row carries no project).</param>
    public AgentRouterNodeExecutor(
        PinnedAgentLoader loader,
        IAgentHarness harness,
        IConnectorRegistry connectorRegistry,
        ISessionProvider sessionProvider,
        IRedactionFilter redaction,
        ILogger<AgentRouterNodeExecutor> logger,
        IJsonSchemaValidator? schemas = null,
        AgentDelegationServices? delegationServices = null,
        IRunAttributionReader? runAttribution = null)
    {
        _delegationServices = delegationServices;
        _runAttribution = runAttribution;
        _loader = loader;
        _harness = harness;
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
        _redaction = redaction;
        _logger = logger;
        _schemas = schemas ?? JsonSchemaValidator.Default;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Runs the pinned agent and records the line it chose, or the fallback.
    /// </summary>
    /// <param name="context">The node's context; its TenantId is the only tenant used.</param>
    /// <param name="cancellationToken">Cancellation from the host (a run cancel or shutdown). It is never turned into a fallback.</param>
    /// <returns>A succeeded result carrying the decision, or a Validation failure when the node cannot be run at all.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the pin (AgentId, AgentVersionId, literal GUIDs), the drawn lines and the fallback (<see cref="RouterContract.Parse"/>), and the optional TimeoutSeconds; any problem is a Validation failure.
    /// 2. Load exactly that version; require it to fit the Classifier / Router shape (<see cref="RouterContract.CheckAgentShape"/>); any problem is a Validation failure and no model call is made.
    /// 3. Build the agent's typed input { item, categories } from the lines and the bound item (TaskInput, else the previous output) and check it against the agent's input schema.
    /// 4. Build the output schema from the drawn lines and offer it as the built-in submit_result tool, with no other tool. Run the Harness, racing an optional timeout.
    /// 5. Map the outcome: a valid submission takes its line; every other outcome (timeout, model error, exception, invalid after the repair, failed status, exhausted budget or iterations) takes the fallback with a plain cause.
    /// 6. Record line, reason, fallback flag, cause and the agent identity in the output; usage is recorded by the LLM Gateway against this node, as for agent steps.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        // build-agents-as-tools: the root row of execution.RunAgentCalls is finished here, whichever way the step ends.
        var calls = new StepAgentCallLog(_delegationServices, _runAttribution, _logger);
        NodeResult result;
        try
        {
            result = await ExecuteCoreAsync(context, calls, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await calls.EndAsync(null, "CANCELLED").ConfigureAwait(false);
            throw;
        }
        catch
        {
            await calls.EndAsync(null, "ERROR").ConfigureAwait(false);
            throw;
        }

        await calls.EndAsync(result, null).ConfigureAwait(false);
        return result;
    }

    /// <summary>The body of <see cref="ExecuteAsync"/>: everything the Router does, with the call log it writes the root row through.</summary>
    /// <param name="context">The node's context.</param>
    /// <param name="calls">The step's call log.</param>
    /// <param name="cancellationToken">Cancellation from the host.</param>
    /// <returns>The node result.</returns>
    private async Task<NodeResult> ExecuteCoreAsync(NodeContext context, StepAgentCallLog calls, CancellationToken cancellationToken)
    {
        var parsed = ParseOptions(context.Properties, out var agentId, out var agentVersionId, out var timeoutSeconds, out var optionFailure);
        if (optionFailure is not null)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, optionFailure);
        }

        var loaded = await _loader.LoadAsync(context.TenantId, agentId, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (loaded.Agent is null)
        {
            _logger.LogWarning("Router {NodeId}: pinned agent version {AgentVersionId} cannot run: {Reason}", context.NodeId, agentVersionId, loaded.FailureMessage);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, loaded.FailureMessage!);
        }

        var agent = loaded.Agent;
        var version = agent.Version;
        var shape = RouterContract.CheckAgentShape(agent.InputSchemaJson, agent.OutputSchemaJson, agent.Tools.Count);
        if (shape is not null)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, $"Router '{context.NodeId}': {shape}");
        }

        if (version.MaxContextTokens < 2)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "The agent's MaxContextTokens is too small to run.");
        }

        if (version.DelegateVersionIds is { Count: > 0 })
        {
            // build-agents-as-tools: a Router decides and nothing else; its agent may not call other agents. Refused before any model call.
            _logger.LogWarning("Router {NodeId}: agent version {AgentVersionId} pins delegate agents ({Code}); no model call was made.", context.NodeId, agentVersionId, AgentHasDelegatesCode);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                $"Router '{context.NodeId}': the agent can call other agents ({AgentHasDelegatesCode}); a Router's agent may only decide. Choose an agent that has no agents to call.");
        }

        var item = context.Properties.TryGetValue("TaskInput", out var task) && !string.IsNullOrWhiteSpace(task) ? task : context.PreviousOutputPayloadJson ?? string.Empty;
        var input = RouterContract.BuildInput(item, parsed.Lines);
        var inputProblems = _schemas.Validate(agent.InputSchemaJson!, input);
        if (inputProblems.Count > 0)
        {
            _logger.LogWarning("Router {NodeId}: the item and lines do not satisfy agent version {AgentVersionId}'s input schema; no model call was made.", context.NodeId, agentVersionId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation,
                $"The Router's item and lines do not match the agent's input ({inputProblems.Count} problem(s)): " + string.Join("; ", ResultEnvelopeSchema.ToLines(inputProblems).Take(5)) + ". The agent was not run.");
        }

        var outputSchema = RouterContract.BuildOutputSchema(parsed.Lines);
        using var submitSchema = JsonDocument.Parse(ResultEnvelopeSchema.BuildSubmitInputSchema(outputSchema));
        var toolSchemas = new List<string>
        {
            JsonSerializer.Serialize(new { name = ResultEnvelopeSchema.ToolName, description = ResultEnvelopeSchema.ToolDescription, input_schema = submitSchema.RootElement }),
        };
        var instructions = version.SystemInstructions
            + "\n\nOutput contract: when you have decided, call the " + ResultEnvelopeSchema.ToolName
            + " tool exactly once with your result, and never answer in plain text. The result's category must be exactly one of the supplied category ids.";
        var submission = new HarnessResultSubmission(
            ResultEnvelopeSchema.ToolName,
            (json, _) => Task.FromResult(ResultEnvelopeSchema.ToLines(ResultEnvelopeSchema.Validate(_schemas, outputSchema, json))));

        await calls.BeginAsync(context, agent, cancellationToken).ConfigureAwait(false);
        var reserved = Math.Clamp(version.MaxContextTokens / 4, 1, 1000);
        var binding = new PinnedToolBinding(Array.Empty<PinnedTool>(), context.NodeId, _connectorRegistry, _sessionProvider, _logger);
        var request = new HarnessRequest(
            RunId: context.RunId,
            NodeId: context.NodeId,
            TenantId: context.TenantId,
            SystemInstructions: instructions,
            TaskInput: input,
            ToolSchemas: toolSchemas,
            Budget: TokenBudget.Create(version.MaxContextTokens, reserved),
            Agent: new HarnessAgentOptions(
                binding, version.ModelAlias, version.MaxIterations,
                agent.EffectiveToolCallLimits.MaxToolCallsPerResponse, agent.EffectiveToolCallLimits.MaxToolCallsPerNode, submission,
                agent.EffectiveToolResultWindow, null, calls.RootUsage));

        HarnessResult? result = null;
        string? failureCause = null;
        using var timeout = timeoutSeconds > 0 ? new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)) : null;
        using var linked = timeout is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            result = await _harness.RunTurnAsync(request, linked?.Token ?? cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failureCause = "the model timed out";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Only the exception type is logged: provider and parse exceptions can embed prompt or model text.
            _logger.LogWarning("Router {NodeId}: agent {AgentName} v{VersionNumber} raised {ExceptionType}; taking the fallback.", context.NodeId, version.AgentName, version.VersionNumber, ex.GetType().Name);
            failureCause = "the model call failed unexpectedly";
        }

        if (failureCause is null && result is { Outcome: HarnessOutcome.LlmCallFailed } && timeout is { IsCancellationRequested: true })
        {
            // The Harness reports a cancelled model call as a failed call; the wait limit is what cancelled it, so say so.
            failureCause = "the model timed out";
        }

        if (failureCause is null && result is not null)
        {
            failureCause = CauseFor(result, out var envelope);
            if (failureCause is null)
            {
                var chosen = parsed.Find(ReadCategory(envelope!));
                if (chosen is null)
                {
                    // Cannot happen after the Harness validated the enum; refused rather than guessed, so a bad answer still takes the fallback.
                    failureCause = "the answer was not one of the lines";
                }
                else
                {
                    var reason = RouterContract.Cut(_redaction.Redact(RouterContract.Sanitize(ReadReason(envelope!))));
                    var status = envelope!.Status == AgentResultEnvelope.Statuses.NeedsReview ? AgentResultEnvelope.Statuses.NeedsReview : AgentResultEnvelope.Statuses.Succeeded;
                    _logger.LogInformation("Router {NodeId}: agent {AgentName} v{VersionNumber} chose a line in {Iterations} iteration(s).", context.NodeId, version.AgentName, version.VersionNumber, result.IterationsUsed);
                    return NodeResult.Succeeded(context.NodeId, BuildOutput(agentId, agentVersionId, version.AgentName, version.VersionNumber, result.IterationsUsed, parsed, chosen, reason, false, string.Empty, status),
                        $"Took '{chosen.Name}'.");
                }
            }
        }

        var fallback = parsed.Fallback!;
        var cause = Cap(failureCause ?? "the model gave no answer");
        _logger.LogWarning("Router {NodeId}: agent {AgentName} v{VersionNumber} could not decide; taking the fallback line.", context.NodeId, version.AgentName, version.VersionNumber);
        return NodeResult.Succeeded(context.NodeId,
            BuildOutput(agentId, agentVersionId, version.AgentName, version.VersionNumber, result?.IterationsUsed ?? 0, parsed, fallback, RouterContract.FallbackReason, true, cause, RouterContract.FallbackReason),
            $"Took '{fallback.Name}' (fallback): {cause}.");
    }

    /// <summary>Reads and validates the node's own properties.</summary>
    /// <param name="properties">The node's (binding-resolved) properties.</param>
    /// <param name="agentId">The pinned agent id.</param>
    /// <param name="agentVersionId">The pinned agent version id.</param>
    /// <param name="timeoutSeconds">The optional model timeout (0 = none).</param>
    /// <param name="failure">The plain failure message, or null when the options are valid.</param>
    /// <returns>The parsed line set (valid only when <paramref name="failure"/> is null).</returns>
    /// <remarks>Steps: require literal AgentId and AgentVersionId GUIDs; parse the lines and fallback and report the first problem; read TimeoutSeconds (0 to 86,400, whole seconds).</remarks>
    private static RouterLineSet ParseOptions(IReadOnlyDictionary<string, string> properties, out Guid agentId, out Guid agentVersionId, out int timeoutSeconds, out string? failure)
    {
        agentId = Guid.Empty;
        agentVersionId = Guid.Empty;
        timeoutSeconds = 0;
        failure = null;
        var lines = RouterContract.Parse(properties);
        if (!properties.TryGetValue("AgentId", out var agentText) || !Guid.TryParse(agentText, out agentId))
        {
            failure = "An 'agent.router' node must pin an 'AgentId' (a GUID).";
        }
        else if (!properties.TryGetValue("AgentVersionId", out var versionText) || !Guid.TryParse(versionText, out agentVersionId))
        {
            failure = "An 'agent.router' node must pin an exact 'AgentVersionId' (a GUID); 'latest' is not resolved.";
        }
        else if (!lines.IsValid)
        {
            failure = "The Router's lines are not valid: " + lines.Problems[0].Message;
        }
        else if (properties.TryGetValue(NodeExecutionPolicy.TimeoutSecondsKey, out var timeoutText) && !string.IsNullOrWhiteSpace(timeoutText)
            && (!int.TryParse(timeoutText.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out timeoutSeconds) || timeoutSeconds > NodeExecutionPolicy.MaxTimeoutSeconds))
        {
            timeoutSeconds = 0;
            failure = $"TimeoutSeconds must be a whole number from 0 to {NodeExecutionPolicy.MaxTimeoutSeconds}.";
        }

        return lines;
    }

    /// <summary>Decides whether the Harness result is a usable choice, and if not, why not.</summary>
    /// <param name="result">The Harness result.</param>
    /// <param name="envelope">The parsed envelope when the result is a usable submission; otherwise null.</param>
    /// <returns>Null when the result carries a usable choice; otherwise the plain cause recorded with the fallback.</returns>
    /// <remarks>Steps: a submitted result that did not say status failed is usable; every other outcome maps to one plain sentence, none of which repeats model text.</remarks>
    private static string? CauseFor(HarnessResult result, out AgentResultEnvelope? envelope)
    {
        envelope = null;
        switch (result.Outcome)
        {
            case HarnessOutcome.ResultSubmitted when result.SubmittedResultJson is not null:
                // Safe to parse: the Harness only reports ResultSubmitted after the submission validator vetted this JSON against the built schema.
                envelope = AgentResultEnvelope.Parse(result.SubmittedResultJson);
                if (envelope.Status == AgentResultEnvelope.Statuses.Failed)
                {
                    envelope = null;
                    return "the agent reported that it could not decide";
                }

                return null;
            case HarnessOutcome.ResultInvalid:
                return "the answer was still not one of the lines after one repair";
            case HarnessOutcome.LlmBudgetExceeded:
                return "the token budget was used up";
            case HarnessOutcome.MaxIterationsExceeded:
                return "the agent used up its allowed steps";
            case HarnessOutcome.ContextLimitExceeded:
                return "the request did not fit the model's limit";
            case HarnessOutcome.LlmCallFailed:
                return "the model call failed";
            default:
                return "the agent did not give a choice";
        }
    }

    /// <summary>Reads the chosen line name from a submitted envelope.</summary>
    /// <param name="envelope">The validated envelope.</param>
    /// <returns>The category text, or null.</returns>
    private static string? ReadCategory(AgentResultEnvelope envelope) => ReadResultText(envelope, "category");

    /// <summary>Reads the reason from a submitted envelope.</summary>
    /// <param name="envelope">The validated envelope.</param>
    /// <returns>The raw reason text (untrusted), or null.</returns>
    private static string? ReadReason(AgentResultEnvelope envelope) => ReadResultText(envelope, "reason");

    /// <summary>Reads one string member of the envelope's result object.</summary>
    private static string? ReadResultText(AgentResultEnvelope envelope, string member)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            envelope.WriteMembers(writer);
            writer.WriteEndObject();
        }

        var root = JsonNode.Parse(stream.ToArray());
        return root?["result"]?[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    /// <summary>Builds the node output JSON.</summary>
    /// <param name="agentId">The pinned agent.</param>
    /// <param name="agentVersionId">The pinned version.</param>
    /// <param name="agentName">The agent's name.</param>
    /// <param name="versionNumber">The version number.</param>
    /// <param name="iterations">Iterations the Harness used.</param>
    /// <param name="lines">The drawn lines and fallback.</param>
    /// <param name="taken">The line taken.</param>
    /// <param name="reason">The cleaned reason, or "fallback".</param>
    /// <param name="fallbackUsed">True when the fallback was taken.</param>
    /// <param name="cause">The plain cause (empty when the agent chose).</param>
    /// <param name="status">succeeded, needs_review or fallback.</param>
    /// <returns>The JSON text.</returns>
    /// <remarks>Steps: write the decision members, then the agent identity members shaped like an agent.invoke output (no tool calls), so the run page reads it the same way.</remarks>
    private static string BuildOutput(Guid agentId, Guid agentVersionId, string agentName, int versionNumber, int iterations, RouterLineSet lines, RouterLine taken, string reason, bool fallbackUsed, string cause, string status)
    {
        var output = new JsonObject
        {
            ["line"] = taken.Name,
            ["reason"] = reason,
            ["fallback"] = fallbackUsed,
            ["cause"] = cause,
            ["fallbackLine"] = lines.FallbackLine,
            ["status"] = status,
            ["lines"] = new JsonArray(lines.Lines.Select(l => (JsonNode)new JsonObject
            {
                ["name"] = l.Name,
                ["description"] = l.Description,
                ["taken"] = string.Equals(l.Name, taken.Name, StringComparison.Ordinal),
            }).ToArray()),
            ["agentId"] = agentId,
            ["agentVersionId"] = agentVersionId,
            ["agentName"] = agentName,
            ["versionNumber"] = versionNumber,
            ["turnText"] = fallbackUsed ? $"Took '{taken.Name}' (fallback): {cause}." : reason,
            ["iterationsUsed"] = iterations,
            ["toolCallCount"] = 0,
            ["refusedToolCalls"] = 0,
            ["toolCalls"] = new JsonArray(),
        };
        return output.ToJsonString();
    }

    /// <summary>Caps the recorded cause.</summary>
    /// <param name="text">The cause.</param>
    /// <returns>At most <see cref="MaxCauseLength"/> characters.</returns>
    private static string Cap(string text) => text.Length <= MaxCauseLength ? text : text[..MaxCauseLength];
}
