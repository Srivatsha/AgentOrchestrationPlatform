// File: CredentialLeaseRequest.cs
// The Application-layer request shape ICredentialBrokerClient.RequestAsync takes - a plain
// projection of build-credential-broker's own CredentialRequestContract wire shape, as seen from
// this component's side of the HTTP boundary. Mirrors
// AgentPlatform.AgentRuntime.Application.Models.CredentialLeaseRequest.cs. RequestedTtl is always
// null for every call this chunk makes (IAssetReader.GetCredentialAsync's own fixed §17 signature
// carries no TTL parameter) - the field is kept for shape parity with the Broker's own contract and
// so a future caller of this internal model is never surprised by its absence.

namespace AgentPlatform.AssetsService.Application.Models;

using AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>What this component asks the real Credential Broker for.</summary>
/// <param name="RunId">The run this lookup is made on behalf of.</param>
/// <param name="Scope">The target type and scope name being requested.</param>
/// <param name="RequestedTtl">
/// Always <see langword="null"/> for this chunk's own calls, meaning "use the Broker's configured
/// default." The Broker clamps this to its own hard maximum regardless of what is requested here.
/// </param>
public sealed record CredentialLeaseRequest(Guid RunId, CredentialScope Scope, TimeSpan? RequestedTtl);
