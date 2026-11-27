// File: BrokerDatabaseLoginSource.cs
// The vault-delivered SQL login of the Relational engine (build-connection-wizard part B; connection-wizard.md 5.6.1 and 5.6.2; controls W29 to W33; relational model section 9). It is the
// ONE IDatabaseLoginSource the Runner composes in every environment except Development with the integrated-security opt-in (W34), and a failure here NEVER falls through to another source (R35).
// It lives in AgentRunner.Infrastructure because it uses the Runtime Broker client and ServiceCallScope; the RelationalEngine projects stay Broker-free.
// build-project-connections (D4, SE-P12): a run lease carries the pinned OperationKey; the Broker issues the PROJECT LINK's login, so the leased pair can differ from the requested one. Only the destination
// (approved server and port) and the material shape are compared, unchanged, so a lease for another pair of the same shape is accepted; the delivery audit records the ISSUED scope name plus linkId and
// linkRevisionId. A Broker denial that carries PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID keeps that code (the Runner turns it into the plain link refusal); every other denial is LOGIN_REFUSED.
//   * RunCall: ONE lease per call (one connection per call, R37) through POST /credentials with the run id, target type Relational, the pinned tool's scope (C19, request.ScopeName),
//     the ConnectionId and a TTL of the call deadline (at most 30 s) plus 60 s, which the Broker clamps; never longer than 90 s here. The host decision (the binding rule: the Active revision's own details
//     server and port) is made BEFORE the lease: no lease is requested for a destination other than the revision's own. The login is revoked when it is disposed.
//   * ConnectionTest / Introspection: the run-less PROBE lease of the claimed relational job (W31). WB-F01(a): the Runner makes its OWN host decision first, from its own read of the revision
//     (state, credential scope, server and port through IRelationalLoginTargetReader) and ICredentialHostPolicy, and requests no lease for a destination other than the revision's own (a Draft only after submission); the Broker then decides on
//     its own read. WB-F01(b): both the probe lease and the run lease answer with the normalised server and port the Broker approved; the Runner compares that with its own read AND with the server
//     it is about to dial, refuses LOGIN_HOST_MISMATCH (lease revoked, no login handed out) when any of the three differ, and stamps BoundServer from the Broker's value.
//   * WB-F02 (superseded 2026-11-20): a Relational login is only ever leased for the destination of the connection revision it belongs to (a Draft only after submission, D1).
//   * WB-F05: disposing a login waits only a short bound for the revoke; the revoke itself keeps its own budget in the background and the lease TTL and the Broker reaper are the backstop.
//   * Material shape (W29): the lease secret MUST be exactly { "username", "password" }. Any other field, a missing one or an empty value is LOGIN_REFUSED (audit reason SecretShapeInvalid), the
//     lease is revoked, and the revealed dictionary is cleared at once. The password goes into DatabaseLogin's pinned char buffer; never into a connection string or a log line.
//     credentialVersion is the first 16 hex characters of SHA-256 of the Broker lease id, never derived from the secret.
//   * Bound server (W32): the login carries DatabaseServerKey.For(server, port) of the details it was leased for; the adapter refuses LOGIN_HOST_MISMATCH against another server.
//   * Audit (W29 to W31): runner.database.login-delivered is written BEFORE the login is returned; a failed write revokes the lease and returns LOGIN_REFUSED.
//   * Broker failure or denial is LOGIN_SOURCE_UNAVAILABLE or LOGIN_REFUSED. Tenant, connection, scope and ids come from trusted context, never from the model (R26); a foreign tenant is the same
//     refusal as a missing one (the Broker's single not-found answer).

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

/// <summary>Leases a SQL login from the Credential Broker for one call or one job.</summary>
public sealed class BrokerDatabaseLoginSource : IDatabaseLoginSource
{
    /// <summary>The longest lease TTL the source asks for (30 s call deadline plus 60 s).</summary>
    public static readonly TimeSpan MaxLeaseTtl = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan RevokeBudget = TimeSpan.FromSeconds(20);

