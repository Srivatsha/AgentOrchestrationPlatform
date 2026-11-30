// File: ProbeCredentialBrokerService.cs
// The run-less PROBE lease (build-connector-credentials part 3; build-connection-wizard W8 and, for relational jobs, W31): the credential of one claimed "Test connection" OR of one claimed
// relational Test or Introspection job. A connection test or a relational job has no run, so the run-bound ICredentialBroker cannot serve it; this is a separate, tightly bounded path
// (own route, own permission, own TTL ceiling, own cap).
//
// Properties this file is load-bearing for:
//   - Everything is derived server-side from the claimed row (connectors.ConnectionTests, or connectors.RelationalIntrospectionJobs for a relational job): the tenant must equal the token's
//     tenant, the row must be Running (claimed, not finished), and the target type, scope name AND DESTINATION HOST come from that row's revision (for a relational job, from the revision's
//     relational details: server and port). The request carries ONE id (test or job) and nothing else; both or neither is a malformed request (400, audited).
//   - Host binding (owner decision 2026-11-20; supersedes the allowed-hosts lists): the credential goes only to the destination of the connection REVISION the row belongs to. The revision id, its
//     status and its destination (relational details, mailbox details or base URL) are read from rows; ICredentialHostPolicy applies the binding rule. An ACTIVE revision is granted for its own
//     destination only. A DRAFT revision is granted only when it has an open submission, for its own destination, and only when that destination is one of the scope's bound destinations
//     (every destination ever approved for the scope, on any connection, archived included, and any earlier open claim) or the scope has none (D1, SE-D01, SE-D02); otherwise HostNotAllowed
//     with the stable refusal code. A test row's kind must be one of the three known kinds and its method GET or HEAD. A relational job must be a Test or Introspection job. Every probe lease
//     response (connection test, relational job, intake cycle, mailbox job) carries the normalised server and port the decision was made on (ApprovedServer / ApprovedPort, WB-F01(b), QA-D04)
//     so the Runner can compare them with its own read before it dials.
//   - ONE denial for an unknown, foreign, unclaimed, finished or scope-less test or job (ProbeNotAvailable): no oracle for another tenant's ids.
//   - Fail closed: the lease record is persisted, then the REQUIRED audit record (broker.probe.granted) is written; a failure of either revokes the backend lease and issues nothing. A denial's
//     audit write is best effort (the denial is returned regardless).
//   - SE-B01(2), SE-B02, SE-B03(2) (project connections part b): a relational job of kind QueryTest maps to purpose QueryTest (NOT a probe purpose, so the Draft Option 2 never applies) and is accepted only
//     on an ACTIVE revision; its leases have their own cap (QueryTestMaxPerTenantPerHour, default 100, configuration can only lower it; denial QueryTestCapExceeded) and count neither in the probe cap nor in the run quota.
//   - build-project-connections-b L2: a relational job of kind LinkLoginCheck maps to purpose LinkLoginCheck (NOT a probe purpose) and is accepted only on the connection's ACTIVE revision (the Active pointer, connection not
//     archived). The job's link revision is authorized explicitly from rows (same tenant, a link of THIS connection, Pending or Approved, link not removed, a frozen pair of the connection's target type); the host policy is
//     asked about the connection's own pair and destination, and the credential issued is the LINK REVISION's frozen pair, for the Active revision's own server and port only (the grant audit records linkId, linkRevisionId,
//     issued and requested pair). Anything else is the single ProbeNotAvailable denial. Own cap LinkLoginCheckMaxPerTenantPerHour (default 100, configuration can only lower it; denial LinkLoginCheckCapExceeded), counted
//     in neither the probe cap, the run quota nor the query test cap.
//   - Bounded: the TTL is fixed at ProbeMaxTtl (never above MaxTtl, no caller input); one unrevoked lease per test and per job (filtered unique indexes back the checks); a per-tenant hourly probe cap;
//     and probe leases count towards the tenant's hourly lease quota together with run grants. EI-R06: an email intake CYCLE lease has its own per-tenant hourly cap
//     (IntakeCycleMaxPerTenantPerHour) and is counted neither in the probe cap nor in the quota, so polling intakes and wizard tests cannot starve each other.
//   - EI-R01: a relational job, an intake cycle and a mailbox job lease carry the approved destination (server and port the host decision was made on).
//   - security.CredentialAuditLog is NOT written for a probe: its RunId is a NOT NULL foreign key and a probe has no run. The platform audit (audit.AuditEvents, no foreign key) is the record:
//     broker.probe.granted / denied / failed with the connectionTestId or relationalJobId attribute and RunId NULL.
//   - The secret value never leaves this class except inside the returned lease; nothing here logs or audits a value.
//   - Project links (build-project-connections D4): an email intake CYCLE lease is decided by the link of (the intake's project, its connection) after every check above, exactly like a run lease
//     (ProjectLinkPolicy; the project and connection come from the intake row, never from the request). ProjectNotLinked, LinkLoginInvalid or OperationNotAllowed deny with a fixed text; an Allow issues the
//     link revision's frozen pair, and the lease record, the grant audit (issued pair, requested pair, linkId, linkRevisionId) and the response (LinkId, LinkRevisionId) say so. Connection tests, relational
//     jobs and mailbox jobs are connection-administration actions and keep the connection's own login unchanged. A host without the link policy refuses every cycle lease (fail closed).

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

