// File: LeaseReaperService.cs
// The lease reaper (build-connector-credentials): a periodic sweep that revokes every issued lease that is past its ExpiresAt and was never revoked
// (the runner crashed, the revoke call failed, or the vault lease outlived the Broker's accepted lifetime). It closes the loop on "no credential is
// ever unrevocable": the persisted record makes every issued lease findable, and this sweep ends the ones nobody closed.
//
// Concurrency: no lock is taken. Every step is idempotent (a vault revoke of an already-revoked lease is a no-op, MarkRevoked keeps the earliest
// timestamp), so two Broker instances sweeping at once only repeat harmless work. A SQL application lease would reduce that repetition but is not
// needed for correctness, and the Broker does not take on the Coordination library for it.
//
// Failing records (CC-F05): the record is marked revoked IMMEDIATELY after the backend revoke succeeds; the legacy audit row and the platform audit event are
// written afterwards, best effort, so a failing audit write can never keep a revoked lease at the head of every sweep. A record whose backend revoke (or mark)
// fails is given an attempt count and a next-attempt time (exponential back-off from one minute, capped at one hour), and the batch is ordered by attempts then
// expiry, so records that keep failing neither starve nor repeat ahead of newer expired leases. The error log and the backend's own lease TTL remain the
// backstops for the failing record itself.
// No value is ever logged: lines carry lease and run ids, scope names and exception type names only.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.Extensions.Logging;

/// <summary>Revokes expired, never-revoked lease records.</summary>
public sealed class LeaseReaperService : ILeaseReaper
{
    private static readonly TimeSpan BackoffBase = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BackoffMax = TimeSpan.FromHours(1);

    private readonly ILeaseStore _leaseStore;
    private readonly ISecretBackend _secretBackend;
    private readonly IAuditLogger _auditLogger;
    private readonly IBrokerAuditTrail _auditTrail;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LeaseReaperService> _logger;

    /// <summary>Creates the reaper.</summary>
    /// <param name="leaseStore">Lists outstanding expired records and marks them revoked.</param>
    /// <param name="secretBackend">Revokes the lease at the vault.</param>
    /// <param name="auditLogger">Records each revocation (legacy narrow view).</param>
    /// <param name="auditTrail">Records each reap in the platform audit (the system principal; best effort).</param>
    /// <param name="timeProvider">The clock (injected so tests control expiry).</param>
    /// <param name="logger">Logs failures (ids and types only).</param>
    public LeaseReaperService(ILeaseStore leaseStore, ISecretBackend secretBackend, IAuditLogger auditLogger, IBrokerAuditTrail auditTrail, TimeProvider timeProvider, ILogger<LeaseReaperService> logger)
    {
        _auditTrail = auditTrail;
        _leaseStore = leaseStore;
        _secretBackend = secretBackend;
        _auditLogger = auditLogger;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. List up to batchSize records with ExpiresAt at or before now, no RevokedAt and no pending back-off, fewest failed attempts first, then oldest.
    /// 2. For each: rebuild the lease from the record and revoke it at the backend; then mark the record revoked at once. A failure of either is logged, counted
    ///    against the record (attempts + 1, next attempt after an exponential back-off) and the record stays outstanding.
    /// 3. Only after the record is closed, write the legacy audit row and the platform audit event, each best effort (a failure is logged and changes nothing).
    /// 4. Return how many records were revoked and closed in this sweep.
    /// </remarks>
    public async Task<int> ReapExpiredAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var expired = await _leaseStore.ListExpiredUnrevokedAsync(now, batchSize).ConfigureAwait(false);
        var closed = 0;
        foreach (var record in expired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _secretBackend.RevokeAsync(CredentialBrokerService.RebuildLease(record)).ConfigureAwait(false);
                await _leaseStore.MarkRevokedAsync(record.LeaseId, now).ConfigureAwait(false);
                closed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The reaper could not close expired lease {LeaseId} (run {RunId}, attempt {Attempt}, {FailureType}); it backs off before the next try.", record.LeaseId, record.RunId, record.ReapAttempts + 1, ex.GetType().Name);
                await BackOffQuietlyAsync(record, now).ConfigureAwait(false);
                continue;
            }

            // The record is closed. The audit writes are best effort: neither can put it back at the head of a sweep.
            try
            {
                if (record.RunId is { } run)
                {
                    await _auditLogger.RecordAsync(CredentialAuditEntry.ForRevocation(run, record.Scope, now, "Reaped after expiry: backend revocation succeeded.")).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The legacy audit row of reaped lease {LeaseId} could not be written ({FailureType}); the lease is revoked.", record.LeaseId, ex.GetType().Name);
            }

            try
            {
                await _auditTrail.RecordAsync(
                    new BrokerAuditEntry { Kind = BrokerAuditKind.LeaseReaped, TenantId = record.TenantId, RunId = record.RunId, ConnectionTestId = record.ConnectionTestId, RelationalJobId = record.RelationalJobId, IntakeCycleId = record.IntakeCycleId, MailboxJobId = record.MailboxJobId, Scope = record.Scope, LeaseId = record.LeaseId, ReasonCode = "Expired" },
                    required: false,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The platform audit event of reaped lease {LeaseId} could not be written ({FailureType}); the lease is revoked.", record.LeaseId, ex.GetType().Name);
            }
        }

        if (closed > 0)
        {
            _logger.LogInformation("The lease reaper revoked {Count} expired lease(s).", closed);
        }

        return closed;
    }

    /// <summary>Records a failed reap against the record: attempts + 1 and a next-attempt time that doubles from one minute up to one hour; never throws.</summary>
    /// <param name="record">The record that failed.</param>
    /// <param name="now">The sweep time.</param>
    private async Task BackOffQuietlyAsync(LeaseRecord record, DateTimeOffset now)
    {
        var minutes = Math.Min(BackoffMax.TotalMinutes, BackoffBase.TotalMinutes * Math.Pow(2, Math.Min(record.ReapAttempts, 16)));
        try
        {
            await _leaseStore.RecordReapFailureAsync(record.LeaseId, now.AddMinutes(minutes)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The reap back-off of lease {LeaseId} could not be recorded ({FailureType}).", record.LeaseId, ex.GetType().Name);
        }
    }
}
