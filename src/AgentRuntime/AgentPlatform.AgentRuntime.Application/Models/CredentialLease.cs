// File: CredentialLease.cs
// The Application-layer shape of a lease returned by ICredentialBrokerClient - a plain
// projection of build-credential-broker's own CredentialLeaseContract wire shape (RunId,
// TargetType, ScopeName, IssuedAt, ExpiresAt, LeaseId) as seen from this
// component's side of the HTTP boundary. Kept as an Application Model (a "computed view an
// interface returns," per the Project structure convention), not a Domain entity, since it
// carries no behavior of its own here - AgentSession is where the actual lifecycle rules live.

namespace AgentPlatform.AgentRuntime.Application.Models;

using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>What the real Credential Broker returned for a successful lease request.</summary>
/// <param name="LeaseId">The Credential Broker's own identifier for the lease.</param>
/// <param name="RunId">The run the lease was issued for.</param>
/// <param name="Scope">The scope the lease covers.</param>
/// <param name="IssuedAt">When the Broker's backend issued the secret.</param>
/// <param name="ExpiresAt">
/// When the Broker's backend will auto-expire the secret regardless of whether this component
/// ever calls <see cref="Interfaces.ICredentialBrokerClient.RevokeAsync"/> - the defense-in-depth
/// backstop the chaos test in component-technical-specification.md §6 depends on.
/// </param>
/// <param name="Secret">
/// The credential value the Broker delivered with the lease (build-connector-credentials), or null when none was delivered. Redacted in every text and
/// JSON form (see <see cref="LeasedSecret"/>); held in memory for the one call only.
/// </param>
/// <param name="ApprovedServer">WB-F01(b): the normalised host the Broker's host decision approved (relational leases); null when none was reported.</param>
/// <param name="ApprovedPort">WB-F01(b): the port the Broker approved; null when none was reported.</param>
/// <param name="LinkId">build-project-connections SE-P12: the project link whose login was issued (then <paramref name="Scope"/> is the link's frozen pair, not the requested one); null when no link decided the lease.</param>
/// <param name="LinkRevisionId">The Approved link revision the issued pair came from; null when no link decided the lease.</param>
public sealed record CredentialLease(
    Guid LeaseId,
    RunId RunId,
    CredentialScope Scope,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    LeasedSecret? Secret = null,
    string? ApprovedServer = null,
    int? ApprovedPort = null,
    Guid? LinkId = null,
    Guid? LinkRevisionId = null);
