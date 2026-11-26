// File: RunStepContracts.cs
// Wire-level response shapes for GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N (RunsController.GetStepDetails),
// kept apart from RunContracts.cs because the timeline contract there is polled and must stay small. Mapped
// from Application/Models/RunStepDetails at the controller boundary; names serialize camelCase.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One attempt of a step in <see cref="RunStepDetailsHttpResponse"/>.</summary>
/// <param name="Attempt">1-based attempt number.</param>
/// <param name="MaxAttempts">Attempts the node's policy allows; null when the run's history did not record it.</param>
/// <param name="StartedAt">When the attempt started, UTC.</param>
/// <param name="CompletedAt">When it ended, UTC; null while running or waiting.</param>
/// <param name="Outcome">Running, Succeeded, Failed, Waiting or WaitingOnApproval.</param>
/// <param name="ErrorCategory">Failure category (Transient, ToolFailure, CredentialFailure, Validation, Unknown), when it failed.</param>
/// <param name="ErrorMessage">Redacted failure message, when it failed.</param>
public sealed record RunStepAttemptHttpResponse(
    int Attempt,
    int? MaxAttempts,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string Outcome,
    string? ErrorCategory,
    string? ErrorMessage);

/// <summary>One recorded LLM call of a step.</summary>
/// <param name="Provider">The provider that served the call.</param>
/// <param name="Model">The model used.</param>
/// <param name="PromptTokens">Prompt tokens.</param>
/// <param name="CompletionTokens">Completion tokens.</param>
/// <param name="CostUsd">Estimated cost in US dollars.</param>
/// <param name="RecordedAt">When the call was recorded, UTC.</param>
/// <param name="CacheReadTokens">Prompt tokens served from the provider cache (included in <paramref name="PromptTokens"/>).</param>
/// <param name="CacheWriteTokens">Prompt tokens written to the provider cache (included in <paramref name="PromptTokens"/>).</param>
public sealed record RunStepUsageCallHttpResponse(string Provider, string Model, int PromptTokens, int CompletionTokens, decimal CostUsd, DateTime RecordedAt, int CacheReadTokens = 0, int CacheWriteTokens = 0);

/// <summary>The LLM calls a step made, with totals.</summary>
/// <param name="Calls">The calls, oldest first (at most 100).</param>
/// <param name="CallCount">How many calls the step made; can exceed the number listed.</param>
/// <param name="TotalPromptTokens">Prompt tokens over all calls.</param>
/// <param name="TotalCompletionTokens">Completion tokens over all calls.</param>
/// <param name="TotalCostUsd">Cost in US dollars over all calls.</param>
public sealed record RunStepUsageHttpResponse(
    IReadOnlyList<RunStepUsageCallHttpResponse> Calls,
    int CallCount,
    long TotalPromptTokens,
    long TotalCompletionTokens,
    decimal TotalCostUsd);

/// <summary>Response body for <c>GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N</c>: one step's own input, output, attempts and LLM usage.</summary>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="Visit">Which visit of the node (1 = first).</param>
/// <param name="NodeType">The node type.</param>
/// <param name="State">Running, Succeeded, Failed, Waiting or WaitingOnApproval.</param>
/// <param name="StartedAt">When the step first started, UTC.</param>
/// <param name="CompletedAt">When its last attempt ended, UTC; null while running or waiting.</param>
/// <param name="Input">Redacted JSON text <c>{"properties":{...},"previousOutput":...}</c>, cut at 8,000 characters; null when the node received nothing, or it was withheld.</param>
/// <param name="InputTruncated">True when the input was cut (it is then no longer valid JSON).</param>
/// <param name="InputWithheld">True when redaction failed and the input was withheld.</param>
/// <param name="Output">Redacted JSON text of the step's output payload, cut at 8,000 characters; null when it produced none, or it was withheld.</param>
/// <param name="OutputTruncated">True when the output was cut.</param>
/// <param name="OutputWithheld">True when redaction failed and the output was withheld.</param>
/// <param name="Attempts">One entry per attempt, in order; never empty.</param>
/// <param name="UsageRecorded">False only when usage cannot be known (the run has cost ledger rows from before nodes were recorded). When true and Usage is null, the step made no LLM calls.</param>
/// <param name="Usage">The step's LLM calls and totals; null when there were none or usage was not recorded.</param>
/// <param name="WithheldProperties">Names of the input's top-level properties whose whole value was a secret asset value. In <c>input</c> each of them reads "[secret withheld]"; the Console shows them as hidden. Always present, empty when none (build-asset-secrets).</param>
public sealed record RunStepDetailsHttpResponse(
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
    IReadOnlyList<RunStepAttemptHttpResponse> Attempts,
    bool UsageRecorded,
    RunStepUsageHttpResponse? Usage,
    IReadOnlyList<string> WithheldProperties);
