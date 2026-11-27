// File: CredentialBrokerRealDbIntegrationTests.cs
// The real, end-to-end verification this chunk's dispatch brief called "the most important
// part of this chunk regardless": deny-by-default, policy evaluation against real
// execution.RunHistory/registry.CredentialScopeDeclarations/tenancy.TenantQuotas, and
// audit-before-response against the real, insert-only security.CredentialAuditLog table on the
// real local SQL Server instance (.\SRI, database the test database) - no mocks, no fakes,
// anywhere in this file except the ISecretBackend (InMemorySecretBackend - a real, functional
// implementation in its own right; see that class's header for exactly what standing in for
// Vault here does and does not prove).
//
// Fixture data note: every tenant/workflow/version/scope-declaration/run row this test seeds
// uses a freshly generated Guid per test run (never a fixed constant), specifically so the
// hourly-quota test is deterministic regardless of how many times this suite has run before
// against this shared database - a fixed tenant id would accumulate real Allow-decision audit
// rows across repeated test runs and eventually make the "first N succeed, the next one is
// denied" assertion depend on how many times this suite happened to run in the last hour.
// Because security.CredentialAuditLog is genuinely insert-only (DENY UPDATE, DELETE - the real
// grant build-data-model-migrations applied), and execution.RunHistory rows this test creates
// become permanent the moment an audit row FK-references them, this test's seed data is
// intentionally never cleaned up - exactly like build-data-model-migrations' own dev-seed
// fixtures, it accumulates as small, harmless, clearly-named rows in the shared dev database.
//
// REAL BUG FOUND AND FIXED WHILE RUNNING THIS SUITE (kept as a comment, not just fixed away):
// the first version of this file put IAsyncLifetime directly on the test class itself. xUnit
// creates a brand-new test class instance PER TEST METHOD (no shared state across [Fact]s
// unless a fixture is used), so with 6 [Fact]s that meant 6 independent InitializeAsync calls
// each opening a fresh SqlConnection and running 5 sequential INSERT round-trips against the
// same real, local SQL Server instance - fine in isolation, but running the full test project
// together (all fake-based unit tests plus this class, under xUnit's default test-class
// parallelism) occasionally produced a real SqlException (timeout/contention) under that
// concurrent load, non-deterministically. Fixed by seeding exactly ONCE per test run via a
// shared IClassFixture (CredentialBrokerIntegrationFixture, below) instead of once per test
// method - 6x less database load, and the flake did not reproduce across repeated full-suite
// runs after the fix.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>
/// Seeds, exactly once per test run, the real tenant/workflow/version/scope-declaration/run
/// rows every test in <see cref="CredentialBrokerRealDbIntegrationTests"/> shares - see this
/// file's header for why a shared xUnit fixture replaced a per-test seed.
/// </summary>
public sealed class CredentialBrokerIntegrationFixture : IAsyncLifetime
{
    /// <summary>Connection string to the real, shared local SQL Server database - not configuration-driven, matching every other real-schema test in this solution (e.g. TenantQuotaServiceRealSchemaTests).</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    // The pre-existing dev user seeded by build-data-model-migrations' own DevSeed fixture
    // (0001_DevTenantAndUser.sql) - reused here as WorkflowDefinitions.CreatedBy /
    // WorkflowVersions.AuthorId, since tenancy.Users is a global identity table this component
    // has no reason to seed its own row into.
    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A workflow version with <see cref="AuthorizedScope"/> declared, owned by a 500/hour-quota tenant.</summary>
    public Guid PrimaryWorkflowVersionId { get; private set; }

    /// <summary>A real, Running run against <see cref="PrimaryWorkflowVersionId"/>.</summary>
    public RunId RunningRunId { get; private set; } = default!;

    /// <summary>A real, Completed (terminal, non-Running) run against <see cref="PrimaryWorkflowVersionId"/>.</summary>
    public RunId CompletedRunId { get; private set; } = default!;

    /// <summary>A real, Running run against a separate, freshly seeded tenant whose quota is exactly 2 leases/hour - dedicated so the quota test's assertions don't depend on any other test's Allow count.</summary>
    public RunId QuotaRunId { get; private set; } = default!;

    /// <summary>The authenticated caller for the primary tenant's runs (the Runner's client id, the primary tenant from the token).</summary>
    public BrokerCaller PrimaryCaller { get; private set; } = default!;

    /// <summary>The authenticated caller for the quota tenant's run.</summary>
    public BrokerCaller QuotaCaller { get; private set; } = default!;

    /// <summary>The scope declared authorized for both seeded workflow versions.</summary>
    public static readonly CredentialScope AuthorizedScope = new("IntegrationTestSystem", "test.read");

