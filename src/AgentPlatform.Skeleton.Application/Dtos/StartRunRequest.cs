// File: StartRunRequest.cs
// Use-case input for starting a run, independent of however the Api layer's wire
// format eventually names its JSON fields. Kept separate from a Contracts-layer
// request type (which the WebApi project owns) per the project structure
// convention: a Domain entity, and even an Application Dto, is never the same
// object a controller/minimal-API endpoint binds directly from the HTTP body.

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>Input to <see cref="Interfaces.IRunStarter.StartRunAsync"/>: which workflow to run and with what input.</summary>
/// <param name="WorkflowId">The id of the workflow whose graph should be executed.</param>
/// <param name="InputPayloadJson">Opaque JSON input handed to the run; the skeleton's sample graph ignores its content but a real node executor could read it.</param>
public sealed record StartRunRequest(string WorkflowId, string InputPayloadJson);
