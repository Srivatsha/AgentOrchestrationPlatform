// File: ProbeCredentialBrokerService.cs
// The run-less PROBE lease (build-connector-credentials part 3): the credential of one claimed "Test connection". A connection test has no run, so the
// run-bound ICredentialBroker cannot serve it; this is a separate, tightly bounded path (own route, own permission, own TTL ceiling, own cap).
//
// Properties this file is load-bearing for:
//   - Everything is derived server-side from the claimed ConnectionTests row: the tenant must equal the token's tenant, the row must be Running (claimed, not
//     finished), and the target type, scope name AND DESTINATION HOST come from that row's revision. The request carries the test id and nothing else.
//   - Host binding (build-connection-wizard W8; supersedes CC-F02's "a Draft is never probed with its credential"): the revision's own base URL host is put to
//     ICredentialHostPolicy. An ACTIVE revision is granted when its host is on a bound scope's list, or its scope has no list (NoListLegacyAllow, audited as such).
//     A DRAFT revision is granted ONLY when its host is on a BOUND scope's list (listed hosts were approved by a second person); otherwise HostNotAllowed. The row's kind
//     must be one of the three known kinds and its method GET or HEAD (a null method counts as GET for a reachability test).
//   - ONE denial for an unknown, foreign, unclaimed, finished or scope-less test (ProbeNotAvailable): no oracle for another tenant's test ids.
//   - Fail closed: the lease record is persisted, then the REQUIRED audit record (broker.probe.granted) is written; a failure of either revokes the backend lease
//     and issues nothing. A denial's audit write is best effort (the denial is returned regardless).
//   - Bounded: the TTL is fixed at ProbeMaxTtl (never above MaxTtl, no caller input); one unrevoked lease per test (a filtered unique index backs the check);
//     a per-tenant hourly probe cap; and probe leases count towards the tenant's hourly lease quota together with run grants.
//   - security.CredentialAuditLog is NOT written for a probe: its RunId is a NOT NULL foreign key and a probe has no run. The platform audit
//     (audit.AuditEvents, no foreign key) is the record: broker.probe.granted / denied / failed with the connectionTestId attribute and RunId NULL.
//   - The secret value never leaves this class except inside the returned lease; nothing here logs or audits a value.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialHosts.Domain;

using Microsoft.Extensions.Logging;

/// <summary>Issues probe leases for claimed connection tests.</summary>
public sealed class ProbeCredentialBrokerService : IProbeCredentialBroker
{
    private const string RunningStatus = "Running";

