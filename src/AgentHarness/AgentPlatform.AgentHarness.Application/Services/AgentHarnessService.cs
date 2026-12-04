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
    /// 0. Agent runs (request.Agent set; agent.invoke only): send the prompt as typed role messages (system instructions, user
    ///    task, assistant tool calls, tool results as Tool messages), and refuse a tool call the provider adapter flagged malformed
    ///    as a recorded outcome before any dispatch. Start from a fresh context, use the request's
    ///    tool binding as the allow-list and the only dispatch path (a tool name outside it is refused
    ///    before dispatch and fed back as a structured result), the agent's own iteration ceiling, a strict
    ///    prompt-size limit (ContextLimitExceeded), and treat a failed LLM call as LlmCallFailed. Every
    ///    requested call is recorded on the result. A request without Agent follows the steps below unchanged.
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
    ///    c. Assemble the prompt via IPromptAssembler (stable content first, volatile last). In agent mode the context is first passed
    ///       through ToolResultWindow.Apply, which replaces tool results older than the newest N with a one-line summary in the prompt only.
    ///    d. Call ILlmClient.CompleteAsync. If the Gateway reports the run's budget now exceeded,
    ///       stop and return LlmBudgetExceeded — the graceful-halt signal the Gateway itself
    ///       produces per §9.
    ///    e. Parse the response via IToolCallParser. A final answer appends one Assistant turn
    ///       and returns FinalAnswer. Tool calls append one Assistant turn (carrying the
    ///       requested calls) plus one ToolResult turn (carrying every outcome), then the loop
    ///       continues at 3a.
    ///    f. Agent runs only: a tool result whose ErrorKind is PlatformFault (no browser could be started) or LinkRefused (the project has no usable link to the tool's connection; build-project-connections)
    ///       is recorded in the tool-call records, then the loop stops at once and returns
    ///       ToolPlatformFault: no further call of the response runs, the model is not called again and the error is never appended to the transcript.
    /// 4. Persist the final context via IContextStore before returning, whichever outcome was reached
    ///    (skipped entirely in agent mode, which never reads the store back).
    /// Structured result (agent mode with HarnessAgentOptions.ResultSubmission, agent contracts, ADR 0002): the turn ends ONLY when the model calls
    /// the submit tool with a result the supplied validator accepts, which returns ResultSubmitted. A final text answer (no submit call) or an invalid
    /// submission is answered once (the one repair attempt): the model is told what was wrong, as a tool result or a user turn, and goes round again; the next
    /// failure returns ResultInvalid. The submit call counts against both tool-call caps and the iteration ceiling like any call, is checked after the cap and
    /// malformed tests, and is never dispatched to the binding. Without a submission contract none of this applies and the loop is unchanged.
    /// Shared allowance (build-agents-as-tools): when HarnessAgentOptions.Allowance is set, each model call also spends one turn and each tool call one call from it (a turn with none left ends the run as
    /// MaxIterationsExceeded; a call with none left is refused as over the run cap); HarnessAgentOptions.Usage collects the tokens and cost of this request's model calls. Both are null for every other caller.
    /// Tool-call caps (agent mode): at most HarnessAgentOptions.MaxToolCallsPerResponse (default 8) and
    /// MaxToolCallsPerRun (default 32) calls are CONSUMED: every call the model makes uses one call from both caps, whether it is dispatched,
    /// malformed, not on the allow-list or refused by the binding (amended 2026-11-13, build-library-console), so refused calls cannot dodge
    /// the caps; call number cap+1 and every later one is refused as tool_limit_exceeded, tested before the malformed and allow-list checks.
    /// A response carrying tool calls when the request offered no tool schemas (and no Agent) is treated as a
    /// final answer with its assistant text; the calls are never dispatched.
    /// </remarks>
    public async Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct)
    {
        // An agent run always starts from a fresh context: its transcript must not depend on what an earlier
        // execution of the same node (a loop-back visit or an activity retry in this process) left in the store.
        var context = request.Agent is null
            ? await _contextStore.GetOrCreateAsync(request.RunId, request.NodeId, request.TenantId, ct).ConfigureAwait(false)
            : new AgentContext(request.RunId, request.NodeId, request.TenantId);
        context = EnsureSeeded(context, request);

        var iterations = 0;
        var agent = request.Agent;
        var ceiling = agent?.MaxIterations ?? _options.MaxToolCallIterations;
        var toolRecords = agent is null ? null : new List<HarnessToolCallRecord>();
        // Every tool call id seen on this node so far (earlier turns, including ones a later compaction may drop).
        var usedToolCallIds = new HashSet<string>(
            context.Turns.SelectMany(t => t.ToolCalls).Select(c => c.ToolCallId), StringComparer.Ordinal);
        // Every raw model-supplied id seen on this node (seeded from the context like the set above), so a repeated unsafe id is caught.
        var seenModelIds = new HashSet<string>(usedToolCallIds, StringComparer.Ordinal);
        // Calls CONSUMED against the per-node cap: every call the model makes counts one, whether it is dispatched, malformed,
        // not on the allow-list, refused by the binding or over a cap (owner decision 2026-11-13, build-library-console).
        var consumedThisRun = 0;
        // Tools are only ever dispatched when the request offered some (an agent run, or harness.turn with
        // schemas). A provider response carrying tool calls for a request that offered none is never acted on.
        var toolsOffered = agent is not null || request.ToolSchemas.Count > 0;
        // Agent contracts: how many repair attempts the model has used (a missing or invalid submission each consume one).
        var submission = agent?.ResultSubmission;
        var repairsUsed = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (iterations >= ceiling)
            {
                _logger.LogWarning(
                    "Agent harness hit the max tool-call iteration ceiling ({Ceiling}) for run {RunId} node {NodeId}.",
                    ceiling, request.RunId, request.NodeId);
                await SaveUnlessAgentAsync(context, agent is not null, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.MaxIterationsExceeded, null, context, iterations, toolRecords);
            }

            if (!request.Budget.Fits(context.EstimatedTokenCount))
            {
                _logger.LogInformation(
                    "Context for run {RunId} node {NodeId} is over budget ({Tokens} tokens); compacting before the next call.",
                    request.RunId, request.NodeId, context.EstimatedTokenCount);
                context = await _contextCompactor.CompactAsync(context, request.Budget).ConfigureAwait(false);
            }

            // Agent runs only: older long tool results are summarised in the prompt (a pure, deterministic view; the real context and the
            // recorded tool calls keep the full results). harness.turn (no Agent) is unchanged.
            var promptContext = agent is null ? context : ToolResultWindow.Apply(context, agent.ToolResultWindow);
            var assembled = _promptAssembler.Assemble(promptContext, request.SystemInstructions, request.ToolSchemas);

            // Agent runs only: the prompt (instructions + tool schemas + context) must fit the agent's own
            // context limit even after compaction; harness.turn keeps its older, context-only check.
            if (agent is not null && assembled.FlattenedText.Length / 4 > request.Budget.MaxPromptTokens)
            {
                _logger.LogWarning(
                    "Agent prompt for run {RunId} node {NodeId} is about {Tokens} tokens, over the agent's limit of {Limit}.",
                    request.RunId, request.NodeId, assembled.FlattenedText.Length / 4, request.Budget.MaxPromptTokens);
                await SaveUnlessAgentAsync(context, agent is not null, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.ContextLimitExceeded, null, context, iterations, toolRecords);
            }

            var llmRequest = new LlmRequest(
                request.RunId,
                request.NodeId,
                request.TenantId,
                assembled.FlattenedText,
                request.ToolSchemas,
                new Dictionary<string, string> { ["complexity"] = "deep-reasoning" },
                agent?.ModelAlias,
                // Agent runs send typed role messages (spec section 8, amended 2026-11-12); harness.turn keeps its one flattened user message.
                agent is null ? null : assembled.Messages);

            // build-agents-as-tools: a request that shares a step allowance spends one turn from it before every model call; with none left the run stops as an exhausted loop.
            if (agent?.Allowance is { } turnAllowance && !turnAllowance.TryConsumeTurn())
            {
                _logger.LogWarning("Agent run {RunId} node {NodeId} stopped: the step's shared model-turn allowance is used up.", request.RunId, request.NodeId);
                await SaveUnlessAgentAsync(context, agent is not null, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.MaxIterationsExceeded, null, context, iterations, toolRecords);
            }

            var response = await _llmClient.CompleteAsync(llmRequest, ct).ConfigureAwait(false);
            iterations++;
            agent?.Usage?.Add(response.Usage);

            if (agent is not null && response.ErrorMessage is not null)
            {
                // Agent runs must not mistake a failed call for an empty final answer.
                await SaveUnlessAgentAsync(context, agent is not null, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.LlmCallFailed, null, context, iterations, toolRecords, response.ErrorMessage);
            }

            if (response.BudgetExceeded)
            {
                await SaveUnlessAgentAsync(context, agent is not null, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.LlmBudgetExceeded, null, context, iterations, toolRecords);
            }

            var parsed = _toolCallParser.Parse(response);

            if (submission is not null && parsed.IsFinalAnswer)
            {
                // The turn may only end on the submit tool. A text-only answer uses the one repair attempt: the model is reminded and goes round again.
                if (repairsUsed >= submission.MaxRepairAttempts)
                {
                    _logger.LogWarning("Agent run {RunId} node {NodeId} ended without a valid result submission after its repair attempt.", request.RunId, request.NodeId);
                    return new HarnessResult(HarnessOutcome.ResultInvalid, null, context, iterations, toolRecords, null, null,
                        new[] { $"The agent ended its turn with text instead of calling {submission.ToolName}." });
                }

                repairsUsed++;
                context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.Assistant, parsed.FinalAnswerText, knownTokenCount: response.Usage.CompletionTokens));
                context = context.WithAppendedTurn(AgentTurn.Create(
                    AgentTurnRole.User,
                    $"You must finish by calling the {submission.ToolName} tool with your result. Do not answer in plain text. Call {submission.ToolName} now."));
                continue;
            }

            if (parsed.IsFinalAnswer || !toolsOffered)
            {
                // When no tools were offered, any tool calls in the response are ignored (never dispatched) and the
                // response's assistant text is the final answer.
                var finalText = parsed.IsFinalAnswer ? parsed.FinalAnswerText : (response.AssistantText ?? string.Empty);
                var finalTurn = AgentTurn.Create(
                    AgentTurnRole.Assistant,
                    finalText,
                    knownTokenCount: response.Usage.CompletionTokens);
                context = context.WithAppendedTurn(finalTurn);
                await SaveUnlessAgentAsync(context, agent is not null, ct).ConfigureAwait(false);
                return new HarnessResult(HarnessOutcome.FinalAnswer, finalText, context, iterations, toolRecords);
            }

            var uniqueCalls = EnsureUniqueToolCallIds(parsed.ToolCalls, usedToolCallIds, seenModelIds, iterations);
            var assistantTurn = AgentTurn.Create(
                AgentTurnRole.Assistant,
                response.AssistantText,
                toolCalls: uniqueCalls,
                knownTokenCount: response.Usage.CompletionTokens);
            context = context.WithAppendedTurn(assistantTurn);

            var outcomes = new List<ToolCallOutcome>(uniqueCalls.Count);
            var consumedThisResponse = 0;
            foreach (var toolCall in uniqueCalls)
            {
                ct.ThrowIfCancellationRequested();

                // Agent runs: this call counts toward both caps whatever becomes of it. The cap test uses the counts BEFORE this call,
                // so the first N calls of a response (or node) run and call N+1 is the first one refused as over the cap.
                var overResponseCap = agent is not null && consumedThisResponse >= agent.MaxToolCallsPerResponse;
                var overCap = overResponseCap || (agent is not null && consumedThisRun >= agent.MaxToolCallsPerRun);
                if (agent?.Allowance is { } callAllowance && !overCap && !callAllowance.TryConsumeToolCall())
                {
                    // build-agents-as-tools: the whole tree's shared tool-call allowance is used up; refused like a run cap.
                    overCap = true;
                }

                if (agent is not null)
                {
                    consumedThisResponse++;
                    consumedThisRun++;
                }

                var invocationRequest = new ToolInvocationRequest(request.RunId, toolCall.ToolCallId, toolCall.ToolName, toolCall.ArgumentsJson);
                ToolInvocationResult invocationResult;
                var refused = false;

                if (agent is null)
                {
                    invocationResult = await _toolInvoker.InvokeAsync(invocationRequest, ct).ConfigureAwait(false);
                }
                else if (overCap)
                {
                    // Over a cap: refused before dispatch, so the binding is never reached. Checked before the malformed and
                    // allow-list tests, because every call counts and a refused call must not escape the cap.
                    refused = true;
                    _logger.LogWarning(
                        "Refused a tool call over the {Scope} cap for run {RunId} node {NodeId}.",
                        overResponseCap ? "response" : "run", request.RunId, request.NodeId);
                    invocationResult = new ToolInvocationResult(
                        toolCall.ToolCallId,
                        false,
                        ToolRefusals.LimitExceededJson(
                            toolCall.ToolName,
                            overResponseCap ? "response" : "run",
                            overResponseCap ? agent!.MaxToolCallsPerResponse : agent!.MaxToolCallsPerRun),
                        ToolInvocationErrorKind.Refused);
                }
                else if (toolCall.MalformedReason is not null)
                {
                    // The provider adapter flagged this call malformed (no id or name, or arguments that are not a JSON
                    // object). It is recorded as a refused outcome and never reaches the binding; it still used one call from each cap.
                    refused = true;
                    _logger.LogWarning(
                        "Refused a malformed tool call ({Reason}) for run {RunId} node {NodeId}.",
                        toolCall.MalformedReason, request.RunId, request.NodeId);
                    invocationResult = new ToolInvocationResult(
                        toolCall.ToolCallId,
                        false,
                        ToolRefusals.MalformedJson(toolCall.ToolName, toolCall.MalformedReason),
                        ToolInvocationErrorKind.Refused);
                }
                else if (submission is not null && string.Equals(toolCall.ToolName, submission.ToolName, StringComparison.Ordinal))
                {
                    // The submit tool: validated here, never dispatched. A valid submission ends the turn; an invalid one is answered with the
                    // problems (the one repair attempt) and the next invalid one ends the run.
                    var problems = await submission.ValidateAsync(toolCall.ArgumentsJson, ct).ConfigureAwait(false);
                    if (problems.Count == 0)
                    {
                        toolRecords?.Add(new HarnessToolCallRecord(iterations, toolCall.ToolCallId, toolCall.ToolName, toolCall.ArgumentsJson, true, false, "{\"accepted\":true}"));
                        return new HarnessResult(HarnessOutcome.ResultSubmitted, null, context, iterations, toolRecords, null, toolCall.ArgumentsJson);
                    }

                    var rejected = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        error = "invalid_result",
                        message = $"The result was not accepted. Fix every problem listed in errors and call {submission.ToolName} again.",
                        errors = problems
                    });
                    toolRecords?.Add(new HarnessToolCallRecord(iterations, toolCall.ToolCallId, toolCall.ToolName, toolCall.ArgumentsJson, false, false, rejected));
                    if (repairsUsed >= submission.MaxRepairAttempts)
                    {
                        _logger.LogWarning(
                            "Agent run {RunId} node {NodeId}: the submitted result was still invalid after its repair attempt ({ProblemCount} problem(s)).",
                            request.RunId, request.NodeId, problems.Count);
                        return new HarnessResult(HarnessOutcome.ResultInvalid, null, context, iterations, toolRecords, null, null, problems);
                    }

                    repairsUsed++;
                    outcomes.Add(new ToolCallOutcome(toolCall.ToolCallId, false, rejected));
                    continue;
                }
                else if (!agent.ToolBinding.AllowedToolNames.Contains(toolCall.ToolName, StringComparer.Ordinal))
                {
                    // Refused before dispatch: the name is not on the pinned allow-list, so no connector or
                    // session is ever touched. The refusal goes back to the model as data.
                    refused = true;
                    _logger.LogWarning(
                        "Refused a tool call outside the allow-list for run {RunId} node {NodeId} (tool name length {Length}).",
                        request.RunId, request.NodeId, toolCall.ToolName.Length);
                    invocationResult = new ToolInvocationResult(
                        toolCall.ToolCallId,
                        false,
                        ToolRefusals.NotAllowedJson(toolCall.ToolName, agent.ToolBinding.AllowedToolNames),
                        ToolInvocationErrorKind.Refused);
                }
                else
                {
                    invocationResult = await agent.ToolBinding.InvokeAsync(invocationRequest, ct).ConfigureAwait(false);
                    refused = invocationResult.ErrorKind is ToolInvocationErrorKind.Refused or ToolInvocationErrorKind.LinkRefused; // a link refusal sent nothing
                }

                toolRecords?.Add(new HarnessToolCallRecord(
                    iterations, toolCall.ToolCallId, toolCall.ToolName, toolCall.ArgumentsJson,
                    invocationResult.Succeeded, refused, invocationResult.ResultJson, invocationResult.ErrorCode));
                if (agent is not null && invocationResult.ErrorKind is ToolInvocationErrorKind.PlatformFault or ToolInvocationErrorKind.LinkRefused)
                {
                    // A platform fault (no browser could be started): stop here. The model is not called again, the remaining calls of this response are not run, and the error is
                    // not appended to the transcript, so the model cannot work around it. The caller turns this into a node failure.
                    _logger.LogWarning("Agent run {RunId} node {NodeId}: tool {ToolName} reported a platform fault; the agent loop was stopped.", request.RunId, request.NodeId, toolCall.ToolName);
                    return new HarnessResult(HarnessOutcome.ToolPlatformFault, null, context, iterations, toolRecords, invocationResult.ResultJson);
                }

                outcomes.Add(new ToolCallOutcome(invocationResult.ToolCallId, invocationResult.Succeeded, invocationResult.ResultJson));
            }

            var toolResultTurn = AgentTurn.Create(AgentTurnRole.ToolResult, textContent: null, toolCallOutcomes: outcomes);
            context = context.WithAppendedTurn(toolResultTurn);

            // Loop back to step 3a — this component's own internal tool-call loop only.
        }
    }

    /// <summary>
    /// Persists the context via IContextStore, except in agent mode where nothing is saved.
    /// </summary>
    /// <param name="context">The context to persist.</param>
    /// <param name="agentMode">True for an agent run (request.Agent set).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// Steps:
    /// 1. Agent runs always start from a fresh context and never read the store back, so saving would only
    ///    leave raw tool output in the long-lived store; skip it.
    /// 2. Otherwise (harness.turn) save exactly as before.
    /// </remarks>
    private async Task SaveUnlessAgentAsync(AgentContext context, bool agentMode, CancellationToken ct)
    {
        if (agentMode)
        {
            return;
        }

        await _contextStore.SaveAsync(context, ct).ConfigureAwait(false);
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

    /// <summary>
    /// Makes every tool call id in a response unique on this node and provider-safe: a model-supplied id repeated within the
    /// response, or reusing an id from an earlier turn, is replaced by a platform-assigned id and flagged <c>duplicate_id</c> so
    /// it is refused; an id that is not provider-safe is silently renamed and the call is otherwise handled normally.
    /// </summary>
    /// <param name="calls">The calls the parser produced for this response.</param>
    /// <param name="usedIds">Every id already used on this node; updated with the ids of this response.</param>
    /// <param name="seenModelIds">Every raw model-supplied id already seen on this node (safe or not); updated with this response's.</param>
    /// <param name="iteration">The 1-based loop iteration, used to build deterministic platform ids.</param>
    /// <returns>The calls in the same order, with colliding or unsafe ids replaced.</returns>
    /// <remarks>
    /// Design: providers reject two tool results carrying the same id, and Anthropic additionally requires ids to match
    /// <c>^[a-zA-Z0-9_-]+$</c>, so neither a collision nor an unsafe id can simply be passed on (a history built on one provider
    /// may be replayed to another through a fallback chain). A safe id is <c>[A-Za-z0-9_-]{1,40}</c>. Platform ids never embed
    /// model text: <c>dup_{iteration}_{n}</c> for a duplicate and <c>tc_{iteration}_{n}</c> for an unsafe id, bumped until
    /// unused, and deterministic (no randomness) because node results may be replayed. Choice for H1: an unsafe id is a silent
    /// safe rename that still dispatches, since the id is only a correlation key; it is not a malformed refusal. Ids are
    /// compared ordinally. A raw model id seen earlier on the node is a duplicate even when it is unsafe (its first use was renamed).
    /// A new, safe model id that matches a platform id handed out earlier on the node is also refused as <c>duplicate_id</c>
    /// (fails closed; the model sees an error result and can retry).
    /// Steps:
    /// 1. For each call, note whether its raw id was already seen on the node, and record it as seen.
    /// 2. If the id is safe, not a raw repeat and unused, keep it and mark it used.
    /// 3. Otherwise pick the first free platform id (dup_ for a duplicate or raw repeat, tc_ for a first-time unsafe id) and mark it used.
    /// 4. A duplicate keeps an earlier malformed reason or gets duplicate_id; a first-time unsafe id keeps its reason unchanged.
    /// </remarks>
    private static IReadOnlyList<ParsedToolCall> EnsureUniqueToolCallIds(
        IReadOnlyList<ParsedToolCall> calls, HashSet<string> usedIds, HashSet<string> seenModelIds, int iteration)
    {
        var result = new List<ParsedToolCall>(calls.Count);
        foreach (var call in calls)
        {
            var safe = IsProviderSafeToolCallId(call.ToolCallId);
            var rawRepeat = !string.IsNullOrEmpty(call.ToolCallId) && !seenModelIds.Add(call.ToolCallId);
            if (safe && !rawRepeat && usedIds.Add(call.ToolCallId))
            {
                result.Add(call);
                continue;
            }

            var duplicate = safe || rawRepeat;
            var prefix = duplicate ? "dup" : "tc";
            var n = 1;
            string fresh;
            do
            {
                fresh = $"{prefix}_{iteration}_{n++}";
            }
            while (!usedIds.Add(fresh));
            result.Add(call with { ToolCallId = fresh, MalformedReason = call.MalformedReason ?? (duplicate ? "duplicate_id" : null) });
        }

        return result;
    }

    /// <summary>
    /// True when the id is 1 to 40 characters of ASCII letters, digits, underscore or hyphen.
    /// </summary>
    /// <param name="id">The model-supplied tool call id.</param>
    /// <returns>Whether every provider accepts the id as is.</returns>
    private static bool IsProviderSafeToolCallId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 40)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
