// File: CredentialLeaseContract.cs
// The wire-level shape of a successful credential-issuance response. Carries exactly what a
// caller needs to later call POST /credentials/revoke (RunId, TargetType, ScopeName,
// BackendLeaseId, IssuedAt, ExpiresAt, LeaseId) - never the underlying secret VALUE itself,
// since this component's own ISecretBackend abstraction hands back a lease reference, not the
// raw credential material (that distinction belongs to whichever component actually opens a
// session with it - Agent Runtime - not this wire contract).

namespace AgentPlatform.CredentialBroker.Api.Contracts;

/// <summary>What the Api returns after a successful <c>POST /credentials</c> request.</summary>
/// <param name="LeaseId">This broker's own identifier for the lease.</param>
/// <param name="RunId">The run the lease was issued for.</param>
/// <param name="TargetType">The scope's target type.</param>
/// <param name="ScopeName">The scope's name.</param>
/// <param name="BackendLeaseId">The backend's own lease identifier - required to revoke later.</param>
/// <param name="IssuedAt">When the backend issued the secret.</param>
/// <param name="ExpiresAt">When the backend will auto-expire the secret.</param>
public sealed record CredentialLeaseContract(
    Guid LeaseId,
    Guid RunId,
    string TargetType,
    string ScopeName,
    string BackendLeaseId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);
