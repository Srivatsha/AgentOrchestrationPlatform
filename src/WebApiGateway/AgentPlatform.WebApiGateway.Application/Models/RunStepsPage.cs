// File: RunStepsPage.cs
// The read models behind the run readability routes (build-run-readability, phase A):
//   GET /api/v1/runs/{runId}/steps                                  one page of structured step records plus issues and totals
//   GET /api/v1/runs/{runId}/steps/{nodeId}/payload                 one step's full cleaned input or output
//   GET /api/v1/runs/{runId}/steps/{nodeId}/tool-calls/{i}/payload  one agent tool call's full cleaned arguments or result
// Everything here is already masked (secret asset values), redacted and stripped of URL query strings by
// RunStepsService; the size caps are per field and each capped field carries its own truncated flag, so a
// reader can tell "short" from "cut" without parsing. Parsed* records that come straight from history live in
// RunStepDetails.cs; ParsedStepVisit (below) adds the visit identity for the one-pass extraction.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>One step visit read from history in a single pass (nothing cleaned yet).</summary>
/// <param name="NodeId">The graph node id.</param>
/// <param name="Visit">Which visit of the node (1 = first).</param>
/// <param name="History">The visit's payloads and attempts.</param>
/// <param name="Summary">The node's own short result summary from its last attempt (raw, not cleaned); null when none.</param>
public sealed record ParsedStepVisit(string NodeId, int Visit, ParsedStepHistory History, string? Summary = null);

/// <summary>One row of the cost ledger of a run, attributed to a node by the reader.</summary>
/// <param name="NodeId">The graph node id the row belongs to.</param>
/// <param name="RecordedAt">When the row was written, UTC.</param>
/// <param name="PromptTokens">Prompt tokens.</param>
/// <param name="CompletionTokens">Completion tokens.</param>
/// <param name="CostUsd">Estimated cost in US dollars.</param>
/// <param name="CacheReadTokens">Prompt tokens served from the provider cache (a subset of <paramref name="PromptTokens"/>).</param>
/// <param name="CacheWriteTokens">Prompt tokens written to the provider cache (a subset of <paramref name="PromptTokens"/>).</param>
public sealed record RunLedgerRow(string NodeId, DateTime RecordedAt, int PromptTokens, int CompletionTokens, decimal CostUsd, int CacheReadTokens = 0, int CacheWriteTokens = 0);

/// <summary>A run's whole ledger, read once.</summary>
/// <param name="Rows">Rows that carry a node key matching one of the run's nodes (capped by the reader).</param>
/// <param name="TotalCalls">Every row of the run, attributed or not.</param>
/// <param name="TotalCostUsd">Cost over every row of the run.</param>
/// <param name="HasUnattributedRows">True when the run has rows with no node key (written before migration 0035).</param>
public sealed record RunLedger(IReadOnlyList<RunLedgerRow> Rows, int TotalCalls, decimal TotalCostUsd, bool HasUnattributedRows);

/// <summary>What the steps route was asked for.</summary>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">1 to 100.</param>
/// <param name="ProblemsOnly">True for outcome=problems.</param>
/// <param name="Kind">One of the kind names, or null for all.</param>
/// <param name="Text">Case-insensitive search text, or null.</param>
public sealed record RunStepsQuery(int Page, int PageSize, bool ProblemsOnly, string? Kind, string? Text);

/// <summary>Header totals of a run.</summary>
/// <param name="Steps">Step visits.</param>
/// <param name="AgentSteps">Step visits of the Agent kind.</param>
/// <param name="ModelCalls">LLM calls in the run's ledger.</param>
/// <param name="CostUsd">Cost of those calls.</param>
/// <param name="DurationMs">Run start to run end, or to now while it runs.</param>
public sealed record RunStepsTotals(int Steps, int AgentSteps, int ModelCalls, decimal CostUsd, long DurationMs);

/// <summary>One thing worth a person's attention in a run.</summary>
/// <param name="Severity">Error, Warning or Note.</param>
/// <param name="Code">A stable machine code (tool error code, step failure category, ARTIFACT_STORE_NOT_CONFIGURED, OUTPUT_TOO_LARGE).</param>
/// <param name="Message">Plain-language text, cleaned.</param>
/// <param name="NodeId">The step it belongs to (the first occurrence when grouped).</param>
/// <param name="Visit">That step's visit.</param>
/// <param name="ToolCallIndex">The recorded index of the tool call (first occurrence when grouped), when it concerns one.</param>
/// <param name="Action">goToStep, howToFix or showFull.</param>
/// <param name="Fix">A plain-language fix when one is known.</param>
/// <param name="Count">How many occurrences were grouped into this issue (1 when not grouped).</param>
/// <param name="Occurrences">Where it happened, newest first, at most 50 (Count is the true total).</param>
public sealed record RunIssue(
    string Severity, string Code, string Message, string NodeId, int Visit, int? ToolCallIndex, string Action, string? Fix, int Count, IReadOnlyList<RunIssueOccurrence> Occurrences);

