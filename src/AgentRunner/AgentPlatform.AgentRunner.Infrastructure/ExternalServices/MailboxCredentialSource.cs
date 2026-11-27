// File: MailboxCredentialSource.cs
// The Runner's mailbox credential source for email intake (build-email-intake; threat model 5.3; controls EI-C02, EI-C05, EI-C06, EI-C13, EI-C14). It lives in
// AgentRunner.Infrastructure because it uses the Runtime Broker client and ServiceCallScope; the EmailIntake projects stay Broker-free.
//   * Host decision FIRST (EI-C06): for an intake cycle the Active revision's server and port (IMAP) or graph.microsoft.com:443 (Graph) are put to ICredentialHostPolicy (the binding rule: the approved destination of the revision only)
//     with purpose MailboxIntake; a refusal requests NO lease. A mailbox Test/Discover job is decided by the Broker (it reads the job's details snapshot itself).
//   * ONE run-less lease per cycle (or job) through POST /credentials/probe {intakeCycleId | mailboxJobId}; never cached across cycles.
//   * Approved destination (EI-R01, as BrokerDatabaseLoginSource WB-F01(b)): the lease names the server and port the Broker's host decision approved; anything but the
//     exact normalised host about to be dialled revokes the lease, audits ApprovedServerMismatch and returns HOST_MISMATCH: nothing connects.
//   * Cancellation (EI-R08): once a lease exists every exit path, a cancelled one included, clears the material and revokes (own 20 s budget).
//   * Material shape (EI-C02): IMAP exactly { "username", "password" }; Graph exactly { "tenantId", "clientId", "clientSecret" }; any other shape (extra, missing or empty
//     field, a "value" or a connection string) is SECRET_SHAPE_INVALID: the revealed dictionary is cleared and the lease revoked at once.
//   * Audit (EI-C14): runner.mailbox.credential-delivered is written (Granted) BEFORE the credential is returned; a failed write revokes the lease and returns nothing.
//     Refusals are audited with Error and a fixed reason (LeaseDenied, LeaseFailed, SecretShapeInvalid, or the binding refusal code: DestinationMismatch, RevisionNotUsable, Unavailable, HostInvalid ...).
//   * Revoke (EI-C13): the returned lease revokes at the Broker when disposed (20 s budget; the Broker TTL and reaper are the backstop). Nothing here logs a value.
//   * Project links (build-project-connections D4, SE-P12): a CYCLE lease issues the login of the intake's project link, so the leased pair can differ from the connection's own. Only the destination and the
//     material shape are compared (unchanged), so such a lease is accepted; the delivery audit records the ISSUED scope name plus linkId and linkRevisionId. A Broker denial that carries PROJECT_NOT_LINKED,
//     LINK_LOGIN_INVALID or OPERATION_NOT_ALLOWED refuses with IntakeReasonCodes.ProjectNotLinked, which the cycle service turns into the intake's paused reason PROJECT_NOT_LINKED at once.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

/// <summary>Leases mailbox credentials from the Broker for one cycle or job.</summary>
public sealed class MailboxCredentialSource : IIntakeCredentialSource
{
    private static readonly TimeSpan RevokeBudget = TimeSpan.FromSeconds(20);
    private static readonly string[] ImapFields = { "username", "password" };
    private static readonly string[] GraphFields = { "tenantId", "clientId", "clientSecret" };

    private readonly IProbeCredentialBrokerClient _probes;
    private readonly ICredentialHostPolicy _hostPolicy;
    private readonly IIntakeAudit _audit;
    private readonly ILogger<MailboxCredentialSource> _logger;

