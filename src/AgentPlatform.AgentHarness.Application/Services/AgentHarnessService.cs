// File: the one implementation of IAgentHarness this chunk ships - the actual assemble → call →
// parse → invoke loop component-technical-specification.md §8 specifies. Every collaborator
// (IContextStore, IContextCompactor, IPromptAssembler, ILlmClient, IToolCallParser,
// IToolInvoker) is injected as an interface, per §8's own SRP/DIP rationale - this class
// composes them, it does not implement any of their strategies itself.
//
// The while loop below is this chunk's one and only "agent loop." It is local to a single
// RunTurnAsync call, resets its iteration counter to zero on every call, and never reads or
// writes anything resembling a graph position or a loop-back edge - see IAgentHarness.cs's
// header for the fuller note on why this must never be confused with the workflow graph's own
// looping mechanism (build-agent-runner-executor's graph interpreter, a different component
// entirely).

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentHarness.Application.Services;

/// <summary>The composed assemble → call → parse → invoke loop described in component-technical-specification.md §8.</summary>
public sealed class AgentHarnessService : IAgentHarness
{
    /// <summary>Loads/persists the turn-sequence context — see <see cref="IContextStore"/>.</summary>
    private readonly IContextStore _contextStore;

    /// <summary>Reduces context that has grown over budget — see <see cref="IContextCompactor"/>.</summary>
    private readonly IContextCompactor _contextCompactor;

    /// <summary>Renders context into a cache-friendly prompt — see <see cref="IPromptAssembler"/>.</summary>
    private readonly IPromptAssembler _promptAssembler;

    /// <summary>The port onto the LLM Gateway — see <see cref="ILlmClient"/>.</summary>
    private readonly ILlmClient _llmClient;

    /// <summary>Parses provider-shaped tool calls into normalized form — see <see cref="IToolCallParser"/>.</summary>
    private readonly IToolCallParser _toolCallParser;

    /// <summary>The port onto the Agent Toolkit — see <see cref="IToolInvoker"/>.</summary>
    private readonly IToolInvoker _toolInvoker;

    /// <summary>Harness tunables, notably the max-iteration ceiling — bound copy from the injected <see cref="IOptions{TOptions}"/>.</summary>
    private readonly AgentHarnessOptions _options;

    /// <summary>Diagnostics for the loop's own iteration/compaction decisions.</summary>
    private readonly ILogger<AgentHarnessService> _logger;

