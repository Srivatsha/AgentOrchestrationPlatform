// File: LocalAgentCallTransport.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 amendment A2 option A). The LOCAL transport adapter of the agent-call contract: it runs a Reasoning agent in-process, as a nested Harness request inside the caller's
// activity, through the same dispatcher path as agent.invoke (one AgentRunBuilder builds both). No HTTP, no A2A or MCP library: the A2A adapter (an outside agent over HTTP) is step 17.2.
//
// WHAT THE CALLEE GETS. It runs with the run's tenant, project, credentials, assets, model key and connection links (they ride the run id and the node id, exactly as for agent.invoke); only its own pinned tools, its own
// capabilities and its own delegates; the caller's scopes are never passed down. Its limits are at most what is left of the step's ONE shared allowance, and its model turns and tool calls spend from that same counter.
// Its answer is its validated submit_result (with the Harness's one repair); the data part of the call result is that result and the text part is its short summary.
// TIMEOUT. The callee runs under its own time limit (AgentDelegationOptions.CalleeTimeoutSeconds) linked to the step's cancellation. When the callee's own limit runs out, the call comes back failed with TIMED_OUT
// (a tool error to the caller; the run continues). When the STEP's token is cancelled (the step timeout covers the whole tree, or the run is cancelled) the cancellation propagates: it is never turned into a result.
// Nothing here logs or returns a prompt, an input, an output or a secret: ids, codes and exception types only.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentContracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Runs a Reasoning agent in-process as a nested Harness request.</summary>
public sealed class LocalAgentCallTransport : IAgentCallTransport
{
    private readonly IServiceProvider _services;
    private readonly PinnedAgentLoader _loader;
    private readonly IAgentHarness _harness;
    private readonly AgentDelegationOptions _options;
    private readonly ILogger<LocalAgentCallTransport> _logger;
    private AgentRunBuilder? _builder;

