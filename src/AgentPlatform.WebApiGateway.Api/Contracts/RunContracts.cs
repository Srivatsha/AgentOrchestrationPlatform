// File: RunContracts.cs
// Wire-level request/response shapes for RunsController - mapped to/from Application/Dtos at the
// controller boundary, per the Project structure convention's Contracts/ rule: "a Domain entity
// is never serialized directly over the wire." Not even an Application Dto is serialized
// directly here either, matching build-walking-skeleton's own precedent for this exact boundary.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/runs</c>.</summary>
/// <param name="WorkflowId">The workflow to run - its currently promoted version for this API
/// instance's configured environment is what executes.</param>
/// <param name="InputPayloadJson">The run's input payload, opaque to this component.</param>
public sealed record StartRunHttpRequest(string WorkflowId, string InputPayloadJson);

/// <summary>Response body for a successful <c>POST /api/v1/runs</c> (202 Accepted).</summary>
/// <param name="RunId">The new run's identifier - poll <c>GET /api/v1/runs/{'{'}runId{'}'}</c> for status.</param>
public sealed record StartRunHttpResponse(string RunId);

/// <summary>Response body for <c>GET /api/v1/runs/{'{'}runId{'}'}</c>.</summary>
/// <param name="RunId">The run's identifier.</param>
/// <param name="Status">The run's current status, as a string matching <c>ref.RunStatusCodes</c>.</param>
/// <param name="WorkflowVersionId">The promoted version this run executes.</param>
/// <param name="StartedAt">When dispatch actually began, if it has.</param>
/// <param name="CompletedAt">When the run reached a terminal status, if it has.</param>
/// <param name="OutputPayloadJson">The run's output payload, populated only once completed.</param>
public sealed record RunSummaryHttpResponse(
    string RunId,
    string Status,
    string WorkflowVersionId,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    string? OutputPayloadJson);
