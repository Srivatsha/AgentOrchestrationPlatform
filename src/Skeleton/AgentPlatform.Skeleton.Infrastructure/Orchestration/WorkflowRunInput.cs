// File: WorkflowRunInput.cs
// The typed input Durable Task Framework serializes into the orchestration
// instance's history when a run is created, and deserializes back on every replay.
// This is an Infrastructure-only shape (not one of Application's Dtos) because it
// exists purely to satisfy TaskOrchestration<TResult,TInput>'s generic parameter -
// Application's StartRunRequest is mapped into this at the DurableTaskRunService
// boundary.

namespace AgentPlatform.Skeleton.Infrastructure.Orchestration;

/// <summary>The input recorded for one <see cref="WorkflowOrchestration"/> instance.</summary>
/// <param name="WorkflowId">The workflow whose graph this run should execute.</param>
/// <param name="InputPayloadJson">Opaque input payload carried through from the run's caller.</param>
public sealed record WorkflowRunInput(string WorkflowId, string InputPayloadJson);
