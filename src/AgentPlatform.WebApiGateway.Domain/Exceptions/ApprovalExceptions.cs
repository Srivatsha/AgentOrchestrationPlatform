// File: ApprovalExceptions.cs
// The three failures the Approvals API can report that the Gateway maps to HTTP statuses. They replace
// the single ApprovalsServiceNotYetIntegratedException placeholder (deleted): the Gateway now really
// forwards to the Approvals API, so its answers - not a blanket "unavailable" - decide the response.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>The Approvals API answered 404: no such task for the caller's tenant (identical for another tenant's task).</summary>
public sealed class ApprovalTaskNotFoundException : Exception
{
    /// <summary>Gets the task id that was not found.</summary>
    public string TaskId { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="taskId">The task id.</param>
    public ApprovalTaskNotFoundException(string taskId)
        : base($"Approval task '{taskId}' was not found.")
    {
        TaskId = taskId;
    }
}

/// <summary>The Approvals API answered 403: the caller is neither an assignee nor the override role for this task.</summary>
public sealed class ApprovalNotPermittedException : Exception
{
    /// <summary>Gets the task id.</summary>
    public string TaskId { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="taskId">The task id.</param>
    public ApprovalNotPermittedException(string taskId)
        : base($"You are not an assignee of approval task '{taskId}'.")
    {
        TaskId = taskId;
    }
}

/// <summary>The Approvals API could not be reached or failed; the Gateway reports it as a gateway failure, never as the caller's mistake.</summary>
public sealed class ApprovalsServiceUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="inner">The underlying transport or server failure.</param>
    public ApprovalsServiceUnavailableException(Exception? inner = null)
        : base("The approvals service could not be reached just now. Try again shortly.", inner)
    {
    }
}
