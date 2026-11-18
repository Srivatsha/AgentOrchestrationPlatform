// File: NodeExecutionRequest.cs
// Input handed to an INodeExecutor.ExecuteAsync call - and, one layer further out,
// the payload the Infrastructure DTF activity actually schedules and replays. Kept
// as a flat record so it round-trips through DTF's JSON-based activity
// serialization without any custom converter.

using System.Collections.Generic;

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>Everything an <see cref="Interfaces.INodeExecutor"/> needs to execute exactly one node.</summary>
/// <param name="NodeId">The node's identifier, echoed back in the result for correlation/logging.</param>
/// <param name="NodeType">The discriminator used by <see cref="Interfaces.INodeExecutorRegistry"/> to resolve the right executor.</param>
/// <param name="Properties">The node's type-specific configuration, copied verbatim from the graph document.</param>
public sealed record NodeExecutionRequest(string NodeId, string NodeType, Dictionary<string, string> Properties);