    /// <summary>A scope deliberately never declared for <see cref="PrimaryWorkflowVersionId"/>.</summary>
    public static readonly CredentialScope UndeclaredScope = new("IntegrationTestSystem", "test.undeclared-scope");

    /// <summary>
    /// Seeds a fresh, uniquely-named tenant/workflow/version/scope-declaration/run stack for
    /// the Allow/ScopeNotAuthorized/RunNotActive scenarios, plus a second, separately-quota'd
    /// tenant+run for the QuotaExceeded scenario - see this file's header for why every id here
    /// is freshly generated rather than fixed, and why this now runs exactly once per test run.
    /// </summary>
    public async Task InitializeAsync()
    {
        var runSuffix = Guid.NewGuid().ToString("N")[..8];

        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();

        var primaryTenantId = await SeedTenantAsync(connection, $"CredentialBroker IT Primary {runSuffix}", maxLeasesPerHour: 500);
        PrimaryCaller = new BrokerCaller("agent-runner", new TenantId(primaryTenantId));
        PrimaryWorkflowVersionId = await SeedWorkflowVersionAsync(connection, primaryTenantId, $"CredentialBroker IT Workflow {runSuffix}");
        await SeedCredentialScopeDeclarationAsync(connection, PrimaryWorkflowVersionId, AuthorizedScope);

        RunningRunId = new RunId(await SeedRunHistoryAsync(connection, primaryTenantId, PrimaryWorkflowVersionId, "Running", $"credential-broker-it-running-{runSuffix}"));
        CompletedRunId = new RunId(await SeedRunHistoryAsync(connection, primaryTenantId, PrimaryWorkflowVersionId, "Completed", $"credential-broker-it-completed-{runSuffix}"));

        var quotaTenantId = await SeedTenantAsync(connection, $"CredentialBroker IT QuotaTenant {runSuffix}", maxLeasesPerHour: 2);
        QuotaCaller = new BrokerCaller("agent-runner", new TenantId(quotaTenantId));
        var quotaWorkflowVersionId = await SeedWorkflowVersionAsync(connection, quotaTenantId, $"CredentialBroker IT Quota Workflow {runSuffix}");
        await SeedCredentialScopeDeclarationAsync(connection, quotaWorkflowVersionId, AuthorizedScope);
        QuotaRunId = new RunId(await SeedRunHistoryAsync(connection, quotaTenantId, quotaWorkflowVersionId, "Running", $"credential-broker-it-quota-{runSuffix}"));
    }

    /// <summary>No cleanup - see this file's header for why the seeded rows are left in place permanently.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Tenants</c> row plus its matching <c>tenancy.TenantQuotas</c> row.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="name">A unique, human-readable tenant name (must satisfy the table's UNIQUE constraint).</param>
    /// <param name="maxLeasesPerHour">The quota to seed for this tenant.</param>
    /// <returns>The newly generated TenantId.</returns>
    private static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name, int maxLeasesPerHour)
    {
        var tenantId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@TenantId, @Name, 'us-dev', SYSUTCDATETIME());
            INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@TenantId, 50, 5000000, @MaxLeasesPerHour);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@MaxLeasesPerHour", maxLeasesPerHour);
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }

    /// <summary>Inserts a real <c>registry.WorkflowDefinitions</c> row (Status "Draft" so no immutability trigger applies) plus its one <c>registry.WorkflowVersions</c> row, authored by the pre-existing dev user.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The owning tenant, from <see cref="SeedTenantAsync"/>.</param>
    /// <param name="workflowName">A unique, human-readable workflow name (must satisfy the table's per-tenant UNIQUE constraint).</param>
    /// <returns>The newly generated WorkflowVersionId.</returns>
    private static async Task<Guid> SeedWorkflowVersionAsync(SqlConnection connection, Guid tenantId, string workflowName)
    {
        var workflowId = Guid.NewGuid();
        var workflowVersionId = Guid.NewGuid();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by CredentialBrokerRealDbIntegrationTests', @DevUserId, SYSUTCDATETIME());

            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@WorkflowVersionId, @WorkflowId, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @DevUserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", workflowName);
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        await command.ExecuteNonQueryAsync();

        return workflowVersionId;
    }

    /// <summary>Inserts a real <c>registry.CredentialScopeDeclarations</c> row authorizing the given scope for the given workflow version.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="workflowVersionId">The workflow version, from <see cref="SeedWorkflowVersionAsync"/>.</param>
    /// <param name="scope">The scope to declare as authorized.</param>
    private static async Task SeedCredentialScopeDeclarationAsync(SqlConnection connection, Guid workflowVersionId, CredentialScope scope)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName)
            VALUES (@WorkflowVersionId, @TargetType, @ScopeName);";
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@TargetType", scope.TargetType);
        command.Parameters.AddWithValue("@ScopeName", scope.ScopeName);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a real <c>execution.RunHistory</c> row with the given status - the row <see cref="EfRunHistoryReader"/> actually queries in production.</summary>
    /// <param name="connection">An open connection to the real shared database.</param>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="workflowVersionId">The workflow version this run is executing.</param>
    /// <param name="status">One of <c>ref.RunStatusCodes</c>'s real values (e.g. "Running", "Completed").</param>
    /// <param name="dtfInstanceId">A unique value for the table's UNIQUE constraint on this column.</param>
    /// <returns>The newly generated RunId.</returns>
    private static async Task<Guid> SeedRunHistoryAsync(SqlConnection connection, Guid tenantId, Guid workflowVersionId, string status, string dtfInstanceId)
    {
        var runId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@RunId, @TenantId, @WorkflowVersionId, NULL, @Status, @DtfInstanceId, SYSUTCDATETIME(), CASE WHEN @Status = 'Completed' THEN SYSUTCDATETIME() ELSE NULL END);";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@Status", status);
        command.Parameters.AddWithValue("@DtfInstanceId", dtfInstanceId);
        await command.ExecuteNonQueryAsync();
        return runId;
    }
}

