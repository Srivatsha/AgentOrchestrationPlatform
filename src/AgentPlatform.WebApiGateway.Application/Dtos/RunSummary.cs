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
public sealed record RunSummary(
    RunId RunId,
    RunStatus Status,
    WorkflowVersionId WorkflowVersionId,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    string? OutputPayloadJson);
