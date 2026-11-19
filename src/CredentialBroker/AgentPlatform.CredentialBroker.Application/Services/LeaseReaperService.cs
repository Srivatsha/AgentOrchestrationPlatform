// File: LeaseReaperService.cs
// The lease reaper (build-connector-credentials): a periodic sweep that revokes every issued lease that is past its ExpiresAt and was never revoked
// (the runner crashed, the revoke call failed, or the vault lease outlived the Broker's accepted lifetime). It closes the loop on "no credential is
// ever unrevocable": the persisted record makes every issued lease findable, and this sweep ends the ones nobody closed.
//
// Concurrency: no lock is taken. Every step is idempotent (a vault revoke of an already-revoked lease is a no-op, MarkRevoked keeps the earliest
// timestamp), so two Broker instances sweeping at once only repeat harmless work. A SQL application lease would reduce that repetition but is not
// needed for correctness, and the Broker does not take on the Coordination library for it.
//
// Known limit, stated honestly: records are taken oldest-expiry first, up to the batch size, per sweep. A record whose backend revoke fails every
// time (for example a malformed backend lease id) is retried at the head of each sweep and logged at Error; with more such records than the batch
// size, newer expired records wait behind them until an operator clears the cause. The error log and the backend's own lease TTL are the backstops.
// No value is ever logged: lines carry lease and run ids, scope names and exception type names only.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.Extensions.Logging;

/// <summary>Revokes expired, never-revoked lease records.</summary>
public sealed class LeaseReaperService : ILeaseReaper
{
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
    /// 1. List up to batchSize records with ExpiresAt at or before now and no RevokedAt, oldest first.
    /// 2. For each: rebuild the lease from the record and revoke it at the backend. A failure is logged and the record stays outstanding for the next sweep.
    /// 3. Write the revocation audit row; a failure is logged and the record stays outstanding (the next sweep repeats the idempotent revoke).
    /// 4. Mark the record revoked. A failure is logged; the next sweep repeats the idempotent work.
    /// 5. Return how many records were revoked and closed in this sweep.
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
                if (record.RunId is { } run)
                {
                    await _auditLogger.RecordAsync(CredentialAuditEntry.ForRevocation(run, record.Scope, now, "Reaped after expiry: backend revocation succeeded.")).ConfigureAwait(false);
                }


                await _leaseStore.MarkRevokedAsync(record.LeaseId, now).ConfigureAwait(false);
                await _auditTrail.RecordAsync(
                    new BrokerAuditEntry { Kind = BrokerAuditKind.LeaseReaped, TenantId = record.TenantId, RunId = record.RunId, ConnectionTestId = record.ConnectionTestId, Scope = record.Scope, LeaseId = record.LeaseId, ReasonCode = "Expired" },
                    required: false,
                    cancellationToken).ConfigureAwait(false);
                closed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The reaper could not close expired lease {LeaseId} (run {RunId}, {FailureType}); it stays outstanding for the next sweep.", record.LeaseId, record.RunId, ex.GetType().Name);
            }
        }

        if (closed > 0)
        {
            _logger.LogInformation("The lease reaper revoked {Count} expired lease(s).", closed);
        }

        return closed;
    }
}
