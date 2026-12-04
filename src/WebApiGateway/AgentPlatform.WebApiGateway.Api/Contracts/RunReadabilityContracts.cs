// File: RunReadabilityContracts.cs
// Wire-level response shapes for the run readability routes (build-run-readability, phase A), mapped from
// Application/Models/RunStepsPage.cs at the controller boundary; names serialize camelCase:
//   GET /api/v1/runs/{runId}/steps?page=&pageSize=&outcome=all|problems&kind=&q=
//   GET /api/v1/runs/{runId}/steps/{nodeId}/payload?visit=N&part=input|output
//   GET /api/v1/runs/{runId}/steps/{nodeId}/tool-calls/{index}/payload?visit=N&part=arguments|result
// All text is already masked, redacted and stripped of URL query strings; every capped field has its own truncated flag.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Header totals of a run.</summary>
/// <param name="Steps">Step visits.</param>
/// <param name="AgentSteps">Agent step visits.</param>
/// <param name="ModelCalls">LLM calls recorded for the run.</param>
/// <param name="CostUsd">Cost of those calls in US dollars.</param>
/// <param name="DurationMs">Run start to end, or to now while it runs.</param>
public sealed record RunStepsTotalsHttpResponse(int Steps, int AgentSteps, int ModelCalls, decimal CostUsd, long DurationMs);

/// <summary>One issue of a run.</summary>
/// <param name="Severity">Error, Warning or Note.</param>
/// <param name="Code">Stable code (tool error code, failure category, ARTIFACT_STORE_NOT_CONFIGURED, OUTPUT_TOO_LARGE).</param>
/// <param name="Message">Plain-language text.</param>
/// <param name="NodeId">The step (first occurrence when grouped).</param>
/// <param name="Visit">The step's visit.</param>
/// <param name="ToolCallIndex">Recorded index of the tool call it concerns, when it concerns one.</param>
/// <param name="Action">goToStep, howToFix or showFull.</param>
/// <param name="Fix">Plain-language fix when known.</param>
/// <param name="Count">Occurrences grouped into this issue.</param>
public sealed record RunIssueHttpResponse(string Severity, string Code, string Message, string NodeId, int Visit, int? ToolCallIndex, string Action, string? Fix, int Count, IReadOnlyList<RunIssueOccurrenceHttpResponse> Occurrences);

/// <summary>One place an issue happened.</summary>
/// <param name="NodeId">The step's graph node id.</param>
/// <param name="Visit">The step's visit.</param>
/// <param name="ToolCallIndex">The recorded tool call index, when it is a tool call.</param>
public sealed record RunIssueOccurrenceHttpResponse(string NodeId, int Visit, int? ToolCallIndex);

/// <summary>Model usage of one step.</summary>
/// <param name="Calls">LLM calls.</param>
/// <param name="PromptTokens">Prompt tokens.</param>
/// <param name="CompletionTokens">Completion tokens.</param>
/// <param name="CostUsd">Cost in US dollars.</param>
/// <param name="CacheReadTokens">Prompt tokens served from the provider cache (included in <paramref name="PromptTokens"/>).</param>
/// <param name="CacheWriteTokens">Prompt tokens written to the provider cache (included in <paramref name="PromptTokens"/>).</param>
public sealed record RunStepModelHttpResponse(int Calls, long PromptTokens, long CompletionTokens, decimal CostUsd, long CacheReadTokens = 0, long CacheWriteTokens = 0);

