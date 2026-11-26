// File: RunStepDetails.cs
// The read model behind GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N: one run step's own input,
// output, attempts and LLM usage, fetched when a person opens the step in the run visualizer's
// drawer. It is deliberately a separate model from RunTimeline, which is polled every few seconds
// and so carries no payloads. The payload, attempt and usage facts come from data that is already
// recorded: the Durable Task history (per-attempt input and result) and observability.CostLedger
// (per-call model, tokens and cost, linked by node key). Nothing is inferred.
//
// Two layers live here. The Parsed* records are what RunHistoryParser extracts from history, before
// anything is redacted or cut. The Step* records are what the service returns after redaction and
// the size cap, which is all the controller ever sees.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>One attempt of a step, as read from history (nothing redacted yet).</summary>
/// <param name="Attempt">1-based attempt number (a context recorded before attempts existed counts as attempt 1, then 2, ... in order).</param>
/// <param name="MaxAttempts">How many attempts the node's policy allows; null when the history did not record it.</param>
/// <param name="StartedAt">When the attempt's activity was scheduled, UTC.</param>
/// <param name="CompletedAt">When it finished, UTC; null while running or waiting.</param>
/// <param name="State">How the attempt is going or ended.</param>
/// <param name="ErrorCategory">Why it failed, when it failed.</param>
/// <param name="ErrorMessage">The raw failure message, when it failed.</param>
public sealed record ParsedStepAttempt(
    int Attempt,
    int? MaxAttempts,
    DateTime StartedAt,
    DateTime? CompletedAt,
    RunNodeState State,
    string? ErrorCategory,
    string? ErrorMessage);

/// <summary>What the history holds for one step visit (nothing redacted yet).</summary>
/// <param name="NodeType">The node type from its context.</param>
/// <param name="InputJson">The step's input as the node received it: <c>{"properties":{...},"previousOutput":...}</c>; null when it received neither.</param>
/// <param name="OutputJson">The output payload of the step's last completed attempt; null when it produced none.</param>
/// <param name="Attempts">One entry per attempt, in order. Never empty.</param>
public sealed record ParsedStepHistory(string NodeType, string? InputJson, string? OutputJson, IReadOnlyList<ParsedStepAttempt> Attempts);

/// <summary>One recorded LLM call.</summary>
/// <param name="Provider">The provider that served it.</param>
/// <param name="Model">The model used.</param>
/// <param name="PromptTokens">Prompt tokens.</param>
/// <param name="CompletionTokens">Completion tokens.</param>
/// <param name="CostUsd">Estimated cost in US dollars.</param>
/// <param name="RecordedAt">When the ledger row was written, UTC.</param>
/// <param name="CacheReadTokens">Prompt tokens served from the provider cache (a subset of <paramref name="PromptTokens"/>).</param>
/// <param name="CacheWriteTokens">Prompt tokens written to the provider cache (a subset of <paramref name="PromptTokens"/>).</param>
public sealed record StepUsageCall(string Provider, string Model, int PromptTokens, int CompletionTokens, decimal CostUsd, DateTime RecordedAt, int CacheReadTokens = 0, int CacheWriteTokens = 0);

/// <summary>What the cost ledger holds for one run step, as the reader returns it.</summary>
/// <param name="Calls">The calls recorded for the step inside its time window, oldest first, capped by the reader.</param>
/// <param name="CallCount">How many calls matched (can exceed <paramref name="Calls"/> when the reader capped the list).</param>
/// <param name="TotalPromptTokens">Prompt tokens over all matching calls.</param>
/// <param name="TotalCompletionTokens">Completion tokens over all matching calls.</param>
/// <param name="TotalCostUsd">Cost over all matching calls.</param>
/// <param name="RunHasUnattributedRows">True when the run has ledger rows with no node key (written before migration 0035), so usage for its steps cannot be attributed.</param>
public sealed record StepUsageLedger(
    IReadOnlyList<StepUsageCall> Calls,
    int CallCount,
    long TotalPromptTokens,
    long TotalCompletionTokens,
    decimal TotalCostUsd,
    bool RunHasUnattributedRows);

/// <summary>One attempt in the response (error message redacted).</summary>
/// <param name="Attempt">1-based attempt number.</param>
/// <param name="MaxAttempts">Attempts the policy allows; null when unknown.</param>
/// <param name="StartedAt">Start, UTC.</param>
/// <param name="CompletedAt">End, UTC; null while running or waiting.</param>
/// <param name="Outcome">Running, Succeeded, Failed, Waiting or WaitingOnApproval.</param>
/// <param name="ErrorCategory">Failure category, when failed.</param>
/// <param name="ErrorMessage">Redacted failure message, when failed.</param>
public sealed record StepAttempt(int Attempt, int? MaxAttempts, DateTime StartedAt, DateTime? CompletedAt, string Outcome, string? ErrorCategory, string? ErrorMessage);

/// <summary>The LLM calls of a step and their totals.</summary>
/// <param name="Calls">The calls (capped; see <paramref name="CallCount"/>).</param>
/// <param name="CallCount">How many calls the step made.</param>
/// <param name="TotalPromptTokens">Prompt tokens over all calls.</param>
/// <param name="TotalCompletionTokens">Completion tokens over all calls.</param>
/// <param name="TotalCostUsd">Cost over all calls.</param>
public sealed record StepUsage(IReadOnlyList<StepUsageCall> Calls, int CallCount, long TotalPromptTokens, long TotalCompletionTokens, decimal TotalCostUsd);

/// <summary>A run step's details, redacted and size-capped, ready to serve.</summary>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="Visit">Which visit of the node (1 = first).</param>
/// <param name="NodeType">The node type.</param>
/// <param name="State">The step's state, as the timeline reports it.</param>
/// <param name="StartedAt">When the step first started, UTC.</param>
/// <param name="CompletedAt">When its last attempt finished, UTC; null while running or waiting.</param>
/// <param name="Input">Redacted input JSON text, cut at the display limit; null when there is none or it was withheld.</param>
/// <param name="InputTruncated">True when <paramref name="Input"/> was cut.</param>
/// <param name="InputWithheld">True when redaction could not be completed so the input was withheld (fail closed).</param>
/// <param name="Output">Redacted output JSON text, cut at the display limit; null when there is none or it was withheld.</param>
/// <param name="OutputTruncated">True when <paramref name="Output"/> was cut.</param>
/// <param name="OutputWithheld">True when redaction could not be completed so the output was withheld.</param>
/// <param name="Attempts">One entry per attempt.</param>
/// <param name="UsageRecorded">False only when usage cannot be known (the run has ledger rows written before node keys existed); true otherwise, so a null <paramref name="Usage"/> with this true means the step made no recorded LLM calls.</param>
/// <param name="Usage">The step's LLM calls and totals; null when none were recorded or usage was not recorded.</param>
/// <param name="WithheldProperties">Names of input properties whose whole value is a secret asset value (build-asset-secrets). Their value in <paramref name="Input"/> is the fixed marker "[secret withheld]"; the Console shows them as hidden. Empty when none.</param>
public sealed record RunStepDetails(
    string RunId,
    string NodeId,
    int Visit,
    string NodeType,
    string State,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string? Input,
    bool InputTruncated,
    bool InputWithheld,
    string? Output,
    bool OutputTruncated,
    bool OutputWithheld,
    IReadOnlyList<StepAttempt> Attempts,
    bool UsageRecorded,
    StepUsage? Usage,
    IReadOnlyList<string> WithheldProperties);
