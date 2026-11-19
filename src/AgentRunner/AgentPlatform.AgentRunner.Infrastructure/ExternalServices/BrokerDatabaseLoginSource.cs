// File: BrokerDatabaseLoginSource.cs
// The vault-delivered SQL login of the Relational engine (build-connection-wizard part B; connection-wizard.md 5.6.1 and 5.6.2; controls W29 to W33; relational model section 9). It is the
// ONE IDatabaseLoginSource the Runner composes in every environment except Development with the integrated-security opt-in (W34), and a failure here NEVER falls through to another source (R35).
// It lives in AgentRunner.Infrastructure because it uses the Runtime Broker client and ServiceCallScope; the RelationalEngine projects stay Broker-free.
//   * RunCall: ONE lease per call (one connection per call, R37) through POST /credentials with the run id, target type Relational, the pinned tool's scope (C19, request.ScopeName),
//     the ConnectionId and a TTL of the call deadline (at most 30 s) plus 60 s, which the Broker clamps; never longer than 90 s here. The host decision (allowed hosts of the scope, the details'
//     server and port, an Active revision) is made BEFORE the lease: no lease is requested for a server the scope does not list. The login is revoked when it is disposed.
//   * ConnectionTest / Introspection: the run-less PROBE lease of the claimed relational job (W31). The Broker reads the job, revision and details itself and decides the host.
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
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

/// <summary>Leases a SQL login from the Credential Broker for one call or one job.</summary>
public sealed class BrokerDatabaseLoginSource : IDatabaseLoginSource
{
    /// <summary>The longest lease TTL the source asks for (30 s call deadline plus 60 s).</summary>
    public static readonly TimeSpan MaxLeaseTtl = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan RevokeBudget = TimeSpan.FromSeconds(20);

    private readonly ICredentialBrokerClient _leases;
    private readonly IProbeCredentialBrokerClient _probes;
    private readonly ICredentialHostPolicy _hostPolicy;
    private readonly IDatabaseLoginDeliveryAudit _audit;
    private readonly ILogger<BrokerDatabaseLoginSource> _logger;

