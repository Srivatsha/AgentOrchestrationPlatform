// File: ITriggeredRunStarter.cs
// THE one path for runs that start because a trigger (not a person) asked: cron, webhook and queue items all come through it. It wraps
// IWorkflowRunService.StartRunAsync, so the tenant run quota, the run-start gate and the promoted-version rule apply to every one of them, and it
// adds what every triggered start needs: the acting service principal's permission, confinement of the start to the trigger's own workflow and tenant,
// and an idempotency reservation so a retry of the same occurrence never starts a second run.
//
// It holds no host or machine assumption (ADR 0005, finding F4): it takes ids, an input document, an idempotency key and the acting service account, and
// returns a run id. Where the run later executes is not its business, which is what lets a future run request and machine claim plug in here.
// The implementation is host composition (it crosses Identity, Multi-Tenancy and the Gateway), see PlatformApi/InProcess/TriggeredRunStarter.cs.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>The acting service account of a triggered start: who the permission check is made for and who is named in the log.</summary>
/// <param name="ServiceAccountId">The registered service account id (tenancy.ServiceAccounts).</param>
/// <param name="ClientId">The account's client id (for example "queue-consumer"); used in log lines only.</param>
public sealed record TriggeredRunActor(Guid ServiceAccountId, string ClientId);

/// <summary>Everything one triggered start needs.</summary>
/// <param name="TenantId">The tenant that owns the trigger's workflow, derived server-side (never client supplied).</param>
/// <param name="WorkflowId">The workflow to run; its promoted version for the served environment executes.</param>
/// <param name="TriggerId">The trigger that fired; must be an enabled trigger of THIS workflow in THIS tenant.</param>
/// <param name="InputPayloadJson">The run input, a JSON document.</param>
/// <param name="IdempotencyKey">A key that is the same for every attempt to start the same occurrence (hashed before it is stored).</param>
/// <param name="Actor">The acting service account.</param>
/// <param name="ReservedRunId">An optional pre-assigned run id (the queue consumer links the item to it first); null generates one.</param>
/// <param name="PreDispatch">An optional hook run after the run row exists and before dispatch (the queue consumer's email attachment grant); null for cron and webhook starts.</param>
public sealed record TriggeredRunStart(
    Guid TenantId,
    Guid WorkflowId,
    Guid TriggerId,
    string InputPayloadJson,
    string IdempotencyKey,
    TriggeredRunActor Actor,
    Guid? ReservedRunId = null,
    IRunPreDispatchContributor? PreDispatch = null);

/// <summary>The outcome of a triggered start that did not throw.</summary>
/// <param name="RunId">The run that was started, or that an earlier attempt of the same occurrence already started.</param>
/// <param name="AlreadyStarted">True when an earlier attempt had already started the run and nothing new was started.</param>
public sealed record TriggeredRunStartResult(Guid RunId, bool AlreadyStarted);

/// <summary>Raised when another attempt for the same occurrence is still starting; the caller releases the occurrence and retries later.</summary>
public sealed class TriggeredRunInFlightException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was in flight.</param>
    public TriggeredRunInFlightException(string message)
        : base(message)
    {
    }
}

/// <summary>Starts a run on behalf of a trigger through the one shared path.</summary>
public interface ITriggeredRunStarter
{
    /// <summary>Starts (or recognises the already started) run for one trigger occurrence.</summary>
    /// <param name="start">What to start.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <returns>The run id and whether it already existed.</returns>
    /// <exception cref="UnauthorizedAccessException">The acting account lacks <c>svc.runs.start-for-trigger</c>, or the trigger is not an enabled trigger of this workflow in this tenant.</exception>
    /// <exception cref="TriggeredRunInFlightException">A concurrent attempt for the same occurrence is still starting.</exception>
    /// <exception cref="Domain.Exceptions.RunQuotaExceededException">The tenant's active-run quota is full.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowNotPromotedException">The workflow has no promoted version for the served environment.</exception>
    Task<TriggeredRunStartResult> StartAsync(TriggeredRunStart start, CancellationToken cancellationToken = default);
}