/// <summary>
/// End-to-end tests of <see cref="IPolicyEvaluator"/>/<see cref="ICredentialBroker"/> against
/// the real, shared <c>.\SRI</c>/<c>the test database</c> database - see this file's header for
/// what is and is not mocked, and <see cref="CredentialBrokerIntegrationFixture"/> for the
/// shared seed data every test method below reads.
/// </summary>
public sealed class CredentialBrokerRealDbIntegrationTests : IClassFixture<CredentialBrokerIntegrationFixture>
{
    private readonly CredentialBrokerIntegrationFixture _fixture;

    /// <summary>Creates the test class, receiving the once-per-run seeded fixture from xUnit.</summary>
    /// <param name="fixture">The shared seed data.</param>
    public CredentialBrokerRealDbIntegrationTests(CredentialBrokerIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>Builds a <see cref="CredentialBrokerService"/> wired entirely against real EF-backed readers/logger over the real shared database, plus a real (non-mocked) in-memory secret backend.</summary>
    /// <param name="backend">The backend instance used, so callers can inspect its call counts/lease state directly.</param>
    private static CredentialBrokerService BuildRealBroker(out InMemorySecretBackend backend)
    {
        var options = new DbContextOptionsBuilder<CredentialBrokerDbContext>().UseSqlServer(CredentialBrokerIntegrationFixture.ConnectionString).Options;
        var dbContext = new CredentialBrokerDbContext(options);

        var runReader = new EfRunHistoryReader(dbContext);
        var scopeReader = new EfCredentialScopeAuthorizationReader(dbContext);
        var quotaReader = new EfTenantCredentialQuotaReader(dbContext);
        var auditLogger = new EfCredentialAuditLogger(dbContext);
        var leaseStore = new EfLeaseStore(dbContext);

        var hosts = new AgentPlatform.CredentialHosts.Application.CredentialHostPolicy(
            new AgentPlatform.CredentialHosts.Infrastructure.SqlRevisionBindingReader(() => CredentialBrokerIntegrationFixture.ConnectionString, NullLogger<AgentPlatform.CredentialHosts.Infrastructure.SqlRevisionBindingReader>.Instance),
            NullLogger<AgentPlatform.CredentialHosts.Application.CredentialHostPolicy>.Instance);
        var evaluator = new PolicyEvaluatorService(runReader, scopeReader, quotaReader, hosts, hosts, new EfRunLeaseConnectionReader(dbContext), new ProjectLinkPolicy(new EfProjectConnectionLinkReader(dbContext), NullLogger<ProjectLinkPolicy>.Instance), TimeProvider.System, NullLogger<PolicyEvaluatorService>.Instance);
        backend = new InMemorySecretBackend(TimeProvider.System);
        return new CredentialBrokerService(evaluator, backend, leaseStore, auditLogger, new FakeBrokerAuditTrail(), new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);
    }

    /// <summary>The full Allow path against real schema: real run, real declared scope, real quota headroom, real audit row.</summary>
    [Fact]
    public async Task RequestAsync_RealRunningRunWithAuthorizedScope_Allows_AndWritesRealAuditRow()
    {
        var broker = BuildRealBroker(out _);

        var lease = await broker.RequestAsync(new CredentialRequest(_fixture.RunningRunId, CredentialBrokerIntegrationFixture.AuthorizedScope, _fixture.PrimaryCaller));

        Assert.NotNull(lease);
        Assert.Equal(_fixture.RunningRunId, lease.RunId!.Value);

        var auditRow = await ReadLatestAuditRowAsync(_fixture.RunningRunId.Value, CredentialBrokerIntegrationFixture.AuthorizedScope, "Allow");
        Assert.NotNull(auditRow);
        Assert.NotNull(auditRow!.Value.IssuedAt);
        Assert.NotNull(auditRow.Value.ExpiresAt);
    }

    /// <summary>
    /// Deny reason: RunId with no RunHistory row at all (real query, not a fake). REAL BUG
    /// FOUND HERE: the first version of this test expected a normal audit row like every other
    /// Deny, and instead surfaced a raw DbUpdateException - security.CredentialAuditLog.RunId is
    /// a real FOREIGN KEY REFERENCES execution.RunHistory(RunId), so a Deny for a RunId with no
    /// backing row cannot be written to that table at all. Fixed by distinguishing
    /// CredentialDenyReason.RunNotFound (this case) from RunNotActive (a real row, wrong
    /// status - see the test below) and having CredentialBrokerService skip the audit write
    /// specifically for RunNotFound (see that class's own comment for the full reasoning). This
    /// test now asserts BOTH halves of that fix: the clean exception, and that no audit row
    /// exists for a RunId that could never have been written against the real schema.
    /// </summary>
    [Fact]
    public async Task RequestAsync_NonExistentRun_Denies_AgainstRealSchema_WithoutAttemptingAnAuditWrite()
    {
        var broker = BuildRealBroker(out var backend);
        var nonExistentRun = new RunId(Guid.NewGuid());

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(new CredentialRequest(nonExistentRun, CredentialBrokerIntegrationFixture.AuthorizedScope, _fixture.PrimaryCaller)));

        Assert.Equal(CredentialDenyReason.RunNotFound, ex.Reason);
        Assert.Equal(0, backend.RevokeCallCount);

        // No audit row is expected (and none could exist - see this test's own header): the FK
        // makes it structurally impossible, so this asserts the absence, not a lost row.
        var auditRow = await ReadLatestAuditRowAsync(nonExistentRun.Value, CredentialBrokerIntegrationFixture.AuthorizedScope, "Deny");
        Assert.Null(auditRow);
    }