    private readonly IProbeTestReader _tests;
    private readonly ICredentialHostPolicy _hostPolicy;
    private readonly ISecretBackend _secretBackend;
    private readonly ILeaseStore _leaseStore;
    private readonly ITenantCredentialQuotaReader _quotaReader;
    private readonly IBrokerAuditTrail _auditTrail;
    private readonly CredentialBrokerPolicyOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProbeCredentialBrokerService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="tests">Reads the claimed test row and its revision's credential pointer and base URL.</param>
    /// <param name="hostPolicy">Decides whether the revision's host may receive the credential (allowed hosts per scope).</param>
    /// <param name="secretBackend">Issues and revokes the secret.</param>
    /// <param name="leaseStore">Persists the lease record and answers the outstanding-lease and cap questions.</param>
    /// <param name="quotaReader">The tenant's hourly lease ceiling and its run-grant count.</param>
    /// <param name="auditTrail">Writes the platform audit record (required for a grant).</param>
    /// <param name="options">The TTL ceiling and the probe cap.</param>
    /// <param name="timeProvider">The clock (tests control it).</param>
    /// <param name="logger">Logs refusals and failures (ids and exception types only).</param>
    public ProbeCredentialBrokerService(
        IProbeTestReader tests,
        ICredentialHostPolicy hostPolicy,
        ISecretBackend secretBackend,
        ILeaseStore leaseStore,
        ITenantCredentialQuotaReader quotaReader,
        IBrokerAuditTrail auditTrail,
        CredentialBrokerPolicyOptions options,
        TimeProvider timeProvider,
        ILogger<ProbeCredentialBrokerService> logger)
    {
        _tests = tests;
        _hostPolicy = hostPolicy;
        _secretBackend = secretBackend;
        _leaseStore = leaseStore;
        _quotaReader = quotaReader;
        _auditTrail = auditTrail;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: see <see cref="IProbeCredentialBroker.RequestProbeAsync"/>; each numbered step is enforced below in that order.
    /// </remarks>
    public async Task<CredentialLease> RequestProbeAsync(ProbeRequest request)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var tenant = request.Caller.TenantId;

        // 1. The claimed row, derived server-side. Unknown, foreign, unclaimed, finished, wrong revision state or no scope: one answer.
        var test = await _tests.FindAsync(request.ConnectionTestId).ConfigureAwait(false);
        if (test is null
            || test.TenantId != tenant.Value
            || !string.Equals(test.Status, RunningStatus, StringComparison.Ordinal)
            || !(string.Equals(test.RevisionStatus, "Active", StringComparison.Ordinal) || string.Equals(test.RevisionStatus, "Draft", StringComparison.Ordinal))
            || string.IsNullOrWhiteSpace(test.TargetType)
            || string.IsNullOrWhiteSpace(test.ScopeName)
            || test.TargetType!.Length > 50
            || test.ScopeName!.Length > 100)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeNotAvailable).ConfigureAwait(false);
        }

        var scope = new CredentialScope(test.TargetType, test.ScopeName);
        var revisionState = string.Equals(test.RevisionStatus, "Active", StringComparison.Ordinal) ? CredentialRevisionState.Active : CredentialRevisionState.Draft;

        // 1b. Host binding (W8). The kind and method are the row's own; the host is the revision row's own base URL: nothing here comes from the request.
        var kindOk = test.Kind is "Reachability" or "TestRequest" or "SampleRequest";
        var methodOk = test.RequestMethod is "GET" or "HEAD" || (test.RequestMethod is null && test.Kind == "Reachability");
        if (!kindOk || !methodOk)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.HostNotAllowed, scope, revisionState, "TestNotPermitted").ConfigureAwait(false);
        }

        var host = Uri.TryCreate(test.RevisionBaseUrl, UriKind.Absolute, out var baseUri) ? CredentialHostNormalizer.FromUrl(baseUri).Value : null;
        // WA-F02: SampleRequest and TestRequest are new capabilities: a scope with no allowed-hosts list never delivers for them, even on an Active revision (decision table row 4).
        // Only the Reachability probe keeps the legacy no-list behaviour for an Active revision.
        var purpose = test.Kind switch
        {
            "SampleRequest" => CredentialHostPurpose.SampleRequest,
            "TestRequest" => CredentialHostPurpose.TestRequest,
            _ => CredentialHostPurpose.ConnectionTest,
        };
        var decision = host is null
            ? CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid)
            : await _hostPolicy.EvaluateAsync(new CredentialHostQuery(tenant.Value, scope.TargetType, scope.ScopeName, host, revisionState, purpose), CancellationToken.None).ConfigureAwait(false);
        if (!decision.MayDeliver)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.HostNotAllowed, scope, revisionState, decision.ReasonCode ?? "Refused").ConfigureAwait(false);
        }

        // 2. One unrevoked lease per test; the per-tenant probe cap; the tenant's hourly lease quota (run grants plus probe leases).
        if (await _leaseStore.HasOutstandingProbeLeaseAsync(request.ConnectionTestId).ConfigureAwait(false))
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeLeaseOutstanding).ConfigureAwait(false);
        }

        var windowStart = _timeProvider.GetUtcNow().AddHours(-1);
        var probeCount = await _leaseStore.CountProbeLeasesAsync(tenant, windowStart).ConfigureAwait(false);
        if (probeCount >= _options.ProbeMaxPerTenantPerHour)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeCapExceeded).ConfigureAwait(false);
        }

        var quota = await _quotaReader.GetQuotaStatusAsync(tenant, windowStart).ConfigureAwait(false);
        if (quota.MaxLeasesPerHour is not { } maxPerHour || quota.CurrentCountInWindow + probeCount >= maxPerHour)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.QuotaExceeded).ConfigureAwait(false);
        }

        // 3. Issue with the fixed probe TTL (never above the Broker maximum, never caller-chosen).
        var ttl = _options.ProbeMaxTtl > _options.MaxTtl ? _options.MaxTtl : _options.ProbeMaxTtl;
        if (ttl <= TimeSpan.Zero)
        {
            ttl = TimeSpan.FromSeconds(1);
        }

        CredentialLease lease;
        CredentialLease? obtained = null;
        try
        {
            obtained = await _secretBackend.IssueAsync(tenant, scope, ttl).ConfigureAwait(false);
            if (obtained.Secret is null)
            {
                throw new InvalidOperationException("The secret backend issued a lease without a credential value.");
            }

            obtained.AssociateTenant(tenant);
            obtained.ClampExpiry(obtained.IssuedAt + ttl);
            lease = obtained;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The secret backend did not issue a probe credential for test {TestId} ({FailureType}).", request.ConnectionTestId, ex.GetType().Name);
            if (obtained is not null)
            {
                await RevokeBackendQuietlyAsync(obtained).ConfigureAwait(false);
            }

            await TryTrailAsync(Entry(BrokerAuditKind.ProbeFailed, request, started, "BackendFailed", scope)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        // 4. Record, then the required audit. Either failure revokes the backend lease and issues nothing.
        var record = new LeaseRecord(lease.LeaseId, null, tenant, lease.Scope, lease.BackendLeaseId, request.Caller.ClientId, lease.IssuedAt, lease.ExpiresAt, null, request.ConnectionTestId);
        try
        {
            await _leaseStore.AddAsync(record).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The probe lease record {LeaseId} (test {TestId}) could not be written ({FailureType}); revoking the backend lease and issuing nothing.", lease.LeaseId, request.ConnectionTestId, ex.GetType().Name);
            await RevokeBackendQuietlyAsync(lease).ConfigureAwait(false);
            await TryTrailAsync(Entry(BrokerAuditKind.ProbeFailed, request, started, "RecordWriteFailed", scope, lease)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        try
        {
            await _auditTrail.RecordAsync(Entry(BrokerAuditKind.ProbeGranted, request, started, null, scope, lease, ttl, revisionState, decision.HostPolicy), required: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The probe grant audit write for lease {LeaseId} (test {TestId}) failed ({FailureType}); revoking the lease and issuing nothing.", lease.LeaseId, request.ConnectionTestId, ex.GetType().Name);
            if (await RevokeBackendQuietlyAsync(lease).ConfigureAwait(false))
            {
                await MarkRevokedQuietlyAsync(lease.LeaseId).ConfigureAwait(false);
            }

            await TryTrailAsync(Entry(BrokerAuditKind.ProbeFailed, request, started, "AuditWriteFailed", scope, lease)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        return lease;
    }

    /// <summary>Audits a denial (best effort) and builds the exception to throw.</summary>
    /// <param name="request">The request.</param>
    /// <param name="started">The Stopwatch timestamp taken when the call began.</param>
    /// <param name="reason">The deny reason.</param>
    /// <param name="scope">The scope read from the revision, for a host refusal (the row passed its tenant and state checks by then); null for a ProbeNotAvailable denial.</param>
    /// <param name="revisionState">The revision state, for a host refusal.</param>
    /// <param name="hostPolicy">The host decision's reason code, for a host refusal.</param>
    /// <returns>The exception (fixed text: it never names the test, the tenant, the scope or the host).</returns>
    private async Task<CredentialDeniedException> DenyAsync(ProbeRequest request, long started, CredentialDenyReason reason, CredentialScope? scope = null, CredentialRevisionState? revisionState = null, string? hostPolicy = null)
    {
        _logger.LogWarning("Probe lease denied for test {TestId} ({Reason}).", request.ConnectionTestId, reason);
        await TryTrailAsync(Entry(BrokerAuditKind.ProbeDenied, request, started, reason.ToString(), scope, null, null, revisionState, hostPolicy)).ConfigureAwait(false);
        return new CredentialDeniedException(reason, "The probe credential request was denied.");
    }

    /// <summary>Builds the platform audit entry of a probe request.</summary>
    /// <param name="kind">What happened.</param>
    /// <param name="request">The request.</param>
    /// <param name="started">The Stopwatch timestamp taken when the call began.</param>
    /// <param name="reason">The reason code, or null.</param>
    /// <param name="scope">The scope derived from the row (null for a denial: the request supplies none and the row is not trusted for a denied caller).</param>
    /// <param name="lease">The issued lease when there is one.</param>
    /// <param name="requestedTtl">The TTL applied.</param>
    /// <param name="revisionState">Draft or Active (host decisions only).</param>
    /// <param name="hostPolicy">Listed, NoListLegacyAllow or the refusal code (host decisions only).</param>
    /// <returns>The entry.</returns>
    private static BrokerAuditEntry Entry(BrokerAuditKind kind, ProbeRequest request, long started, string? reason, CredentialScope? scope, CredentialLease? lease = null, TimeSpan? requestedTtl = null, CredentialRevisionState? revisionState = null, string? hostPolicy = null) => new()
    {
        Kind = kind,
        TenantId = request.Caller.TenantId,
        ConnectionTestId = request.ConnectionTestId,
        RevisionState = revisionState?.ToString(),
        HostPolicy = hostPolicy,
        Scope = scope,
        LeaseId = lease?.LeaseId,
        ReasonCode = reason,
        RequestedTtl = requestedTtl,
        GrantedTtl = lease is null ? null : lease.ExpiresAt - lease.IssuedAt,
        Duration = System.Diagnostics.Stopwatch.GetElapsedTime(started),
    };

    /// <summary>Writes a platform audit entry best effort; a failure is logged, never thrown.</summary>
    /// <param name="entry">The entry.</param>
    private async Task TryTrailAsync(BrokerAuditEntry entry)
    {
        try
        {
            await _auditTrail.RecordAsync(entry, required: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A platform audit entry ({Kind}) could not be written ({FailureType}).", entry.Kind, ex.GetType().Name);
        }
    }

    /// <summary>Revokes a just-issued backend lease best effort (the fail-closed cleanup paths); never throws.</summary>
    /// <param name="lease">The lease.</param>
    /// <returns>True when the backend revoke succeeded.</returns>
    private async Task<bool> RevokeBackendQuietlyAsync(CredentialLease lease)
    {
        try
        {
            await _secretBackend.RevokeAsync(lease).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cleanup revoke of probe lease {LeaseId} failed ({FailureType}); the reaper retries it from the record.", lease.LeaseId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Marks a lease record revoked; a failure is logged and swallowed (the reaper reconciles it).</summary>
    /// <param name="leaseId">The lease id.</param>
    private async Task MarkRevokedQuietlyAsync(Guid leaseId)
    {
        try
        {
            await _leaseStore.MarkRevokedAsync(leaseId, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Marking probe lease {LeaseId} revoked failed ({FailureType}); the reaper will reconcile it.", leaseId, ex.GetType().Name);
        }
    }
}