    /// <summary>The longest a login's Dispose waits for its revoke (WB-F05); the revoke carries on in the background and the lease TTL and the reaper bound it.</summary>
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(2);

    private readonly ICredentialBrokerClient _leases;
    private readonly IProbeCredentialBrokerClient _probes;
    private readonly ICredentialHostPolicy _hostPolicy;
    private readonly IRelationalLoginTargetReader _targets;
    private readonly IDatabaseLoginDeliveryAudit _audit;
    private readonly ILogger<BrokerDatabaseLoginSource> _logger;

    /// <summary>Creates the source.</summary>
    /// <param name="leases">The run lease client (POST /credentials, revoke).</param>
    /// <param name="probes">The run-less probe lease client (POST /credentials/probe, revoke).</param>
    /// <param name="hostPolicy">The destination binding rule (the revision's own approved destination only).</param>
    /// <param name="targets">The Runner's own read of a revision's state, credential scope, server and port, for the host decision on job leases (WB-F01(a)).</param>
    /// <param name="audit">The login delivery audit.</param>
    /// <param name="logger">Logs ids and codes only.</param>
    public BrokerDatabaseLoginSource(ICredentialBrokerClient leases, IProbeCredentialBrokerClient probes, ICredentialHostPolicy hostPolicy, IRelationalLoginTargetReader targets, IDatabaseLoginDeliveryAudit audit, ILogger<BrokerDatabaseLoginSource> logger)
    {
        _leases = leases;
        _probes = probes;
        _hostPolicy = hostPolicy;
        _targets = targets;
        _audit = audit;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate the request: server, port and (for a run call) the pinned scope name must be present; the destination must normalise (else LOGIN_REFUSED).
    /// 2. Decide the destination binding rule BEFORE any lease, for every purpose. A run call decides on the pinned scope and the Active revision. A job (test or discover) re-reads its own revision
    ///    (state, target type, scope, server, port) through the target reader (WB-F01(a)); a missing read, a target type other than Relational, a state other than Draft or Active or a server that
    ///    differs from the one the caller is about to dial is refused (LOGIN_HOST_MISMATCH for a changed server), and the decision is asked of the policy for that scope and state. A refusal is
    ///    LOGIN_REFUSED with the audit reason, and no lease is requested.
    /// 3. Lease (per-call lease, or the run-less probe lease of the job) inside a ServiceCallScope for the request's tenant; a denial or failure is LOGIN_REFUSED or LOGIN_SOURCE_UNAVAILABLE.
    /// 4. Compare the destination the Broker approved with the one decided on (WB-F01(b)); any difference, or none reported, revokes the lease and refuses LOGIN_HOST_MISMATCH.
    /// 5. Check the material shape (exactly username and password), build the login bound to the BROKER's approved server and a revoke-on-dispose release, clear the revealed fields.
    /// 6. Write the required audit record; a failed write revokes and refuses. Otherwise return the login.
    /// </remarks>
    public async Task<DatabaseLoginResult> ResolveAsync(DatabaseLoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var purpose = request.Purpose switch
        {
            DatabaseLoginPurpose.RunCall => "RunCall",
            DatabaseLoginPurpose.ConnectionTest => "ConnectionTest",
            DatabaseLoginPurpose.Introspection => "Introspection",
            DatabaseLoginPurpose.QueryTest => "QueryTest",
            DatabaseLoginPurpose.LinkLoginCheck => "LinkLoginCheck",
            _ => "Unknown",
        };
        Guid? runId = (request.Purpose as DatabaseLoginPurpose.RunCall)?.RunId;
        Guid? jobId = request.Purpose switch
        {
            DatabaseLoginPurpose.ConnectionTest t => t.TestId,
            DatabaseLoginPurpose.Introspection i => i.JobId,
            DatabaseLoginPurpose.QueryTest q => q.JobId,
            DatabaseLoginPurpose.LinkLoginCheck l => l.JobId,
            _ => null,
        };
        var scopeName = request.ScopeName ?? string.Empty;

        var host = request.Server is null || request.Port is null ? null : CredentialHostNormalizer.FromServer(request.Server, request.Port.Value).Value;
        if (host is null || purpose == "Unknown" || (runId is not null && string.IsNullOrWhiteSpace(request.ScopeName)))
        {
            await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, "HostInvalid", null, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
        }

        // WB-F01(a): the host decision is the Runner's own for EVERY purpose. A job re-reads its revision (state, scope, server, port) itself instead of leaving the decision to the Broker.
        var policyScope = scopeName;
        var policyState = CredentialRevisionState.Active;
        var policyPurpose = CredentialHostPurpose.RunCall;
        if (runId is null)
        {
            RelationalLoginTarget? target;
            try
            {
                target = await _targets.FindAsync(request.TenantId, request.ConnectionId, request.RevisionId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational login for connection {ConnectionId}: the job target could not be read ({FailureType}); no lease was requested.", request.ConnectionId, ex.GetType().Name);
                target = null;
            }

            var ownHost = target is null ? null : CredentialHostNormalizer.FromServer(target.Server, target.Port).Value;
            if (target is null
                || ownHost is null
                || !string.Equals(target.TargetType, CredentialHostNormalizer.RelationalTargetType, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(target.ScopeName)
                || target.RevisionStatus is not ("Draft" or "Active")
                || (request.Purpose is DatabaseLoginPurpose.LinkLoginCheck && target.RevisionStatus != "Active"))
            {
                await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, "TargetNotAvailable", "Refused", cancellationToken).ConfigureAwait(false);
                return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
            }

            if (!SameDestination(ownHost.Name, ownHost.Port, host))
            {
                // The details changed between the caller's read and this one: nothing was leased and nothing is dialled.
                _logger.LogWarning("Relational login for connection {ConnectionId}: the server changed between the two reads; refused with {Code}.", request.ConnectionId, RelationalErrorCodes.LoginHostMismatch);
                await RecordQuietlyAsync(request, runId, jobId, target.ScopeName, null, purpose, false, "ServerChanged", "Refused", cancellationToken).ConfigureAwait(false);
                return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginHostMismatch);
            }

            scopeName = target.ScopeName;
            policyScope = target.ScopeName;
            policyState = target.RevisionStatus == "Active" ? CredentialRevisionState.Active : CredentialRevisionState.Draft;
            policyPurpose = request.Purpose switch
            {
                DatabaseLoginPurpose.Introspection => CredentialHostPurpose.Introspection,
                DatabaseLoginPurpose.QueryTest => CredentialHostPurpose.QueryTest,
                DatabaseLoginPurpose.LinkLoginCheck => CredentialHostPurpose.LinkLoginCheck,
                _ => CredentialHostPurpose.ConnectionTest,
            };
        }

        string? hostPolicy;
        bool? approvedDestinationSubmitted = null;
        {
            CredentialHostDecision decision;
            try
            {
                decision = await _hostPolicy.EvaluateAsync(
                    new CredentialHostQuery(request.TenantId, CredentialHostNormalizer.RelationalTargetType, policyScope, host, policyState, policyPurpose, request.RevisionId),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational login for connection {ConnectionId}: the destination binding decision failed ({FailureType}); no lease was requested.", request.ConnectionId, ex.GetType().Name);
                decision = CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable);
            }

            hostPolicy = decision.HostPolicy ?? decision.ReasonCode;
            approvedDestinationSubmitted = decision.ViaApprovedDestination ? decision.RevisionSubmitted : null;
            if (!decision.MayDeliver)
            {
                await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, decision.ReasonCode ?? "Refused", hostPolicy, cancellationToken).ConfigureAwait(false);
                return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
            }
        }

        Guid leaseId;
        Dictionary<string, string>? fields;
        string? approvedServer;
        int? approvedPort;
        string? issuedScopeName = null;
        Guid? linkId = null;
        Guid? linkRevisionId = null;
        bool probeLease = runId is null;
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(request.TenantId);
            if (probeLease)
            {
                var lease = await _probes.RequestRelationalProbeAsync(jobId!.Value, cancellationToken).ConfigureAwait(false);
                leaseId = lease.LeaseId;
                fields = lease.Secret?.Reveal();
                approvedServer = lease.ApprovedServer;
                approvedPort = lease.ApprovedPort;
                if (request.Purpose is DatabaseLoginPurpose.LinkLoginCheck)
                {
                    // build-project-connections-b L2: the Broker issued the LINK revision's pair for the Active destination; the delivery audit records the issued scope name and the link ids.
                    issuedScopeName = lease.ScopeName;
                    linkId = lease.LinkId;
                    linkRevisionId = lease.LinkRevisionId;
                }
            }
            else
            {
                var lease = await _leases.RequestAsync(
                    new CredentialLeaseRequest(new RunId(runId!.Value), new CredentialScope(CredentialHostNormalizer.RelationalTargetType, scopeName), MaxLeaseTtl, request.ConnectionId, (request.Purpose as DatabaseLoginPurpose.RunCall)?.OperationKey), cancellationToken).ConfigureAwait(false);
                leaseId = lease.LeaseId;
                fields = lease.Secret?.Reveal();
                approvedServer = lease.ApprovedServer;
                approvedPort = lease.ApprovedPort;

                // build-project-connections D4, SE-P12: the Broker issues the project link's login, so the lease's pair can differ from the requested one. Nothing below compares the pair (only the
                // destination and the material shape are checked, unchanged); the audit records the ISSUED scope name and the link.
                issuedScopeName = lease.Scope.ScopeName;
                linkId = lease.LinkId;
                linkRevisionId = lease.LinkRevisionId;
            }
        }
        catch (CredentialCheckoutDeniedException denied)
        {
            // D4: a project link denial keeps its stable code so the Runner can give the plain refusal; any other denial stays LOGIN_REFUSED.
            await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, denied.Code ?? "LeaseDenied", hostPolicy, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(denied.Code is RelationalErrorCodes.ProjectNotLinked or RelationalErrorCodes.OperationNotAllowed or RelationalErrorCodes.LinkLoginInvalid or RelationalErrorCodes.LoginNotInVault ? denied.Code : RelationalErrorCodes.LoginRefused);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Relational login for connection {ConnectionId}: the Broker lease failed ({FailureType}); no other source is tried.", request.ConnectionId, ex.GetType().Name);
            await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, "LeaseFailed", hostPolicy, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginSourceUnavailable);
        }

        // WB-F01(b): the Broker says which server it approved. It must be the one decided on here (and the one about to be dialled); otherwise the lease is given back and no login is handed out.
        if (approvedServer is null || approvedPort is null || !SameDestination(approvedServer, approvedPort.Value, host))
        {
            fields?.Clear();
            _logger.LogWarning("Relational login for connection {ConnectionId}: the Broker approved a different server than the one to be dialled; lease revoked, refused with {Code}.", request.ConnectionId, RelationalErrorCodes.LoginHostMismatch);
            await RevokeAsync(request.TenantId, leaseId, probeLease).ConfigureAwait(false);
            await RecordQuietlyAsync(request, runId, jobId, issuedScopeName ?? scopeName, leaseId, purpose, false, "ApprovedServerMismatch", hostPolicy, cancellationToken, linkId, linkRevisionId).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginHostMismatch);
        }

        // W29: exactly username and password; anything else is refused and the lease is given back at once.
        if (fields is null || fields.Count != 2 || !fields.TryGetValue("username", out var user) || !fields.TryGetValue("password", out var password) || string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
        {
            fields?.Clear();
            await RevokeAsync(request.TenantId, leaseId, probeLease).ConfigureAwait(false);
            await RecordQuietlyAsync(request, runId, jobId, issuedScopeName ?? scopeName, leaseId, purpose, false, "SecretShapeInvalid", hostPolicy, cancellationToken, linkId, linkRevisionId).ConfigureAwait(false);
            // A distinct outcome code so the Console can say what is wrong; the audit reason above is unchanged.
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginNotSqlPassword);
        }

        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(leaseId.ToString("D"))))[..16].ToLowerInvariant();
        var tenantForRevoke = request.TenantId;
        var login = DatabaseLogin.SqlPassword(user, password.AsSpan(), version, DatabaseServerKey.For(approvedServer, approvedPort.Value), () => RevokeOnDispose(tenantForRevoke, leaseId, probeLease), issuedScopeName, linkRevisionId);
        fields.Clear();

        try
        {
            await _audit.RecordAsync(
                new DatabaseLoginDelivery(request.TenantId, runId, jobId, request.ConnectionId, issuedScopeName ?? scopeName, leaseId, purpose, true, null, hostPolicy, policyState.ToString(), approvedDestinationSubmitted, linkId, linkRevisionId), required: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Relational login for connection {ConnectionId}: the delivery audit record could not be written ({FailureType}); the login is withheld.", request.ConnectionId, ex.GetType().Name);
            login.Dispose();
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
        }

        return DatabaseLoginResult.Ok(login);
    }

    /// <summary>True when the normalised destination equals the host the caller is about to dial (ordinal name, equal port).</summary>
    private static bool SameDestination(string name, int port, CredentialHost host) => port == host.Port && string.Equals(name, host.Name, StringComparison.Ordinal);

    /// <summary>The release callback of a login: starts the revoke (20 s budget of its own) and waits at most <see cref="DisposeWait"/> for it (WB-F05); it never throws.</summary>
    /// <remarks>Steps: run the revoke on the pool, wait the short bound, then return whether or not it finished. A slow Broker costs the caller two seconds at most; the revoke carries on and logs its own failure, and the lease TTL and the Broker reaper are the backstop.</remarks>
    private void RevokeOnDispose(Guid tenantId, Guid leaseId, bool probeLease)
    {
        try
        {
            var revoke = Task.Run(() => RevokeAsync(tenantId, leaseId, probeLease));
            revoke.Wait(DisposeWait);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Relational login lease revoke raised {FailureType}; the Broker's TTL and reaper are the backstop.", ex.GetType().Name);
        }
    }

    /// <summary>Revokes a lease inside a tenant scope with a 20 s budget; a failure is logged by type only.</summary>
    private async Task RevokeAsync(Guid tenantId, Guid leaseId, bool probeLease)
    {
        using var budget = new CancellationTokenSource(RevokeBudget);
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(tenantId);
            if (probeLease)
            {
                await _probes.RevokeProbeAsync(leaseId, budget.Token).ConfigureAwait(false);
            }
            else
            {
                await _leases.RevokeAsync(new CredentialLease(leaseId, new RunId(Guid.NewGuid()), new CredentialScope(CredentialHostNormalizer.RelationalTargetType, "revoke"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), budget.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Relational login lease revoke failed ({FailureType}); the Broker's TTL and reaper are the backstop.", ex.GetType().Name);
        }
    }

    /// <summary>Writes a refusal audit record best effort (the refusal is returned whether or not the write works).</summary>
    private async Task RecordQuietlyAsync(DatabaseLoginRequest request, Guid? runId, Guid? jobId, string scopeName, Guid? leaseId, string purpose, bool delivered, string reason, string? hostPolicy, CancellationToken cancellationToken, Guid? linkId = null, Guid? linkRevisionId = null)
    {
        try
        {
            await _audit.RecordAsync(new DatabaseLoginDelivery(request.TenantId, runId, jobId, request.ConnectionId, scopeName, leaseId, purpose, delivered, reason, hostPolicy, LinkId: linkId, LinkRevisionId: linkRevisionId), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Relational login refusal audit record could not be written ({FailureType}).", ex.GetType().Name);
        }
    }
}
