// File: IWorkflowRunCanceller.cs
// The cancel and run-again seams of the Gateway (component-technical-specification.md section 22).
// The signatures are the ones fixed in that section. The Gateway only ever depends on these two
// interfaces; the fact that cancellation is a Durable Task event is known only to Infrastructure
// (DIP), and the Gateway never calls the Credential Broker or Runtime - cleanup runs in the
// execution plane.

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Asks the Runner to end a run cooperatively.</summary>
public interface IWorkflowRunCanceller
{
    /// <summary>Requests cancellation of a run.</summary>
    /// <param name="runId">The run to cancel.</param>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="requestedBy">The caller's validated user id (never a request field).</param>
    /// <param name="reason">Optional free text, at most 500 characters.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">No such run for this tenant (identical for another tenant's run).</exception>
    /// <exception cref="Domain.Exceptions.RunAlreadyTerminalException">The run has already finished.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Confirm the run belongs to the caller's tenant (reading it also reconciles its status).
    /// 2. Refuse a terminal run with RunAlreadyTerminalException.
    /// 3. Record the request in execution.RunCancellationRequests. A repeat records nothing new.
    /// 4. A run still Queued (no orchestration instance yet) is cancelled directly, by the same
    ///    conditional update the starter uses to claim it, so exactly one of them wins.
    /// 5. Otherwise raise the "RunCancelRequested" event through the task hub. If the instance is
    ///    not there yet (the starter claimed the run but has not finished creating it), the starter's
    ///    own post-dispatch check delivers the signal, so a cancel is never lost.
    /// </remarks>
    Task RequestCancelAsync(RunId runId, TenantId tenantId, UserId requestedBy, string? reason, CancellationToken cancellationToken);
}

/// <summary>Starts a new run from an earlier one.</summary>
public interface IWorkflowRunRerunner
{
    /// <summary>Starts a new run with the source run's original input, on the workflow's currently promoted version.</summary>
    /// <param name="sourceRunId">The run to repeat.</param>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="startedByUserId">The authenticated user re-running (validated sub claim); recorded as the new run's starter for usage attribution. Null leaves the new run without a starter.</param>
    /// <returns>The new run's id.</returns>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">No such run for this tenant.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowNotPromotedException">The workflow has no promoted version.</exception>
    /// <remarks>Never edits the source run. The new run records RerunOfRunId.</remarks>
    Task<RunId> RerunAsync(RunId sourceRunId, TenantId tenantId, CancellationToken cancellationToken, Guid? startedByUserId = null);
}