    /// <summary>Creates the source.</summary>
    /// <param name="probes">The Broker probe client.</param>
    /// <param name="hostPolicy">The credential binding policy (the login goes only to the Active revision's own server and port).</param>
    /// <param name="audit">The intake audit writer.</param>
    /// <param name="logger">The logger.</param>
    public MailboxCredentialSource(IProbeCredentialBrokerClient probes, ICredentialHostPolicy hostPolicy, IIntakeAudit audit, ILogger<MailboxCredentialSource> logger)
    {
        _probes = probes;
        _hostPolicy = hostPolicy;
        _audit = audit;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the host from the connection view; invalid: HostInvalid, nothing requested.
    /// 2. A cycle: the Runner's own host decision (purpose MailboxIntake, Active); a refusal: audited, nothing requested.
    /// 3. Request the probe lease inside the tenant's ServiceCallScope (a denial: LEASE_UNAVAILABLE; a failure: LEASE_UNAVAILABLE).
    /// 4. The lease's approved server and port must equal the host to be dialled (else clear, revoke, audit ApprovedServerMismatch, HOST_MISMATCH).
    /// 5. Check the exact shape for the protocol (else revoke, clear, SECRET_SHAPE_INVALID).
    /// 6. Write the required delivery audit (any failure, cancellation included, disposes and revokes; a non-cancel failure returns AUDIT_FAILED); return the lease that revokes on dispose.
    /// </remarks>
    public async Task<IntakeCredentialResult> AcquireAsync(IntakeCredentialRequest request, CancellationToken cancellationToken)
    {
        var isJob = request.MailboxJobId is not null;
        var ownerId = request.MailboxJobId ?? request.CycleId;
        var purpose = isJob ? "MailboxJob" : "MailboxIntake";
        var target = request.Connection.Target;
        var host = target.Protocol switch
        {
            MailboxProtocols.Imap when target.Server is not null => CredentialHostNormalizer.FromServer(target.Server, target.Port).Value,
            MailboxProtocols.Graph => CredentialHostNormalizer.FromServer("graph.microsoft.com", 443).Value,
            _ => null,
        };
        if (host is null || ownerId == Guid.Empty)
        {
            await RecordAsync(request, purpose, false, "HostInvalid", null, null, cancellationToken).ConfigureAwait(false);
            return new IntakeCredentialResult(null, "HOST_NOT_LISTED");
        }

        var hostText = host.Name + ":" + host.Port;
        string hostPolicy = "BrokerDecided";
        if (!isJob)
        {
            CredentialHostDecision decision;
            try
            {
                decision = await _hostPolicy.EvaluateAsync(
                    new CredentialHostQuery(request.TenantId, CredentialHostNormalizer.MailboxTargetType, request.Connection.ScopeName, host, CredentialRevisionState.Active, CredentialHostPurpose.MailboxIntake, request.Connection.RevisionId),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Mailbox credential for intake {IntakeId}: the destination binding decision failed ({FailureType}); no lease was requested.", request.IntakeId, ex.GetType().Name);
                decision = CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable);
            }

            hostPolicy = decision.HostPolicy ?? decision.ReasonCode ?? "Refused";
            if (!decision.MayDeliver)
            {
                await RecordAsync(request, purpose, false, decision.ReasonCode ?? "Refused", hostPolicy, hostText, cancellationToken).ConfigureAwait(false);
                return new IntakeCredentialResult(null, "HOST_NOT_LISTED");
            }
        }

        Guid leaseId;
        Dictionary<string, string>? fields;
        string? approvedServer;
        int? approvedPort;
        string? issuedScopeName = null;
        Guid? linkId = null;
        Guid? linkRevisionId = null;
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(request.TenantId);
            var lease = await _probes.RequestIntakeProbeAsync(ownerId, isJob, cancellationToken).ConfigureAwait(false);
            leaseId = lease.LeaseId;
            fields = lease.Secret?.Reveal();
            approvedServer = lease.ApprovedServer;
            approvedPort = lease.ApprovedPort;
            issuedScopeName = lease.ScopeName;
            linkId = lease.LinkId;
            linkRevisionId = lease.LinkRevisionId;
        }
        catch (CredentialCheckoutDeniedException denied)
        {
            if (denied.Code == "LOGIN_NOT_IN_VAULT")
            {
                // build-project-connections R3-B5: every check passed and the vault says the intake's login is not there yet: the cycle pauses the intake with LOGIN_NOT_IN_VAULT (a vault team stores it and a person restarts the intake).
                await RecordAsync(request, purpose, false, denied.Code, hostPolicy, hostText, cancellationToken).ConfigureAwait(false);
                return new IntakeCredentialResult(null, IntakeReasonCodes.LoginNotInVault);
            }

            if (denied.Code is "PROJECT_NOT_LINKED" or "LINK_LOGIN_INVALID" or "OPERATION_NOT_ALLOWED")
            {
                // D4: the intake's project has no usable link to this mailbox connection. The cycle pauses the intake with the reason PROJECT_NOT_LINKED (a project admin links the connection and restarts it).
                await RecordAsync(request, purpose, false, denied.Code, hostPolicy, hostText, cancellationToken).ConfigureAwait(false);
                return new IntakeCredentialResult(null, IntakeReasonCodes.ProjectNotLinked);
            }

            await RecordAsync(request, purpose, false, "LeaseDenied", hostPolicy, hostText, cancellationToken).ConfigureAwait(false);
            return new IntakeCredentialResult(null, "LEASE_UNAVAILABLE");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Mailbox credential for {OwnerKind} {OwnerId}: the Broker lease failed ({FailureType}).", isJob ? "mailbox job" : "intake cycle", ownerId, ex.GetType().Name);
            await RecordAsync(request, purpose, false, "LeaseFailed", hostPolicy, hostText, cancellationToken).ConfigureAwait(false);
            return new IntakeCredentialResult(null, "LEASE_UNAVAILABLE");
        }

        // EI-R01 (WB-F01(b)): the Broker says which server and port its host decision approved. It must be exactly the one about to be dialled (the cycle's Active
        // details, or the job's snapshot); otherwise the lease is given back at once and nothing connects.
        if (approvedServer is null || approvedPort is null || approvedPort.Value != host.Port || !string.Equals(approvedServer, host.Name, StringComparison.Ordinal))
        {
            fields?.Clear();
            _logger.LogWarning("Mailbox credential for {OwnerKind} {OwnerId}: the Broker approved a different server than the one to be dialled; lease revoked, refused with {Code}.", isJob ? "mailbox job" : "intake cycle", ownerId, IntakeCredentialRefusals.HostMismatch);
            await RevokeAsync(request.TenantId, leaseId).ConfigureAwait(false);
            await RecordAsync(request, purpose, false, "ApprovedServerMismatch", hostPolicy, hostText, CancellationToken.None, issuedScopeName, linkId, linkRevisionId).ConfigureAwait(false);
            return new IntakeCredentialResult(null, IntakeCredentialRefusals.HostMismatch);
        }

        var expected = target.Protocol == MailboxProtocols.Graph ? GraphFields : ImapFields;
        if (!IsExactShape(fields, expected))
        {
            fields?.Clear();
            await RevokeAsync(request.TenantId, leaseId).ConfigureAwait(false);
            await RecordAsync(request, purpose, false, "SecretShapeInvalid", hostPolicy, hostText, CancellationToken.None, issuedScopeName, linkId, linkRevisionId).ConfigureAwait(false);
            return new IntakeCredentialResult(null, MailboxErrorCodes.SecretShapeInvalid);
        }

        var credential = new MailboxCredential(fields!);
        fields!.Clear();
        try
        {
            await _audit.WriteAsync(Delivery(request, purpose, true, null, hostPolicy, hostText, issuedScopeName, linkId, linkRevisionId), required: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // EI-R08: every failure here, cancellation included, disposes the material and revokes the lease (the revoke has its own budget, never the caller's token).
            credential.Dispose();
            await RevokeAsync(request.TenantId, leaseId).ConfigureAwait(false);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            _logger.LogError("Mailbox credential for {OwnerKind} {OwnerId}: the delivery audit could not be written ({FailureType}); the credential is withheld.", isJob ? "mailbox job" : "intake cycle", ownerId, ex.GetType().Name);
            return new IntakeCredentialResult(null, "AUDIT_FAILED");
        }

        return new IntakeCredentialResult(new Lease(this, request.TenantId, leaseId, credential), null);
    }

    /// <summary>True when the fields are exactly the expected names, each non-empty (EI-C02).</summary>
    /// <param name="fields">The revealed fields.</param>
    /// <param name="expected">The expected names.</param>
    /// <returns>True for the exact shape.</returns>
    internal static bool IsExactShape(IReadOnlyDictionary<string, string>? fields, IReadOnlyCollection<string> expected) =>
        fields is not null && fields.Count == expected.Count && expected.All(name => fields.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value));

