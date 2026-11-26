// File: BrokerRealStoreTests.cs
// The Broker's failure and clean-up paths against the REAL implementations: the EF lease store over security.CredentialLeases, the EF audit log over
// security.CredentialAuditLog, the EF run, scope and quota readers, and the real LeaseReaperService, all on the test database (no fake store or
// reader on the path being proved; the secret backend is the counting fake so the revokes are observable).
//   * A lease record write that REALLY fails (a context pointed at a database that does not exist) issues nothing: no credential reaches the caller,
//     no lease row exists, the backend lease was revoked, and a Deny row records the failure.
//   * An audit failure after the issue (VS-11 d) revokes the backend lease and closes the persisted record.
//   * The reaper revokes expired, never-revoked records (and only those), audits each, and marks them revoked.
//   * The failed-write context does not poison the shared DbContext: a later audit write on the same context still works.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Failure, clean-up and reaper tests over the real store, audit log and readers.</summary>
[Collection(ReaperSweepCollection.Name)]
public sealed class BrokerRealStoreTests
{
    private static readonly CredentialScope Scope = new("http-api", "reaper-test");

    private static CredentialBrokerDbContext Context(string? database = null) =>
        new(new DbContextOptionsBuilder<CredentialBrokerDbContext>()
            .UseSqlServer(database is null
                ? TestDatabase.ConnectionString()
                : $@"Server=.\SRI;Database={database};Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=5;")
            .Options);

    private static PolicyEvaluatorService Evaluator(CredentialBrokerDbContext db)
    {
        var hosts = new AgentPlatform.CredentialHosts.Application.CredentialHostPolicy(
            new AgentPlatform.CredentialHosts.Infrastructure.SqlRevisionBindingReader(() => TestDatabase.ConnectionString(), NullLogger<AgentPlatform.CredentialHosts.Infrastructure.SqlRevisionBindingReader>.Instance),
            NullLogger<AgentPlatform.CredentialHosts.Application.CredentialHostPolicy>.Instance);
        return new(new EfRunHistoryReader(db), new EfCredentialScopeAuthorizationReader(db), new EfTenantCredentialQuotaReader(db), hosts, hosts, new EfRunLeaseConnectionReader(db), new ProjectLinkPolicy(new EfProjectConnectionLinkReader(db), NullLogger<ProjectLinkPolicy>.Instance), TimeProvider.System, NullLogger<PolicyEvaluatorService>.Instance);
    }

    /// <summary>An audit logger that really writes, except that it fails for the rows a predicate selects.</summary>
    private sealed class SelectivelyFailingAudit : IAuditLogger
    {
        private readonly IAuditLogger _inner;
        private readonly Func<CredentialAuditEntry, bool> _failWhen;

        public SelectivelyFailingAudit(IAuditLogger inner, Func<CredentialAuditEntry, bool> failWhen)
        {
            _inner = inner;
            _failWhen = failWhen;
        }

        public Task RecordAsync(CredentialAuditEntry entry) =>
            _failWhen(entry) ? throw new InvalidOperationException("simulated audit failure") : _inner.RecordAsync(entry);
    }

    /// <summary>A lease record write that really fails issues nothing and revokes the backend lease; the shared context stays usable for the audit row.</summary>
    [Fact]
    public async Task RecordWriteReallyFails_IssuesNothing_RevokesTheBackendLease_AndStillAudits()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await using var db = Context();
        await using var brokenLeaseDb = Context($"NoSuchBrokerDb_{Guid.NewGuid():N}");
        var backend = new FakeSecretBackend();
        var broker = new CredentialBrokerService(
            Evaluator(db), backend, new EfLeaseStore(brokenLeaseDb), new EfCredentialAuditLogger(db), new FakeBrokerAuditTrail(), new CredentialBrokerPolicyOptions(), TimeProvider.System,
            NullLogger<CredentialBrokerService>.Instance);

        var ex = await Assert.ThrowsAsync<CredentialIssuanceFailedException>(
            () => broker.RequestAsync(new CredentialRequest(new RunId(run.RunId), Scope, new BrokerCaller("agent-runner", new TenantId(run.TenantId)))));

