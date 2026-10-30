// File: CredentialLease.cs
// The exact return type of IAssetReader.GetCredentialAsync (component-technical-specification.md
// §17's "Core contracts" block) - a plain projection of build-credential-broker's own
// CredentialLeaseContract wire shape (LeaseId, RunId, TargetType, ScopeName, BackendLeaseId,
// IssuedAt, ExpiresAt), as seen from this component's side of the HTTP boundary. Mirrors
// AgentPlatform.AgentRuntime.Application.Models.CredentialLease.cs. Returned to
// GetCredentialAsync's own caller unchanged, per this chunk's Deliverables - this service never
// inspects or mutates the lease beyond handing it back.

namespace AgentPlatform.AssetsService.Application.Models;

using AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>What the real Credential Broker returned for a successful lease request.</summary>
/// <param name="LeaseId">The Credential Broker's own identifier for the lease.</param>
/// <param name="RunId">The run the lease was issued for.</param>
/// <param name="Scope">The scope the lease covers.</param>
/// <param name="BackendLeaseId">The Broker's backend (Vault/CyberArk, or its dev stand-in) lease identifier.</param>
/// <param name="IssuedAt">When the Broker's backend issued the secret.</param>
/// <param name="ExpiresAt">
/// When the Broker's backend will auto-expire the secret - the defense-in-depth backstop
/// component-technical-specification.md §11 describes, since this service never calls a revoke
/// endpoint of its own (see ICredentialBrokerClient.cs's header).
/// </param>
public sealed record CredentialLease(
    Guid LeaseId,
    Guid RunId,
    CredentialScope Scope,
    string BackendLeaseId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);
