// File: RevokeModels.cs
// The input and outcome of ICredentialBroker.RevokeAsync (build-connector-credentials). A revoke names ONE thing, the lease id; scope, backend lease
// id and times are loaded from the Broker's own record, never accepted from the caller (the old contract rebuilt the lease from the request body,
// which was forgeable).

namespace AgentPlatform.CredentialBroker.Application.Models;

/// <summary>A request to revoke one lease.</summary>
/// <param name="LeaseId">The Broker's lease id from the earlier issuance response.</param>
/// <param name="Caller">The authenticated service caller; must be the client the lease was issued to, for the lease's own tenant.</param>
public sealed record RevokeRequest(Guid LeaseId, BrokerCaller Caller);

/// <summary>How a revoke request ended.</summary>
public enum RevokeOutcome
{
    /// <summary>The lease is revoked (now, or already was: revoking twice is a no-op).</summary>
    Revoked,

    /// <summary>No such lease for this caller. An unknown lease and another tenant's or client's lease give this same outcome (no oracle).</summary>
    NotFound,
}
