// File: RunStatusResult.cs
// Use-case output for reading a run's status - the shape IRunStatusReader hands
// back to any caller (the WebApi's status endpoint today; a Console poll loop in
// the full build later). Kept independent of the DTF OrchestrationState type that
// Infrastructure actually reads from, so Application never needs a reference to
// DurableTask.Core just to describe "what a run's status looks like."

using System;

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>The current status and, if finished, outcome of one run.</summary>
/// <param name="RunId">The run's identifier, as returned by <see cref="Interfaces.IRunStarter.StartRunAsync"/>.</param>
/// <param name="Status">The run's coarse-grained status.</param>
/// <param name="CurrentNodeId">The node id the interpreter most recently started or finished, if known.</param>
/// <param name="OutputPayloadJson">The run's final output, when <paramref name="Status"/> is <see cref="RunExecutionStatus.Completed"/>; otherwise <c>null</c>.</param>
/// <param name="LastUpdatedAtUtc">When this status snapshot was last known to have changed.</param>
public sealed record RunStatusResult(
    string RunId,
    RunExecutionStatus Status,
    string? CurrentNodeId,
    string? OutputPayloadJson,
    DateTime LastUpdatedAtUtc);
