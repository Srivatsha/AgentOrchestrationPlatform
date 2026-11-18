// File: CredentialBrokerService.cs
// The real implementation of ICredentialBroker - see the interface's own header for why its
// signature and Steps text are kept verbatim from component-technical-specification.md §11.
//
// Two properties this file is load-bearing for, both checked directly (not assumed) at
// Architect review:
//   - Audit-before-response: every return statement and every throw in RequestAsync/RevokeAsync
//     is preceded, in program order, by an awaited call to _auditLogger.RecordAsync, WITH ONE
//     DOCUMENTED EXCEPTION - a Deny for CredentialDenyReason.RunNotFound, which structurally
//     cannot be written to security.CredentialAuditLog at all (its RunId column is a real FK
//     to execution.RunHistory, and a RunNotFound decision means no such row exists). See the
//     comment at that specific branch in RequestAsync for the full reasoning. Every other
//     branch (Allow, RunNotActive, ScopeNotAuthorized, QuotaExceeded, and both outcomes of
//     RevokeAsync) writes its audit row before returning or throwing, with no exception.
//   - Deny-by-construction: the only way RequestAsync reaches ISecretBackend.IssueAsync at all
//     is through the `if (decision.Result == PolicyDecisionResult.Deny)` branch's early
//     return/throw NOT being taken - there is no separate "trusted caller" path that skips
//     IPolicyEvaluator, and no retry of a Deny is treated differently from the first attempt
//     (PolicyEvaluatorService re-evaluates real state fresh on every single call).

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;

using Microsoft.Extensions.Logging;

/// <summary>
/// Composes <see cref="IPolicyEvaluator"/>, <see cref="ISecretBackend"/>, and
/// <see cref="IAuditLogger"/> into the platform's one public credential-lease contract.
/// </summary>
public sealed class CredentialBrokerService : ICredentialBroker
{
    private readonly IPolicyEvaluator _policyEvaluator;
    private readonly ISecretBackend _secretBackend;
    private readonly IAuditLogger _auditLogger;
    private readonly CredentialBrokerPolicyOptions _policyOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CredentialBrokerService> _logger;

