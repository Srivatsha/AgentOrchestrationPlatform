// File: CredentialPresenceService.cs
// One pass of the Broker's "is this login in the vault?" worker (build-project-connections R3-B3, R3-B4; security amendments SE-R01, SE-R03, SE-R04). The hosted service calls RunOnceAsync on a short poll.
//
// What a pass does, in order:
//   1. Close every Pending row older than the stale limit (5 minutes) as Failed / Unknown, so a crashed claim or an abandoned row never blocks the one-Pending-per-pair index.
//   2. Claim a bounded batch of unclaimed Pending rows atomically, oldest first.
//   3. For each row, RE-VALIDATE before any vault call (SE-R03), through the store: the target type and the scope name each pass the credential naming rule (one segment), the tenant has a
//      security.TenantCredentialScopes row for the pair, and the requester is a user of that tenant. Otherwise the row is closed Failed / Unknown and NO vault call is made. The Broker does not trust
//      the row just because the Platform API wrote it.
//   4. Ask ISecretPresenceChecker (existence only: it follows the branch the backend's issuance takes, SE-R01) and close the row Done with Present, Absent or Unknown. An exception from the checker is
//      Unknown, never Absent. A cancelled pass leaves the rows Pending (the stale close ends them if nobody finishes).
//   5. Record credentials.login.vault-checked best effort: tenant, check id, target type, scope name and the result. Never the entry name, a path, a value or a vault text.
// Nothing here logs a value, an entry name or a vault message; log lines carry ids, the result word and exception TYPE names only.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Microsoft.Extensions.Logging;

/// <summary>Processes queued vault presence checks.</summary>
public sealed class CredentialPresenceService
{
    /// <summary>A Pending row older than this is closed Failed / Unknown (SE-R03).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);

    private readonly IPresenceCheckStore _store;
    private readonly ISecretPresenceChecker _checker;
    private readonly IBrokerAuditTrail _audit;
    private readonly ILogger<CredentialPresenceService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The check queue and the re-validation reads.</param>
    /// <param name="checker">The existence-only backend check.</param>
    /// <param name="audit">The platform audit trail (best effort here).</param>
    /// <param name="logger">Logs ids, the result word and exception types only.</param>
    public CredentialPresenceService(IPresenceCheckStore store, ISecretPresenceChecker checker, IBrokerAuditTrail audit, ILogger<CredentialPresenceService> logger)
    {
        _store = store;
        _checker = checker;
        _audit = audit;
        _logger = logger;
    }

    /// <summary>Runs one pass.</summary>
    /// <param name="batchSize">The most rows to claim.</param>
    /// <param name="cancellationToken">Host shutdown.</param>
    /// <returns>How many claimed rows were closed (Done or Failed).</returns>
    /// <remarks>Steps: see the file header; the stale close first, then the atomic claim, then each row validated, checked and closed.</remarks>
    public async Task<int> RunOnceAsync(int batchSize, CancellationToken cancellationToken)
    {
        var stale = await _store.CloseStaleAsync(StaleAfter, cancellationToken).ConfigureAwait(false);
        if (stale > 0)
        {
            _logger.LogWarning("{Count} vault check(s) were closed as unknown because they stayed pending too long.", stale);
        }

        var claims = await _store.ClaimAsync(batchSize, cancellationToken).ConfigureAwait(false);
        var closed = 0;
        foreach (var claim in claims)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ProcessAsync(claim, cancellationToken).ConfigureAwait(false))
            {
                closed++;
            }
        }

        return closed;
    }

    /// <summary>Validates, checks and closes one claimed row.</summary>
    /// <param name="claim">The row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the row was closed by this call.</returns>
    private async Task<bool> ProcessAsync(PresenceCheckClaim claim, CancellationToken cancellationToken)
    {
        bool valid;
        try
        {
            valid = await _store.IsValidAsync(claim, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Vault check {CheckId}: the row could not be validated ({FailureType}); it stays pending until it goes stale.", claim.CheckId, ex.GetType().Name);
            return false;
        }

        if (!valid)
        {
            var failed = await _store.FailAsync(claim.CheckId, cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Vault check {CheckId}: the row did not pass re-validation; closed as unknown and no vault call was made.", claim.CheckId);
            await TryAuditAsync(claim, "Invalid", null, includePair: false).ConfigureAwait(false);
            return failed;
        }

        PresenceResult result;
        try
        {
            result = await _checker.CheckAsync(claim.TenantId, claim.TargetType, claim.ScopeName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never Absent on an error (SE-R04): only the backend's own not-found answer says Absent.
            _logger.LogWarning("Vault check {CheckId}: the existence check raised {FailureType}; the answer is unknown.", claim.CheckId, ex.GetType().Name);
            result = PresenceResult.Unknown;
        }

        var done = await _store.CompleteAsync(claim.CheckId, result, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Vault check {CheckId} for tenant {TenantId}: {Result}.", claim.CheckId, claim.TenantId, result);
        await TryAuditAsync(claim, null, result, includePair: true).ConfigureAwait(false);
        return done;
    }

    /// <summary>Records credentials.login.vault-checked best effort (a failure is logged by the trail and never changes the answer).</summary>
    /// <param name="claim">The row.</param>
    /// <param name="failureReason">A fixed reason code for a row that failed re-validation, else null.</param>
    /// <param name="result">The result, or null for a failed row.</param>
    /// <param name="includePair">True when the pair passed validation and may be recorded (a pair that failed validation is never put in an audit record).</param>
    private async Task TryAuditAsync(PresenceCheckClaim claim, string? failureReason, PresenceResult? result, bool includePair)
    {
        try
        {
            await _audit.RecordAsync(
                new BrokerAuditEntry
                {
                    Kind = BrokerAuditKind.VaultChecked,
                    TenantId = new TenantId(claim.TenantId),
                    Scope = includePair ? new CredentialScope(claim.TargetType, claim.ScopeName) : null,
                    PresenceCheckId = claim.CheckId,
                    PresenceResult = result?.ToString() ?? "Unknown",
                    ReasonCode = failureReason,
                },
                required: false).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The vault check audit record could not be written ({FailureType}).", ex.GetType().Name);
        }
    }

}
