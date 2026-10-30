// File: ApprovalContracts.cs
// Wire-level shape for ApprovalsController's resolve endpoint, matching component-technical-
// specification.md §1's IApprovalClient.resolve(taskId, decision: "approved" | "rejected",
// comment?) exactly - Console/Studio build against this literal shape.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/approvals/{'{'}taskId{'}'}/resolve</c>.</summary>
/// <param name="Decision">Either <c>"approved"</c> or <c>"rejected"</c>, matching §1's IApprovalClient exactly.</param>
/// <param name="Comment">Required when <paramref name="Decision"/> is <c>"rejected"</c> - validated by <see cref="Validation.ResolveApprovalHttpRequestValidator"/>.</param>
public sealed record ResolveApprovalHttpRequest(string Decision, string? Comment);

/// <summary>Added 2026-10-30. Response item for <c>GET /api/v1/approvals</c> -- matches the shape
/// Console's `HttpApprovalClient.ts` has specified since Tier 3 (`ApprovalTaskHttpResponse`), now
/// backed for real.</summary>
/// <param name="TaskId">The task's identity.</param>
/// <param name="RunId">The paused run this task belongs to.</param>
/// <param name="Assignee">The assignee rule this task was raised against - see
/// `IApprovalTaskListReader.cs`'s own header for why this is a rule, not a literal user id.</param>
/// <param name="Reason">A human-readable reason, derived from the paused node's id.</param>
/// <param name="CreatedAt">When the task was raised.</param>
/// <param name="SlaDueAt">When this task breaches its SLA.</param>
/// <param name="Status">"Pending" or "Resolved".</param>
public sealed record ApprovalTaskHttpResponse(string TaskId, string RunId, string Assignee, string Reason, DateTime CreatedAt, DateTime SlaDueAt, string Status);
