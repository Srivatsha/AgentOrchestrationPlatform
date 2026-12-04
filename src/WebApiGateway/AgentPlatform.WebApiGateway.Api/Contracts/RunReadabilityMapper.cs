// File: RunReadabilityMapper.cs
// Maps the Application read models of the run readability routes (build-run-readability, phase A) onto their
// wire contracts (RunReadabilityContracts.cs). Mapping only: no cleaning, no capping, no decisions; those were
// all made by RunStepsService, so the controller never sees raw text.

using AgentPlatform.WebApiGateway.Application.Models;

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Application model to wire contract mapping for the Steps tab and the payload routes.</summary>
internal static class RunReadabilityMapper
{
    /// <summary>Maps one page.</summary>
    /// <param name="page">The page from the service.</param>
    /// <returns>The wire response.</returns>
    public static RunStepsPageHttpResponse ToHttp(RunStepsPage page) => new(
        page.IsTerminal,
        new RunStepsTotalsHttpResponse(page.Totals.Steps, page.Totals.AgentSteps, page.Totals.ModelCalls, page.Totals.CostUsd, page.Totals.DurationMs),
        page.Issues.Select(i => new RunIssueHttpResponse(i.Severity, i.Code, i.Message, i.NodeId, i.Visit, i.ToolCallIndex, i.Action, i.Fix, i.Count,
            i.Occurrences.Select(o => new RunIssueOccurrenceHttpResponse(o.NodeId, o.Visit, o.ToolCallIndex)).ToList())).ToList(),
        page.Items.Select(ToHttp).ToList(),
        page.Page,
        page.PageSize,
        page.TotalCount);

    /// <summary>Maps one full payload.</summary>
    /// <param name="payload">The payload from the service.</param>
    /// <returns>The wire response.</returns>
    public static RunPayloadHttpResponse ToHttp(RunPayloadText payload) => new(payload.Text, payload.Withheld);

    /// <summary>Maps one step item.</summary>
    /// <param name="i">The item.</param>
    private static RunStepItemHttpResponse ToHttp(RunStepItem i) => new(
        i.NodeId,
        i.Visit,
        i.NodeType,
        i.Kind,
        i.State,
        i.Outcome,
        i.HasProblems,
        i.StartedAt,
        i.CompletedAt,
        i.DurationMs,
        i.Attempts,
        i.MaxAttempts,
        i.ErrorCategory,
        i.ErrorMessage,
        i.ResultLine,
        i.Model is null ? null : new RunStepModelHttpResponse(i.Model.Calls, i.Model.PromptTokens, i.Model.CompletionTokens, i.Model.CostUsd, i.Model.CacheReadTokens, i.Model.CacheWriteTokens),
        i.UsageRecorded,
        i.Input,
        i.InputTruncated,
        i.InputWithheld,
        i.Output,
        i.OutputTruncated,
        i.OutputWithheld,
        i.WithheldProperties,
        i.Agent is null
            ? null
            : new RunStepAgentHttpResponse(
                i.Agent.AgentId, i.Agent.AgentVersionId, i.Agent.AgentName, i.Agent.VersionNumber, i.Agent.IterationsUsed,
                i.Agent.ToolCallCount, i.Agent.RefusedToolCalls, i.Agent.ToolCalls.Select(ToHttp).ToList(),
                i.Agent.AgentTree is null
                    ? null
                    : new RunStepAgentTreeHttpResponse(
                        i.Agent.AgentTree.Calls.Select(t => new RunStepTreeCallHttpResponse(
                            t.CallId, t.ParentCallId, t.AgentName, t.VersionNumber, t.Kind, t.Depth, t.State, t.RefusalCode, t.InputTokens, t.OutputTokens, t.CostUsd, t.DurationMs)).ToList(),
                        i.Agent.AgentTree.Truncated)),
        i.Router is null
            ? null
            : new RunStepRouterHttpResponse(
                i.Router.Line, i.Router.Reason, i.Router.FallbackUsed, i.Router.Cause, i.Router.FallbackLine, i.Router.Status,
                i.Router.Lines.Select(l => new RunStepRouterLineHttpResponse(l.Name, l.Description, l.Taken)).ToList()));

    /// <summary>Maps one tool call and its nested calls.</summary>
    /// <param name="c">The call.</param>
    private static RunStepToolCallHttpResponse ToHttp(RunStepToolCall c) => new(
        c.Index, c.Iteration, c.ToolName, c.Outcome, c.ErrorCode, c.Arguments, c.ArgumentsTruncated, c.ArgumentsWithheld,
        c.Result, c.ResultTruncated, c.ResultWithheld, c.RecordedTruncated, c.Children.Select(ToHttp).ToList(), c.CalleeName);
}
