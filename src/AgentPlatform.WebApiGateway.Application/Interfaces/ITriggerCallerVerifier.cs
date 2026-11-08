// File: ITriggerCallerVerifier.cs
// Interim, database-backed answer to "is this caller a registered, enabled trigger of this tenant?".
// A fired trigger has no human persona: the Registry Worker presents a token whose subject is the
// trigger id. Until build-identity-provider adds the allow-listed service client with an
// acting-tenant value (spec section 20 Decisions), the Gateway admits that caller for run start ONLY
// (never rerun), only after confirming the subject really is an enabled trigger of a live workflow in
// the token's tenant, and only for that trigger's own workflow. Server-side data, never a token role claim.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Confirms a token subject is an enabled trigger belonging to the caller's tenant.</summary>
public interface ITriggerCallerVerifier
{
    /// <summary>Checks whether <paramref name="subjectId"/> is an enabled trigger of a live workflow in <paramref name="tenantId"/>, optionally of one specific workflow.</summary>
    /// <param name="tenantId">The ambient tenant resolved from the validated token.</param>
    /// <param name="subjectId">The token's <c>sub</c> value.</param>
    /// <param name="workflowId">The workflow the caller wants to start; null asks only "is this any enabled trigger" (policy-level screening).</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>True only for an enabled trigger whose workflow belongs to <paramref name="tenantId"/>, is not soft-deleted and, when given, is <paramref name="workflowId"/>.</returns>
    Task<bool> IsEnabledTriggerAsync(Guid tenantId, Guid subjectId, Guid? workflowId, CancellationToken ct);
}
