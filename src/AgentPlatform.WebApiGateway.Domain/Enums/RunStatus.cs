// File: RunStatus.cs
// Mirrors ref.RunStatusCodes' eight seeded values exactly (data-model-specification.md §4.1):
// Queued, Dispatched, Running, Paused, Retrying, Completed, Failed, Cancelled. Kept as a closed
// C# enum (rather than a free string) so a typo can never reach the database - the FK to
// ref.RunStatusCodes on execution.RunHistory.Status is the database-level backstop; this is the
// same validation applied before a write is even attempted, matching the pattern
// build-workflow-registry's own EnvironmentName/WorkflowVersionStatus value objects establish.

namespace AgentPlatform.WebApiGateway.Domain.Enums;

/// <summary>The lifecycle status of a run, matching <c>ref.RunStatusCodes</c> exactly.</summary>
public enum RunStatus
{
    /// <summary>Accepted, waiting for dispatch.</summary>
    Queued,

    /// <summary>Handed to the event bus. Not used by this chunk's own dispatch path (which calls
    /// the Durable Task Framework client directly, per the chat decision on record in this
    /// chunk's own SKILL.md), retained only because it is one of the eight seeded, FK-enforced
    /// values a status column may legally hold.</summary>
    Dispatched,

    /// <summary>A Runner is actively executing it.</summary>
    Running,

    /// <summary>Suspended on a human-approval wait.</summary>
    Paused,

    /// <summary>Suspended after a transient failure.</summary>
    Retrying,

    /// <summary>Reached a terminal success node.</summary>
    Completed,

    /// <summary>Reached a terminal failure state.</summary>
    Failed,

    /// <summary>Terminated by an operator or rejection.</summary>
    Cancelled
}
