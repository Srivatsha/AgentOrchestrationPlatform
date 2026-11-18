// File: StartRunHttpResponse.cs
// The wire-level JSON shape returned by the "start a run" endpoint.

namespace AgentPlatform.Skeleton.WebApi.Contracts;

/// <summary>HTTP response body for <c>POST /api/v1/runs</c>.</summary>
/// <param name="RunId">The identifier of the newly created run; pass this to <c>GET /api/v1/runs/{runId}</c> to poll status.</param>
public sealed record StartRunHttpResponse(string RunId);
