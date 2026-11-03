// File: WorkflowLayoutContracts.cs
// Wire shape for the layouts endpoint. The GET response is IWorkflowLayoutStore's own
// WorkflowLayoutDto; only the PUT body needs its own record.

using AgentPlatform.WebApiGateway.Application.Interfaces;

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>PUT body: the complete layout to store (an empty <paramref name="Positions"/> clears it - "Tidy layout").</summary>
/// <param name="Positions">Node id to position.</param>
/// <param name="Direction">"horizontal" or "vertical".</param>
public sealed record SaveWorkflowLayoutHttpRequest(Dictionary<string, NodeLayoutPosition>? Positions, string? Direction);
