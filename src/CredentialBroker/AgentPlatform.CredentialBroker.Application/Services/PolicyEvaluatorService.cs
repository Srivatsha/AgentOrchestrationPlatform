// File: PolicyEvaluatorService.cs
// The real implementation of IPolicyEvaluator - see the interface's own header for why its
// signature and Steps text are kept verbatim from component-technical-specification.md §11.
// Fail-closed by construction: every early return in EvaluateAsync is a Deny, and the single
// Allow path is reached only after all three checks pass explicitly - there is no default or
// fallthrough branch that could ever produce an accidental Allow.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Enums;

using Microsoft.Extensions.Logging;

/// <summary>
/// The one place run-active / scope-authorized / quota-remaining checks are made. No other
/// component in the platform is meant to re-implement any of these three checks itself.
/// </summary>
public sealed class PolicyEvaluatorService : IPolicyEvaluator
{
    /// <summary>The exact status string a Running run carries in <c>execution.RunHistory.Status</c> (see <c>ref.RunStatusCodes</c>).</summary>
    private const string RunningStatus = "Running";

    private readonly IRunHistoryReader _runHistoryReader;
    private readonly ICredentialScopeAuthorizationReader _scopeAuthorizationReader;
    private readonly ITenantCredentialQuotaReader _quotaReader;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PolicyEvaluatorService> _logger;

    /// <summary>
    /// Creates a <see cref="PolicyEvaluatorService"/> from its three read ports.
    /// </summary>
    /// <param name="runHistoryReader">Answers "is this run actually Running."</param>
    /// <param name="scopeAuthorizationReader">Answers "did this workflow version declare this scope."</param>
    /// <param name="quotaReader">Answers "is this tenant within its hourly credential-lease quota."</param>
    /// <param name="timeProvider">The clock used to compute the quota window - injected so tests never race wall-clock time.</param>
    /// <param name="logger">Logs every decision (Allow and Deny alike), independent of the audit log write the caller performs.</param>
    public PolicyEvaluatorService(
        IRunHistoryReader runHistoryReader,
        ICredentialScopeAuthorizationReader scopeAuthorizationReader,
        ITenantCredentialQuotaReader quotaReader,
        TimeProvider timeProvider,
        ILogger<PolicyEvaluatorService> logger)
    {
        _runHistoryReader = runHistoryReader;
        _scopeAuthorizationReader = scopeAuthorizationReader;
        _quotaReader = quotaReader;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (identical to the interface's own Steps text, restated at the implementation
    /// because this is where each one is actually enforced):
    /// 1. Look up the real execution.RunHistory row for the requested RunId (never trust the
    ///    caller's own claim about run state) and deny if it's missing, if it belongs to a tenant other than the caller's
    ///    validated token tenant (TenantMismatch), or if it is not Running.
    /// 2. Look up whether the run's workflow version declared this exact scope at authoring
    ///    time and deny if it did not.
    /// 3. Compute the tenant's current-hour Allow count against its configured
    ///    MaxCredentialLeasesPerHour and deny if the ceiling is already met or exceeded, or if
    ///    no quota row exists at all (fail closed on missing configuration, never "no limit").
    /// 4. Only if all three checks pass, return Allow. Every branch (Allow and every Deny) logs
    ///    the outcome and its reason before returning.
    /// </remarks>
    public async Task<PolicyDecision> EvaluateAsync(CredentialRequest request)
    {
        var runSnapshot = await _runHistoryReader.GetRunSnapshotAsync(request.RunId).ConfigureAwait(false);
        if (runSnapshot is null)
        {
            // Distinct from RunNotActive below: no execution.RunHistory row exists for this
            // RunId at all, so CredentialBrokerService cannot write a real audit row against it
            // (the table's RunId column is a real FK to that row) - see CredentialDenyReason.cs.
            return Deny(CredentialDenyReason.RunNotFound, $"No run exists for RunId {request.RunId}.");
        }

        // Tenant binding (E1): the tenant comes from the caller's validated token, never from the request, and must be the run's own tenant. The
        // check precedes every other one so a foreign run's status, declarations and quota are never evaluated (or revealed) for the wrong tenant.
        if (runSnapshot.TenantId != request.Caller.TenantId)
        {
            return Deny(CredentialDenyReason.TenantMismatch, $"Run {request.RunId} does not belong to the authenticated tenant.");
        }

        if (!string.Equals(runSnapshot.Status, RunningStatus, StringComparison.Ordinal))
        {
            return Deny(CredentialDenyReason.RunNotActive,
                $"Run {request.RunId} is not Running (status: {runSnapshot.Status}).");
        }

        var scopeAuthorized = await _scopeAuthorizationReader
            .IsScopeAuthorizedAsync(runSnapshot.WorkflowVersionId, request.Scope)
            .ConfigureAwait(false);
        if (!scopeAuthorized)
        {
            return Deny(CredentialDenyReason.ScopeNotAuthorized,
                $"Workflow version {runSnapshot.WorkflowVersionId} never declared scope {request.Scope}.");
        }

        var windowStart = _timeProvider.GetUtcNow().AddHours(-1);
        var quotaStatus = await _quotaReader.GetQuotaStatusAsync(runSnapshot.TenantId, windowStart).ConfigureAwait(false);
        if (quotaStatus.MaxLeasesPerHour is not { } maxLeasesPerHour || quotaStatus.CurrentCountInWindow >= maxLeasesPerHour)
        {
            var limitText = quotaStatus.MaxLeasesPerHour?.ToString() ?? "none";
            return Deny(CredentialDenyReason.QuotaExceeded,
                $"Tenant {runSnapshot.TenantId} used {quotaStatus.CurrentCountInWindow}/{limitText} hourly leases.");
        }

        var decision = PolicyDecision.Allow($"Run active, scope authorized, quota {quotaStatus.CurrentCountInWindow}/{maxLeasesPerHour}.");
        _logger.LogInformation("Credential policy Allow for run {RunId}, scope {Scope}: {Reason}", request.RunId, request.Scope, decision.ReasonText);
        return decision;
    }

    /// <summary>
    /// Builds a Deny decision and logs it - factored out so every deny branch above logs
    /// identically instead of repeating the same two lines three times.
    /// </summary>
    /// <param name="reason">The structured deny reason.</param>
    /// <param name="reasonText">The human-readable explanation, also written to the audit log by the caller.</param>
    private PolicyDecision Deny(CredentialDenyReason reason, string reasonText)
    {
        var decision = PolicyDecision.Deny(reason, reasonText);
        _logger.LogWarning("Credential policy Deny ({Reason}): {ReasonText}", reason, reasonText);
        return decision;
    }
}