    /// <summary>Creates the adapter.</summary>
    /// <param name="services">Resolves the shared builder when the first call arrives (the builder holds the adapter registry, which holds this adapter, so it cannot be constructor-injected).</param>
    /// <param name="loader">Loads the callee's exact pinned version.</param>
    /// <param name="harness">The real Agent Harness.</param>
    /// <param name="options">The delegation settings.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    public LocalAgentCallTransport(IServiceProvider services, PinnedAgentLoader loader, IAgentHarness harness, IOptions<AgentDelegationOptions> options, ILogger<LocalAgentCallTransport> logger)
    {
        _services = services;
        _loader = loader;
        _harness = harness;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    public string Kind => AgentKinds.Reasoning;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Load the callee's exact pinned version once per step (cached in the step's scope); a version that cannot run fails the call (AGENT_UNAVAILABLE).
    /// 1b. Defence in depth, fail closed: refuse with DELEGATE_NOT_READ_ONLY (state refused, the callee never runs) when a pinned tool writes, when a planned capability action writes, or, with the distinct code DELEGATE_UNVERIFIED, when its declared capabilities cannot be planned (so it cannot be shown read-only).
    /// 2. Give the callee at most what is left of the shared allowance, lowered to its own caps; build its request (own pins, capabilities and delegates, one level below the caller) with the callee's usage tally.
    /// 3. Run it under its own time limit linked to the step's token. Its own limit running out is TIMED_OUT; the step's token being cancelled propagates.
    /// 4. Map the outcome: a valid submission is a completed result (data and summary); a status failed, an invalid result, an exhausted allowance, its own caps or a model failure are failed results with a stable code.
    /// </remarks>
    public async Task<AgentCallResult> CallAsync(AgentCallRequest request, CancellationToken cancellationToken)
    {
        var scope = request.Scope;
        var card = request.Card;
        PinnedAgent? agent = scope.LoadedAgents.TryGetValue(card.AgentVersionId, out var cached) ? cached as PinnedAgent : null;
        if (agent is null)
        {
            var loaded = await _loader.LoadAsync(scope.TenantId, card.AgentId, card.AgentVersionId, cancellationToken).ConfigureAwait(false);
            if (loaded.Agent is null)
            {
                _logger.LogWarning("Node {NodeId}: the called agent version {CalleeVersionId} cannot run: {Reason}", scope.NodeId, card.AgentVersionId, loaded.FailureMessage);
                return AgentCallResult.Failed("AGENT_UNAVAILABLE");
            }

            agent = loaded.Agent;
            scope.LoadedAgents[card.AgentVersionId] = agent;
        }

        if (agent.Version.MaxContextTokens < 2)
        {
            return AgentCallResult.Failed("AGENT_UNAVAILABLE");
        }

        if (!agent.Tools.All(t => t.Definition.SideEffect == AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.ReadOnly))
        {
            // Defence in depth (before anything is built): a pinned tool that writes is refused whatever the publish-time check said.
            _logger.LogWarning("Node {NodeId}: the called agent version {CalleeVersionId} pins a tool that writes; the call was refused and the callee did not run.", scope.NodeId, card.AgentVersionId);
            return AgentCallResult.Refused(DelegationCodes.NotReadOnly);
        }

        var allowance = scope.Allowance;
        var turns = Math.Min(agent.Version.MaxIterations, allowance.RemainingTurns);
        var toolCalls = Math.Min(agent.EffectiveToolCallLimits.MaxToolCallsPerNode, allowance.RemainingToolCalls);
        if (turns < 1 || toolCalls < 1)
        {
            return AgentCallResult.Failed(DelegatedCallRunner.BudgetExhaustedCode);
        }

        _builder ??= _services.GetRequiredService<AgentRunBuilder>();
        var built = await _builder.BuildAsync(
            new AgentRunSpec(
                scope.TenantId, scope.RunId, scope.NodeId, agent, request.InputJson, turns,
                Math.Min(agent.EffectiveToolCallLimits.MaxToolCallsPerResponse, toolCalls), toolCalls,
                allowance, request.Usage, scope, request.Caller.Below(card, request.CallId)),
            cancellationToken).ConfigureAwait(false);
        if (built.Request is null)
        {
            if (agent.Version.Capabilities is { Count: > 0 })
            {
                // A callee that declares capabilities and could not be planned cannot be shown to be read-only: fail closed with the distinct "unverified" code (it is not known to write).
                _logger.LogWarning("Node {NodeId}: the called agent version {CalleeVersionId} declares capabilities that could not be planned, so it cannot be shown to be read-only; the call was refused (unverified).", scope.NodeId, card.AgentVersionId);
                return AgentCallResult.Refused(DelegationCodes.Unverified);
            }

            _logger.LogWarning("Node {NodeId}: the called agent version {CalleeVersionId} could not be built: {Reason}", scope.NodeId, card.AgentVersionId, built.FailureMessage);
            return AgentCallResult.Failed("AGENT_UNAVAILABLE");
        }

        if (!IsReadOnlyAtRunTime(agent, built.CapabilityPlan)) // built.CapabilityPlan holds the actions planned for this very run
        {
            _logger.LogWarning("Node {NodeId}: the called agent version {CalleeVersionId} is not read-only at run time (a write tool or a write capability action); the call was refused and the callee did not run.", scope.NodeId, card.AgentVersionId);
            return AgentCallResult.Refused(DelegationCodes.NotReadOnly);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.CalleeTimeoutSeconds)));
        HarnessResult result;
        try
        {
            result = await _harness.RunTurnAsync(built.Request, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentCallResult.Failed(DelegatedCallRunner.TimedOutCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: the called agent version {CalleeVersionId} raised {ExceptionType}.", scope.NodeId, card.AgentVersionId, ex.GetType().Name);
            return AgentCallResult.Failed("AGENT_ERROR");
        }

        if (!cancellationToken.IsCancellationRequested && limit.IsCancellationRequested)
        {
            // The Harness reports a cancelled model call as a failed call; the callee's own time limit is what cancelled it.
            return AgentCallResult.Failed(DelegatedCallRunner.TimedOutCode);
        }

        return Map(result, allowance);
    }

    /// <summary>Defence in depth: decides again, at run time, that the callee only reads (the publish-time check can be out of date or bypassed by data).</summary>
    /// <param name="agent">The callee's pinned version.</param>
    /// <param name="plan">The callee's planned capability actions for this run.</param>
    /// <returns>True only when no pinned tool writes and no planned capability action writes.</returns>
    /// <remarks>Steps: any pinned tool with side effect Write refuses; any planned action with IsWrite refuses; an unknown side effect value is not ReadOnly, so it refuses (fail closed).</remarks>
    internal static bool IsReadOnlyAtRunTime(PinnedAgent agent, CapabilityPlan plan) =>
        agent.Tools.All(t => t.Definition.SideEffect == AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.ReadOnly) && !plan.Actions.Any(a => a.IsWrite);

    /// <summary>Maps the callee's Harness result to the contract's result.</summary>
    /// <param name="result">The Harness result.</param>
    /// <param name="allowance">The shared allowance (an exhausted counter explains a stopped loop).</param>
    /// <returns>A completed result for a valid, non-failed submission; otherwise a failed result with a stable code.</returns>
    private static AgentCallResult Map(HarnessResult result, AgentPlatform.AgentHarness.Application.Models.StepAllowance allowance)
    {
        switch (result.Outcome)
        {
            case HarnessOutcome.ResultSubmitted when result.SubmittedResultJson is not null:
                // Safe to parse: the Harness only reports ResultSubmitted after the submission validator vetted this JSON.
                var envelope = AgentResultEnvelope.Parse(result.SubmittedResultJson);
                return envelope.Status == AgentResultEnvelope.Statuses.Failed || envelope.ResultJson is null
                    ? AgentCallResult.Failed("AGENT_REPORTED_FAILED")
                    : AgentCallResult.Completed(envelope.ResultJson, envelope.Summary);
            case HarnessOutcome.ResultInvalid:
                return AgentCallResult.Failed("RESULT_INVALID");
            case HarnessOutcome.MaxIterationsExceeded:
                return AgentCallResult.Failed(allowance.RemainingTurns < 1 || allowance.RemainingToolCalls < 1 ? DelegatedCallRunner.BudgetExhaustedCode : "ITERATION_LIMIT");
            case HarnessOutcome.LlmBudgetExceeded:
                return AgentCallResult.Failed("LLM_BUDGET_EXCEEDED");
            case HarnessOutcome.ContextLimitExceeded:
                return AgentCallResult.Failed("CONTEXT_LIMIT");
            case HarnessOutcome.LlmCallFailed:
                return AgentCallResult.Failed("MODEL_CALL_FAILED");
            case HarnessOutcome.ToolPlatformFault:
                return AgentCallResult.Failed("TOOL_PLATFORM_FAULT");
            default:
                return AgentCallResult.Failed("NO_RESULT");
        }
    }
}