    /// <summary>Deny reason: a real, seeded run that has already reached a terminal (Completed) status - this one DOES get a real audit row, since the row genuinely exists.</summary>
    [Fact]
    public async Task RequestAsync_RealCompletedRun_Denies_AgainstRealSchema_AndWritesRealAuditRow()
    {
        var broker = BuildRealBroker(out _);

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(new CredentialRequest(_fixture.CompletedRunId, CredentialBrokerIntegrationFixture.AuthorizedScope, _fixture.PrimaryCaller)));

        Assert.Equal(CredentialDenyReason.RunNotActive, ex.Reason);

        var auditRow = await ReadLatestAuditRowAsync(_fixture.CompletedRunId.Value, CredentialBrokerIntegrationFixture.AuthorizedScope, "Deny");
        Assert.NotNull(auditRow);
    }

    /// <summary>Deny reason: the run is Running, but the requested scope was never declared for its workflow version.</summary>
    [Fact]
    public async Task RequestAsync_ScopeNeverDeclared_Denies_AgainstRealSchema()
    {
        var broker = BuildRealBroker(out _);

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(new CredentialRequest(_fixture.RunningRunId, CredentialBrokerIntegrationFixture.UndeclaredScope, _fixture.PrimaryCaller)));

        Assert.Equal(CredentialDenyReason.ScopeNotAuthorized, ex.Reason);
    }

    /// <summary>
    /// The quota check end to end against real schema: a tenant with MaxCredentialLeasesPerHour
    /// = 2 gets exactly two real Allow decisions, then a real Deny on the third - counted from
    /// the real, insert-only security.CredentialAuditLog table, not an in-memory counter. Uses
    /// the fixture's dedicated quota-tenant run so this assertion never depends on how many
    /// other tests in this class already ran.
    /// </summary>
    [Fact]
    public async Task RequestAsync_ThirdRequestWithinHour_ExceedsRealTenantQuota_Denies()
    {
        var broker = BuildRealBroker(out _);
        var request = new CredentialRequest(_fixture.QuotaRunId, CredentialBrokerIntegrationFixture.AuthorizedScope, _fixture.QuotaCaller);

        var firstLease = await broker.RequestAsync(request);
        var secondLease = await broker.RequestAsync(request);
        Assert.NotNull(firstLease);
        Assert.NotNull(secondLease);

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(request));

        Assert.Equal(CredentialDenyReason.QuotaExceeded, ex.Reason);
    }

    /// <summary>Revoke path against real schema: a real revoke produces a second, separate audit row (never an UPDATE of the issuance row).</summary>
    [Fact]
    public async Task RevokeAsync_RealLease_WritesSeparateRealAuditRow_NeverUpdatingTheIssuanceRow()
    {
        var broker = BuildRealBroker(out var backend);
        var lease = await broker.RequestAsync(new CredentialRequest(_fixture.RunningRunId, CredentialBrokerIntegrationFixture.AuthorizedScope, _fixture.PrimaryCaller));

        Assert.Equal(RevokeOutcome.Revoked, await broker.RevokeAsync(new RevokeRequest(lease.LeaseId, _fixture.PrimaryCaller)));

        Assert.Equal(1, backend.RevokeCallCount);
        Assert.False(backend.IsLeaseActive(lease));

        var revokeRow = await ReadLatestAuditRowAsync(_fixture.RunningRunId.Value, CredentialBrokerIntegrationFixture.AuthorizedScope, "Allow", requireRevokedAt: true);
        Assert.NotNull(revokeRow);
        Assert.NotNull(revokeRow!.Value.RevokedAt);
    }

    /// <summary>The three time columns this test suite reads back from a real <c>security.CredentialAuditLog</c> row.</summary>
    private readonly record struct AuditRowProjection(DateTime? IssuedAt, DateTime? ExpiresAt, DateTime? RevokedAt);

    /// <summary>
    /// Reads a real <c>security.CredentialAuditLog</c> row matching the given key, directly via
    /// ADO.NET (never through the component's own EF Core context, so this assertion never
    /// accidentally trusts the same code path it's verifying).
    /// </summary>
    /// <param name="runId">The run to match.</param>
    /// <param name="scope">The scope to match.</param>
    /// <param name="decision">"Allow" or "Deny" to match.</param>
    /// <param name="requireRevokedAt">
    /// When <see langword="true"/>, matches only a revocation row (RevokedAt IS NOT NULL); when
    /// <see langword="false"/>, matches only an issuance/deny row (RevokedAt IS NULL). REAL BUG
    /// FOUND HERE: the first version of this filter was <c>(@RequireRevokedAt = 0 OR RevokedAt
    /// IS NOT NULL)</c> - which does not exclude a revocation row when
    /// <paramref name="requireRevokedAt"/> is false, so once a test's RunId+Scope had BOTH an
    /// issuance row and a later revocation row (both carry Decision = "Allow" - see
    /// CredentialAuditEntry.ForRevocation's own header), a plain "Allow, don't care about
    /// RevokedAt" query could non-deterministically return the revocation row (ExpiresAt NULL)
    /// instead of the issuance row, failing an unrelated test's NotNull(ExpiresAt) assertion.
    /// Since an issuance row and a revocation row are mutually exclusive by construction (one
    /// always has RevokedAt NULL, the other always has it set), this filter is now a strict
    /// partition instead of an inclusive one.
    /// </param>
    /// <returns>The matching row's projection, or <see langword="null"/> if none exists.</returns>
    private static async Task<AuditRowProjection?> ReadLatestAuditRowAsync(Guid runId, CredentialScope scope, string decision, bool requireRevokedAt = false)
    {
        await using var connection = new SqlConnection(CredentialBrokerIntegrationFixture.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT TOP 1 IssuedAt, ExpiresAt, RevokedAt
            FROM security.CredentialAuditLog
            WHERE RunId = @RunId AND TargetType = @TargetType AND ScopeName = @ScopeName AND Decision = @Decision
                  AND (CASE WHEN RevokedAt IS NOT NULL THEN 1 ELSE 0 END) = @RequireRevokedAt;";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TargetType", scope.TargetType);
        command.Parameters.AddWithValue("@ScopeName", scope.ScopeName);
        command.Parameters.AddWithValue("@Decision", decision);
        command.Parameters.AddWithValue("@RequireRevokedAt", requireRevokedAt ? 1 : 0);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new AuditRowProjection(
            reader.IsDBNull(0) ? null : reader.GetDateTime(0),
            reader.IsDBNull(1) ? null : reader.GetDateTime(1),
            reader.IsDBNull(2) ? null : reader.GetDateTime(2));
    }
}