/// <summary>One agent tool call.</summary>
/// <param name="Index">0-based recorded index (use it for the payload route).</param>
/// <param name="Iteration">Agent iteration.</param>
/// <param name="ToolName">Tool name.</param>
/// <param name="Outcome">succeeded, refused or failed.</param>
/// <param name="ErrorCode">Code read from the result, when any.</param>
/// <param name="Arguments">Arguments text, cut at 4,000 characters.</param>
/// <param name="ArgumentsTruncated">True when cut.</param>
/// <param name="ArgumentsWithheld">True when cleaning failed.</param>
/// <param name="Result">Result text, cut at 4,000 characters.</param>
/// <param name="ResultTruncated">True when cut.</param>
/// <param name="ResultWithheld">True when cleaning failed.</param>
/// <param name="RecordedTruncated">True when the Runner itself cut the recorded text at 2,000 characters.</param>
/// <param name="Children">Nested calls of a sub-agent; always empty today.</param>
/// <param name="CalleeName">For a call to a delegate agent, the called agent's display name; null for other tools.</param>
public sealed record RunStepToolCallHttpResponse(
    int Index,
    int Iteration,
    string ToolName,
    string Outcome,
    string? ErrorCode,
    string? Arguments,
    bool ArgumentsTruncated,
    bool ArgumentsWithheld,
    string? Result,
    bool ResultTruncated,
    bool ResultWithheld,
    bool RecordedTruncated,
    IReadOnlyList<RunStepToolCallHttpResponse> Children,
    string? CalleeName = null);

/// <summary>The agent part of an agent step.</summary>
/// <param name="AgentId">Agent id.</param>
/// <param name="AgentVersionId">Pinned version id.</param>
/// <param name="AgentName">Agent name.</param>
/// <param name="VersionNumber">Pinned version number.</param>
/// <param name="IterationsUsed">Iterations used.</param>
/// <param name="ToolCallCount">Tool calls made.</param>
/// <param name="RefusedToolCalls">Refused calls.</param>
/// <param name="ToolCalls">Recorded calls, newest first.</param>
/// <param name="AgentTree">The delegated calls of the step (build-agents-as-tools); null when the agent has no delegates.</param>
public sealed record RunStepAgentHttpResponse(
    string? AgentId,
    string? AgentVersionId,
    string? AgentName,
    int? VersionNumber,
    int IterationsUsed,
    int ToolCallCount,
    int RefusedToolCalls,
    IReadOnlyList<RunStepToolCallHttpResponse> ToolCalls,
    RunStepAgentTreeHttpResponse? AgentTree = null);

/// <summary>One delegated call in an agent step's tree.</summary>
/// <param name="CallId">The call.</param>
/// <param name="ParentCallId">The calling call.</param>
/// <param name="AgentName">The callee's name.</param>
/// <param name="VersionNumber">The callee's version number.</param>
/// <param name="Kind">The callee's kind code.</param>
/// <param name="Depth">Levels below the step's agent.</param>
/// <param name="State">completed, failed or refused.</param>
/// <param name="RefusalCode">The refusal or failure code, or null.</param>
/// <param name="InputTokens">The callee's own prompt tokens.</param>
/// <param name="OutputTokens">The callee's own completion tokens.</param>
/// <param name="CostUsd">The callee's own cost.</param>
/// <param name="DurationMs">How long the call took.</param>
public sealed record RunStepTreeCallHttpResponse(
    Guid CallId, Guid? ParentCallId, string? AgentName, int VersionNumber, string Kind, int Depth, string State, string? RefusalCode, long InputTokens, long OutputTokens, decimal CostUsd, long DurationMs);

/// <summary>The delegated calls of an agent step.</summary>
/// <param name="Calls">The calls in the order they finished (at most 50).</param>
/// <param name="Truncated">True when the Runner dropped calls past its cap.</param>
public sealed record RunStepAgentTreeHttpResponse(IReadOnlyList<RunStepTreeCallHttpResponse> Calls, bool Truncated);

/// <summary>One drawn line of a Router step.</summary>
/// <param name="Name">The line name.</param>
/// <param name="Description">What belongs on the line.</param>
/// <param name="Taken">True for the line the run took.</param>
public sealed record RunStepRouterLineHttpResponse(string Name, string? Description, bool Taken);

/// <summary>The decision of a Router step (agent.router): the line taken and why. Texts are cleaned and cut; the reason is the agent's own words and must be shown as plain text.</summary>
/// <param name="Line">The line taken.</param>
/// <param name="Reason">Why, or the word fallback when the fallback was taken.</param>
/// <param name="FallbackUsed">True when the fallback was taken because the agent could not decide.</param>
/// <param name="Cause">The plain cause when the fallback was used (for example the model timed out); otherwise null.</param>
/// <param name="FallbackLine">The name of the fallback line.</param>
/// <param name="Status">succeeded, needs_review or fallback.</param>
/// <param name="Lines">Every drawn line with a taken flag; the lines with Taken false are the other lines.</param>
public sealed record RunStepRouterHttpResponse(string Line, string? Reason, bool FallbackUsed, string? Cause, string? FallbackLine, string? Status, IReadOnlyList<RunStepRouterLineHttpResponse> Lines);

