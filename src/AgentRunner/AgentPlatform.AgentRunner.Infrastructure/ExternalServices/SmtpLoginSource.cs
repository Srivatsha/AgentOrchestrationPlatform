// File: SmtpLoginSource.cs
// The Runner's SMTP login source for the "Send email" step (build-send-email-step; the same shape as BrokerDatabaseLoginSource and MailboxCredentialSource). It lives in
// AgentRunner.Infrastructure because it uses the Runtime Broker client and ServiceCallScope; the EmailIntake projects stay Broker-free.
//   * Host decision FIRST: the connection revision's approved SMTP host and port are put to ICredentialHostPolicy with purpose MailboxSend (the binding rule: an ACTIVE revision's approved
//     SMTP destination only; never the IMAP server, never a Draft). A refusal requests NO lease.
//   * ONE lease per send through POST /credentials with the run id, target type Mailbox, the connection's pair (the Broker requires it to equal the Active revision's), the connection id and
//     the operation key email.send. The Broker (policy evaluator, then ProjectLinkPolicy) issues the PROJECT LINK revision's login for this one send, only when the link has the Send
//     permission; the lease is revoked when the returned lease is disposed.
//   * Approved destination: the lease names the host and port the Broker approved; anything but the exact normalised host about to be dialled revokes the lease and returns HOST_MISMATCH:
//     nothing connects.
//   * Material shape: exactly { "username", "password" }, each non-empty; anything else is SECRET_SHAPE_INVALID, the revealed dictionary is cleared and the lease revoked at once.
//   * A Broker denial keeps its stable code when it is one the step explains (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, SEND_NOT_ALLOWED, CONNECTION_NOT_SENDABLE, LINK_LOGIN_INVALID,
//     LOGIN_NOT_IN_VAULT); every other denial or failure is LOGIN_REFUSED. The step audits the outcome; nothing here logs a name, a pair, a vault path or a value.
// There is no retry: one request, one lease.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.EmailIntake.Application;
using Microsoft.Extensions.Logging;

/// <summary>What the step asks the login source for.</summary>
/// <param name="TenantId">The run's tenant (validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="ConnectionId">The mailbox connection.</param>
/// <param name="RevisionId">The connection's Active revision.</param>
/// <param name="ScopeName">The Active revision's credential scope name (the pair the Broker matches).</param>
/// <param name="SmtpServer">The approved SMTP server.</param>
/// <param name="SmtpPort">The approved SMTP port.</param>
public sealed record SmtpLoginRequest(Guid TenantId, Guid RunId, Guid ConnectionId, Guid RevisionId, string ScopeName, string SmtpServer, int SmtpPort);

/// <summary>A leased send login; disposing clears the material and revokes the Broker lease.</summary>
public interface ISmtpLoginLease : IAsyncDisposable
{
    /// <summary>The login (username and password) for this one send.</summary>
    MailboxCredential Credential { get; }

    /// <summary>The project link whose login was issued, or null.</summary>
    Guid? LinkId { get; }

    /// <summary>The link revision whose login was issued, or null.</summary>
    Guid? LinkRevisionId { get; }
}

/// <summary>The answer of the login source: a lease, or a stable refusal code.</summary>
/// <param name="Lease">The lease, or null when refused.</param>
/// <param name="Code">The refusal code, or null.</param>
/// <param name="LinkId">The link of a refusal that found one, else null.</param>
/// <param name="LinkRevisionId">The link revision of a refusal that found one, else null.</param>
public sealed record SmtpLoginResult(ISmtpLoginLease? Lease, string? Code, Guid? LinkId = null, Guid? LinkRevisionId = null);

/// <summary>Leases the SMTP login of a project link for one send.</summary>
public interface ISmtpLoginSource
{
    /// <summary>Leases the login for one send.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The lease, or a refusal code.</returns>
    Task<SmtpLoginResult> AcquireAsync(SmtpLoginRequest request, CancellationToken cancellationToken);
}