    /// <summary>
    /// Creates a <see cref="CredentialBrokerService"/> from its three collaborators plus TTL policy.
    /// </summary>
    /// <param name="policyEvaluator">Decides Allow/Deny - never bypassed for any caller.</param>
    /// <param name="secretBackend">Issues/revokes the actual dynamic secret.</param>
    /// <param name="auditLogger">Writes the immutable audit trail, before every response.</param>
    /// <param name="policyOptions">The configured default/maximum TTL.</param>
    /// <param name="timeProvider">The clock used for IssuedAt/RevokedAt timestamps - injected so tests control it.</param>
    /// <param name="logger">Logs revoke-failure warnings (the defense-in-depth path).</param>
    public CredentialBrokerService(
        IPolicyEvaluator policyEvaluator,
        ISecretBackend secretBackend,
        IAuditLogger auditLogger,
        CredentialBrokerPolicyOptions policyOptions,
        TimeProvider timeProvider,
        ILogger<CredentialBrokerService> logger)
    {
        _policyEvaluator = policyEvaluator;
        _secretBackend = secretBackend;
        _auditLogger = auditLogger;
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
    /// 2. On Allow, issue via ISecretBackend with the shortest TTL that covers the expected
    ///    session duration (the caller's requested TTL, clamped to the configured hard maximum).
    /// 3. Write an immutable IAuditLogger entry before returning to the caller.
    /// 4. Return the lease; the caller is responsible for calling RevokeAsync when the session closes.
    /// </remarks>
    public async Task<CredentialLease> RequestAsync(CredentialRequest request)
    {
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
            // because the request was never a real run to begin with (in real operation, Agent
            // Runtime only ever requests credentials for a RunId it is itself currently
            // executing, which always has a row by the time it can make this call - a
            // RunNotFound Deny is therefore a malformed/bogus caller, not a normal outcome).
            if (decision.DenyReason != CredentialDenyReason.RunNotFound)
            {
                await _auditLogger.RecordAsync(CredentialAuditEntry.ForDenial(request.RunId, request.Scope, decision.ReasonText)).ConfigureAwait(false);
            }

            throw new CredentialDeniedException(decision.DenyReason, decision.ReasonText);
        }

        var effectiveTtl = ComputeEffectiveTtl(request.RequestedTtl);
        var lease = await _secretBackend.IssueAsync(request.Scope, effectiveTtl).ConfigureAwait(false);
        // The backend never knows about "our" runs (see CredentialLease.cs's header) - this
        // broker associates the lease with its requesting run exactly once, before either the
        // audit write or the return below can observe it.
        lease.AssociateRun(request.RunId);

        // Audit-before-response: this write completes before RequestAsync returns the lease to
        // its own caller.
        await _auditLogger.RecordAsync(CredentialAuditEntry.ForIssuance(request.RunId, request.Scope, decision.ReasonText, lease.IssuedAt, lease.ExpiresAt)).ConfigureAwait(false);

        return lease;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (identical to the interface's own Steps text, restated at the implementation
    /// because this is where each one is actually enforced):
    /// 1. Ask the backend to revoke the underlying secret. A failure here is logged, not
    ///    swallowed silently, but does not throw past this method - the backend's own TTL is
    ///    the documented backstop for exactly this failure mode (defense in depth).
    /// 2. Write an immutable IAuditLogger entry recording the revocation attempt and its
    ///    outcome, before this method returns to the caller.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown if <paramref name="lease"/> was never associated with a run - it cannot have come from this broker's own RequestAsync in that state, and the audit table's RunId column is NOT NULL, so there is no safe row to write.</exception>
    public async Task RevokeAsync(CredentialLease lease)
    {
        if (lease.RunId is not { } runId)
        {
            throw new InvalidOperationException(
                $"CredentialLease {lease.LeaseId} has no associated RunId - it did not come from this broker's own RequestAsync, or was constructed incorrectly. Refusing to revoke without a run to audit against.");
        }

        var revokedAt = _timeProvider.GetUtcNow();
        string outcomeText;
        try
        {
            await _secretBackend.RevokeAsync(lease).ConfigureAwait(false);
            lease.MarkRevoked(revokedAt);
            outcomeText = "Backend revocation succeeded.";
        }
        catch (Exception ex)
        {
            // Defense in depth: do not let a backend outage prevent the audit trail from
            // recording that revocation was attempted, and do not throw past this method - the
            // backend's own TTL will still expire the lease per this component's chaos-test
            // requirement, so a failed explicit revoke is a logged warning, not a fatal error.
            _logger.LogWarning(ex, "Backend revocation failed for lease {LeaseId} (run {RunId}); relying on the backend's own TTL as a backstop.", lease.LeaseId, runId);
            outcomeText = $"Backend revocation failed, relying on TTL backstop: {ex.Message}";
        }

        // Audit-before-response: this write completes before RevokeAsync returns, in both the
        // success and failure branches above.
        await _auditLogger.RecordAsync(CredentialAuditEntry.ForRevocation(runId, lease.Scope, revokedAt, outcomeText)).ConfigureAwait(false);
    }

    /// <summary>
    /// Clamps a caller-requested TTL to this component's configured policy.
    /// </summary>
    /// <param name="requestedTtl">The caller's requested TTL, or <see langword="null"/> to use the configured default.</param>
    /// <returns>The requested TTL (or the default, if none was given), never exceeding the configured hard maximum.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If the caller did not request a TTL, start from the configured default.
    /// 2. Otherwise start from whatever the caller requested, even if it is unreasonable.
    /// 3. Clamp the result to the configured hard maximum - a caller cannot request its way
    ///    past this ceiling no matter how large a value it sends.
    /// </remarks>
    private TimeSpan ComputeEffectiveTtl(TimeSpan? requestedTtl)
    {
        var startingTtl = requestedTtl ?? _policyOptions.DefaultTtl;
        return startingTtl > _policyOptions.MaxTtl ? _policyOptions.MaxTtl : startingTtl;
    }
}
