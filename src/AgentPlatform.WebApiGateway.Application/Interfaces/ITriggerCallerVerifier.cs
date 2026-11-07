// File: ITriggerCallerVerifier.cs
// Interim, database-backed answer to "is this caller a registered, enabled trigger of this tenant?".
// A fired trigger has no human persona: the Registry Worker presents a token whose subject is the
// trigger id. Until build-identity-provider adds the allow-listed service client with an
// acting-tenant value (spec section 20 Decisions), the Gateway admits that caller for run start ONLY,
// and only after confirming the subject really is an enabled trigger of a workflow in the token's
// tenant. This is server-side data, never a token role claim.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Confirms a token subject is an enabled trigger belonging to the caller's tenant.</summary>
public interface ITriggerCallerVerifier
{
    /// <summary>Checks whether <paramref name="subjectId"/> is an enabled trigger of a workflow in <paramref name="tenantId"/>.</summary>
    /// <param name="tenantId">The ambient tenant resolved from the validated token.</param>
    /// <param name="subjectId">The token's <c>sub</c> value.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>True only for an enabled trigger whose workflow belongs to <paramref name="tenantId"/>.</returns>
    Task<bool> IsEnabledTriggerAsync(Guid tenantId, Guid subjectId, CancellationToken ct);
}
