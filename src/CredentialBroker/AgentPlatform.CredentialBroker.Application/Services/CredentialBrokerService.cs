// File: CredentialBrokerService.cs
// The real implementation of ICredentialBroker - see the interface's own header for why its
// signature and Steps text follow component-technical-specification.md §11 (and the two deliberate changes
// build-connector-credentials made to it).
//
// Properties this file is load-bearing for, all checked directly (not assumed) at Architect review:
//   - Audit-before-response: every return statement and every throw in RequestAsync/RevokeAsync
//     is preceded, in program order, by an awaited call to _auditLogger.RecordAsync, WITH TWO
//     DOCUMENTED EXCEPTIONS. (1) A Deny for CredentialDenyReason.RunNotFound structurally
//     cannot be written to security.CredentialAuditLog at all (its RunId column is a real FK
//     to execution.RunHistory, and a RunNotFound decision means no such row exists). (2) A revoke of a lease that does not exist, or one
//     already revoked, changes nothing and writes no row; a foreign revoke attempt IS audited against the lease's own run.
//   - Deny-by-construction: the only way RequestAsync reaches ISecretBackend.IssueAsync at all
//     is through the `if (decision.Result == PolicyDecisionResult.Deny)` branch's early
//     throw NOT being taken - there is no separate "trusted caller" path that skips
//     IPolicyEvaluator, and no retry of a Deny is treated differently from the first attempt
//     (PolicyEvaluatorService re-evaluates real state fresh on every single call).
//   - No credential without a record: the lease record is persisted BEFORE the lease is returned. If that write fails, or the audit write
//     after it fails, the backend lease is revoked (best effort), the record is marked revoked where it exists, and the caller gets a generic
//     CredentialIssuanceFailedException and no credential. This closes VS-11 item (d), the orphaned lease after an audit-write failure.
//   - Platform audit (build-connector-credentials part 1b): next to the legacy security.CredentialAuditLog row, every decision also writes the rich record
//     to audit.AuditEvents through IBrokerAuditTrail. A GRANT's write is REQUIRED (it joins the lease record and the legacy audit write in the fail-closed
//     contract: a failure revokes the backend lease and issues nothing); a DENIAL's, a failure's and a revoke's write is best effort (the denial is still
//     returned, the failure is logged and counted). A RunNotFound denial, which the legacy table cannot hold, IS recorded in the new table (no foreign key).
//   - The secret value never leaves this class except inside the returned CredentialLease. It is not logged, audited or persisted here;
//     log lines carry ids, scope names, exception TYPE names and outcomes only.
//   - Project links (build-project-connections D4, D9 SE-P12): when the policy decision carries a project link, the pair ISSUED is the link revision's frozen pair, not the requested one. The lease
//     record, the legacy security.CredentialAuditLog issuance row and the platform trail then hold the ISSUED pair; the issuance reason text and the trail also carry the link id, the link revision id and
//     (trail) the requested pair, so an investigator can tell whose login a run used. A lease no link decided is issued and audited exactly as before.
//   - Login not in the vault (build-project-connections R3-B5, SE-R05): when the backend raises LoginNotInVaultException (its own not-found answer, after every policy check above passed) the request is denied with
//     CredentialDenyReason.LoginNotInVault, audited before the 403; any other backend failure stays the generic issuance failure.
//   - Revoke is by LeaseId only: the scope, backend lease id and times come from the Broker's own persisted record, never from the caller.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;

using Microsoft.Extensions.Logging;

/// <summary>
/// Composes <see cref="IPolicyEvaluator"/>, <see cref="ISecretBackend"/>, <see cref="ILeaseStore"/> and
/// <see cref="IAuditLogger"/> into the platform's one public credential-lease contract.
/// </summary>
public sealed class CredentialBrokerService : ICredentialBroker
{
    private readonly IPolicyEvaluator _policyEvaluator;
    private readonly ISecretBackend _secretBackend;
    private readonly ILeaseStore _leaseStore;
    private readonly IAuditLogger _auditLogger;
    private readonly IBrokerAuditTrail _auditTrail;
    private readonly CredentialBrokerPolicyOptions _policyOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CredentialBrokerService> _logger;