    /// <summary>Creates the source.</summary>
    /// <param name="leases">The run lease client (POST /credentials, revoke).</param>
    /// <param name="probes">The run-less probe lease client (POST /credentials/probe, revoke).</param>
    /// <param name="hostPolicy">The allowed-hosts decision (applies to Relational scopes too).</param>
    /// <param name="audit">The login delivery audit.</param>
    /// <param name="logger">Logs ids and codes only.</param>
    public BrokerDatabaseLoginSource(ICredentialBrokerClient leases, IProbeCredentialBrokerClient probes, ICredentialHostPolicy hostPolicy, IDatabaseLoginDeliveryAudit audit, ILogger<BrokerDatabaseLoginSource> logger)
    {
        _leases = leases;
        _probes = probes;
        _hostPolicy = hostPolicy;
        _audit = audit;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate the request: server, port and (for a run call) the pinned scope name must be present; the destination must normalise (else LOGIN_REFUSED).
    /// 2. Run call only: decide the allowed-hosts policy for the Active revision BEFORE any lease (Refuse is LOGIN_REFUSED with the audit reason, and no lease is requested).
    /// 3. Lease (per-call lease, or the run-less probe lease of the job) inside a ServiceCallScope for the request's tenant; a denial or failure is LOGIN_REFUSED or LOGIN_SOURCE_UNAVAILABLE.
    /// 4. Check the material shape (exactly username and password), build the login with the bound server and a revoke-on-dispose release, clear the revealed fields.
    /// 5. Write the required audit record; a failed write revokes and refuses. Otherwise return the login.
    /// </remarks>
    public async Task<DatabaseLoginResult> ResolveAsync(DatabaseLoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var purpose = request.Purpose switch
        {
            DatabaseLoginPurpose.RunCall => "RunCall",
            DatabaseLoginPurpose.ConnectionTest => "ConnectionTest",
            DatabaseLoginPurpose.Introspection => "Introspection",
            _ => "Unknown",
        };
        Guid? runId = (request.Purpose as DatabaseLoginPurpose.RunCall)?.RunId;
        Guid? jobId = request.Purpose switch
        {
            DatabaseLoginPurpose.ConnectionTest t => t.TestId,
            DatabaseLoginPurpose.Introspection i => i.JobId,
            _ => null,
        };
        var scopeName = request.ScopeName ?? string.Empty;

        var host = request.Server is null || request.Port is null ? null : CredentialHostNormalizer.FromServer(request.Server, request.Port.Value).Value;
        if (host is null || purpose == "Unknown" || (runId is not null && string.IsNullOrWhiteSpace(request.ScopeName)))
        {
            await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, "HostInvalid", null, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
        }

        string? hostPolicy = null;
        if (runId is not null)
        {
            CredentialHostDecision decision;
            try
            {
                decision = await _hostPolicy.EvaluateAsync(
                    new CredentialHostQuery(request.TenantId, CredentialHostNormalizer.RelationalTargetType, scopeName, host, CredentialRevisionState.Active, CredentialHostPurpose.RunCall),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational login for connection {ConnectionId}: the allowed-hosts decision failed ({FailureType}); no lease was requested.", request.ConnectionId, ex.GetType().Name);
                decision = CredentialHostDecision.Refuse(CredentialHostRefusal.ListUnavailable);
            }

            hostPolicy = decision.HostPolicy ?? decision.ReasonCode;
            if (!decision.MayDeliver)
            {
                await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, decision.ReasonCode ?? "HostNotListed", hostPolicy, cancellationToken).ConfigureAwait(false);
                return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
            }
        }
        else
        {
            hostPolicy = "BrokerDecided";
        }

        Guid leaseId;
        Dictionary<string, string>? fields;
        bool probeLease = runId is null;
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(request.TenantId);
            if (probeLease)
            {
                var lease = await _probes.RequestRelationalProbeAsync(jobId!.Value, cancellationToken).ConfigureAwait(false);
                leaseId = lease.LeaseId;
                fields = lease.Secret?.Reveal();
            }
            else
            {
                var lease = await _leases.RequestAsync(
                    new CredentialLeaseRequest(new RunId(runId!.Value), new CredentialScope(CredentialHostNormalizer.RelationalTargetType, scopeName), MaxLeaseTtl, request.ConnectionId), cancellationToken).ConfigureAwait(false);
                leaseId = lease.LeaseId;
                fields = lease.Secret?.Reveal();
            }
        }
        catch (CredentialCheckoutDeniedException)
        {
            await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, "LeaseDenied", hostPolicy, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Relational login for connection {ConnectionId}: the Broker lease failed ({FailureType}); no other source is tried.", request.ConnectionId, ex.GetType().Name);
            await RecordQuietlyAsync(request, runId, jobId, scopeName, null, purpose, false, "LeaseFailed", hostPolicy, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginSourceUnavailable);
        }

        // W29: exactly username and password; anything else is refused and the lease is given back at once.
        if (fields is null || fields.Count != 2 || !fields.TryGetValue("username", out var user) || !fields.TryGetValue("password", out var password) || string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
        {
            fields?.Clear();
            await RevokeAsync(request.TenantId, leaseId, probeLease).ConfigureAwait(false);
            await RecordQuietlyAsync(request, runId, jobId, scopeName, leaseId, purpose, false, "SecretShapeInvalid", hostPolicy, cancellationToken).ConfigureAwait(false);
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
        }

        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(leaseId.ToString("D"))))[..16].ToLowerInvariant();
        var tenantForRevoke = request.TenantId;
        var login = DatabaseLogin.SqlPassword(user, password.AsSpan(), version, DatabaseServerKey.For(request.Server!, request.Port!.Value), () => RevokeOnDispose(tenantForRevoke, leaseId, probeLease));
        fields.Clear();

        try
        {
            await _audit.RecordAsync(
                new DatabaseLoginDelivery(request.TenantId, runId, jobId, request.ConnectionId, scopeName, leaseId, purpose, true, null, hostPolicy), required: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Relational login for connection {ConnectionId}: the delivery audit record could not be written ({FailureType}); the login is withheld.", request.ConnectionId, ex.GetType().Name);
            login.Dispose();
            return DatabaseLoginResult.Refused(RelationalErrorCodes.LoginRefused);
        }

        return DatabaseLoginResult.Ok(login);
    }

    /// <summary>The release callback of a login: revokes its lease with a 20 s budget; it never throws.</summary>
    private void RevokeOnDispose(Guid tenantId, Guid leaseId, bool probeLease)
    {
        try
        {
            Task.Run(() => RevokeAsync(tenantId, leaseId, probeLease)).GetAwaiter().GetResult();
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
    private async Task RecordQuietlyAsync(DatabaseLoginRequest request, Guid? runId, Guid? jobId, string scopeName, Guid? leaseId, string purpose, bool delivered, string reason, string? hostPolicy, CancellationToken cancellationToken)
    {
        try
        {
            await _audit.RecordAsync(new DatabaseLoginDelivery(request.TenantId, runId, jobId, request.ConnectionId, scopeName, leaseId, purpose, delivered, reason, hostPolicy), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Relational login refusal audit record could not be written ({FailureType}).", ex.GetType().Name);
        }
    }
}
