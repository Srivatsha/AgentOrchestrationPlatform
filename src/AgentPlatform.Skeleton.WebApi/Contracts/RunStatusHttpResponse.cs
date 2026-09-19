// File: RunStatusHttpResponse.cs
// The wire-level JSON shape returned by the "read run status" endpoint. The
// Status field is serialized as its enum name (a string) rather than a numeric
// value, so a Console/Studio client never has to hardcode DTF's or this
// skeleton's internal numbering.

using System;

namespace AgentPlatform.Skeleton.WebApi.Contracts;

/// <summary>HTTP response body for <c>GET /api/v1/runs/{runId}</c>.</summary>
/// <param name="RunId">The run identifier this status describes.</param>
/// <param name="Status">The run's coarse-grained status, as its enum name (e.g. "Running", "Completed", "Failed").</param>
/// <param name="CurrentNodeId">The most recently known current node id, if tracked.</param>
/// <param name="OutputPayloadJson">The run's final output, once completed; otherwise <c>null</c>.</param>
/// <param name="LastUpdatedAtUtc">When this status was last known to have changed.</param>
public sealed record RunStatusHttpResponse(
    string RunId,
    string Status,
    string? CurrentNodeId,
    string? OutputPayloadJson,
    DateTime LastUpdatedAtUtc);
