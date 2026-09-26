// File: CreateApprovalTaskRequest.cs
// Use-case input for IApprovalTaskService.CreateAsync - independent of the Api layer's wire
// format, per the Project structure convention's "Dtos/: use-case input/output shapes,
// independent of the Api layer's wire format." SlaWindow (not a precomputed SlaDeadline) is
// carried here so ApprovalTaskService computes the deadline from its own injected TimeProvider,
// keeping "when is now" a single, test-substitutable decision rather than something every caller
// must get right independently.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Input to <c>IApprovalTaskService.CreateAsync</c>.</summary>
/// <param name="RunId">The run raising this approval gate.</param>
/// <param name="NodeId">The graph node that raised it.</param>
/// <param name="AssigneeRule">Who may resolve this task, as raw text (parsed via <see cref="AssigneeRule.Parse"/>).</param>
/// <param name="SlaWindow">How long from creation the resolver has before the SLA monitor escalates.</param>
public sealed record CreateApprovalTaskRequest(RunId RunId, string NodeId, string AssigneeRule, TimeSpan SlaWindow);