/// <summary>One place an issue happened.</summary>
/// <param name="NodeId">The step's graph node id.</param>
/// <param name="Visit">The step's visit.</param>
/// <param name="ToolCallIndex">The recorded tool call index, when the occurrence is a tool call.</param>
public sealed record RunIssueOccurrence(string NodeId, int Visit, int? ToolCallIndex);

/// <summary>Model usage attributed to one step visit.</summary>
/// <param name="Calls">Ledger rows in the visit's time window.</param>
/// <param name="PromptTokens">Prompt tokens.</param>
/// <param name="CompletionTokens">Completion tokens.</param>
/// <param name="CostUsd">Cost.</param>
/// <param name="CacheReadTokens">Prompt tokens served from the provider cache.</param>
/// <param name="CacheWriteTokens">Prompt tokens written to the provider cache.</param>
public sealed record RunStepModel(int Calls, long PromptTokens, long CompletionTokens, decimal CostUsd, long CacheReadTokens = 0, long CacheWriteTokens = 0);

/// <summary>One agent tool call, cleaned and capped.</summary>
/// <param name="Index">0-based position in the Runner's recorded order.</param>
/// <param name="Iteration">The agent iteration that requested it.</param>
/// <param name="ToolName">The tool's name, cleaned.</param>
/// <param name="Outcome">succeeded, refused or failed, as recorded.</param>
/// <param name="ErrorCode">A code read from the result (refused or failed calls, or the artifact store code); null when none.</param>
/// <param name="Arguments">Cleaned arguments text, cut at 4,000 characters; null when none or withheld.</param>
/// <param name="ArgumentsTruncated">True when the cut applied.</param>
/// <param name="ArgumentsWithheld">True when cleaning failed and the text was withheld.</param>
/// <param name="Result">Cleaned result text, cut at 4,000 characters; null when none or withheld.</param>
/// <param name="ResultTruncated">True when the cut applied.</param>
/// <param name="ResultWithheld">True when cleaning failed and the text was withheld.</param>
/// <param name="RecordedTruncated">True when the Runner itself cut the recorded text at 2,000 characters (it cannot be shown in full by any route).</param>
/// <param name="Children">Calls made on behalf of this call by a sub-agent; always empty today, nothing records them.</param>
/// <param name="CalleeName">For a call to a delegate agent, the called agent's display name, cleaned (for example "PO matcher"); null for every other tool. ToolName stays the generated name.</param>
public sealed record RunStepToolCall(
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
    IReadOnlyList<RunStepToolCall> Children,
    string? CalleeName = null);

/// <summary>The agent part of an agent step.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="AgentVersionId">The pinned version.</param>
/// <param name="AgentName">The agent's name, cleaned.</param>
/// <param name="VersionNumber">The pinned version number.</param>
/// <param name="IterationsUsed">Iterations the agent used.</param>
/// <param name="ToolCallCount">Tool calls the agent made.</param>
/// <param name="RefusedToolCalls">How many were refused.</param>
/// <param name="ToolCalls">The recorded calls, newest first (at most 50 are recorded).</param>
/// <param name="AgentTree">The step's delegated calls (build-agents-as-tools), read whole from the recorded output so the output text's display cut cannot drop it; null when the agent has no delegates.</param>
public sealed record RunStepAgent(
    string? AgentId,
    string? AgentVersionId,
    string? AgentName,
    int? VersionNumber,
    int IterationsUsed,
    int ToolCallCount,
    int RefusedToolCalls,
    IReadOnlyList<RunStepToolCall> ToolCalls,
    RunStepAgentTree? AgentTree = null);

/// <summary>One delegated call of an agent step, cleaned.</summary>
/// <param name="CallId">The call.</param>
/// <param name="ParentCallId">The calling call (the step's root call for a first-level delegate).</param>
/// <param name="AgentName">The callee's name, cleaned.</param>
/// <param name="VersionNumber">The callee's version number.</param>
/// <param name="Kind">The callee's kind code (match it to GET /api/v1/agents/kinds).</param>
/// <param name="Depth">Levels below the step's agent (1 to 3).</param>
/// <param name="State">completed, failed or refused.</param>
/// <param name="RefusalCode">The refusal or failure code; null when none.</param>
/// <param name="InputTokens">The callee's own prompt tokens.</param>
/// <param name="OutputTokens">The callee's own completion tokens.</param>
/// <param name="CostUsd">The callee's own cost.</param>
/// <param name="DurationMs">How long the call took.</param>
public sealed record RunStepTreeCall(
    Guid CallId, Guid? ParentCallId, string? AgentName, int VersionNumber, string Kind, int Depth, string State, string? RefusalCode, long InputTokens, long OutputTokens, decimal CostUsd, long DurationMs);

