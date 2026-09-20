// File: RevokeRequestContract.cs
// The wire-level shape of a POST /credentials/revoke request - carries exactly the fields a
// CredentialLeaseContract handed back, round-tripped so the endpoint can reconstruct the
// Domain CredentialLease object ICredentialBroker.RevokeAsync requires (including its
// RunId association - see CredentialLease.cs's header for why the lease itself must carry that).

namespace AgentPlatform.CredentialBroker.Api.Contracts;

/// <summary>What a caller POSTs to close out a previously issued lease.</summary>
/// <param name="LeaseId">The lease id from the original <see cref="CredentialLeaseContract"/>.</param>
/// <param name="RunId">The run the lease was issued for.</param>
/// <param name="TargetType">The scope's target type.</param>
/// <param name="ScopeName">The scope's name.</param>
/// <param name="BackendLeaseId">The backend's own lease identifier.</param>
/// <param name="IssuedAt">When the backend issued the secret.</param>
/// <param name="ExpiresAt">When the backend will auto-expire the secret.</param>
public sealed record RevokeRequestContract(
    Guid LeaseId,
    Guid RunId,
    string TargetType,
    string ScopeName,
    string BackendLeaseId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);
