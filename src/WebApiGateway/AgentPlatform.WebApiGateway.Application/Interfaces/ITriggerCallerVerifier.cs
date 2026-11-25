// File: ITriggerCallerVerifier.cs
// Database-backed answer to "is this an enabled trigger of a live workflow in this tenant?". Used by the Platform API's
// in-process trigger run starter (InProcessWorkflowRunTrigger) to confine the trigger-scheduler service account to a
// trigger's OWN workflow in its own tenant before any run starts. (It used to also screen HTTP callers whose token subject
// was a trigger id; that path is gone now that trigger runs start in process.) Server-side data, never a token claim.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Confirms a trigger is enabled and belongs to a live workflow of a tenant.</summary>
public interface ITriggerCallerVerifier
{
    /// <summary>Checks whether <paramref name="subjectId"/> is an enabled trigger of a live workflow in <paramref name="tenantId"/>, optionally of one specific workflow.</summary>
    /// <param name="tenantId">The tenant that owns the trigger's workflow (derived server-side).</param>
    /// <param name="subjectId">The trigger id.</param>
    /// <param name="workflowId">The workflow the caller wants to start; null asks only "is this any enabled trigger" (policy-level screening).</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>True only for an enabled trigger whose workflow belongs to <paramref name="tenantId"/>, is not soft-deleted and, when given, is <paramref name="workflowId"/>.</returns>
    /// <param name="allowedTriggerTypes">When given, the trigger's type must be one of these (for example the queue consumer may only act on "Queue" triggers); null accepts any type.</param>
    Task<bool> IsEnabledTriggerAsync(Guid tenantId, Guid subjectId, Guid? workflowId, CancellationToken ct, IReadOnlyCollection<string>? allowedTriggerTypes = null);
}
