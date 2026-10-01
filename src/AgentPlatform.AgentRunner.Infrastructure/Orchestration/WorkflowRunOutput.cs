// File: WorkflowRunOutput.cs
// The typed result Durable Task Framework records as the orchestration's final output on
// completion, surfaced later via OrchestrationState.Output - exactly what
// build-web-api-gateway's own DurableTaskWorkflowRunDispatcher.GetStatusAsync reads back as
// OutputPayloadJson for a Completed run. Kept Infrastructure-local, like WorkflowRunInput, since
// it exists only to satisfy TaskOrchestration<TResult,TInput>'s generic parameter.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>The final result recorded for one completed <see cref="WorkflowOrchestration"/> instance.</summary>
/// <param name="FinalNodeId">The last node the interpreter executed before the walk completed.</param>
/// <param name="Succeeded">Whether the run finished on a terminal node reached via success routing, rather than an unrecovered failure.</param>
/// <param name="OutputSummary">A short, human-readable summary of the run's final node output.</param>
/// <param name="OutputPayloadJson">The final node's structured output as JSON, if any.</param>
public sealed record WorkflowRunOutput(string FinalNodeId, bool Succeeded, string? OutputSummary, string? OutputPayloadJson);