/// <summary>One step visit of the Steps tab.</summary>
/// <param name="NodeId">Graph node id.</param>
/// <param name="Visit">Visit.</param>
/// <param name="NodeType">Node type key.</param>
/// <param name="Kind">Agent, Tool, Rule, Decision, Transform, Approval or Other.</param>
/// <param name="State">Running, Succeeded, Failed, Waiting or WaitingOnApproval.</param>
/// <param name="Outcome">Same as State.</param>
/// <param name="HasProblems">Failed, refused or failed tool calls, or artifact store not configured.</param>
/// <param name="StartedAt">Start, UTC.</param>
/// <param name="CompletedAt">End, UTC; null while running or waiting.</param>
/// <param name="DurationMs">Duration; null while running or waiting.</param>
/// <param name="Attempts">Attempts made.</param>
/// <param name="MaxAttempts">Attempts allowed; null when not recorded.</param>
/// <param name="ErrorCategory">Failure category.</param>
/// <param name="ErrorMessage">Cleaned failure message, cut at 500 characters.</param>
/// <param name="ResultLine">One line, at most 200 characters.</param>
/// <param name="Model">Model usage; null for non-agent steps or no calls.</param>
/// <param name="UsageRecorded">False only when usage cannot be known.</param>
/// <param name="Input">Input text, cut at 16,000 characters.</param>
/// <param name="InputTruncated">True when cut.</param>
/// <param name="InputWithheld">True when cleaning failed.</param>
/// <param name="Output">Output text, cut at 16,000 characters.</param>
/// <param name="OutputTruncated">True when cut.</param>
/// <param name="OutputWithheld">True when cleaning failed.</param>
/// <param name="WithheldProperties">Input properties that are wholly a secret value.</param>
/// <param name="Agent">Agent details for an agent step; otherwise null.</param>
/// <param name="Router">The decision of a Router step (nodeType agent.router); otherwise null.</param>
public sealed record RunStepItemHttpResponse(
    string NodeId,
    int Visit,
    string NodeType,
    string Kind,
    string State,
    string Outcome,
    bool HasProblems,
    DateTime StartedAt,
    DateTime? CompletedAt,
    long? DurationMs,
    int Attempts,
    int? MaxAttempts,
    string? ErrorCategory,
    string? ErrorMessage,
    string? ResultLine,
    RunStepModelHttpResponse? Model,
    bool UsageRecorded,
    string? Input,
    bool InputTruncated,
    bool InputWithheld,
    string? Output,
    bool OutputTruncated,
    bool OutputWithheld,
    IReadOnlyList<string> WithheldProperties,
    RunStepAgentHttpResponse? Agent,
    RunStepRouterHttpResponse? Router = null);

/// <summary>Response body of <c>GET /api/v1/runs/{runId}/steps</c>.</summary>
/// <param name="IsTerminal">True once the run can no longer change (stop polling).</param>
/// <param name="Totals">Header totals of the whole run.</param>
/// <param name="Issues">Issues of the whole run (not paged).</param>
/// <param name="Items">This page's steps, newest first.</param>
/// <param name="Page">Page returned.</param>
/// <param name="PageSize">Page size used.</param>
/// <param name="TotalCount">Steps matching the filters before paging.</param>
public sealed record RunStepsPageHttpResponse(
    bool IsTerminal,
    RunStepsTotalsHttpResponse Totals,
    IReadOnlyList<RunIssueHttpResponse> Issues,
    IReadOnlyList<RunStepItemHttpResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>Response body of both full-payload routes.</summary>
/// <param name="Text">The full cleaned text (no cut); null when empty or withheld.</param>
/// <param name="Withheld">True when cleaning failed and the text was withheld.</param>
public sealed record RunPayloadHttpResponse(string? Text, bool Withheld);
