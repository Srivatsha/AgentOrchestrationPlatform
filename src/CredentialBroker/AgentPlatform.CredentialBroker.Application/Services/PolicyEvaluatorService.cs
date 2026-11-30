// File: PolicyEvaluatorService.cs
// The real implementation of IPolicyEvaluator - see the interface's own header for why its
// signature and Steps text are kept verbatim from component-technical-specification.md §11.
// Fail-closed by construction: every early return in EvaluateAsync is a Deny, and the single
// Allow path is reached only after all three checks pass explicitly - there is no default or
// build-project-connections D4: AFTER every check below has passed, a lease that names a connection is decided by the run's project link (ProjectLinkPolicy): ProjectNotLinked, LinkLoginInvalid or
// OperationNotAllowed deny; otherwise the Allow carries the link revision's frozen pair, which CredentialBrokerService then issues instead of the requested pair. The link read is fresh every time.
// fallthrough branch that could ever produce an accidental Allow.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialHosts.Domain;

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
    private readonly ICredentialHostPolicy _hostPolicy;
    private readonly ICredentialScopeBindingReader _bindings;
    private readonly IRunLeaseConnectionReader _connections;
    private readonly ProjectLinkPolicy _links;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PolicyEvaluatorService> _logger;

    /// <summary>
    /// Creates a <see cref="PolicyEvaluatorService"/> from its read ports.
    /// </summary>
    /// <param name="runHistoryReader">Answers "is this run actually Running."</param>
    /// <param name="scopeAuthorizationReader">Answers "did this workflow version declare this scope."</param>
    /// <param name="quotaReader">Answers "is this tenant within its hourly credential-lease quota."</param>
    /// <param name="hostPolicy">Decides whether the credential may be sent to the connection's host (the binding rule: only the Active revision's own destination).</param>
    /// <param name="bindings">Answers "is this scope referenced by any connection revision of the tenant", for a request that names no connection (D2).</param>
    /// <param name="connections">Reads the Active revision of the connection a lease request names (the Broker derives the host from it, never from the request).</param>
    /// <param name="links">Decides which link login a lease for a connection issues (build-project-connections D4); required: there is no way to build the evaluator without the link check.</param>
    /// <param name="timeProvider">The clock used to compute the quota window - injected so tests never race wall-clock time.</param>
    /// <param name="logger">Logs every decision (Allow and Deny alike), independent of the audit log write the caller performs.</param>
    public PolicyEvaluatorService(
        IRunHistoryReader runHistoryReader,
        ICredentialScopeAuthorizationReader scopeAuthorizationReader,
        ITenantCredentialQuotaReader quotaReader,
        ICredentialHostPolicy hostPolicy,
        ICredentialScopeBindingReader bindings,
        IRunLeaseConnectionReader connections,
        ProjectLinkPolicy links,
        TimeProvider timeProvider,
        ILogger<PolicyEvaluatorService> logger)
    {
        _runHistoryReader = runHistoryReader;
        _scopeAuthorizationReader = scopeAuthorizationReader;
        _quotaReader = quotaReader;
        _hostPolicy = hostPolicy;
        _bindings = bindings;
        _connections = connections;
        _links = links;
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
    /// 4. For a lease that names a connection, decide by the run's project link (D4): the run's project comes from the run row; no approved link is ProjectNotLinked, an
    ///    unusable login is LinkLoginInvalid, an unlisted operation is OperationNotAllowed. The Allow then carries the link revision's frozen pair as the pair to issue.
    /// 5. Only if all checks pass, return Allow. Every branch (Allow and every Deny) logs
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

        // Host binding (build-connection-wizard W9): before the quota is consulted, so a refused host never counts against the tenant.
        var (hostRefusal, hostPolicyText, approvedHost, activeConnection) = await EvaluateHostBindingAsync(request).ConfigureAwait(false);
        if (hostRefusal is not null)
        {
            return hostRefusal;
        }

        var windowStart = _timeProvider.GetUtcNow().AddHours(-1);
        var quotaStatus = await _quotaReader.GetQuotaStatusAsync(runSnapshot.TenantId, windowStart).ConfigureAwait(false);
        if (quotaStatus.MaxLeasesPerHour is not { } maxLeasesPerHour || quotaStatus.CurrentCountInWindow >= maxLeasesPerHour)
        {
            var limitText = quotaStatus.MaxLeasesPerHour?.ToString() ?? "none";
            return Deny(CredentialDenyReason.QuotaExceeded,
                $"Tenant {runSnapshot.TenantId} used {quotaStatus.CurrentCountInWindow}/{limitText} hourly leases.");
        }

        // Project link (build-project-connections D4): last, after every existing check passed, only for a lease that names a connection (activeConnection is non-null exactly then).
        ProjectLinkDecision? linkDecision = null;
        if (request.ConnectionId is { } linkConnectionId && activeConnection is not null)
        {
            linkDecision = await _links.DecideAsync(
                request.Caller.TenantId.Value, linkConnectionId, runSnapshot.ProjectId, request.Scope, request.OperationKey).ConfigureAwait(false);
            if (!linkDecision.Allowed)
            {
                return Deny(linkDecision.Reason, linkDecision.Text, hostPolicyText).WithLink(linkDecision.Link);
            }
        }

        var decision = PolicyDecision.Allow($"Run active, scope authorized, quota {quotaStatus.CurrentCountInWindow}/{maxLeasesPerHour}.", hostPolicyText, approvedHost?.Name, approvedHost?.Port);
        if (linkDecision is not null)
        {
            decision = decision.WithLink(linkDecision.Link);
        }

        _logger.LogInformation("Credential policy Allow for run {RunId}, scope {Scope}: {Reason}", request.RunId, request.Scope, decision.ReasonText);
        return decision;
    }

    /// <summary>
    /// Binds the credential to the destination of the connection the request names (owner decision 2026-11-20, which supersedes threat model connection-wizard.md 5.2 control W9;
    /// decisions D1 and D2). Everything about the destination is read from rows by the Broker: the request carries only a connection id.
    /// </summary>
    /// <param name="request">The lease request.</param>
    /// <returns>A Deny decision, or (null, the host policy text to audit, the destination decided on, the connection's Active revision); the text and the destination are null when no host decision applied, and the connection is null unless the request named one.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No ConnectionId (D2): a Relational, Mailbox or Browser scope is always HostBindingRequired (a login or mailbox or typed secret is only ever delivered for a named connection). Otherwise ask
    ///    whether any connection revision of the tenant references the scope. Bound is HostBindingRequired (the scope is used by a connection, so the request must name it); Unavailable is
    ///    HostNotAllowed (fail closed); Unbound keeps today's behaviour (a plain credential asset read), audited as Unbound.
    /// 2. With a ConnectionId: load the connection's ACTIVE revision IN THE TOKEN'S TENANT. Unknown, foreign, archived, no Active revision, or a credential pair that is not the
    ///    requested scope: ConnectionScopeMismatch (one reason, one text: no oracle for another tenant's connection ids).
    /// 3. Derive the destination from the revision row (relational details when it has them, else the base URL) and ask the binding rule with the revision id and purpose RunCall.
    ///    A refusal is HostNotAllowed (the audit carries the refusal code in hostPolicy); an Allow passes and the destination is returned as ApprovedServer and ApprovedPort.
    /// </remarks>
    private async Task<(PolicyDecision? Refusal, string? HostPolicy, CredentialHost? Host, RunLeaseConnection? Connection)> EvaluateHostBindingAsync(CredentialRequest request)
    {
        var tenant = request.Caller.TenantId.Value;
        if (request.ConnectionId is not { } connectionId)
        {
            if (string.Equals(request.Scope.TargetType, CredentialHostNormalizer.RelationalTargetType, StringComparison.OrdinalIgnoreCase)
                || string.Equals(request.Scope.TargetType, CredentialHostNormalizer.MailboxTargetType, StringComparison.OrdinalIgnoreCase)
                || string.Equals(request.Scope.TargetType, CredentialHostNormalizer.BrowserTargetType, StringComparison.OrdinalIgnoreCase))
            {
                return (Deny(CredentialDenyReason.HostBindingRequired, "This kind of credential is only issued for a named connection.", CredentialHostRefusal.ConnectionRequired.ToString()), null, null, null);
            }

            var state = await _bindings.GetStateAsync(tenant, request.Scope.TargetType, request.Scope.ScopeName, CancellationToken.None).ConfigureAwait(false);
            return state switch
            {
                CredentialScopeBindingState.Unbound => (null, "Unbound", null, null),
                CredentialScopeBindingState.Bound => (Deny(CredentialDenyReason.HostBindingRequired, "The scope is used by a connection, so the request must name its connection.", CredentialHostRefusal.ConnectionRequired.ToString()), null, null, null),
                _ => (Deny(CredentialDenyReason.HostNotAllowed, "The scope's connection usage could not be read.", CredentialHostRefusal.Unavailable.ToString()), null, null, null),
            };
        }

        var connection = await _connections.FindActiveAsync(tenant, connectionId).ConfigureAwait(false);
        if (connection is null
            || !string.Equals(connection.TargetType, request.Scope.TargetType, StringComparison.Ordinal)
            || !string.Equals(connection.ScopeName, request.Scope.ScopeName, StringComparison.OrdinalIgnoreCase))
        {
            return (Deny(CredentialDenyReason.ConnectionScopeMismatch, "The named connection is not available for this scope.", "ConnectionScopeMismatch"), null, null, null);
        }

        // build-send-email-step: an email.send lease is decided on the revision's approved SMTP destination (never the IMAP server) and the MailboxSend purpose; a connection with no approved
        // send details is ConnectionNotSendable before anything else is looked at.
        var isSend = string.Equals(request.OperationKey, MailboxOperationKeys.Send, StringComparison.Ordinal);
        if (isSend && (connection.SmtpServer is null || connection.SmtpPort is null))
        {
            return (Deny(CredentialDenyReason.ConnectionNotSendable, "The connection is not approved for sending email.", "SendNotApproved"), null, null, null);
        }

        var host = isSend
            ? CredentialHostNormalizer.FromServer(connection.SmtpServer, connection.SmtpPort!.Value).Value
            : connection.ServerName is not null
                ? CredentialHostNormalizer.FromServer(connection.ServerName, connection.ServerPort ?? 1433).Value
                : Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out var uri) ? CredentialHostNormalizer.FromUrl(uri).Value : null;
        if (host is null)
        {
            return (Deny(CredentialDenyReason.HostNotAllowed, "The connection's host is not acceptable.", "HostInvalid"), null, null, null);
        }

        var decision = await _hostPolicy.EvaluateAsync(
            new CredentialHostQuery(tenant, request.Scope.TargetType, request.Scope.ScopeName, host, CredentialRevisionState.Active, isSend ? CredentialHostPurpose.MailboxSend : CredentialHostPurpose.RunCall, connection.RevisionId),
            CancellationToken.None).ConfigureAwait(false);
        return decision.MayDeliver
            ? (null, decision.HostPolicy, host, connection)
            : (Deny(CredentialDenyReason.HostNotAllowed, "The connection's host is not allowed for this credential.", decision.ReasonCode ?? "Refused"), null, null, null);
    }

    /// <summary>
    /// Builds a Deny decision and logs it - factored out so every deny branch above logs
    /// identically instead of repeating the same two lines three times.
    /// </summary>
    /// <param name="reason">The structured deny reason.</param>
    /// <param name="reasonText">The human-readable explanation, also written to the audit log by the caller.</param>
    private PolicyDecision Deny(CredentialDenyReason reason, string reasonText, string? hostPolicy = null)
    {
        var decision = PolicyDecision.Deny(reason, reasonText, hostPolicy);
        _logger.LogWarning("Credential policy Deny ({Reason}): {ReasonText}", reason, reasonText);
        return decision;
    }
}
