// File: TenantCredentialQuotaStatus.cs
// What ITenantCredentialQuotaReader hands back: the tenant's configured ceiling plus how many
// Allow decisions have already been recorded in the trailing window, so PolicyEvaluatorService
// can compare the two without knowing how either number was computed.

namespace AgentPlatform.CredentialBroker.Application.Models;

/// <summary>A tenant's credential-lease quota and its current usage in the evaluated window.</summary>
/// <param name="MaxLeasesPerHour">
/// The tenant's configured ceiling (<c>tenancy.TenantQuotas.MaxCredentialLeasesPerHour</c>), or
/// <see langword="null"/> if no quota row exists for this tenant at all - treated as "quota
/// exceeded" (fail-closed) by the policy evaluator rather than "no limit."
/// </param>
/// <param name="CurrentCountInWindow">
/// How many Allow decisions this tenant already has recorded in the trailing window being
/// evaluated (counted from the real, insert-only <c>security.CredentialAuditLog</c> table).
/// </param>
public sealed record TenantCredentialQuotaStatus(int? MaxLeasesPerHour, int CurrentCountInWindow);
