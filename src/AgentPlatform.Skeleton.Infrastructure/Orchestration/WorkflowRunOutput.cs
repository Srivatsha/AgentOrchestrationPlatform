// File: WorkflowRunOutput.cs
// The typed result Durable Task Framework records as the orchestration's final
// output on completion (surfaced later via OrchestrationState.Output). Kept
// Infrastructure-local for the same reason as WorkflowRunInput - it exists to
// satisfy the generic TaskOrchestration<TResult,TInput> contract, not as a
// cross-layer port shape.

namespace AgentPlatform.Skeleton.Infrastructure.Orchestration;

/// <summary>The final result recorded for one completed <see cref="WorkflowOrchestration"/> instance.</summary>
/// <param name="FinalNodeId">The last node the interpreter executed before the walk completed.</param>
/// <param name="Succeeded">Whether the run finished without an unhandled failure.</param>
/// <param name="OutputSummary">A short human-readable summary of the run's outcome.</param>
public sealed record WorkflowRunOutput(string FinalNodeId, bool Succeeded, string? OutputSummary);
