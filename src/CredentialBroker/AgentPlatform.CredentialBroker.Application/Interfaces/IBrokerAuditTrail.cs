// File: IBrokerAuditTrail.cs
// The Broker's port to the shared platform audit (build-connector-credentials part 1b). security.CredentialAuditLog (IAuditLogger) stays as the legacy
// narrow view; THIS port writes the rich record (who called, from where, which process, what was requested and decided) to audit.AuditEvents.
// The Application layer knows nothing of the audit component: Infrastructure implements this over IAuditWriter, and the caller context (remote address,
// token claims, machine) is captured there from the ambient request, so no ASP.NET type reaches this layer.
//
// Two write modes, which is the whole contract of "the event write is part of the decision":
//   required = true    a GRANT. The write must succeed or the lease is not issued: a failure throws (the broker then revokes the backend lease and closes
//                      the lease record), exactly as a failed lease record or credential-audit write already does.
//   required = false   a DENIAL, a failure or a reap. A failed write is logged at Error and counted, never thrown: the denial is still returned.
//   RecordAuthFailureAsync is always non-throwing and coalesces repeats so an unauthenticated flood cannot fill the table.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>What the Broker is reporting.</summary>
public enum BrokerAuditKind
{
    /// <summary>A lease was issued.</summary>
    LeaseGranted,

    /// <summary>A lease request was denied by policy.</summary>
    LeaseDenied,

    /// <summary>A lease could not be issued (backend, record or audit failure).</summary>
    LeaseFailed,

    /// <summary>A lease was revoked by its owner (including an idempotent repeat).</summary>
    LeaseRevoked,

    /// <summary>A revoke was refused: the lease is unknown or belongs to another tenant or client.</summary>
    RevokeDenied,

    /// <summary>The reaper revoked an expired, never-revoked lease.</summary>
    LeaseReaped,

    /// <summary>A run-less probe lease was issued for a connection test.</summary>
    ProbeGranted,

    /// <summary>A probe lease request was denied by policy.</summary>
    ProbeDenied,

    /// <summary>A probe lease could not be issued (backend, record or audit failure).</summary>
    ProbeFailed,

    /// <summary>A queued "is this login in the vault?" check was closed (build-project-connections R3-B3): Present, Absent or Unknown, never a value.</summary>
    VaultChecked,
}

/// <summary>One thing the Broker did, with the facts the audit record needs. No credential value, ever.</summary>
public sealed record BrokerAuditEntry
{
    /// <summary>Gets what happened.</summary>
    public required BrokerAuditKind Kind { get; init; }

    /// <summary>Gets the tenant the event concerns (the token's tenant, or the lease's).</summary>
    public TenantId? TenantId { get; init; }

    /// <summary>Gets the run id, when known. Not a foreign key: an unknown run is still recorded.</summary>
    public RunId? RunId { get; init; }

    /// <summary>Gets the connection test a probe event (or the revoke or reap of a probe lease) concerns. Recorded as the <c>connectionTestId</c> attribute; no foreign key.</summary>
    public Guid? ConnectionTestId { get; init; }

    /// <summary>The relational job a probe lease belongs to (build-connection-wizard W31); recorded as the relationalJobId attribute.</summary>
    public Guid? RelationalJobId { get; init; }

    /// <summary>The email intake cycle a probe lease belongs to (build-email-intake); recorded as the intakeCycleId attribute.</summary>
    public Guid? IntakeCycleId { get; init; }

    /// <summary>The mailbox job a probe lease belongs to (build-email-intake); recorded as the mailboxJobId attribute.</summary>
    public Guid? MailboxJobId { get; init; }

    /// <summary>Gets the scope.</summary>
    public CredentialScope? Scope { get; init; }

    /// <summary>Gets the lease id.</summary>
    public Guid? LeaseId { get; init; }

    /// <summary>Gets the machine-readable reason (a <c>CredentialDenyReason</c> name or a fixed failure code).</summary>
    public string? ReasonCode { get; init; }

    /// <summary>Gets the connection a run lease was for (build-connection-wizard W9). Recorded as the <c>connectionId</c> attribute.</summary>
    public Guid? ConnectionId { get; init; }