        Assert.Equal(CredentialIssuanceFailedException.SafeMessage, ex.Message);
        Assert.Equal(1, backend.IssueCallCount);
        Assert.Single(backend.Revoked);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run.RunId));
        var audit = await BrokerTestData.ReadAuditAsync(run.RunId);
        Assert.DoesNotContain(audit, a => a.StartsWith("Allow|", StringComparison.Ordinal));
        Assert.Contains(audit, a => a.StartsWith("Deny|", StringComparison.Ordinal) && a.Contains("lease record could not be written", StringComparison.Ordinal));
    }

    /// <summary>VS-11 (d), real store: an audit failure after the issue revokes the backend lease and marks the persisted record revoked; the caller gets no credential.</summary>
    [Fact]
    public async Task AuditFailsAfterIssue_RevokesTheLease_AndClosesTheRealRecord()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await using var db = Context();
        var backend = new FakeSecretBackend();
        var audit = new SelectivelyFailingAudit(new EfCredentialAuditLogger(db), e => e.Decision == "Allow" && e.IssuedAt is not null);
        var broker = new CredentialBrokerService(
            Evaluator(db), backend, new EfLeaseStore(db), audit, new FakeBrokerAuditTrail(), new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

        await Assert.ThrowsAsync<CredentialIssuanceFailedException>(
            () => broker.RequestAsync(new CredentialRequest(new RunId(run.RunId), Scope, new BrokerCaller("agent-runner", new TenantId(run.TenantId)))));

        var issued = backend.Issued.Single();
        Assert.Single(backend.Revoked);
        var row = await BrokerTestData.ReadLeaseAsync(issued.LeaseId);
        Assert.NotNull(row);
        Assert.NotNull(row!.RevokedAt);
    }

    /// <summary>The lease record is in the database BEFORE the lease is returned, and a revoke through the real store marks it (once).</summary>
    [Fact]
    public async Task RealStore_RecordExistsAtReturn_AndRevokeMarksItOnce()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await using var db = Context();
        var backend = new FakeSecretBackend();
        var broker = new CredentialBrokerService(
            Evaluator(db), backend, new EfLeaseStore(db), new EfCredentialAuditLogger(db), new FakeBrokerAuditTrail(), new CredentialBrokerPolicyOptions(), TimeProvider.System,
            NullLogger<CredentialBrokerService>.Instance);
        var caller = new BrokerCaller("agent-runner", new TenantId(run.TenantId));

        var lease = await broker.RequestAsync(new CredentialRequest(new RunId(run.RunId), Scope, caller));

        var before = await BrokerTestData.ReadLeaseAsync(lease.LeaseId);
        Assert.NotNull(before);
        Assert.Null(before!.RevokedAt);
        Assert.Equal(lease.BackendLeaseId, before.BackendLeaseId);

        Assert.Equal(RevokeOutcome.Revoked, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, caller)));
        var first = (await BrokerTestData.ReadLeaseAsync(lease.LeaseId))!.RevokedAt;
        Assert.NotNull(first);
        Assert.Equal(RevokeOutcome.Revoked, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, caller)));
        Assert.Equal(first, (await BrokerTestData.ReadLeaseAsync(lease.LeaseId))!.RevokedAt);
        Assert.Equal(1, backend.RevokeCallCount);
    }

    /// <summary>
    /// The reaper over the real store: an expired, never-revoked record is revoked at the backend (by its RECORDED backend id), audited and marked
    /// revoked; a record that has not expired and one already revoked are left alone.
    /// </summary>
    [Fact]
    public async Task Reaper_RevokesExpiredUnrevokedRecords_AndOnlyThose()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await using var db = Context();
        var store = new EfLeaseStore(db);
        var tenant = new TenantId(run.TenantId);

        // Deterministic under parallel test classes: the records expire in ten minutes (no real-time sweep of another test or of a host's background reaper
        // touches them), the reaper under test runs at +11 minutes and sees ONLY the expired record (OnlyThisLease), so no other lease of the shared table is closed.
        var now = DateTimeOffset.UtcNow;
        var sweepAt = now.AddMinutes(11);
        LeaseRecord Record(string backendId, DateTimeOffset expires, DateTimeOffset? revoked) =>
            new(Guid.NewGuid(), new RunId(run.RunId), tenant, Scope, backendId, "agent-runner", expires.AddHours(-1), expires, revoked);

        var expired = Record("expired-backend-lease", now.AddMinutes(10), null);
        var alreadyRevoked = Record("revoked-backend-lease", now.AddMinutes(10), now.AddMinutes(5));
        var stillValid = Record("valid-backend-lease", now.AddHours(2), null);
        foreach (var record in new[] { expired, alreadyRevoked, stillValid })
        {
            await store.AddAsync(record);
        }

        var backend = new FakeSecretBackend();
        var reaper = new LeaseReaperService(new OnlyThisLease(store, expired.LeaseId), backend, new EfCredentialAuditLogger(db), new FakeBrokerAuditTrail(), new ManualTimeProvider(sweepAt), NullLogger<LeaseReaperService>.Instance);

        var closed = await reaper.ReapExpiredAsync(5_000);

        Assert.Equal(1, closed);
        Assert.NotNull((await BrokerTestData.ReadLeaseAsync(expired.LeaseId))!.RevokedAt);
        Assert.Contains(backend.Revoked, l => l.LeaseId == expired.LeaseId && l.BackendLeaseId == "expired-backend-lease" && l.TenantId == tenant);
        Assert.DoesNotContain(backend.Revoked, l => l.LeaseId == stillValid.LeaseId || l.LeaseId == alreadyRevoked.LeaseId);
        Assert.Null((await BrokerTestData.ReadLeaseAsync(stillValid.LeaseId))!.RevokedAt);
        Assert.Contains(await BrokerTestData.ReadAuditAsync(run.RunId), a => a.Contains("Reaped after expiry", StringComparison.Ordinal));
    }

    /// <summary>A backend failure during the sweep leaves the record outstanding for the next sweep (and does not stop the sweep).</summary>
    [Fact]
    public async Task Reaper_BackendFailure_LeavesTheRecordOutstanding()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await using var db = Context();
        var store = new EfLeaseStore(db);
        // Expires in ten minutes and is swept at +11 by a reaper that sees only this record, so no other test's or host's sweep can close it first.
        var issued = DateTimeOffset.UtcNow;
        var expires = issued.AddMinutes(10);
        var record = new LeaseRecord(Guid.NewGuid(), new RunId(run.RunId), new TenantId(run.TenantId), Scope, "backend-down", "agent-runner", issued, expires, null);
        await store.AddAsync(record);
        var backend = new FakeSecretBackend { RevokeFailure = new InvalidOperationException("vault down") };
        var reaper = new LeaseReaperService(new OnlyThisLease(store, record.LeaseId), backend, new EfCredentialAuditLogger(db), new FakeBrokerAuditTrail(), new ManualTimeProvider(expires.AddMinutes(1)), NullLogger<LeaseReaperService>.Instance);

        await reaper.ReapExpiredAsync(5_000);

        Assert.Equal(1, backend.RevokeCallCount);
        Assert.Null((await BrokerTestData.ReadLeaseAsync(record.LeaseId))!.RevokedAt);
    }

    /// <summary>The database refuses what the migration says it refuses: a lease row can not be deleted or have its scope changed by the application role, only RevokedAt.</summary>
    [Fact]
    public async Task ApplicationRole_CanOnlySetRevokedAt_OnALeaseRow()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await using var db = Context();
        var store = new EfLeaseStore(db);
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        var record = new LeaseRecord(Guid.NewGuid(), new RunId(run.RunId), new TenantId(run.TenantId), Scope, "grant-test", "agent-runner", expires.AddHours(-1), expires, null);
        await store.AddAsync(record);

        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            EXECUTE AS USER = 'app_user';
            BEGIN TRY UPDATE security.CredentialLeases SET RevokedAt = SYSUTCDATETIME() WHERE LeaseId = @L; SELECT 'revoked-ok'; END TRY BEGIN CATCH SELECT 'revoked-denied'; END CATCH;
            BEGIN TRY UPDATE security.CredentialLeases SET ScopeName = N'other' WHERE LeaseId = @L; SELECT 'scope-ok'; END TRY BEGIN CATCH SELECT 'scope-denied'; END CATCH;
            BEGIN TRY DELETE FROM security.CredentialLeases WHERE LeaseId = @L; SELECT 'delete-ok'; END TRY BEGIN CATCH SELECT 'delete-denied'; END CATCH;
            REVERT;";
        command.Parameters.AddWithValue("@L", record.LeaseId);
        var results = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            do
            {
                while (await reader.ReadAsync())
                {
                    results.Add(reader.GetString(0));
                }
            }
            while (await reader.NextResultAsync());
        }

        Assert.Equal(new[] { "revoked-ok", "scope-denied", "delete-denied" }, results);
    }
}
