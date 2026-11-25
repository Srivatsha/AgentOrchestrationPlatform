// File: QueueTargetNotFoundException.cs
// Thrown when a Queue trigger names a queue that is not a valid target for its workflow: the queue does not exist, belongs to another tenant, or belongs to another project
// than the workflow. All three are deliberately ONE outcome with ONE message, so a caller can never use the trigger routes to learn that a queue id exists somewhere they
// cannot see (threat note QC3).

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>The queue named by a Queue trigger is missing, foreign or in another project.</summary>
public sealed class QueueTargetNotFoundException : Exception
{
    /// <summary>Creates the exception with the one fixed message.</summary>
    public QueueTargetNotFoundException()
        : base("No such queue in this workflow's project.")
    {
    }
}
