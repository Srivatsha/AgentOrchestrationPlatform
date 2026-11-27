// File: CredentialBrokerServiceTests.cs
// Covers this chunk's Definition-of-Done items directly against CredentialBrokerService, using fakes for the collaborators so each property is
// isolated from whether the real EF-backed readers/backend work (those are covered by Integration/CredentialBrokerRealDbIntegrationTests and the
// host tests instead):
//   1. "A Deny decision never issues a credential regardless of caller retries - test this explicitly, including a retry-storm scenario."
//   2. "Every issuance and revocation has a corresponding audit row before the caller sees a response" - proven here by asserting the audit logger
//      already holds the entry by the time RequestAsync/RevokeAsync return, not merely that it eventually gets one.
//   3. "TTL defaults to the shortest value covering a typical session, with a hard maximum enforced regardless of what a caller requests" - including a
//      backend that grants MORE than asked (build-connector-credentials, VS-11 item c).
//   4. build-connector-credentials: the lease record exists before the response, a failed record write issues nothing and revokes the backend lease,
//      an audit failure after the issue revokes the lease and closes its record (VS-11 item d), revoke is by lease id against the persisted record,
//      and the secret value is delivered in the lease only.
// Plus the defense-in-depth requirement: a failed backend revocation is logged, not thrown, and still produces an audit row.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Unit tests of <see cref="CredentialBrokerService"/> against fakes for its collaborators - see this file's header for exactly which Definition-of-Done items these cover.</summary>
public sealed class CredentialBrokerServiceTests
{
    private static readonly RunId TestRunId = new(Guid.NewGuid());
    private static readonly CredentialScope TestScope = new("Salesforce", "read-only");
    private static readonly BrokerCaller Caller = new("agent-runner", new TenantId(Guid.NewGuid()));

    /// <summary>Builds a request for the shared run and scope as <see cref="Caller"/>.</summary>
    /// <param name="ttl">An optional requested TTL.</param>
    private static CredentialRequest Request(TimeSpan? ttl = null) => new(TestRunId, TestScope, Caller, ttl);

    /// <summary>Builds the service over the given fakes.</summary>
    private static CredentialBrokerService Build(
        Application.Interfaces.IPolicyEvaluator evaluator,
        FakeSecretBackend backend,
        FakeAuditLogger audit,
        FakeLeaseStore? leases = null,
        CredentialBrokerPolicyOptions? options = null,
        FakeBrokerAuditTrail? trail = null) =>
        new(evaluator, backend, leases ?? new FakeLeaseStore(), audit, trail ?? new FakeBrokerAuditTrail(), options ?? new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

    /// <summary>
    /// A platform audit trail that fails ONLY a required write (the grant row) and accepts every best-effort one: the lease is not issued, the backend lease is
    /// revoked and the caller gets the safe failure. Kills the mutation that writes the grant row as required:false (a failed grant write would then be swallowed
    /// and the lease issued without its platform audit row).
    /// </summary>
    [Fact]
    public async Task RequestAsync_GrantAuditWriteFailsOnlyWhenRequired_IssuesNothing_AndRevokesTheBackendLease()
    {
        var backend = new FakeSecretBackend();
        var trail = new FakeBrokerAuditTrail { FailRequired = true };
        var broker = Build(new AllowPolicyEvaluator(), backend, new FakeAuditLogger(), trail: trail);

        var ex = await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => broker.RequestAsync(Request()));

        Assert.Equal(CredentialIssuanceFailedException.SafeMessage, ex.Message);
        Assert.Equal(1, backend.IssueCallCount);
        Assert.Single(backend.Revoked);
        Assert.Equal(backend.Issued.Single().LeaseId, backend.Revoked.Single().LeaseId);
        Assert.DoesNotContain(trail.Entries, e => e.Entry.Kind == Application.Interfaces.BrokerAuditKind.LeaseGranted && e.Required);
    }

