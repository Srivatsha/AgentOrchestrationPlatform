// File: CredentialLease.cs
// The one entity with real behavior in this Domain: a leased, short-TTL credential issued by
// an ISecretBackend. Carries enough state (ExpiresAt, RevokedAt) to answer "is this still
// usable" from wall-clock time alone - the same defense-in-depth property the chaos test in
// component-technical-specification.md §11 depends on: a backend's own TTL must expire a
// lease even if the Broker process that would have called RevokeAsync never runs again.
//
// RunId association: component-technical-specification.md §11's ISecretBackend.IssueAsync
// signature is literally `IssueAsync(CredentialScope scope, TimeSpan ttl)` - the backend never
// receives a RunId, because a real secrets backend (Vault/CyberArk) has no concept of "our"
// runs. But ICredentialBroker.RevokeAsync(CredentialLease lease) takes only the lease, and the
// audit row it must write has a NOT NULL RunId column - so the lease has to carry that
// correlation somewhere. Resolution: RunId starts unset on the object a backend constructs,
// and CredentialBrokerService.RequestAsync (which does know the request's RunId) associates it
// exactly once before the lease is ever handed to the Broker's own caller - see
// CredentialBrokerService.cs's own header for the call site.

namespace AgentPlatform.CredentialBroker.Domain.Entities;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// A short-lived credential lease issued by an <c>ISecretBackend</c>.
/// </summary>
public sealed class CredentialLease
{
    /// <summary>This broker's own identifier for the lease (distinct from the backend's own lease id).</summary>
    public Guid LeaseId { get; }

    /// <summary>What the lease grants access to.</summary>
    public CredentialScope Scope { get; }

    /// <summary>The backend's own identifier for this lease (e.g. Vault's lease_id) - used to call the backend's revoke API.</summary>
    public string BackendLeaseId { get; }

    /// <summary>When the backend issued the underlying secret.</summary>
    public DateTimeOffset IssuedAt { get; }

    /// <summary>
    /// When the backend will auto-expire the secret regardless of whether anyone calls
    /// <c>RevokeAsync</c> - the defense-in-depth backstop this component's checklist requires.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>
    /// The credential value the backend issued, carried to the caller ONCE in the lease response (build-connector-credentials). Set only on a lease
    /// a backend has just issued; a lease rebuilt from the persisted record for revocation or reaping has none (the value is never stored).
    /// <see cref="LeaseSecret"/> prints as a redacted marker.
    /// </summary>
    public LeaseSecret? Secret { get; }

    /// <summary>
    /// The tenant the lease was issued for. Set exactly once by the backend that issued it (it needs the tenant to rebuild the tenant-bound vault
    /// role or secret name when the lease is revoked later) or by the code that rebuilds a lease from its persisted record.
    /// </summary>
    public TenantId? TenantId { get; private set; }

    /// <summary>WB-F01(b): the normalised host name the Broker's host decision approved for this lease (a relational connection's server); not persisted, returned once in the lease response so the Runner can compare it with its own read. Null when no destination applied.</summary>
    public string? ApprovedHost { get; private set; }

    /// <summary>WB-F01(b): the port the Broker's host decision approved; null when no destination applied.</summary>
    public int? ApprovedPort { get; private set; }

    /// <summary>build-project-connections SE-P12: the project link whose login this lease issued (the lease's <see cref="Scope"/> is then the link's frozen pair, not the requested pair); not persisted, returned once so the Runner's delivery audit can name it. Null for a lease no link decided.</summary>
    public Guid? LinkId { get; private set; }

    /// <summary>build-project-connections SE-P12: the Approved link revision the issued pair came from; null for a lease no link decided.</summary>
    public Guid? LinkRevisionId { get; private set; }

    /// <summary>Records the project link and revision that chose the issued pair (SE-P12). Not persisted.</summary>
    /// <param name="linkId">The link.</param>
    /// <param name="revisionId">The Approved revision of that link.</param>
    public void AssociateLink(Guid linkId, Guid revisionId)
    {
        LinkId = linkId;
        LinkRevisionId = revisionId;
    }

    /// <summary>When this lease was explicitly revoked, or <see langword="null"/> if it hasn't been (yet).</summary>
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>
    /// The run this lease was issued for. Unset (<see langword="null"/>) on the object an
    /// <c>ISecretBackend</c> implementation constructs (the backend's own interface never
    /// receives a RunId - see this file's header); set exactly once by
    /// <see cref="AssociateRun"/> before the lease leaves <c>CredentialBrokerService</c>.
    /// </summary>
    public RunId? RunId { get; private set; }

