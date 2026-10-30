// File: ICallerContextAccessor.cs
// A NEW ambient port this chunk introduces, deliberately modeled on
// AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor and on
// build-projects-service's own identically-named, identically-shaped precedent (see that file's
// header for the full original reasoning, reproduced/adapted here since both chunks hit the exact
// same gap independently).
//
// WHY THIS EXISTS - THE SAME FIXED-SIGNATURE GAP build-projects-service ALREADY FLAGGED FOR
// ARCHITECT REVIEW, HIT AGAIN HERE. component-technical-specification.md §16's
// IQueueWriter.AddItemAsync(queueId, specificContentJson, reference, priority, dueDate) and
// IQueueConsumer.CompleteAsync(itemId, consumerId, outputJson)/FailAsync(itemId, consumerId,
// exceptionMessage) carry no explicit "which human/service principal is calling, for authorization
// purposes" parameter - ClaimNextAsync's own consumerId parameter is a WORKER identity (the thing
// that holds the claim once granted), not a caller identity for IPermissionChecker.HasPermissionAsync
// (tenantId, userId, code), which needs a real userId. Yet this chunk's own Deliverables require a
// real queues.manage check on every one of these four mutations.
//
// Same resolution build-projects-service's CallerContextAccessor.cs already proved: an ambient
// accessor, symmetric with the TenantId one the Multi-Tenancy library already established as this
// platform's sanctioned mechanism for exactly this class of problem - keeps every §16 signature
// byte-identical rather than widening a fixed interface. A judgment call, not an
// Architect-pre-approved decision; called out explicitly in this chunk's completion report for
// confirmation, exactly as build-projects-service's own did.

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Populated once per request/orchestration by whichever host authenticates the caller;
/// read everywhere else this component needs to know who is acting.</summary>
public interface ICallerContextAccessor
{
    /// <summary>
    /// The user id of the caller for the current request or orchestration scope.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if read before the hosting layer has
    /// populated it for this scope - there is no default caller to fall back to.</exception>
    Guid CurrentUserId { get; }
}