/// <summary>Leases SMTP logins from the Credential Broker.</summary>
public sealed class BrokerSmtpLoginSource : ISmtpLoginSource
{
    /// <summary>The lease the source asks for: connect (30 s) plus sign in plus one send (60 s) with a little room, about 100 s. The Broker only clamps a request DOWN to its maximum (one hour), so the shorter ask is honoured; a lease the send never needs is not left open longer.</summary>
    public static readonly TimeSpan LeaseTtl = TimeSpan.FromSeconds(100);

    private static readonly TimeSpan RevokeBudget = TimeSpan.FromSeconds(20);
    private static readonly string[] ShapeFields = { "username", "password" };

    private readonly ICredentialBrokerClient _leases;
    private readonly ICredentialHostPolicy _hostPolicy;
    private readonly ILogger<BrokerSmtpLoginSource> _logger;

    /// <summary>Creates the source.</summary>
    /// <param name="leases">The run lease client (POST /credentials, revoke).</param>
    /// <param name="hostPolicy">The destination binding rule.</param>
    /// <param name="logger">Logs ids and codes only.</param>
    public BrokerSmtpLoginSource(ICredentialBrokerClient leases, ICredentialHostPolicy hostPolicy, ILogger<BrokerSmtpLoginSource> logger)
    {
        _leases = leases;
        _hostPolicy = hostPolicy;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Normalise the approved SMTP host and port (invalid: HOST_NOT_LISTED, nothing requested).
    /// 2. The host decision with purpose MailboxSend on the Active revision; a refusal or a failed read is HOST_NOT_LISTED and no lease is requested.
    /// 3. Request the lease inside the tenant's ServiceCallScope (operation key email.send); a denial keeps an explained code, anything else is LOGIN_REFUSED.
    /// 4. The lease's approved server and port must equal the host to be dialled (else clear, revoke, HOST_MISMATCH).
    /// 5. The material must be exactly username and password (else clear, revoke, SECRET_SHAPE_INVALID).
    /// 6. Return the lease that revokes on dispose.
    /// </remarks>
    public async Task<SmtpLoginResult> AcquireAsync(SmtpLoginRequest request, CancellationToken cancellationToken)
    {
        var host = CredentialHostNormalizer.FromServer(request.SmtpServer, request.SmtpPort).Value;
        if (host is null)
        {
            return new SmtpLoginResult(null, "HOST_NOT_LISTED");
        }

        CredentialHostDecision decision;
        try
        {
            decision = await _hostPolicy.EvaluateAsync(
                new CredentialHostQuery(request.TenantId, CredentialHostNormalizer.MailboxTargetType, request.ScopeName, host, CredentialRevisionState.Active, CredentialHostPurpose.MailboxSend, request.RevisionId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Send login for connection {ConnectionId}: the destination binding decision failed ({FailureType}); no lease was requested.", request.ConnectionId, ex.GetType().Name);
            decision = CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable);
        }

        if (!decision.MayDeliver)
        {
            _logger.LogWarning("Send login for connection {ConnectionId}: the destination binding refused ({Reason}); no lease was requested.", request.ConnectionId, decision.ReasonCode);
            return new SmtpLoginResult(null, "HOST_NOT_LISTED");
        }

        CredentialLease lease;
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(request.TenantId);
            lease = await _leases.RequestAsync(
                new CredentialLeaseRequest(new RunId(request.RunId), new CredentialScope(CredentialHostNormalizer.MailboxTargetType, request.ScopeName), LeaseTtl, request.ConnectionId, MailboxOperationKeys.Send),
                cancellationToken).ConfigureAwait(false);
        }
        catch (CredentialCheckoutDeniedException denied)
        {
            var code = denied.Code is "PROJECT_NOT_LINKED" or "OPERATION_NOT_ALLOWED" or "SEND_NOT_ALLOWED" or "CONNECTION_NOT_SENDABLE" or "LINK_LOGIN_INVALID" or "LOGIN_NOT_IN_VAULT" ? denied.Code : "LOGIN_REFUSED";
            _logger.LogWarning("Send login for connection {ConnectionId}: the Broker denied the lease ({Code}).", request.ConnectionId, code);
            return new SmtpLoginResult(null, code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Send login for connection {ConnectionId}: the Broker lease failed ({FailureType}).", request.ConnectionId, ex.GetType().Name);
            return new SmtpLoginResult(null, "LOGIN_REFUSED");
        }

        var fields = lease.Secret?.Reveal();
        if (lease.ApprovedServer is null || lease.ApprovedPort is null || lease.ApprovedPort.Value != host.Port || !string.Equals(lease.ApprovedServer, host.Name, StringComparison.Ordinal))
        {
            fields?.Clear();
            _logger.LogWarning("Send login for connection {ConnectionId}: the Broker approved a different server than the one to be dialled; lease revoked.", request.ConnectionId);
            await RevokeAsync(request.TenantId, lease).ConfigureAwait(false);
            return new SmtpLoginResult(null, "HOST_MISMATCH", lease.LinkId, lease.LinkRevisionId);
        }

        if (fields is null || fields.Count != ShapeFields.Length || ShapeFields.Any(name => !fields.TryGetValue(name, out var value) || string.IsNullOrEmpty(value)))
        {
            fields?.Clear();
            await RevokeAsync(request.TenantId, lease).ConfigureAwait(false);
            return new SmtpLoginResult(null, MailboxErrorCodes.SecretShapeInvalid, lease.LinkId, lease.LinkRevisionId);
        }

        var credential = new MailboxCredential(fields);
        fields.Clear();
        return new SmtpLoginResult(new Lease(this, request.TenantId, lease, credential), null);
    }

    /// <summary>Revokes a lease at the Broker within the budget; never throws.</summary>
    private async Task RevokeAsync(Guid tenantId, CredentialLease lease)
    {
        using var budget = new CancellationTokenSource(RevokeBudget);
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(tenantId);
            await _leases.RevokeAsync(lease with { Secret = null }, budget.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Send login lease revoke failed ({FailureType}); the Broker's TTL and reaper are the backstop.", ex.GetType().Name);
        }
    }

    /// <summary>A delivered send login; disposing clears the material and revokes the lease.</summary>
    private sealed class Lease : ISmtpLoginLease
    {
        private readonly BrokerSmtpLoginSource _owner;
        private readonly Guid _tenantId;
        private readonly CredentialLease _lease;
        private int _disposed;

        /// <summary>Creates the delivered lease.</summary>
        /// <param name="owner">The source that issued it (it revokes at the Broker).</param>
        /// <param name="tenantId">The tenant whose ServiceCallScope the revoke runs in.</param>
        /// <param name="lease">The Broker lease (its secret already cleared into <paramref name="credential"/>).</param>
        /// <param name="credential">The username and password for this one send.</param>
        public Lease(BrokerSmtpLoginSource owner, Guid tenantId, CredentialLease lease, MailboxCredential credential)
        {
            _owner = owner;
            _tenantId = tenantId;
            _lease = lease;
            Credential = credential;
        }

        /// <inheritdoc/>
        public MailboxCredential Credential { get; }

        /// <inheritdoc/>
        public Guid? LinkId => _lease.LinkId;

        /// <inheritdoc/>
        public Guid? LinkRevisionId => _lease.LinkRevisionId;

        /// <inheritdoc/>
        /// <remarks>Steps: the first call only (a second is a no-op): clear the credential material, then revoke the lease at the Broker within the revoke budget (never throws).</remarks>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            Credential.Dispose();
            await _owner.RevokeAsync(_tenantId, _lease).ConfigureAwait(false);
        }
    }
}