    /// <summary>
    /// Creates the harness with every collaborator it composes injected as an interface — see
    /// this file's header for why none of them is a concrete type.
    /// </summary>
    /// <param name="contextStore">Loads/persists the turn-sequence context.</param>
    /// <param name="contextCompactor">Reduces context that has grown over budget.</param>
    /// <param name="promptAssembler">Renders context into a cache-friendly prompt.</param>
    /// <param name="llmClient">The port onto the LLM Gateway.</param>
    /// <param name="toolCallParser">Parses provider-shaped tool calls into normalized form.</param>
    /// <param name="toolInvoker">The port onto the Agent Toolkit.</param>
    /// <param name="options">Harness tunables, notably the max-iteration ceiling.</param>
    /// <param name="logger">Diagnostics for the loop's own iteration/compaction decisions.</param>
    public AgentHarnessService(
        IContextStore contextStore,
        IContextCompactor contextCompactor,
        IPromptAssembler promptAssembler,
        ILlmClient llmClient,
        IToolCallParser toolCallParser,
        IToolInvoker toolInvoker,
        IOptions<AgentHarnessOptions> options,
        ILogger<AgentHarnessService> logger)
    {
        _contextStore = contextStore;
        _contextCompactor = contextCompactor;
        _promptAssembler = promptAssembler;
        _llmClient = llmClient;
        _toolCallParser = toolCallParser;
        _toolInvoker = toolInvoker;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Runs one agent turn sequence for a single graph node to completion.
    /// </summary>
    /// <param name="request">The node's input for this turn sequence.</param>
    /// <param name="ct">Cancellation token, observed at the top of every iteration and passed to every awaited call.</param>
    /// <returns>The outcome of the turn sequence.</returns>
    /// <remarks>
    /// Steps (this component's own internal loop — see this file's header for why it is not the
    /// workflow graph's loop-back mechanism):
    /// 1. Load (or create) the context via IContextStore. If it has no turns yet, seed it with a
    ///    single pinned User turn carrying the node's task input — the "original task
    ///    instructions" example component-technical-specification.md §8's IContextCompactor
    ///    Steps names explicitly — so it survives every later compaction pass regardless of how
    ///    long this turn sequence runs. The node's system instructions are deliberately NOT
    ///    stored as a context turn at all: they are supplied fresh to IPromptAssembler on every
    ///    iteration directly from the (unchanging, for the lifetime of this call) HarnessRequest,
    ///    so they can never age out or need compaction in the first place, and are never
    ///    duplicated against the dedicated stable prompt segment IPromptAssembler renders for them.
    /// 2. Reset the iteration counter to zero — it is local to this call and is never carried
    ///    over from a previous RunTurnAsync invocation or from the graph's own loop-back count.
    /// 3. Loop:
    ///    a. If the iteration ceiling (AgentHarnessOptions.MaxToolCallIterations) has already
    ///       been reached, stop immediately without making another LLM call and return
    ///       MaxIterationsExceeded — the runaway-loop guard, checked before spending another
    ///       call, not after.
    ///    b. Check the token budget against the current context's estimated size. If it does not
    ///       fit, invoke IContextCompactor before building the next prompt — never send an
    ///       over-budget prompt. This check runs before every single LLM call, not only once at
    ///       the top of RunTurnAsync.
    ///    c. Assemble the prompt via IPromptAssembler (stable content first, volatile last).
    ///    d. Call ILlmClient.CompleteAsync. If the Gateway reports the run's budget now exceeded,
    ///       stop and return LlmBudgetExceeded — the graceful-halt signal the Gateway itself
    ///       produces per §9.
    ///    e. Parse the response via IToolCallParser. A final answer appends one Assistant turn
    ///       and returns FinalAnswer. Tool calls append one Assistant turn (carrying the
    ///       requested calls) plus one ToolResult turn (carrying every outcome), then the loop
    ///       continues at 3a.
    /// 4. Persist the final context via IContextStore before returning, whichever outcome was reached.
    /// </remarks>
    public async Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct)
    {
        var context = await _contextStore.GetOrCreateAsync(request.RunId, request.NodeId, request.TenantId, ct).ConfigureAwait(false);
        context = EnsureSeeded(context, request);

        var iterations = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (iterations >= _options.MaxToolCallIterations)
            {
                _logger.LogWarning(
                    "Agent harness hit the max tool-call iteration ceiling ({Ceiling}) for run {RunId} node {NodeId}.",
                    _options.MaxToolCallIterations, request.RunId, request.NodeId);
                await _contextStore.SaveAsync(context, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.MaxIterationsExceeded, null, context, iterations);
            }

            if (!request.Budget.Fits(context.EstimatedTokenCount))
            {
                _logger.LogInformation(
                    "Context for run {RunId} node {NodeId} is over budget ({Tokens} tokens); compacting before the next call.",
                    request.RunId, request.NodeId, context.EstimatedTokenCount);
                context = await _contextCompactor.CompactAsync(context, request.Budget).ConfigureAwait(false);
            }

            var assembled = _promptAssembler.Assemble(context, request.SystemInstructions, request.ToolSchemas);

            var llmRequest = new LlmRequest(
                request.RunId,
                request.NodeId,
                request.TenantId,
                assembled.FlattenedText,
                request.ToolSchemas,
                new Dictionary<string, string> { ["complexity"] = "deep-reasoning" });

            var response = await _llmClient.CompleteAsync(llmRequest, ct).ConfigureAwait(false);
            iterations++;

            if (response.BudgetExceeded)
            {
                await _contextStore.SaveAsync(context, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.LlmBudgetExceeded, null, context, iterations);
            }

            var parsed = _toolCallParser.Parse(response);

            if (parsed.IsFinalAnswer)
            {
                var finalTurn = AgentTurn.Create(
                    AgentTurnRole.Assistant,
                    parsed.FinalAnswerText,
                    knownTokenCount: response.Usage.CompletionTokens);
                context = context.WithAppendedTurn(finalTurn);
                await _contextStore.SaveAsync(context, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.FinalAnswer, parsed.FinalAnswerText, context, iterations);
            }

            var assistantTurn = AgentTurn.Create(
                AgentTurnRole.Assistant,
                response.AssistantText,
                toolCalls: parsed.ToolCalls,
                knownTokenCount: response.Usage.CompletionTokens);
            context = context.WithAppendedTurn(assistantTurn);

            var outcomes = new List<ToolCallOutcome>(parsed.ToolCalls.Count);
            foreach (var toolCall in parsed.ToolCalls)
            {
                ct.ThrowIfCancellationRequested();

                var invocationResult = await _toolInvoker.InvokeAsync(
                    new ToolInvocationRequest(request.RunId, toolCall.ToolCallId, toolCall.ToolName, toolCall.ArgumentsJson),
                    ct).ConfigureAwait(false);

                outcomes.Add(new ToolCallOutcome(invocationResult.ToolCallId, invocationResult.Succeeded, invocationResult.ResultJson));
            }

            var toolResultTurn = AgentTurn.Create(AgentTurnRole.ToolResult, textContent: null, toolCallOutcomes: outcomes);
            context = context.WithAppendedTurn(toolResultTurn);

            // Loop back to step 3a — this component's own internal tool-call loop only.
        }
    }

    /// <summary>
    /// Seeds a brand-new (turn-less) context with a single pinned User turn carrying the node's
    /// task input, so it is never dropped by a later compaction pass. System instructions are
    /// intentionally not seeded here — see this method's caller's remarks.
    /// </summary>
    /// <param name="context">The context returned by IContextStore.GetOrCreateAsync.</param>
    /// <param name="request">The current call's request, supplying the seed content.</param>
    /// <returns><paramref name="context"/> unchanged if it already has turns; otherwise a seeded copy.</returns>
    private static AgentContext EnsureSeeded(AgentContext context, HarnessRequest request)
    {
        if (context.Turns.Count > 0)
        {
            return context;
        }

        var taskTurn = AgentTurn.Create(AgentTurnRole.User, request.TaskInput, isPinned: true);
        return context.WithAppendedTurn(taskTurn);
    }
}
