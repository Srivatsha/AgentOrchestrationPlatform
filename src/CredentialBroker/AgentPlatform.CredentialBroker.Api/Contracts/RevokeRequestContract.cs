// File: RevokeRequestContract.cs
// The wire-level shape of POST /credentials/revoke (build-connector-credentials). A revoke names ONE thing: the lease id from the issuance response.
// The Broker loads its own persisted record for everything else (scope, backend lease id, times, tenant, owner client), so a caller can no longer
// forge what is revoked. Any other member in the request body (the old contract carried the scope, backend lease id and times) is ignored.

namespace AgentPlatform.CredentialBroker.Api.Contracts;

/// <summary>What a caller sends to <c>POST /credentials/revoke</c>.</summary>
/// <param name="LeaseId">The Broker's lease id from the earlier issuance response.</param>
public sealed record RevokeRequestContract(Guid LeaseId);