    /// <summary>
    /// Creates a new, unrevoked, not-yet-run-associated <see cref="CredentialLease"/>. Called
    /// by an <see cref="Application.Interfaces.ISecretIssuer"/> implementation at issuance time.
    /// </summary>
    /// <param name="leaseId">This broker's own identifier for the lease.</param>
    /// <param name="scope">What the lease grants access to.</param>
    /// <param name="backendLeaseId">The backend's own identifier for the underlying secret lease.</param>
    /// <param name="issuedAt">When the backend issued the secret.</param>
    /// <param name="expiresAt">
    /// When the backend will auto-expire the secret. Must be strictly after
    /// <paramref name="issuedAt"/> - a lease that is already expired the moment it's issued
    /// would defeat the TTL backstop's entire purpose.
    /// </param>
    /// <param name="secret">The issued credential value, when the backend has one to deliver (null for a lease rebuilt from its persisted record).</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="backendLeaseId"/> is
    /// empty, or when <paramref name="expiresAt"/> does not fall strictly after
    /// <paramref name="issuedAt"/>.</exception>
    public CredentialLease(
        Guid leaseId,
        CredentialScope scope,
        string backendLeaseId,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        LeaseSecret? secret = null)
    {
        if (string.IsNullOrWhiteSpace(backendLeaseId))
        {
            throw new ArgumentException("BackendLeaseId must be provided.", nameof(backendLeaseId));
        }

        if (expiresAt <= issuedAt)
        {
            throw new ArgumentException("ExpiresAt must be strictly after IssuedAt.", nameof(expiresAt));
        }

        LeaseId = leaseId;
        Scope = scope;
        BackendLeaseId = backendLeaseId;
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        Secret = secret;
    }

    /// <summary>
    /// Brings the expiry forward to <paramref name="latest"/> when the backend granted a longer life than the Broker allows (the Broker's hard
    /// maximum or the caller's requested TTL). Never extends: a later <paramref name="latest"/> changes nothing. The backend lease itself still
    /// lives to its own end, so the persisted ExpiresAt (this value) is when the Broker's reaper revokes it.
    /// </summary>
    /// <param name="latest">The latest expiry the Broker accepts.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="latest"/> is not after the issue time (nothing could be left of the lease).</exception>
    public void ClampExpiry(DateTimeOffset latest)
    {
        if (latest <= IssuedAt)
        {
            throw new ArgumentException("The clamped expiry must be after the issue time.", nameof(latest));
        }

        if (latest < ExpiresAt)
        {
            ExpiresAt = latest;
        }
    }

    /// <summary>Records the destination the host decision approved (WB-F01(b)), so the response can return it. Not persisted.</summary>
    /// <param name="host">The normalised host name.</param>
    /// <param name="port">The port.</param>
    public void AssociateApprovedDestination(string host, int port)
    {
        ApprovedHost = host;
        ApprovedPort = port;
    }

    /// <summary>Associates the tenant the lease belongs to, once. Re-associating the same tenant is a no-op; a different tenant is refused.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <exception cref="InvalidOperationException">The lease already belongs to a different tenant.</exception>
    public void AssociateTenant(TenantId tenantId)
    {
        if (TenantId is { } existing && existing != tenantId)
        {
            throw new InvalidOperationException($"CredentialLease {LeaseId} already belongs to a different tenant.");
        }

        TenantId = tenantId;
    }

    /// <summary>
    /// Whether this lease is still usable as of <paramref name="asOf"/> - never explicitly
    /// revoked, and not yet past its TTL.
    /// </summary>
    /// <param name="asOf">The instant to evaluate against (injected, not <see cref="DateTimeOffset.UtcNow"/>, so callers control the clock in tests).</param>
    /// <returns><see langword="true"/> if the lease is neither revoked nor TTL-expired at <paramref name="asOf"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If RevokedAt is set and is at-or-before asOf, the lease is inactive (explicit revocation).
    /// 2. Otherwise, if asOf is at-or-after ExpiresAt, the lease is inactive (TTL expiry -
    ///    this is the check a real backend performs independently of the Broker process).
    /// 3. Otherwise the lease is still active.
    /// </remarks>
    public bool IsActive(DateTimeOffset asOf)
    {
        if (RevokedAt is { } revokedAt && revokedAt <= asOf)
        {
            return false;
        }

        return asOf < ExpiresAt;
    }

    /// <summary>
    /// Marks this lease as explicitly revoked at <paramref name="revokedAt"/>. Idempotent -
    /// revoking an already-revoked lease keeps the earlier timestamp rather than overwriting it,
    /// since the earliest revocation is the one that actually mattered operationally.
    /// </summary>
    /// <param name="revokedAt">When the revocation happened.</param>
    public void MarkRevoked(DateTimeOffset revokedAt)
    {
        RevokedAt ??= revokedAt;
    }

    /// <summary>
    /// Associates this lease with the run it was issued for. Called exactly once, by
    /// <c>CredentialBrokerService.RequestAsync</c>, immediately after an
    /// <see cref="Application.Interfaces.ISecretIssuer"/> returns the freshly issued lease -
    /// see this file's header for why the backend itself never sets this.
    /// </summary>
    /// <param name="runId">The run this lease was issued for.</param>
    /// <exception cref="InvalidOperationException">Thrown if this lease is already associated with a run - re-association would silently corrupt audit correlation for whichever run loses the race.</exception>
    public void AssociateRun(RunId runId)
    {
        if (RunId is not null)
        {
            throw new InvalidOperationException($"CredentialLease {LeaseId} is already associated with run {RunId}.");
        }

        RunId = runId;
    }
}