    /// <summary>Gets the state of the revision whose host was decided (Draft or Active). Recorded as the <c>revisionState</c> attribute of a probe event.</summary>
    public string? RevisionState { get; init; }

    /// <summary>Gets the host policy outcome (Bound (the credential goes to the connection's own destination), Unbound (a scope no connection references), or the refusal code such as DestinationMismatch<c>hostPolicy</c> attribute.</summary>
    public string? HostPolicy { get; init; }

    /// <summary>Gets, for a probe grant by the ApprovedDestination rule only, whether the Draft revision had an open submission. Recorded as the <c>submitted</c> attribute (a boolean); null for every other event.</summary>
    public bool? Submitted { get; init; }

    /// <summary>
    /// build-project-connections SE-P12: the pair the caller REQUESTED when a project link chose a different pair to issue (then <see cref="Scope"/> holds the ISSUED pair). Recorded as the
    /// <c>requestedTargetType</c> and <c>requestedScopeName</c> attributes; null when no link decided the lease.
    /// </summary>
    public CredentialScope? RequestedScope { get; init; }

    /// <summary>SE-B02: the host-decision purpose of a probe event when it is QueryTest; recorded as the <c>purpose</c> attribute (null for every other probe event).</summary>
    public string? Purpose { get; init; }

    /// <summary>The project link a lease request was decided by (granted or denied after the link was found); recorded as the <c>linkId</c> attribute.</summary>
    public Guid? LinkId { get; init; }

    /// <summary>The link's Approved revision; recorded as the <c>linkRevisionId</c> attribute.</summary>
    public Guid? LinkRevisionId { get; init; }

    /// <summary>The presence check a <see cref="BrokerAuditKind.VaultChecked"/> event concerns; recorded as the <c>checkId</c> attribute.</summary>
    public Guid? PresenceCheckId { get; init; }

    /// <summary>The answer of a presence check (Present, Absent or Unknown); recorded as the <c>result</c> attribute. Never an entry name or path.</summary>
    public string? PresenceResult { get; init; }

    /// <summary>Gets the TTL the caller asked for.</summary>
    public TimeSpan? RequestedTtl { get; init; }

    /// <summary>Gets the TTL that was granted.</summary>
    public TimeSpan? GrantedTtl { get; init; }

    /// <summary>Gets how long the operation took.</summary>
    public TimeSpan? Duration { get; init; }
}

/// <summary>Why a request failed authentication or authorization at the Broker.</summary>
public enum BrokerAuthFailureReason
{
    /// <summary>No bearer token was sent.</summary>
    TokenMissing,

    /// <summary>The token is malformed, has a bad signature, issuer or claims.</summary>
    TokenInvalid,

    /// <summary>The token has expired.</summary>
    TokenExpired,

    /// <summary>The token was minted for another audience.</summary>
    WrongAudience,

    /// <summary>The token is a user token, not a service token.</summary>
    UserToken,

    /// <summary>The service account does not hold the route's permission.</summary>
    PermissionMissing,

    /// <summary>The service account exists but is inactive.</summary>
    AccountInactive,

    /// <summary>No service account has this client id.</summary>
    AccountUnknown,
}

/// <summary>The audit port of the Credential Broker.</summary>
public interface IBrokerAuditTrail
{
    /// <summary>Records a Broker event.</summary>
    /// <param name="entry">The event.</param>
    /// <param name="required">True for a grant: a failed write throws so the caller can fail closed. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the row is durably written (or, for a non-required write, has failed and been logged).</returns>
    /// <exception cref="Exception">When <paramref name="required"/> is true and the write failed.</exception>
    Task RecordAsync(BrokerAuditEntry entry, bool required, CancellationToken cancellationToken = default);

    /// <summary>Records an authentication or authorization failure, coalescing repeats from the same source. Never throws.</summary>
    /// <param name="reason">Why the request was refused.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The request path (no query string).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RecordAuthFailureAsync(BrokerAuthFailureReason reason, string method, string path, CancellationToken cancellationToken = default);
}
