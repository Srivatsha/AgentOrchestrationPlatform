// File: RunExecutionStatus.cs
// The run-level status vocabulary exposed by IRunStatusReader. This is an
// Application-level concept (not Domain) because "a run" - as opposed to "a graph"
// - only exists once something is actually executing a graph; the walking skeleton
// deliberately does not model a Run as a rich Domain entity (that belongs to the
// full Workflow Registry/Agent Runner-Executor build), so this enum is the
// lightest-weight vocabulary that still lets callers distinguish the run states
// this slice can actually produce.

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>Coarse-grained run status, mapped from the underlying Durable Task Framework orchestration status by Infrastructure.</summary>
public enum RunExecutionStatus
{
    /// <summary>The run has been accepted but the orchestration has not yet started processing.</summary>
    Pending,

    /// <summary>The orchestration is actively executing (including while dehydrated between activity calls).</summary>
    Running,

    /// <summary>The orchestration reached a terminal node and finished without error.</summary>
    Completed,

    /// <summary>The orchestration finished with an unhandled failure.</summary>
    Failed
}
