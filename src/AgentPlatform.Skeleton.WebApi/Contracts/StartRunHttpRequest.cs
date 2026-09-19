// File: StartRunHttpRequest.cs
// The wire-level JSON shape the "start a run" endpoint binds from the HTTP request
// body. Per the Project structure convention, this is deliberately never the same
// type as Application's StartRunRequest Dto - a controller/endpoint always maps
// between its own Contracts/ shape and Application's Dtos/ shape at the boundary,
// so the two can evolve independently (e.g. adding an API version header field
// here should never ripple into Application's use-case contract).

namespace AgentPlatform.Skeleton.WebApi.Contracts;

/// <summary>HTTP request body for <c>POST /api/v1/runs</c>.</summary>
/// <param name="WorkflowId">The id of the workflow to run - in this skeleton, <c>"demo-http-workflow"</c>.</param>
/// <param name="InputPayloadJson">Opaque input JSON for the run; may be an empty string.</param>
public sealed record StartRunHttpRequest(string WorkflowId, string InputPayloadJson);
