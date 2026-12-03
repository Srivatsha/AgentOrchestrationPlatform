// File: HarnessAgentOptions.cs
// The optional "run as a pinned agent" settings on a HarnessRequest. A request without these
// (harness.turn) behaves exactly as it always has. With them, the Harness uses the supplied tool
// binding as the only tool path, the agent's own iteration ceiling, a strict context limit, and a
// model alias carried through to the LLM Gateway's routing.

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Application.Dtos;

/// <summary>Settings that make a <see cref="HarnessRequest"/> an agent run with a fixed tool set and limits.</summary>
/// <param name="ToolBinding">The per-request allow-list and dispatcher. Every tool call is checked against it before dispatch.</param>
/// <param name="ModelAlias">The agent's logical model alias, or null for the tenant default route. Never a provider key or a real model id.</param>
/// <param name="MaxIterations">The agent version's iteration ceiling (LLM calls); replaces the Harness default for this request.</param>
/// <param name="MaxToolCallsPerResponse">Most tool calls the model may make in one response (every call counts: dispatched, malformed, unknown or refused). agent.invoke passes the pinned version's cap lowered to the tenant maximum; the constant default is only a fallback for other callers; extra calls in that response are refused with a structured <c>tool_limit_exceeded</c> result and never reach the binding.</param>
/// <param name="MaxToolCallsPerRun">Most tool calls the model may make across the whole node execution (every call counts: dispatched, malformed, unknown or refused) (agent.invoke passes the pinned version's per-node cap lowered to the tenant maximum; the constant default is only a fallback); calls beyond it are refused the same way.</param>
/// <param name="ToolResultWindow">How many of the newest tool results stay in full in each prompt; older long ones are replaced by a one-line summary (build-agent-execution-performance). 0 keeps all. agent.invoke passes the version value, else the tenant default, else 3.</param>
/// <param name="ResultSubmission">Agent contracts (ADR 0002): when set, the turn ends ONLY when the model calls the named submit tool with a result that validates; null (every existing caller) keeps the free-text ending.</param>
/// <param name="Allowance">build-agents-as-tools: the model turns and tool calls a whole agent tree shares. When set, every model call and every tool call of this request ALSO spends one unit from it, and a request that finds none left stops (a turn: MaxIterationsExceeded; a tool call: refused as over the run cap). Null (every existing caller) changes nothing.</param>
/// <param name="Usage">build-agents-as-tools: when set, every model call of this request adds its tokens and cost to this tally, so the caller can record what this one run spent. Null changes nothing.</param>
public sealed record HarnessAgentOptions(
    IToolBinding ToolBinding,
    string? ModelAlias,
    int MaxIterations,
    int MaxToolCallsPerResponse = HarnessAgentOptions.DefaultMaxToolCallsPerResponse,
    int MaxToolCallsPerRun = HarnessAgentOptions.DefaultMaxToolCallsPerRun,
    HarnessResultSubmission? ResultSubmission = null,
    int ToolResultWindow = HarnessAgentOptions.DefaultToolResultWindow,
    StepAllowance? Allowance = null,
    HarnessUsageTally? Usage = null)
{
    /// <summary>Platform default for the tool-result window (matches the catalog default).</summary>
    public const int DefaultToolResultWindow = 3;

    /// <summary>Fallback per-response cap for a caller that supplies none; agent.invoke never relies on it (its cap is data on the agent version).</summary>
    public const int DefaultMaxToolCallsPerResponse = 8;

    /// <summary>Fallback per-run (per node execution) cap for a caller that supplies none; agent.invoke never relies on it.</summary>
    public const int DefaultMaxToolCallsPerRun = 32;
}

/// <summary>
/// The structured-result contract of an agent run (ADR 0002): the Harness offers no tool of this name itself (the caller adds its schema to the request's tool
/// schemas) but treats a call to it as the end of the turn when it validates. The Harness stays generic: validation is a delegate the caller supplies.
/// </summary>
/// <param name="ToolName">The built-in submit tool's name, for example submit_result.</param>
/// <param name="ValidateAsync">Validates the arguments the model sent (JSON text) and returns the problems as short lines; an empty list accepts the result. Must not log or echo values.</param>
/// <param name="MaxRepairAttempts">How many times the model may be told its submission was missing or invalid and try again; one by owner decision. The next failure ends the run as <see cref="HarnessOutcome.ResultInvalid"/>.</param>
public sealed record HarnessResultSubmission(
    string ToolName,
    Func<string, CancellationToken, Task<IReadOnlyList<string>>> ValidateAsync,
    int MaxRepairAttempts = 1);