/// <summary>Issues probe leases for claimed connection tests and claimed relational jobs.</summary>
public sealed class ProbeCredentialBrokerService : IProbeCredentialBroker
{
    /// <summary>The ceiling of an intake cycle lease (EI-C05): 10 minutes whatever the configuration says.</summary>
    public static readonly TimeSpan IntakeCycleTtlCeiling = TimeSpan.FromMinutes(10);

    /// <summary>A cycle row older than this cannot get a lease (EI-C05).</summary>
    public static readonly TimeSpan IntakeCycleMaxAge = TimeSpan.FromMinutes(2);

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
    private readonly IProbeRelationalJobReader? _relationalJobs;
    private readonly IProbeIntakeReader? _intakes;
    private readonly ProjectLinkPolicy? _links;

    /// <summary>Creates the service.</summary>
    /// <param name="tests">Reads the claimed test row and its revision's credential pointer and base URL.</param>
    /// <param name="hostPolicy">Decides whether the revision's host may receive the credential (the binding rule: only the revision's own destination).</param>
    /// <param name="secretBackend">Issues and revokes the secret.</param>
    /// <param name="leaseStore">Persists the lease record and answers the outstanding-lease and cap questions.</param>
    /// <param name="quotaReader">The tenant's hourly lease ceiling and its run-grant count.</param>
    /// <param name="auditTrail">Writes the platform audit record (required for a grant).</param>
    /// <param name="options">The TTL ceiling and the probe cap.</param>
    /// <param name="timeProvider">The clock (tests control it).</param>
    /// <param name="logger">Logs refusals and failures (ids and exception types only).</param>
    /// <param name="relationalJobs">Reads a claimed relational job and its revision's details (W31); null on a host that serves no relational jobs (every relational request is then denied as not available).</param>
    /// <param name="links">Decides the project link login for an intake cycle lease (build-project-connections D4); null on a host that serves no cycles (every cycle lease is then denied as not linked).</param>
    public ProbeCredentialBrokerService(
        IProbeTestReader tests,
        ICredentialHostPolicy hostPolicy,
        ISecretBackend secretBackend,
        ILeaseStore leaseStore,
        ITenantCredentialQuotaReader quotaReader,
        IBrokerAuditTrail auditTrail,
        CredentialBrokerPolicyOptions options,
        TimeProvider timeProvider,
        ILogger<ProbeCredentialBrokerService> logger,
        IProbeRelationalJobReader? relationalJobs = null,
        IProbeIntakeReader? intakes = null,
        ProjectLinkPolicy? links = null)
    {
        _links = links;
        _tests = tests;
        _hostPolicy = hostPolicy;
        _secretBackend = secretBackend;
        _leaseStore = leaseStore;
        _quotaReader = quotaReader;
        _auditTrail = auditTrail;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
        _relationalJobs = relationalJobs;
        _intakes = intakes;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: see <see cref="IProbeCredentialBroker.RequestProbeAsync"/>; each numbered step is enforced below in that order.
    /// 0. Exactly one of the two ids must be given (else a malformed request, audited, ArgumentException).
    /// 1. Resolve the claimed row (test or relational job) to the scope, revision state, destination host and host-decision purpose; one denial for anything not eligible.
    /// 2. Host binding, one open lease per owner, the per-tenant probe cap and the hourly quota; then issue, record and audit (shared by both owners).
    /// </remarks>
    public async Task<CredentialLease> RequestProbeAsync(ProbeRequest request)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var tenant = request.Caller.TenantId;
        var owners = new[] { request.ConnectionTestId, request.RelationalJobId, request.IntakeCycleId, request.MailboxJobId };
        if (owners.Count(o => o is not null) != 1 || owners.Any(o => o == Guid.Empty))
        {
            await TryTrailAsync(Entry(BrokerAuditKind.ProbeDenied, request, started, "InvalidRequest", null)).ConfigureAwait(false);
            throw new ArgumentException("A probe request names exactly one connection test or one relational job.", nameof(request));
        }

        var subject = request.IntakeCycleId is { } cycleId
            ? await ResolveIntakeAsync(request, cycleId, isJob: false, started).ConfigureAwait(false)
            : request.MailboxJobId is { } mailboxJobId
            ? await ResolveIntakeAsync(request, mailboxJobId, isJob: true, started).ConfigureAwait(false)
            : request.RelationalJobId is { } jobId
            ? await ResolveRelationalJobAsync(request, jobId, started).ConfigureAwait(false)
            : await ResolveTestAsync(request, request.ConnectionTestId!.Value, started).ConfigureAwait(false);

        // SE-B02: a query test lease says so in its probe audit rows (purpose attribute QueryTest); other probe rows are unchanged.
        var isQueryTest = subject.Purpose == CredentialHostPurpose.QueryTest;
        var isLinkCheck = subject.Purpose == CredentialHostPurpose.LinkLoginCheck;
        var auditPurpose = isQueryTest ? nameof(CredentialHostPurpose.QueryTest) : isLinkCheck ? nameof(CredentialHostPurpose.LinkLoginCheck) : null;

        // 1b. Host binding (W8, W31): the destination is the row's own revision (never the request).
        var decision = subject.Host is null
            ? CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid)
            : await _hostPolicy.EvaluateAsync(new CredentialHostQuery(tenant.Value, subject.Scope.TargetType, subject.Scope.ScopeName, subject.Host, subject.RevisionState, subject.Purpose, subject.RevisionId), CancellationToken.None).ConfigureAwait(false);
        if (!decision.MayDeliver)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.HostNotAllowed, subject.Scope, subject.RevisionState, decision.ReasonCode ?? "Refused", purpose: auditPurpose).ConfigureAwait(false);
        }

        // 2. One unrevoked lease per owner; the per-tenant probe cap; the tenant's hourly lease quota (run grants plus probe leases).
        var outstanding = subject.IntakeCycleId is { } ownedCycle
            ? await _leaseStore.HasOutstandingIntakeLeaseAsync(ownedCycle, isMailboxJob: false).ConfigureAwait(false)
            : subject.MailboxJobId is { } ownedMailboxJob
            ? await _leaseStore.HasOutstandingIntakeLeaseAsync(ownedMailboxJob, isMailboxJob: true).ConfigureAwait(false)
            : subject.RelationalJobId is { } ownedJob
            ? await _leaseStore.HasOutstandingRelationalJobLeaseAsync(ownedJob).ConfigureAwait(false)
            : await _leaseStore.HasOutstandingProbeLeaseAsync(subject.ConnectionTestId!.Value).ConfigureAwait(false);
        if (outstanding)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeLeaseOutstanding, purpose: auditPurpose).ConfigureAwait(false);
        }

        // EI-R06: an intake cycle lease counts against its OWN cap (IntakeCycleMaxPerTenantPerHour), not the wizard probe cap, and not the tenant's lease quota:
        // polling intakes can then never exhaust the tests an Admin runs in the wizard (or the run grants), and a burst of wizard tests never stops intake.
        var windowStart = _timeProvider.GetUtcNow().AddHours(-1);
        if (subject.IntakeCycleId is not null)
        {
            var cycleCount = await _leaseStore.CountIntakeCycleLeasesAsync(tenant, windowStart).ConfigureAwait(false);
            if (cycleCount >= _options.IntakeCycleMaxPerTenantPerHour)
            {
                throw await DenyAsync(request, started, CredentialDenyReason.IntakeCapExceeded).ConfigureAwait(false);
            }
        }
        else if (isQueryTest)
        {
            // SE-B03(2): a query test lease has its OWN cap (QueryTestMaxPerTenantPerHour, never above 100) and counts neither in the probe cap nor in the run quota,
            // so a burst of query tests can starve neither run leases nor the wizard's Test and Discover.
            var queryTestCount = await _leaseStore.CountQueryTestLeasesAsync(tenant, windowStart).ConfigureAwait(false);
            if (queryTestCount >= _options.EffectiveQueryTestCap())
            {
                throw await DenyAsync(request, started, CredentialDenyReason.QueryTestCapExceeded, purpose: auditPurpose).ConfigureAwait(false);
            }
        }
        else if (isLinkCheck)
        {
            // build-project-connections-b L2: a link login check lease has its OWN cap (LinkLoginCheckMaxPerTenantPerHour, never above 100) and counts neither in the probe cap, the run quota nor the query test cap.
            var linkCheckCount = await _leaseStore.CountLinkLoginCheckLeasesAsync(tenant, windowStart).ConfigureAwait(false);
            if (linkCheckCount >= _options.EffectiveLinkLoginCheckCap())
            {
                throw await DenyAsync(request, started, CredentialDenyReason.LinkLoginCheckCapExceeded, purpose: auditPurpose).ConfigureAwait(false);
            }
        }
        else
        {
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
        }

        // 2b. Project link (D4), for an intake cycle only and after every existing check: the intake's project and connection choose whose login is issued.
        // A LinkLoginCheck job already carries its link decision (made in ResolveRelationalJobAsync from rows): the link revision's frozen pair is issued, bound to the Active destination.
        ProjectLinkIssue? link = subject.LinkCheck;
        if (subject.IntakeCycleId is not null)
        {
            var linkDecision = _links is null || subject.ConnectionId is not { } cycleConnectionId
                ? null
                : await _links.DecideAsync(tenant.Value, cycleConnectionId, subject.ProjectId, subject.Scope, null).ConfigureAwait(false);
            if (linkDecision is null)
            {
                throw await DenyAsync(request, started, CredentialDenyReason.ProjectNotLinked, subject.Scope, subject.RevisionState, decision.HostPolicy).ConfigureAwait(false);
            }

            if (!linkDecision.Allowed)
            {
                throw await DenyAsync(request, started, linkDecision.Reason, subject.Scope, subject.RevisionState, decision.HostPolicy, linkDecision.Link).ConfigureAwait(false);
            }

            link = linkDecision.Link;
        }

        // 3. Issue with the fixed probe TTL (never above the Broker maximum, never caller-chosen).
        // EI-C05: an intake cycle lease lives for the cycle budget (IntakeCycleTtl, clamped to 10 minutes and the Broker maximum); every other probe uses the probe TTL.
        var wanted = subject.IntakeCycleId is not null ? (_options.IntakeCycleTtl > IntakeCycleTtlCeiling ? IntakeCycleTtlCeiling : _options.IntakeCycleTtl) : _options.ProbeMaxTtl;
        var ttl = wanted > _options.MaxTtl ? _options.MaxTtl : wanted;
        if (ttl <= TimeSpan.Zero)
        {
            ttl = TimeSpan.FromSeconds(1);
        }

        var requestedScope = subject.Scope;
        var scope = link?.IssuedScope ?? subject.Scope; // D4: the link's frozen pair is what is issued and recorded.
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
            if (link is { LinkId: { } issuedLinkId, RevisionId: { } issuedRevisionId })
            {
                obtained.AssociateLink(issuedLinkId, issuedRevisionId); // SE-P12
            }

            if (subject.Host is not null)
            {
                // WB-F01(b), EI-R01, QA-D04: the destination the decision was made on (every probe kind); the Runner compares it with the server it is about to dial.
                obtained.AssociateApprovedDestination(subject.Host.Name, subject.Host.Port);
            }

            lease = obtained;
        }
        catch (LoginNotInVaultException) when (subject.IntakeCycleId is not null || isLinkCheck)
        {
            // R3-B5, SE-R05: an intake CYCLE lease follows its project link like a run lease; after every check above passed, the backend's own not-found answer is the LoginNotInVault denial (audited before the 403).
            throw await DenyAsync(request, started, CredentialDenyReason.LoginNotInVault, scope, subject.RevisionState, decision.HostPolicy, link).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The secret backend did not issue a probe credential for {OwnerKind} {OwnerId} ({FailureType}).", subject.OwnerKind, subject.OwnerId, ex.GetType().Name);
            if (obtained is not null)
            {
                await RevokeBackendQuietlyAsync(obtained).ConfigureAwait(false);
            }

            await TryTrailAsync(Entry(BrokerAuditKind.ProbeFailed, request, started, "BackendFailed", scope, link: link)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        // 4. Record, then the required audit. Either failure revokes the backend lease and issues nothing.
        var record = new LeaseRecord(lease.LeaseId, null, tenant, lease.Scope, lease.BackendLeaseId, request.Caller.ClientId, lease.IssuedAt, lease.ExpiresAt, null, subject.ConnectionTestId, 0, subject.RelationalJobId, subject.IntakeCycleId, subject.MailboxJobId);
        try
        {
            await _leaseStore.AddAsync(record).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The probe lease record {LeaseId} ({OwnerKind} {OwnerId}) could not be written ({FailureType}); revoking the backend lease and issuing nothing.", lease.LeaseId, subject.OwnerKind, subject.OwnerId, ex.GetType().Name);
            await RevokeBackendQuietlyAsync(lease).ConfigureAwait(false);

            // A concurrent request for the same owner won the race the filtered unique index backs: the loser is a normal denial (ProbeLeaseOutstanding), not an issuance failure (QA-B09).
            var lostRace = false;
            try
            {
                lostRace = subject.IntakeCycleId is { } raceCycle
                    ? await _leaseStore.HasOutstandingIntakeLeaseAsync(raceCycle, isMailboxJob: false).ConfigureAwait(false)
                    : subject.MailboxJobId is { } raceMailboxJob
                    ? await _leaseStore.HasOutstandingIntakeLeaseAsync(raceMailboxJob, isMailboxJob: true).ConfigureAwait(false)
                    : subject.RelationalJobId is { } raceJob
                    ? await _leaseStore.HasOutstandingRelationalJobLeaseAsync(raceJob).ConfigureAwait(false)
                    : await _leaseStore.HasOutstandingProbeLeaseAsync(subject.ConnectionTestId!.Value).ConfigureAwait(false);
            }
            catch (Exception probeEx)
            {
                _logger.LogWarning("The outstanding-lease check after a failed probe lease write also failed ({FailureType}).", probeEx.GetType().Name);
            }

            if (lostRace)
            {
                throw await DenyAsync(request, started, CredentialDenyReason.ProbeLeaseOutstanding).ConfigureAwait(false);
            }

            await TryTrailAsync(Entry(BrokerAuditKind.ProbeFailed, request, started, "RecordWriteFailed", scope, lease, link: link)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        try
        {
            // Option 2 (owner, 2026-11-25): an ApprovedDestination grant also records whether the Draft was submitted (revisionState and hostPolicy are always recorded).
            await _auditTrail.RecordAsync(Entry(BrokerAuditKind.ProbeGranted, request, started, null, scope, lease, ttl, subject.RevisionState, decision.HostPolicy, link) with { Submitted = decision.ViaApprovedDestination ? decision.RevisionSubmitted : null, Purpose = auditPurpose, RequestedScope = link?.IssuedScope is not null ? requestedScope : null }, required: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The probe grant audit write for lease {LeaseId} ({OwnerKind} {OwnerId}) failed ({FailureType}); revoking the lease and issuing nothing.", lease.LeaseId, subject.OwnerKind, subject.OwnerId, ex.GetType().Name);
            if (await RevokeBackendQuietlyAsync(lease).ConfigureAwait(false))
            {
                await MarkRevokedQuietlyAsync(lease.LeaseId).ConfigureAwait(false);
            }

            await TryTrailAsync(Entry(BrokerAuditKind.ProbeFailed, request, started, "AuditWriteFailed", scope, lease, link: link)).ConfigureAwait(false);
            throw new CredentialIssuanceFailedException(ex);
        }

        return lease;
    }

    /// <summary>What step 1 resolves for either owner: the scope, the revision state, the destination, the purpose and which id owns the lease.</summary>
    private sealed record ProbeSubject(
        CredentialScope Scope, CredentialRevisionState RevisionState, CredentialHost? Host, CredentialHostPurpose Purpose, Guid? ConnectionTestId, Guid? RelationalJobId,
        Guid? IntakeCycleId = null, Guid? MailboxJobId = null, Guid? RevisionId = null, Guid? ConnectionId = null, Guid? ProjectId = null, ProjectLinkIssue? LinkCheck = null)
    {
        /// <summary>The owning id (for log lines).</summary>
        public Guid OwnerId => IntakeCycleId ?? MailboxJobId ?? RelationalJobId ?? ConnectionTestId ?? Guid.Empty;

        /// <summary>A label of the owner for log lines.</summary>
        public string OwnerKind => IntakeCycleId is not null ? "intake cycle" : MailboxJobId is not null ? "mailbox job" : RelationalJobId is null ? "connection test" : "relational job";
    }

    /// <summary>Resolves a claimed connection test (the existing path, W8).</summary>
    /// <remarks>Steps: read the row; one denial for unknown, foreign, unclaimed, finished, wrong revision state or no scope; then the kind and method checks, the host from the revision's base URL and the purpose from the kind.</remarks>
    private async Task<ProbeSubject> ResolveTestAsync(ProbeRequest request, Guid testId, long started)
    {
        var tenant = request.Caller.TenantId;
        var test = await _tests.FindAsync(testId).ConfigureAwait(false);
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

        // The kind and method are the row's own; the host is the revision row's own base URL: nothing here comes from the request.
        var kindOk = test.Kind is "Reachability" or "TestRequest" or "SampleRequest";
        var methodOk = test.RequestMethod is "GET" or "HEAD" || (test.RequestMethod is null && test.Kind == "Reachability");
        if (!kindOk || !methodOk)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.HostNotAllowed, scope, revisionState, "TestNotPermitted").ConfigureAwait(false);
        }

        var host = Uri.TryCreate(test.RevisionBaseUrl, UriKind.Absolute, out var baseUri) ? CredentialHostNormalizer.FromUrl(baseUri).Value : null;
        // Every kind is decided by the same binding rule: the credential goes only to the revision's own destination (a Draft only after submission, D1). The purpose is carried for audit.
        // WA-F10: every known kind is mapped explicitly; an unknown kind never reaches here (refused above) and would be refused again here rather than defaulting to a reachability test.
        CredentialHostPurpose? purpose = test.Kind switch
        {
            "Reachability" => CredentialHostPurpose.ConnectionTest,
            "SampleRequest" => CredentialHostPurpose.SampleRequest,
            "TestRequest" => CredentialHostPurpose.TestRequest,
            _ => null,
        };
        if (purpose is null)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.HostNotAllowed, scope, revisionState, "TestNotPermitted").ConfigureAwait(false);
        }

        return new ProbeSubject(scope, revisionState, host, purpose.Value, testId, null, RevisionId: test.RevisionId);
    }

    /// <summary>Resolves a claimed relational job (W31).</summary>
    /// <remarks>
    /// Steps: read the job joined to its revision and that revision's relational details; one denial (ProbeNotAvailable) for unknown, foreign (tenant differs from the token's), not Running, a revision that
    /// is neither Draft nor Active, a target type other than Relational, no scope, or no details; the host is the details' server and port normalised by CredentialHostNormalizer.FromServer; the
    /// purpose is Introspection for an introspection job and ConnectionTest for a test job (the binding rule then delivers only for the revision's own server and port, see the file header).
    /// </remarks>
    private async Task<ProbeSubject> ResolveRelationalJobAsync(ProbeRequest request, Guid jobId, long started)
    {
        var tenant = request.Caller.TenantId;
        var job = _relationalJobs is null ? null : await _relationalJobs.FindAsync(jobId).ConfigureAwait(false);
        if (job is null
            || job.TenantId != tenant.Value
            || !string.Equals(job.Status, RunningStatus, StringComparison.Ordinal)
            || !(string.Equals(job.RevisionStatus, "Active", StringComparison.Ordinal) || string.Equals(job.RevisionStatus, "Draft", StringComparison.Ordinal))
            || !string.Equals(job.TargetType, CredentialHostNormalizer.RelationalTargetType, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(job.ScopeName)
            || job.ScopeName!.Length > 100
            || job.ServerName is null
            || job.ServerPort is null)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeNotAvailable).ConfigureAwait(false);
        }

        // SE-B01(2), SE-B02: the job's kind selects the purpose through a switch with NO default allow. A QueryTest job is accepted only on the connection's ACTIVE revision (a Draft QueryTest row,
        // for example one forged by SQL, gets the single ProbeNotAvailable denial); an unknown kind is the same denial.
        CredentialHostPurpose? purpose = job.JobKind switch
        {
            "Test" => CredentialHostPurpose.ConnectionTest,
            "Introspection" => CredentialHostPurpose.Introspection,
            "QueryTest" when string.Equals(job.RevisionStatus, "Active", StringComparison.Ordinal) => CredentialHostPurpose.QueryTest,
            "LinkLoginCheck" when string.Equals(job.RevisionStatus, "Active", StringComparison.Ordinal) => CredentialHostPurpose.LinkLoginCheck,
            _ => null,
        };
        if (purpose is null)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeNotAvailable).ConfigureAwait(false);
        }

        // build-project-connections-b L2: a LinkLoginCheck job is authorized explicitly from rows. The job's revision must be the connection's ACTIVE pointer (connection not archived); the link revision must
        // belong to a link of THIS connection in the SAME tenant, be Pending or Approved, have a frozen pair of the connection's target type, and its link must not be removed. The pair issued is the link
        // revision's, for the Active revision's own server and port only (the host policy below is asked about the connection's own pair and destination). Anything else is the single denial.
        ProjectLinkIssue? linkCheck = null;
        if (purpose == CredentialHostPurpose.LinkLoginCheck)
        {
            var facts = job.Link;
            if (facts is null
                || !facts.RevisionIsActivePointer
                || facts.ConnectionArchived
                || facts.LinkRevisionId is not { } linkRevisionId
                || facts.LinkId is not { } linkId
                || facts.LinkTenantId != job.TenantId
                || facts.LinkConnectionId != facts.JobConnectionId
                || facts.LinkRemoved
                || !(string.Equals(facts.LinkRevisionStatus, "Pending", StringComparison.Ordinal) || string.Equals(facts.LinkRevisionStatus, "Approved", StringComparison.Ordinal))
                || !CredentialHostRules.IsValidTargetType(facts.LinkTargetType)
                || !CredentialHostRules.IsValidScopeName(facts.LinkScopeName)
                || !string.Equals(facts.LinkTargetType, job.TargetType, StringComparison.Ordinal))
            {
                throw await DenyAsync(request, started, CredentialDenyReason.ProbeNotAvailable).ConfigureAwait(false);
            }

            linkCheck = new ProjectLinkIssue(linkId, linkRevisionId, new CredentialScope(facts.LinkTargetType!, facts.LinkScopeName!));
        }

        var scope = new CredentialScope(job.TargetType!, job.ScopeName);
        var revisionState = string.Equals(job.RevisionStatus, "Active", StringComparison.Ordinal) ? CredentialRevisionState.Active : CredentialRevisionState.Draft;
        var host = CredentialHostNormalizer.FromServer(job.ServerName, job.ServerPort.Value).Value;
        return new ProbeSubject(scope, revisionState, host, purpose.Value, null, jobId, RevisionId: job.RevisionId, LinkCheck: linkCheck);
    }

    /// <summary>Resolves an email intake cycle or mailbox job (build-email-intake EI-C05): every fact comes from rows the Broker reads itself.</summary>
    /// <param name="request">The request.</param>
    /// <param name="ownerId">The cycle id or the mailbox job id.</param>
    /// <param name="isJob">True for a mailbox Test/Discover job.</param>
    /// <param name="started">The start timestamp.</param>
    /// <returns>The subject (purpose MailboxIntake; the binding rule delivers only for the revision's own server and port).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Unknown, foreign tenant, not Running: the single ProbeNotAvailable denial.
    /// 2. A cycle: created within two minutes, its intake Running, its connection's ACTIVE revision (not archived). A job: its revision Draft or Active, the connection not archived.
    /// 3. Target type Mailbox with a scope; the host is the details' server and port (IMAP; for a job, the job's own details snapshot, EI-R01) or graph.microsoft.com:443 (Graph).
    /// 4. build-send-email-step: a SendTest job is eligible only on the connection's ACTIVE revision (the Active pointer); its host is the job's SMTP snapshot and its purpose is MailboxSend,
    ///    so the host policy lets the login go only to the revision's own approved SMTP server and port (never the IMAP one, never a Draft, never a request value).
    /// </remarks>
    private async Task<ProbeSubject> ResolveIntakeAsync(ProbeRequest request, Guid ownerId, bool isJob, long started)
    {
        var tenant = request.Caller.TenantId;
        var row = _intakes is null ? null : isJob ? await _intakes.FindMailboxJobAsync(ownerId).ConfigureAwait(false) : await _intakes.FindCycleAsync(ownerId).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var isSendTest = isJob && string.Equals(row?.JobKind, "SendTest", StringComparison.Ordinal);
        var revisionOk = isSendTest
            ? row is { RevisionStatus: "Active", RevisionIsActivePointer: true, ConnectionArchived: false }
            : isJob
            ? row is { RevisionStatus: "Active" or "Draft", ConnectionArchived: false }
            : row is { RevisionStatus: "Active", RevisionIsActivePointer: true, ConnectionArchived: false, IntakeStatus: "Running" } && now - row.CreatedAt <= IntakeCycleMaxAge;
        if (row is null
            || row.TenantId != tenant.Value
            || !string.Equals(row.Status, RunningStatus, StringComparison.Ordinal)
            || !revisionOk
            || !string.Equals(row.TargetType, CredentialHostNormalizer.MailboxTargetType, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(row.ScopeName)
            || row.ScopeName!.Length > 100)
        {
            throw await DenyAsync(request, started, CredentialDenyReason.ProbeNotAvailable).ConfigureAwait(false);
        }

        var scope = new CredentialScope(row.TargetType!, row.ScopeName);
        var revisionState = string.Equals(row.RevisionStatus, "Active", StringComparison.Ordinal) ? CredentialRevisionState.Active : CredentialRevisionState.Draft;
        var host = isSendTest
            ? (row.SmtpServer is not null && row.SmtpPort is { } smtpPort ? CredentialHostNormalizer.FromServer(row.SmtpServer, smtpPort).Value : null)
            : row.Protocol switch
        {
            "imap" when row.ServerName is not null && row.ServerPort is { } port => CredentialHostNormalizer.FromServer(row.ServerName, port).Value,
            "graph" => CredentialHostNormalizer.FromServer("graph.microsoft.com", 443).Value,
            _ => null,
        };
        return new ProbeSubject(scope, revisionState, host, isSendTest ? CredentialHostPurpose.MailboxSend : CredentialHostPurpose.MailboxIntake, null, null, isJob ? null : ownerId, isJob ? ownerId : null, row.RevisionId, isJob ? null : row.ConnectionId, isJob ? null : row.ProjectId);
    }

    /// <summary>Audits a denial (best effort) and builds the exception to throw.</summary>
    /// <param name="request">The request.</param>
    /// <param name="started">The Stopwatch timestamp taken when the call began.</param>
    /// <param name="reason">The deny reason.</param>
    /// <param name="scope">The scope read from the revision, for a host refusal (the row passed its tenant and state checks by then); null for a ProbeNotAvailable denial.</param>
    /// <param name="revisionState">The revision state, for a host refusal.</param>
    /// <param name="hostPolicy">The host decision's reason code, for a host refusal.</param>
    /// <param name="link">The project link that decided the request, or null.</param>
    /// <param name="purpose">SE-B02: QueryTest for a query test lease request, else null; recorded as the purpose attribute.</param>
    /// <returns>The exception (fixed text: it never names the test, the tenant, the scope or the host).</returns>
    private async Task<CredentialDeniedException> DenyAsync(ProbeRequest request, long started, CredentialDenyReason reason, CredentialScope? scope = null, CredentialRevisionState? revisionState = null, string? hostPolicy = null, ProjectLinkIssue? link = null, string? purpose = null)
    {
        _logger.LogWarning("Probe lease denied for {OwnerId} ({Reason}).", request.IntakeCycleId ?? request.MailboxJobId ?? request.RelationalJobId ?? request.ConnectionTestId, reason);
        await TryTrailAsync(Entry(BrokerAuditKind.ProbeDenied, request, started, reason.ToString(), scope, null, null, revisionState, hostPolicy, link) with { Purpose = purpose }).ConfigureAwait(false);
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
    /// <param name="hostPolicy">Bound or the refusal code (host decisions only).</param>
    /// <param name="link">The project link that decided an intake cycle lease (its ids are recorded; the issued pair is <paramref name="scope"/>), or null.</param>
    /// <returns>The entry.</returns>
    private static BrokerAuditEntry Entry(BrokerAuditKind kind, ProbeRequest request, long started, string? reason, CredentialScope? scope, CredentialLease? lease = null, TimeSpan? requestedTtl = null, CredentialRevisionState? revisionState = null, string? hostPolicy = null, ProjectLinkIssue? link = null) => new()
    {
        LinkId = link?.LinkId,
        LinkRevisionId = link?.RevisionId,
        Kind = kind,
        TenantId = request.Caller.TenantId,
        ConnectionTestId = request.ConnectionTestId,
        RelationalJobId = request.RelationalJobId,
        IntakeCycleId = request.IntakeCycleId,
        MailboxJobId = request.MailboxJobId,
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