    /// <summary>
    /// build-project-connections R3-B5, SE-R05: the backend's own not-found (LoginNotInVaultException) after an Allow decision is the LoginNotInVault DENIAL: no lease, no record, nothing revoked, the legacy
    /// audit row and the platform trail written BEFORE the exception leaves.
    /// </summary>
    [Fact]
    public async Task RequestAsync_WhenTheBackendSaysNotInVault_IsADenial_AuditedBeforeTheException()
    {
        var backend = new FakeSecretBackend { IssueFailure = new LoginNotInVaultException() };
        var audit = new FakeAuditLogger();
        var leases = new FakeLeaseStore();
        var trail = new FakeBrokerAuditTrail();
        var broker = Build(new AllowPolicyEvaluator(), backend, audit, leases, trail: trail);

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(Request()));

        Assert.Equal(CredentialDenyReason.LoginNotInVault, ex.Reason);
        Assert.Empty(leases.Records);
        Assert.Empty(backend.Revoked);
        var legacy = Assert.Single(audit.Entries);
        Assert.Equal("Deny", legacy.Decision);
        var denied = Assert.Single(trail.Entries, e => e.Entry.Kind == Application.Interfaces.BrokerAuditKind.LeaseDenied);
        Assert.Equal("LoginNotInVault", denied.Entry.ReasonCode);
        Assert.DoesNotContain(trail.Entries, e => e.Entry.Kind == Application.Interfaces.BrokerAuditKind.LeaseFailed);
    }

    /// <summary>SE-R3-04: the LoginNotInVault denial's security.CredentialAuditLog row is FAIL CLOSED: when it cannot be written the audit failure leaves (no 403 without its row), no lease is made and the platform trail is not written.</summary>
    [Fact]
    public async Task RequestAsync_WhenTheBackendSaysNotInVault_AndTheAuditWriteFails_FailsClosed()
    {
        var backend = new FakeSecretBackend { IssueFailure = new LoginNotInVaultException() };
        var audit = new FakeAuditLogger { FailWhen = _ => true };
        var leases = new FakeLeaseStore();
        var trail = new FakeBrokerAuditTrail();
        var broker = Build(new AllowPolicyEvaluator(), backend, audit, leases, trail: trail);

        var ex = await Record.ExceptionAsync(() => broker.RequestAsync(Request()));

        Assert.IsType<InvalidOperationException>(ex);
        Assert.Empty(leases.Records);
        Assert.Empty(audit.Entries);
        Assert.DoesNotContain(trail.Entries, e => e.Entry.ReasonCode == "LoginNotInVault");
    }

    /// <summary>Any OTHER backend failure (a timeout, a refusal, an unreadable answer) stays the generic issuance failure, audited as LeaseFailed, never LoginNotInVault.</summary>
    [Fact]
    public async Task RequestAsync_WhenTheBackendFailsForAnyOtherReason_IsTheGenericFailure()
    {
        var backend = new FakeSecretBackend { IssueFailure = new InvalidOperationException("vault says: access denied to secret/path") };
        var trail = new FakeBrokerAuditTrail();
        var broker = Build(new AllowPolicyEvaluator(), backend, new FakeAuditLogger(), trail: trail);

        var ex = await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => broker.RequestAsync(Request()));

        Assert.Equal(CredentialIssuanceFailedException.SafeMessage, ex.Message);
        Assert.Single(trail.Entries, e => e.Entry.Kind == Application.Interfaces.BrokerAuditKind.LeaseFailed && e.Entry.ReasonCode == "BackendFailed");
        Assert.DoesNotContain(trail.Entries, e => e.Entry.ReasonCode == "LoginNotInVault");
    }

    /// <summary>A request that FAILS policy never reaches the backend, so it can never learn whether the entry exists (SE-R05 ordering).</summary>
    [Fact]
    public async Task RequestAsync_WhenPolicyDenies_TheBackendIsNeverAsked_SoNothingIsLearnedAboutTheEntry()
    {
        var backend = new FakeSecretBackend { IssueFailure = new LoginNotInVaultException() };
        var broker = Build(new AlwaysDenyPolicyEvaluator(), backend, new FakeAuditLogger());

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(Request()));

        Assert.NotEqual(CredentialDenyReason.LoginNotInVault, ex.Reason);
        Assert.Equal(0, backend.IssueCallCount);
    }

    /// <summary>
    /// The retry-storm scenario: many concurrent RequestAsync calls against a policy evaluator
    /// that always denies must all be refused, and the backend must never be asked to issue -
    /// not once, regardless of how many times the caller "retries."
    /// </summary>
    [Fact]
    public async Task RequestAsync_DenyDecision_NeverIssues_EvenUnderConcurrentRetries()
    {
        var denyEvaluator = new AlwaysDenyPolicyEvaluator();
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var leases = new FakeLeaseStore();
        var broker = Build(denyEvaluator, backend, auditLogger, leases);

        const int retryCount = 50;
        var tasks = Enumerable.Range(0, retryCount)
            .Select(_ => Record.ExceptionAsync(() => broker.RequestAsync(Request())))
            .ToArray();

        var exceptions = await Task.WhenAll(tasks);

        Assert.All(exceptions, ex => Assert.IsType<CredentialDeniedException>(ex));
        Assert.Equal(retryCount, denyEvaluator.EvaluateCallCount);
        Assert.Equal(0, backend.IssueCallCount);
        Assert.Empty(leases.Records);
        Assert.Equal(retryCount, auditLogger.Entries.Count);
        Assert.All(auditLogger.Entries, entry => Assert.Equal("Deny", entry.Decision));
    }

    /// <summary>
    /// Audit-before-response for the Deny path: by the time RequestAsync's exception has been
    /// thrown and caught, the audit row must already be recorded - not "eventually," now.
    /// </summary>
    [Fact]
    public async Task RequestAsync_OnDeny_AuditRowExists_BeforeExceptionPropagates()
    {
        var broker = Build(new AlwaysDenyPolicyEvaluator(), new FakeSecretBackend(), out var auditLogger);

        var ex = await Record.ExceptionAsync(() => broker.RequestAsync(Request()));

        Assert.IsType<CredentialDeniedException>(ex);
        // The audit write happened synchronously (awaited) inside RequestAsync before the throw reached this line.
        Assert.Single(auditLogger.Entries);
        Assert.Equal("Deny", auditLogger.Entries.Single().Decision);
    }

    /// <summary>TTL policy: no requested TTL falls back to the configured default.</summary>
    [Fact]
    public async Task RequestAsync_NoRequestedTtl_UsesConfiguredDefault()
    {
        var options = new CredentialBrokerPolicyOptions { DefaultTtl = TimeSpan.FromMinutes(10), MaxTtl = TimeSpan.FromHours(2) };
        var broker = Build(new AllowPolicyEvaluator(), new FakeSecretBackend(), new FakeAuditLogger(), options: options);

        var lease = await broker.RequestAsync(Request());

        var actualTtl = lease.ExpiresAt - lease.IssuedAt;
        Assert.True((actualTtl - options.DefaultTtl).Duration() < TimeSpan.FromSeconds(1), $"Expected TTL near {options.DefaultTtl}, got {actualTtl}.");
    }

    /// <summary>TTL policy: a caller-requested TTL far beyond the hard maximum is clamped down to it.</summary>
    [Fact]
    public async Task RequestAsync_RequestedTtlExceedsMax_IsClampedToConfiguredMax()
    {
        var options = new CredentialBrokerPolicyOptions { DefaultTtl = TimeSpan.FromMinutes(10), MaxTtl = TimeSpan.FromHours(1) };
        var broker = Build(new AllowPolicyEvaluator(), new FakeSecretBackend(), new FakeAuditLogger(), options: options);

        var lease = await broker.RequestAsync(Request(TimeSpan.FromDays(1)));

        var actualTtl = lease.ExpiresAt - lease.IssuedAt;
        Assert.True((actualTtl - options.MaxTtl).Duration() < TimeSpan.FromSeconds(1), $"Expected TTL near {options.MaxTtl}, got {actualTtl}.");
    }

    /// <summary>VS-11 (c): a backend that grants a life LONGER than the request or the maximum is clamped, and the persisted ExpiresAt is the clamped value.</summary>
    [Fact]
    public async Task RequestAsync_BackendOverGrants_LeaseAndRecordAreClamped()
    {
        var options = new CredentialBrokerPolicyOptions { DefaultTtl = TimeSpan.FromMinutes(10), MaxTtl = TimeSpan.FromHours(1) };
        var backend = new FakeSecretBackend { OverGrantLifetime = TimeSpan.FromDays(30) };
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), backend, new FakeAuditLogger(), leases, options);

        var lease = await broker.RequestAsync(Request(TimeSpan.FromDays(1)));

        Assert.True(lease.ExpiresAt - lease.IssuedAt <= options.MaxTtl);
        var record = Assert.Single(leases.Records);
        Assert.Equal(lease.ExpiresAt, record.ExpiresAt);
    }

    /// <summary>The lease record exists, with the right owner, tenant and times, by the time the lease is returned; it holds no secret.</summary>
    [Fact]
    public async Task RequestAsync_PersistsTheLeaseRecord_BeforeReturning()
    {
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), new FakeSecretBackend(), new FakeAuditLogger(), leases);

        var lease = await broker.RequestAsync(Request());

        var record = Assert.Single(leases.Records);
        Assert.Equal(lease.LeaseId, record.LeaseId);
        Assert.Equal(TestRunId, record.RunId);
        Assert.Equal(Caller.TenantId, record.TenantId);
        Assert.Equal("agent-runner", record.IssuedToClientId);
        Assert.Equal(lease.BackendLeaseId, record.BackendLeaseId);
        Assert.Null(record.RevokedAt);
        Assert.DoesNotContain(FakeSecretBackend.SecretValue, record.ToString());
        Assert.Equal(FakeSecretBackend.SecretValue, lease.Secret!.Reveal()["apiKey"]);
    }

    /// <summary>Ordering: the lease record is already stored when the issuance audit row is written, and both exist before the lease is returned.</summary>
    [Fact]
    public async Task RequestAsync_RecordIsStored_BeforeTheAuditRow_AndBeforeTheReturn()
    {
        var leases = new FakeLeaseStore();
        var recordCountAtAudit = -1;
        var audit = new FakeAuditLogger { FailWhen = e => { if (e.Decision == "Allow") { recordCountAtAudit = leases.Records.Count; } return false; } };
        var broker = Build(new AllowPolicyEvaluator(), new FakeSecretBackend(), audit, leases);

        var lease = await broker.RequestAsync(Request());

        Assert.Equal(1, recordCountAtAudit);
        Assert.Single(audit.Entries, e => e.Decision == "Allow");
        Assert.Equal(lease.LeaseId, leases.Records.Single().LeaseId);
    }

    /// <summary>A failing record write issues nothing: the caller gets the generic failure, the backend lease is revoked, no issuance audit row exists.</summary>
    [Fact]
    public async Task RequestAsync_RecordWriteFails_IssuesNothing_AndRevokesTheBackendLease()
    {
        var backend = new FakeSecretBackend();
        var audit = new FakeAuditLogger();
        var leases = new FakeLeaseStore { AddFailure = new InvalidOperationException("database down") };
        var broker = Build(new AllowPolicyEvaluator(), backend, audit, leases);

        var ex = await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => broker.RequestAsync(Request()));

        Assert.Equal(CredentialIssuanceFailedException.SafeMessage, ex.Message);
        Assert.Equal(1, backend.IssueCallCount);
        Assert.Single(backend.Revoked);
        Assert.Equal(backend.Issued.Single().LeaseId, backend.Revoked.Single().LeaseId);
        Assert.Empty(leases.Records);
        Assert.DoesNotContain(audit.Entries, e => e.Decision == "Allow");
    }

    /// <summary>VS-11 (d): an audit failure after the issue revokes the backend lease and marks the record revoked; the caller gets no credential.</summary>
    [Fact]
    public async Task RequestAsync_AuditWriteFailsAfterIssue_RevokesTheLease_AndClosesTheRecord()
    {
        var backend = new FakeSecretBackend();
        var audit = new FakeAuditLogger { FailWhen = e => e.Decision == "Allow" && e.IssuedAt is not null };
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), backend, audit, leases);

        await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => broker.RequestAsync(Request()));

        Assert.Single(backend.Revoked);
        var record = Assert.Single(leases.Records);
        Assert.NotNull(record.RevokedAt);
    }

    /// <summary>A backend failure is generic to the caller and never leaves a record or an issuance row.</summary>
    [Fact]
    public async Task RequestAsync_BackendFails_IsAGenericFailure_WithNoRecord()
    {
        var backend = new FakeSecretBackend { IssueFailure = new InvalidOperationException("vault unreachable at secret-path-xyz") };
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), backend, new FakeAuditLogger(), leases);

        var ex = await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => broker.RequestAsync(Request()));

        Assert.DoesNotContain("secret-path-xyz", ex.Message);
        Assert.Empty(leases.Records);
    }

    /// <summary>A backend that returns a lease with no credential value is refused and its lease revoked (no credential, no record).</summary>
    [Fact]
    public async Task RequestAsync_LeaseWithoutASecret_IsRefused_AndRevoked()
    {
        var backend = new FakeSecretBackend { OmitSecret = true };
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), backend, new FakeAuditLogger(), leases);

        await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => broker.RequestAsync(Request()));

        Assert.Single(backend.Revoked);
        Assert.Empty(leases.Records);
    }

    /// <summary>Defense in depth: a backend revoke failure is swallowed (not thrown), still produces an audit row, and leaves the record outstanding for the reaper.</summary>
    [Fact]
    public async Task RevokeAsync_BackendThrows_DoesNotPropagate_ButStillAudits_AndKeepsTheRecordOutstanding()
    {
        var backend = new FakeSecretBackend { RevokeFailure = new InvalidOperationException("simulated backend outage") };
        var auditLogger = new FakeAuditLogger();
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), backend, auditLogger, leases);

        var lease = await broker.RequestAsync(Request());
        Assert.Single(auditLogger.Entries); // the issuance row, before revoke is attempted

        var outcome = await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, Caller));

        Assert.Equal(RevokeOutcome.Revoked, outcome);
        Assert.Equal(1, backend.RevokeCallCount);
        Assert.Equal(2, auditLogger.Entries.Count); // issuance row + revocation row (never an UPDATE of the first - see CredentialAuditEntry.cs)
        Assert.Null(leases.Records.Single().RevokedAt); // the backend call failed: the record stays outstanding so the reaper retries
    }

    /// <summary>Revoke by lease id: the Broker revokes the lease from ITS record (the backend sees the recorded backend id), marks it revoked, and a repeat is a no-op.</summary>
    [Fact]
    public async Task RevokeAsync_ByLeaseId_RevokesTheRecordedLease_AndIsIdempotent()
    {
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), backend, auditLogger, leases);
        var lease = await broker.RequestAsync(Request());

        Assert.Equal(RevokeOutcome.Revoked, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, Caller)));
        Assert.Equal(RevokeOutcome.Revoked, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, Caller)));

        Assert.Equal(1, backend.RevokeCallCount);
        Assert.Equal(lease.BackendLeaseId, backend.Revoked.Single().BackendLeaseId);
        Assert.Equal(lease.Scope, backend.Revoked.Single().Scope);
        Assert.Equal(Caller.TenantId, backend.Revoked.Single().TenantId);
        Assert.NotNull(leases.Records.Single().RevokedAt);
        Assert.Equal(2, auditLogger.Entries.Count); // one issuance row, one revocation row; the repeat wrote nothing
    }

    /// <summary>An unknown lease, another tenant's lease and another client's lease all give the same NotFound outcome and never reach the backend; the foreign attempts are audited.</summary>
    [Fact]
    public async Task RevokeAsync_UnknownOrForeignLease_IsNotFound_AndNeverTouchesTheBackend()
    {
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var broker = Build(new AllowPolicyEvaluator(), backend, auditLogger, new FakeLeaseStore());
        var lease = await broker.RequestAsync(Request());

        var otherTenant = new BrokerCaller("agent-runner", new TenantId(Guid.NewGuid()));
        var otherClient = new BrokerCaller("someone-else", Caller.TenantId);

        Assert.Equal(RevokeOutcome.NotFound, await broker.RevokeAsync(new RevokeRequest(Guid.NewGuid(), Caller)));
        Assert.Equal(RevokeOutcome.NotFound, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, otherTenant)));
        Assert.Equal(RevokeOutcome.NotFound, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, otherClient)));

        Assert.Equal(0, backend.RevokeCallCount);
        Assert.Equal(3, auditLogger.Entries.Count); // the issuance row plus one denial row for each of the two foreign attempts
        Assert.Equal(2, auditLogger.Entries.Count(e => e.Decision == "Deny"));
    }

    /// <summary>
    /// The one documented exception to audit-before-response (see CredentialBrokerService.cs's
    /// RequestAsync): a RunNotFound Deny cannot be written to security.CredentialAuditLog at
    /// all (its RunId is a real FK to execution.RunHistory, and no such row exists) - this
    /// proves CredentialBrokerService recognizes that specific reason and skips the write,
    /// while still throwing CredentialDeniedException, rather than attempting a write that
    /// would fail with a raw FK-violation exception against the real database.
    /// </summary>
    [Fact]
    public async Task RequestAsync_RunNotFoundDeny_SkipsAuditWrite_ButStillThrows()
    {
        var evaluator = new FixedDecisionPolicyEvaluator(PolicyDecision.Deny(CredentialDenyReason.RunNotFound, "No such run."));
        var backend = new FakeSecretBackend();
        var broker = Build(evaluator, backend, out var auditLogger);

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(Request()));

        Assert.Equal(CredentialDenyReason.RunNotFound, ex.Reason);
        Assert.Empty(auditLogger.Entries);
        Assert.Equal(0, backend.IssueCallCount);
    }

    /// <summary>Every OTHER deny reason (a tenant mismatch included) still writes a real audit row - the RunNotFound skip above is the only exception.</summary>
    [Theory]
    [InlineData(CredentialDenyReason.ScopeNotAuthorized)]
    [InlineData(CredentialDenyReason.TenantMismatch)]
    public async Task RequestAsync_NonRunNotFoundDeny_StillWritesAuditRow(CredentialDenyReason reason)
    {
        var evaluator = new FixedDecisionPolicyEvaluator(PolicyDecision.Deny(reason, "Not authorized."));
        var broker = Build(evaluator, new FakeSecretBackend(), out var auditLogger);

        await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(Request()));

        Assert.Single(auditLogger.Entries);
        Assert.Equal("Deny", auditLogger.Entries.Single().Decision);
    }

    /// <summary>The secret value is not part of any default formatting of the lease, the secret object or the lease's record.</summary>
    [Fact]
    public async Task TheSecretValue_IsNotPrintedByAnyToString()
    {
        var leases = new FakeLeaseStore();
        var broker = Build(new AllowPolicyEvaluator(), new FakeSecretBackend(), new FakeAuditLogger(), leases);
        var lease = await broker.RequestAsync(Request());

        Assert.DoesNotContain(FakeSecretBackend.SecretValue, lease.Secret!.ToString());
        Assert.DoesNotContain(FakeSecretBackend.SecretValue, lease.ToString());
        Assert.DoesNotContain(FakeSecretBackend.SecretValue, System.Text.Json.JsonSerializer.Serialize(lease.Secret));
        Assert.DoesNotContain(FakeSecretBackend.SecretValue, System.Text.Json.JsonSerializer.Serialize(leases.Records));
    }

    /// <summary>Convenience overload: builds the service and hands back the audit logger it uses.</summary>
    private static CredentialBrokerService Build(Application.Interfaces.IPolicyEvaluator evaluator, FakeSecretBackend backend, out FakeAuditLogger audit)
    {
        audit = new FakeAuditLogger();
        return Build(evaluator, backend, audit);
    }

    /// <summary>A minimal always-Allow IPolicyEvaluator fake, local to this file since only the TTL/audit tests above need it.</summary>
    private sealed class AllowPolicyEvaluator : Application.Interfaces.IPolicyEvaluator
    {
        /// <inheritdoc/>
        public Task<PolicyDecision> EvaluateAsync(CredentialRequest request) =>
            Task.FromResult(PolicyDecision.Allow("Allow fixture."));
    }
}