    /// <summary>
    /// Creates a <see cref="CredentialBrokerService"/> from its collaborators plus TTL policy.
    /// </summary>
    /// <param name="policyEvaluator">Decides Allow/Deny - never bypassed for any caller.</param>
    /// <param name="secretBackend">Issues/revokes the actual secret.</param>
    /// <param name="leaseStore">Persists the lease record before a lease is returned and answers revoke lookups.</param>
    /// <param name="auditLogger">Writes the immutable audit trail, before every response.</param>
    /// <param name="auditTrail">Writes the rich platform audit record (required for a grant, best effort otherwise).</param>
    /// <param name="policyOptions">The configured default/maximum TTL.</param>
    /// <param name="timeProvider">The clock used for RevokedAt timestamps - injected so tests control it.</param>
    /// <param name="logger">Logs failures and refusals (ids and types only, never values).</param>
    public CredentialBrokerService(
        IPolicyEvaluator policyEvaluator,
        ISecretBackend secretBackend,
        ILeaseStore leaseStore,
        IAuditLogger auditLogger,
        IBrokerAuditTrail auditTrail,
        CredentialBrokerPolicyOptions policyOptions,
        TimeProvider timeProvider,
        ILogger<CredentialBrokerService> logger)
    {
        _policyEvaluator = policyEvaluator;
        _secretBackend = secretBackend;
        _leaseStore = leaseStore;
        _auditLogger = auditLogger;
        _auditTrail = auditTrail;
        _policyOptions = policyOptions;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (identical to the interface's own Steps text, restated at the implementation
    /// because this is where each one is actually enforced):
    /// 1. Evaluate policy via IPolicyEvaluator; on Deny, write an audit entry and throw
    ///    CredentialDeniedException - never issue on a Deny regardless of caller retries.
    /// 2. On Allow, issue via ISecretBackend for (tenant, the pair to issue: the project link's frozen pair when the decision carries a link, else the requested scope) with the shortest TTL that covers the expected session duration (the
    ///    caller's requested TTL, clamped to the configured hard maximum). A backend failure is audited best effort and surfaces as the
    ///    generic CredentialIssuanceFailedException.
    /// 3. Clamp the lease's expiry to the requested effective TTL (the backend already takes the shortest of vault grant and request; this
    ///    makes the persisted ExpiresAt hold even for a backend that over-grants - the vault lease then lives on until the reaper or an explicit
    ///    revoke ends it at that time).
    /// 4. Persist the lease record. On failure: revoke the backend lease (best effort), audit if possible, issue nothing.
    /// 5. Write the immutable issuance audit entry, then the REQUIRED platform audit record (audit.AuditEvents, who called and from where). On either
    ///    failure: revoke the backend lease, mark the record revoked, record the failure best effort, issue nothing.
    /// 6. Return the lease (carrying the secret once).
    /// Every denial and failure above also writes a best-effort platform audit record (a failed audit write never changes the denial).
    /// </remarks>
    public async Task<CredentialLease> RequestAsync(CredentialRequest request)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var decision = await _policyEvaluator.EvaluateAsync(request).ConfigureAwait(false);

        if (decision.Result == PolicyDecisionResult.Deny)
        {
            // Audit-before-response: this write completes before the exception ever leaves
            // this method, so a Deny is never observable to the caller without a matching row
            // already present in security.CredentialAuditLog - with ONE deliberate, documented
            // exception: RunNotFound. security.CredentialAuditLog.RunId is a real, enforced
            // FOREIGN KEY REFERENCES execution.RunHistory(RunId) (data-model-specification.md
            // §4.5) - if no such row exists at all, there is no valid RunId this table could
            // ever accept a row against, and attempting the insert would throw a raw
            // DbUpdateException instead of the clean CredentialDeniedException callers depend
            // on. This case is still fully denied, still fail-closed, and still logged (by
            // PolicyEvaluatorService's own ILogger call, made before this method ever sees the
            // decision) - it just cannot also produce a durable, FK-valid audit-table row,
            // because the request was never a real run to begin with. A TenantMismatch denial
            // DOES have a real run row, so it IS audited.
            if (decision.DenyReason != CredentialDenyReason.RunNotFound)
            {
                await _auditLogger.RecordAsync(CredentialAuditEntry.ForDenial(request.RunId, request.Scope, decision.ReasonText)).ConfigureAwait(false);
            }

            // The platform audit record has no foreign key, so it holds EVERY deny reason, RunNotFound included.
            await TryTrailAsync(Entry(BrokerAuditKind.LeaseDenied, request, started, decision.DenyReason.ToString(), hostPolicy: decision.HostPolicy, link: decision.Link)).ConfigureAwait(false);
            throw new CredentialDeniedException(decision.DenyReason, decision.ReasonText);
        }

        var effectiveTtl = ComputeEffectiveTtl(request.RequestedTtl);

        CredentialLease lease;
        CredentialLease? obtained = null;

        // D4: the pair issued is the project link's frozen pair when a link decided the lease; the requested pair stays what the declaration, the binding rule and the approvers saw.
        var issueScope = decision.Link?.IssuedScope ?? request.Scope;
        try
        {
            obtained = await _secretBackend.IssueAsync(request.Caller.TenantId, issueScope, effectiveTtl).ConfigureAwait(false);
            if (obtained.Secret is null)
            {
                // No credential value, no credential: a lease the caller could not use is revoked, not recorded.
                throw new InvalidOperationException("The secret backend issued a lease without a credential value.");
            }

            obtained.AssociateTenant(request.Caller.TenantId);
            obtained.ClampExpiry(obtained.IssuedAt + effectiveTtl);
            lease = obtained;
        }
        catch (LoginNotInVaultException)
        {
            // build-project-connections R3-B5, SE-R05: every policy check has passed, and the backend answered "not found" for the login's entry. Only THIS result (never a timeout, a refusal or an
            // unreadable answer) becomes the LoginNotInVault denial; the denial is audited BEFORE the 403 leaves, like every other denial, and nothing names the entry, the pair or the vault.
            _logger.LogWarning("The login for run {RunId} is not in the vault; the request is denied.", request.RunId);
            // SE-R3-04: the security.CredentialAuditLog denial is written FAIL CLOSED, as the policy-deny path above: if it cannot be written the exception leaves and no 403 is observable without its row.
            // The platform trail below stays best effort.
            await _auditLogger.RecordAsync(CredentialAuditEntry.ForDenial(request.RunId, issueScope, "Denied: the login is not in the vault.")).ConfigureAwait(false);
            await TryTrailAsync(Entry(BrokerAuditKind.LeaseDenied, request, started, CredentialDenyReason.LoginNotInVault.ToString(), hostPolicy: decision.HostPolicy, link: decision.Link)).ConfigureAwait(false);
            throw new CredentialDeniedException(CredentialDenyReason.LoginNotInVault, "The login is not in the vault yet.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The secret backend did not issue a credential for run {RunId}, scope {Scope} ({FailureType}).", request.RunId, request.Scope, ex.GetType().Name);
            if (obtained is not null)
            {
                // The backend issued something this method then could not accept: do not leave it outstanding.
                await RevokeBackendQuietlyAsync(obtained).ConfigureAwait(false);
            }

            await TryAuditAsync(CredentialAuditEntry.ForDenial(request.RunId, issueScope, "Issuance failed: the secret backend did not issue a credential.")).ConfigureAwait(false);
            await TryTrailAsync(Entry(BrokerAuditKind.LeaseFailed, request, started, "BackendFailed", link: decision.Link)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        // The backend never knows about "our" runs (see CredentialLease.cs's header) - this
        // broker associates the lease with its requesting run exactly once, before either the
        // record write or the audit write below can observe it.
        lease.AssociateRun(request.RunId);
        if (decision.Link is { LinkId: { } issuedLinkId, RevisionId: { } issuedRevisionId })
        {
            lease.AssociateLink(issuedLinkId, issuedRevisionId); // SE-P12: returned once so the Runner's delivery audits can name the link.
        }

        if (decision.ApprovedHost is not null && decision.ApprovedPort is { } approvedPort)
        {
            lease.AssociateApprovedDestination(decision.ApprovedHost, approvedPort); // WB-F01(b): returned in the response so the Runner compares it with its own read.
        }

        var record = new LeaseRecord(
            lease.LeaseId, request.RunId, request.Caller.TenantId, lease.Scope, lease.BackendLeaseId, request.Caller.ClientId, lease.IssuedAt, lease.ExpiresAt, RevokedAt: null);
        try
        {
            await _leaseStore.AddAsync(record).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Fail closed: no record means the credential could not be revoked later by id or reaped, so it must not leave this process.
            _logger.LogError(ex, "The lease record for {LeaseId} (run {RunId}) could not be written ({FailureType}); revoking the backend lease and issuing nothing.", lease.LeaseId, request.RunId, ex.GetType().Name);
            await RevokeBackendQuietlyAsync(lease).ConfigureAwait(false);
            await TryAuditAsync(CredentialAuditEntry.ForDenial(request.RunId, lease.Scope, "Issuance failed: the lease record could not be written.")).ConfigureAwait(false);
            await TryTrailAsync(Entry(BrokerAuditKind.LeaseFailed, request, started, "RecordWriteFailed", lease, link: decision.Link)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        // Audit-before-response: this write completes before RequestAsync returns the lease to its own caller.
        try
        {
            // SE-P12: the legacy row holds the ISSUED pair (lease.Scope); with a link, its reason text names the link, its revision and the requested pair (truncated to the column by the logger).
            var issuanceReason = decision.Link is { LinkId: { } auditLinkId, RevisionId: { } auditRevisionId }
                ? $"Link {auditLinkId:N} rev {auditRevisionId:N}; requested {request.Scope}"
                : decision.ReasonText;
            await _auditLogger.RecordAsync(CredentialAuditEntry.ForIssuance(request.RunId, lease.Scope, issuanceReason, lease.IssuedAt, lease.ExpiresAt)).ConfigureAwait(false);

            // The platform audit record joins the fail-closed contract: required, so a failed write falls into the catch below and issues nothing.
            await _auditTrail.RecordAsync(Entry(BrokerAuditKind.LeaseGranted, request, started, null, lease, decision.HostPolicy, decision.Link), required: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // VS-11 (d): an issued lease must not outlive a failed audit write. Revoke it and close its record before reporting the failure.
            _logger.LogError(ex, "The issuance audit write for lease {LeaseId} (run {RunId}) failed ({FailureType}); revoking the lease and issuing nothing.", lease.LeaseId, request.RunId, ex.GetType().Name);
            var revoked = await RevokeBackendQuietlyAsync(lease).ConfigureAwait(false);
            if (revoked)
            {
                await MarkRevokedQuietlyAsync(lease.LeaseId).ConfigureAwait(false);
            }

            await TryTrailAsync(Entry(BrokerAuditKind.LeaseFailed, request, started, "AuditWriteFailed", lease, link: decision.Link)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        return lease;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (identical to the interface's own Steps text, restated at the implementation
    /// because this is where each one is actually enforced):
    /// 1. Load the persisted record by LeaseId. Unknown: NotFound. Issued for another tenant or to another client: audited against the lease's run
    ///    (best effort) and NotFound - the same outcome as unknown, so there is no oracle for lease ids.
    /// 2. An already-revoked record is a no-op success (idempotent revoke).
    /// 3. Rebuild the lease from the RECORD (scope, backend lease id, times, tenant) and ask the backend to revoke it. A failure is logged, not thrown:
    ///    the vault's own TTL and the reaper are the backstops, and the record stays outstanding so the reaper retries.
    /// 4. Write the audit entry (before returning), then mark the record revoked when the backend revoke succeeded. A failed mark is logged only:
    ///    revoking again is harmless and the reaper reconciles it.
    /// </remarks>
    public async Task<RevokeOutcome> RevokeAsync(RevokeRequest request)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var record = await _leaseStore.FindAsync(request.LeaseId).ConfigureAwait(false);
        if (record is null)
        {
            _logger.LogInformation("Revoke refused for lease {LeaseId}: no such lease.", request.LeaseId);
            await TryTrailAsync(new BrokerAuditEntry { Kind = BrokerAuditKind.RevokeDenied, TenantId = request.Caller.TenantId, LeaseId = request.LeaseId, ReasonCode = "LeaseNotFound", Duration = System.Diagnostics.Stopwatch.GetElapsedTime(started) }).ConfigureAwait(false);
            return RevokeOutcome.NotFound;
        }

        if (record.TenantId != request.Caller.TenantId || !string.Equals(record.IssuedToClientId, request.Caller.ClientId, StringComparison.Ordinal))
        {
            _logger.LogWarning("Revoke refused for lease {LeaseId}: the lease belongs to another tenant or client.", request.LeaseId);
            if (record.RunId is { } foreignRun)
            {
                await TryAuditAsync(CredentialAuditEntry.ForDenial(foreignRun, record.Scope, "Revoke refused: the lease is not the caller's.")).ConfigureAwait(false);
            }

            await TryTrailAsync(new BrokerAuditEntry { Kind = BrokerAuditKind.RevokeDenied, TenantId = request.Caller.TenantId, RunId = record.RunId, ConnectionTestId = record.ConnectionTestId, RelationalJobId = record.RelationalJobId, IntakeCycleId = record.IntakeCycleId, MailboxJobId = record.MailboxJobId, Scope = record.Scope, LeaseId = record.LeaseId, ReasonCode = "LeaseNotOwned", Duration = System.Diagnostics.Stopwatch.GetElapsedTime(started) }).ConfigureAwait(false);
            return RevokeOutcome.NotFound;
        }

        if (record.RevokedAt is not null)
        {
            await TryTrailAsync(new BrokerAuditEntry { Kind = BrokerAuditKind.LeaseRevoked, TenantId = record.TenantId, RunId = record.RunId, ConnectionTestId = record.ConnectionTestId, RelationalJobId = record.RelationalJobId, IntakeCycleId = record.IntakeCycleId, MailboxJobId = record.MailboxJobId, Scope = record.Scope, LeaseId = record.LeaseId, ReasonCode = "AlreadyRevoked", Duration = System.Diagnostics.Stopwatch.GetElapsedTime(started) }).ConfigureAwait(false);
            return RevokeOutcome.Revoked;
        }

        var lease = RebuildLease(record);
        var revokedAt = _timeProvider.GetUtcNow();
        var backendRevoked = false;
        string outcomeText;
        try
        {
            await _secretBackend.RevokeAsync(lease).ConfigureAwait(false);
            backendRevoked = true;
            outcomeText = "Backend revocation succeeded.";
        }
        catch (Exception ex)
        {
            // Defense in depth: do not let a backend outage prevent the audit trail from
            // recording that revocation was attempted, and do not throw past this method - the
            // backend's own TTL and the reaper still end the lease, so a failed explicit revoke is a logged warning.
            _logger.LogWarning(ex, "Backend revocation failed for lease {LeaseId} (run {RunId}, {FailureType}); the reaper and the backend TTL remain as backstops.", record.LeaseId, record.RunId, ex.GetType().Name);
            outcomeText = "Backend revocation failed; the reaper and the backend TTL remain as backstops.";
        }

        // Audit-before-response: this write completes before RevokeAsync returns, in both the success and failure branches above. A failure here
        // propagates, leaving the record outstanding so a retry repeats the (idempotent) revoke and writes the row.
        if (record.RunId is { } revokedRun)
        {
            // A probe lease has no run, so no row can be written to the legacy table (its RunId is a foreign key); the platform audit below records it.
            await _auditLogger.RecordAsync(CredentialAuditEntry.ForRevocation(revokedRun, record.Scope, revokedAt, outcomeText)).ConfigureAwait(false);
        }

        await TryTrailAsync(new BrokerAuditEntry { Kind = BrokerAuditKind.LeaseRevoked, TenantId = record.TenantId, RunId = record.RunId, ConnectionTestId = record.ConnectionTestId, RelationalJobId = record.RelationalJobId, IntakeCycleId = record.IntakeCycleId, MailboxJobId = record.MailboxJobId, Scope = record.Scope, LeaseId = record.LeaseId, ReasonCode = backendRevoked ? "Revoked" : "BackendRevokeFailed", Duration = System.Diagnostics.Stopwatch.GetElapsedTime(started) }).ConfigureAwait(false);

        if (backendRevoked)
        {
            await MarkRevokedQuietlyAsync(record.LeaseId).ConfigureAwait(false);
        }

        return RevokeOutcome.Revoked;
    }

    /// <summary>
    /// Clamps a caller-requested TTL to this component's configured policy.
    /// </summary>
    /// <param name="requestedTtl">The caller's requested TTL, or <see langword="null"/> to use the configured default.</param>
    /// <returns>The requested TTL (or the default, if none or a non-positive one was given), never exceeding the configured hard maximum.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If the caller did not request a TTL (or asked for zero or less), start from the configured default.
    /// 2. Otherwise start from whatever the caller requested, even if it is unreasonable.
    /// 3. Clamp the result to the configured hard maximum - a caller cannot request its way
    ///    past this ceiling no matter how large a value it sends.
    /// </remarks>
    private TimeSpan ComputeEffectiveTtl(TimeSpan? requestedTtl)
    {
        var startingTtl = requestedTtl is { } asked && asked > TimeSpan.Zero ? asked : _policyOptions.DefaultTtl;
        return startingTtl > _policyOptions.MaxTtl ? _policyOptions.MaxTtl : startingTtl;
    }

    /// <summary>Rebuilds the backend-facing lease from a persisted record (no secret value: it was never stored).</summary>
    /// <param name="record">The persisted record.</param>
    /// <returns>A lease carrying the record's scope, backend lease id, times, run and tenant.</returns>
    internal static CredentialLease RebuildLease(LeaseRecord record)
    {
        var lease = new CredentialLease(record.LeaseId, record.Scope, record.BackendLeaseId, record.IssuedAt, record.ExpiresAt);
        if (record.RunId is { } runId)
        {
            lease.AssociateRun(runId);
        }

        lease.AssociateTenant(record.TenantId);
        return lease;
    }

    /// <summary>Revokes a just-issued backend lease on a best-effort basis (the fail-closed cleanup paths); never throws.</summary>
    /// <param name="lease">The lease to revoke.</param>
    /// <returns>True when the backend revoke succeeded.</returns>
    private async Task<bool> RevokeBackendQuietlyAsync(CredentialLease lease)
    {
        try
        {
            await _secretBackend.RevokeAsync(lease).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cleanup revoke of lease {LeaseId} failed ({FailureType}); the vault lease lives until its own expiry and the reaper retries it when a record exists.", lease.LeaseId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Marks a lease record revoked; a failure is logged and swallowed (the reaper reconciles it).</summary>
    /// <param name="leaseId">The lease id.</param>
    private async Task MarkRevokedQuietlyAsync(Guid leaseId)
    {
        try
        {
            await _leaseStore.MarkRevokedAsync(leaseId, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Marking lease {LeaseId} revoked failed ({FailureType}); the reaper will reconcile it.", leaseId, ex.GetType().Name);
        }
    }

    /// <summary>Builds the platform audit entry of a lease request.</summary>
    /// <param name="kind">What happened.</param>
    /// <param name="request">The request (tenant, run, scope, requested TTL).</param>
    /// <param name="started">The Stopwatch timestamp taken when the call began.</param>
    /// <param name="reason">The reason code, or null.</param>
    /// <param name="lease">The issued lease when there is one (lease id and granted TTL).</param>
    /// <param name="hostPolicy">The host policy outcome of the decision (Bound, Unbound or a refusal code), or null.</param>
    /// <param name="link">The project link that decided the request (SE-P12), or null. With a pair to issue, the entry's Scope is the ISSUED pair and RequestedScope the requested one.</param>
    /// <returns>The entry.</returns>
    private static BrokerAuditEntry Entry(BrokerAuditKind kind, CredentialRequest request, long started, string? reason, CredentialLease? lease = null, string? hostPolicy = null, ProjectLinkIssue? link = null) => new()
    {
        Kind = kind,
        TenantId = request.Caller.TenantId,
        RunId = request.RunId,
        Scope = lease?.Scope ?? link?.IssuedScope ?? request.Scope,
        RequestedScope = link?.IssuedScope is not null ? request.Scope : null,
        LinkId = link?.LinkId,
        LinkRevisionId = link?.RevisionId,
        LeaseId = lease?.LeaseId,
        ConnectionId = request.ConnectionId,
        HostPolicy = hostPolicy,
        ReasonCode = reason,
        RequestedTtl = request.RequestedTtl,
        GrantedTtl = lease is null ? null : lease.ExpiresAt - lease.IssuedAt,
        Duration = System.Diagnostics.Stopwatch.GetElapsedTime(started),
    };

    /// <summary>Writes a platform audit entry best effort (denials, failures, revokes): a failure is logged by the trail, never thrown.</summary>
    /// <param name="entry">The entry.</param>
    private async Task TryTrailAsync(BrokerAuditEntry entry)
    {
        try
        {
            await _auditTrail.RecordAsync(entry, required: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A platform audit entry ({Kind}) could not be written ({FailureType}).", entry.Kind, ex.GetType().Name);
        }
    }

    /// <summary>Writes an audit row on a best-effort basis (cleanup and failure paths where a second failure must not hide the first); never throws.</summary>
    /// <param name="entry">The row.</param>
    private async Task TryAuditAsync(CredentialAuditEntry entry)
    {
        try
        {
            await _auditLogger.RecordAsync(entry).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A best-effort audit row could not be written ({FailureType}).", ex.GetType().Name);
        }
    }
}
