// File: ApprovalContracts.cs
// Wire-level shape for ApprovalsController's resolve endpoint, matching component-technical-
// specification.md §1's IApprovalClient.resolve(taskId, decision: "approved" | "rejected",
// comment?) exactly - Console/Studio build against this literal shape.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/approvals/{'{'}taskId{'}'}/resolve</c>.</summary>
/// <param name="Decision">Either <c>"approved"</c> or <c>"rejected"</c>, matching §1's IApprovalClient exactly.</param>
/// <param name="Comment">Required when <paramref name="Decision"/> is <c>"rejected"</c> - validated by <see cref="Validation.ResolveApprovalHttpRequestValidator"/>.</param>
public sealed record ResolveApprovalHttpRequest(string Decision, string? Comment);
