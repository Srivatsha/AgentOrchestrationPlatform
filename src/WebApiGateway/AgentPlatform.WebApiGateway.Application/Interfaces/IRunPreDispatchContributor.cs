// File: IRunPreDispatchContributor.cs
// A narrow, host-neutral hook in the ONE run-start path (WorkflowRunService.StartRunAsync): an in-process caller may hand the start an optional contributor, which the
// start path invokes AFTER the run row is inserted and committed and BEFORE the orchestration is claimed for dispatch. It exists so a caller can write something that must
// exist before the workflow's first activity can run, and that can only be written once the run row exists (a foreign key to execution.RunHistory). The first user is the
// queue consumer's email attachment grant (build-queue-consumer, threat note queue-consumer.md QC26 to QC31).
//
// Contract: the contributor sees ids only (tenant, run, workflow); if it throws, the start path cancels the still-Queued run (nothing is ever dispatched) and rethrows, so a failed
// contributor means "no run started". It carries no email, queue or host type. It is never reachable from HTTP: the start-run controller never sets it, and an architecture test
// (StartRunRequestRunIdArchitectureTests) pins that only TriggeredRunStarter constructs a StartRunRequest with one.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>The ids a pre-dispatch contributor is given. Never the input payload.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="RunId">The run, whose row already exists (status Queued).</param>
/// <param name="WorkflowId">The workflow the run executes.</param>
public sealed record RunPreDispatchContext(Guid TenantId, Guid RunId, Guid WorkflowId);

/// <summary>Does work that must exist before a new run is dispatched.</summary>
public interface IRunPreDispatchContributor
{
    /// <summary>Runs after the run row exists and before the run is claimed for dispatch.</summary>
    /// <param name="context">The ids of the run about to be dispatched.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>A task that completes when the run may be dispatched.</returns>
    /// <exception cref="RunPreDispatchRefusedException">The run must not start and its caller should treat the attempt as failed (fixed reason code).</exception>
    /// <exception cref="RunPreDispatchDeferredException">The run must not start but the attempt is not the run's fault; the caller gives the work back without consuming a retry.</exception>
    /// <exception cref="UnauthorizedAccessException">The acting account lacks the permission the contributor needs; treated as a deferral by the caller.</exception>
    Task BeforeDispatchAsync(RunPreDispatchContext context, CancellationToken cancellationToken);
}

/// <summary>A contributor refused: the run does not start and the attempt counts as failed.</summary>
public sealed class RunPreDispatchRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reasonCode">The fixed reason code (audited; never free text).</param>
    public RunPreDispatchRefusedException(string reasonCode)
        : base("A pre-dispatch contributor refused the run: " + reasonCode) => ReasonCode = reasonCode;

    /// <summary>The fixed reason code.</summary>
    public string ReasonCode { get; }
}

/// <summary>A contributor could not complete for a reason outside the run: the run does not start and the work is given back without a retry.</summary>
public sealed class RunPreDispatchDeferredException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reasonCode">The fixed reason code (audited; never free text).</param>
    public RunPreDispatchDeferredException(string reasonCode)
        : base("A pre-dispatch contributor deferred the run: " + reasonCode) => ReasonCode = reasonCode;

    /// <summary>The fixed reason code.</summary>
    public string ReasonCode { get; }
}