/// <summary>The delegated calls of an agent step (at most 50).</summary>
/// <param name="Calls">The calls in the order they finished.</param>
/// <param name="Truncated">True when the Runner dropped calls past its cap.</param>
public sealed record RunStepAgentTree(IReadOnlyList<RunStepTreeCall> Calls, bool Truncated);

/// <summary>One drawn line of a Router step.</summary>
/// <param name="Name">The line name, cleaned.</param>
/// <param name="Description">What belongs on the line, cleaned and cut at 1,000 characters.</param>
/// <param name="Taken">True for the line the run took.</param>
public sealed record RunStepRouterLine(string Name, string? Description, bool Taken);

/// <summary>The decision of a Router step (build-router-step, 17.1a): the line taken and why. Every text is cleaned and cut.</summary>
/// <param name="Line">The line taken.</param>
/// <param name="Reason">Why, in the agent's words (untrusted text, cut at 1,000 characters); the word fallback when the fallback was taken.</param>
/// <param name="FallbackUsed">True when the fallback line was taken because the agent could not decide.</param>
/// <param name="Cause">When the fallback was used, the plain cause (for example the model timed out); otherwise null.</param>
/// <param name="FallbackLine">The name of the fallback line.</param>
/// <param name="Status">succeeded, needs_review or fallback.</param>
/// <param name="Lines">Every drawn line with a taken flag; the lines not taken are the "other lines".</param>
public sealed record RunStepRouter(string Line, string? Reason, bool FallbackUsed, string? Cause, string? FallbackLine, string? Status, IReadOnlyList<RunStepRouterLine> Lines);

/// <summary>One step visit on the Steps tab.</summary>
/// <param name="NodeId">The graph node id.</param>
/// <param name="Visit">Which visit.</param>
/// <param name="NodeType">The node type key.</param>
/// <param name="Kind">Agent, Tool, Rule, Decision, Transform, Approval or Other.</param>
/// <param name="State">The step's state (Running, Succeeded, Failed, Waiting, WaitingOnApproval).</param>
/// <param name="Outcome">Same as the state; the problems flag is separate.</param>
/// <param name="HasProblems">True when the step failed, had refused or failed tool calls, or reports the artifact store is not configured.</param>
/// <param name="StartedAt">First attempt start, UTC.</param>
/// <param name="CompletedAt">Last attempt end, UTC; null while running or waiting.</param>
/// <param name="DurationMs">Start to end; null while running or waiting.</param>
/// <param name="Attempts">Attempts made.</param>
/// <param name="MaxAttempts">Attempts the policy allows; null when not recorded.</param>
/// <param name="ErrorCategory">Failure category of the last attempt.</param>
/// <param name="ErrorMessage">Cleaned failure message, cut at 500 characters.</param>
/// <param name="ResultLine">One cleaned line, at most 200 characters.</param>
/// <param name="Model">Model usage; null for non-agent steps or when no calls were recorded.</param>
/// <param name="UsageRecorded">False only when usage cannot be known (ledger rows without node keys).</param>
/// <param name="Input">Cleaned input, cut at 16,000 characters.</param>
/// <param name="InputTruncated">True when cut.</param>
/// <param name="InputWithheld">True when cleaning failed.</param>
/// <param name="Output">Cleaned output, cut at 16,000 characters.</param>
/// <param name="OutputTruncated">True when cut.</param>
/// <param name="OutputWithheld">True when cleaning failed.</param>
/// <param name="WithheldProperties">Input properties that are wholly a secret value.</param>
/// <param name="Agent">Agent details for an agent step that recorded them; otherwise null.</param>
/// <param name="Router">The decision of a Router step (agent.router) that recorded one; otherwise null.</param>
public sealed record RunStepItem(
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
    RunStepModel? Model,
    bool UsageRecorded,
    string? Input,
    bool InputTruncated,
    bool InputWithheld,
    string? Output,
    bool OutputTruncated,
    bool OutputWithheld,
    IReadOnlyList<string> WithheldProperties,
    RunStepAgent? Agent,
    RunStepRouter? Router = null);

/// <summary>One page of the Steps tab.</summary>
/// <param name="IsTerminal">True once the run can no longer change (stop polling).</param>
/// <param name="Totals">Header totals (whole run).</param>
/// <param name="Issues">Issues of the whole run, not paged.</param>
/// <param name="Items">The page's steps, newest first.</param>
/// <param name="Page">The page returned.</param>
/// <param name="PageSize">The page size used.</param>
/// <param name="TotalCount">Steps matching the filters, before paging.</param>
public sealed record RunStepsPage(
    bool IsTerminal,
    RunStepsTotals Totals,
    IReadOnlyList<RunIssue> Issues,
    IReadOnlyList<RunStepItem> Items,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>A full cleaned payload (no cut).</summary>
/// <param name="Text">The full cleaned text; null when empty or withheld.</param>
/// <param name="Withheld">True when cleaning failed and the text was withheld (fail closed).</param>
public sealed record RunPayloadText(string? Text, bool Withheld);
