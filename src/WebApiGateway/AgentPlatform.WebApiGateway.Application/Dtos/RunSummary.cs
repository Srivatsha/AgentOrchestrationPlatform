// File: RunSummary.cs
// The use-case output shape for IWorkflowRunService.GetRunAsync - an Application-level model
// (component-technical-specification.md §3's own doc comment: "Reads current status and metadata
// for a run, tenant-scoped"), mapped into Api/Contracts/RunSummaryHttpResponse.cs at the
// controller boundary.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Dtos;

/// <summary>Current status and metadata for one run, as returned by <see cref="Interfaces.IWorkflowRunService.GetRunAsync"/>.</summary>
/// <param name="RunId">The run's identifier.</param>
/// <param name="Status">The run's current lifecycle status, reconciled against the live Durable
/// Task Framework orchestration state at read time.</param>
/// <param name="WorkflowVersionId">The promoted version this run executes.</param>
/// <param name="StartedAt">When dispatch actually began, if it has.</param>
/// <param name="CompletedAt">When the run reached a terminal status, if it has.</param>
/// <param name="OutputPayloadJson">The run's output payload, populated only once
/// <paramref name="Status"/> is <see cref="RunStatus.Completed"/>.</param>
/// <param name="Details">The run's workflow, project, trigger and input.</param>
/// <param name="OutputWithheld">True when the run has an output that was withheld (it is null) because it could not be masked safely.</param>
/// <param name="InputWithheld">True when the run has an input that was withheld (Details.InputPayloadJson is null) because it could not be masked safely.</param>
/// <param name="Failure">For a run that ended Failed on a named step (build-run-failure-status): the step and the reason. Null for every other run, and on list rows.</param>
public sealed record RunSummary(
    RunId RunId,
    RunStatus Status,
    WorkflowVersionId WorkflowVersionId,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    string? OutputPayloadJson,
    RunDetails? Details = null,
    bool OutputWithheld = false,
    bool InputWithheld = false,
    RunFailure? Failure = null);

/// <summary>The step a failed run stopped on, and why.</summary>
/// <param name="StepId">The failed step's node id.</param>
/// <param name="StepName">The failed step's display name (its id when it has none).</param>
/// <param name="Reason">The step's own failure message (first line, capped, masked and redacted before it leaves the Gateway); null when it was withheld.</param>
public sealed record RunFailure(string StepId, string StepName, string? Reason);

/// <summary>
/// What a run row says about itself beyond its status: which workflow it ran, where it came from,
/// and whether someone has asked for it to be cancelled. Populated on a single-run read, and on
/// each list row.
/// </summary>
/// <param name="WorkflowId">The workflow the run's version belongs to.</param>
/// <param name="WorkflowName">That workflow's name.</param>
/// <param name="WorkflowVersionNumber">The version's number within the workflow.</param>
/// <param name="ProjectId">The workflow's project, when it has one.</param>
/// <param name="ProjectName">That project's name.</param>
/// <param name="TriggerType">How the run started: Manual, Cron, Webhook, or whatever trigger type fired it.</param>
/// <param name="RerunOfRunId">The run this one repeats, or null.</param>
/// <param name="CancellationRequested">True when a cancellation request is recorded. This is a fact about a Running or Paused run, not a ninth status.</param>
/// <param name="CancellationRequestedAt">When the request was recorded.</param>
/// <param name="InputPayloadJson">The run's input (single-run read only; null on list rows).</param>
/// <param name="StartedBy">Who or what started the run (build-run-origin), on list rows and the single-run read.</param>
/// <param name="RanOn">The Runner the run started on; single-run read only, and null for a run with no host record (older runs).</param>
/// <param name="ResumedOn">The Runner the run continued on after a wait, only when it differs from <paramref name="RanOn"/>; single-run read only.</param>
public sealed record RunDetails(
    Guid? WorkflowId,
    string? WorkflowName,
    int? WorkflowVersionNumber,
    Guid? ProjectId,
    string? ProjectName,
    string TriggerType,
    Guid? RerunOfRunId,
    bool CancellationRequested,
    DateTime? CancellationRequestedAt,
    string? InputPayloadJson = null,
    bool WorkflowDeleted = false,
    RunStartedBy? StartedBy = null,
    RunHost? RanOn = null,
    RunResumedHost? ResumedOn = null);

/// <summary>Filters for the run list. Every filter is applied server-side, in the query.</summary>
/// <param name="ProjectId">Only runs of workflows in this project.</param>
/// <param name="Status">Only runs currently in this status.</param>
/// <param name="WorkflowId">Only runs of this workflow.</param>
/// <param name="FromUtc">Only runs started at or after this instant (a run not yet started counts as started now).</param>
/// <param name="ToUtc">Only runs started before this instant.</param>
/// <param name="StartedByKind">Only runs started by this kind (Person, Queue, Email, Schedule or Webhook; see RunOrigin). Null means anyone.</param>
/// <param name="AccessibleProjectIds">Project membership (build-admin-users): null means unrestricted (a tenant Admin); otherwise only runs of workflows in these projects, or of workflows with no project, are returned. Set by the controller from the validated caller, never from a request parameter.</param>
public sealed record RunListFilter(
    Guid? ProjectId = null,
    Domain.Enums.RunStatus? Status = null,
    Guid? WorkflowId = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    IReadOnlyCollection<Guid>? AccessibleProjectIds = null,
    string? StartedByKind = null);