    /// <summary>Revokes a lease at the Broker within the budget; never throws.</summary>
    private async Task RevokeAsync(Guid tenantId, Guid leaseId)
    {
        using var budget = new CancellationTokenSource(RevokeBudget);
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(tenantId);
            await _probes.RevokeProbeAsync(leaseId, budget.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Mailbox lease revoke failed ({FailureType}); the Broker's TTL and reaper are the backstop.", ex.GetType().Name);
        }
    }

    /// <summary>Writes a refusal record best effort.</summary>
    private async Task RecordAsync(IntakeCredentialRequest request, string purpose, bool delivered, string reason, string? hostPolicy, string? host, CancellationToken cancellationToken, string? issuedScopeName = null, Guid? linkId = null, Guid? linkRevisionId = null)
    {
        try
        {
            await _audit.WriteAsync(Delivery(request, purpose, delivered, reason, hostPolicy, host, issuedScopeName, linkId, linkRevisionId), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Mailbox credential refusal audit could not be written ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>Builds the delivery record: ids, purpose, host decision and the host (a server name, never a user name, password, vault path or key id).</summary>
    private static IntakeAuditRecord Delivery(IntakeCredentialRequest request, string purpose, bool delivered, string? reason, string? hostPolicy, string? host, string? issuedScopeName = null, Guid? linkId = null, Guid? linkRevisionId = null) => new(
        IntakeAuditEvents.CredentialDelivered,
        request.TenantId,
        null,
        delivered ? IntakeAuditEvents.Granted : IntakeAuditEvents.Error,
        reason,
        new Dictionary<string, object?>
        {
            ["connectionId"] = request.Connection.ConnectionId,
            ["intakeId"] = request.IntakeId == Guid.Empty ? null : request.IntakeId,
            ["intakeCycleId"] = request.CycleId == Guid.Empty ? null : request.CycleId,
            ["mailboxJobId"] = request.MailboxJobId,
            ["purpose"] = purpose,
            ["hostPolicy"] = hostPolicy,
            ["host"] = host,
            ["scopeName"] = issuedScopeName,
            ["linkId"] = linkId,
            ["linkRevisionId"] = linkRevisionId,
        });

    /// <summary>A delivered credential; disposing revokes the Broker lease.</summary>
    private sealed class Lease : IIntakeCredentialLease
    {
        private readonly MailboxCredentialSource _owner;
        private readonly Guid _tenantId;
        private readonly Guid _leaseId;
        private int _disposed;

        public Lease(MailboxCredentialSource owner, Guid tenantId, Guid leaseId, MailboxCredential credential)
        {
            _owner = owner;
            _tenantId = tenantId;
            _leaseId = leaseId;
            Credential = credential;
        }

        public MailboxCredential Credential { get; }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            Credential.Dispose();
            await _owner.RevokeAsync(_tenantId, _leaseId).ConfigureAwait(false);
        }
    }
}
