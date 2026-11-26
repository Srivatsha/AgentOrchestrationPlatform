// File: EfTenantTokenBudgetGuardRealDbTests.cs
// Real, end-to-end verification of this chunk's core Deliverable ("Per-run and per-tenant token
// budget enforcement against tenancy.TenantQuotas, writing to observability.CostLedger after every
// call") against the real, shared .\SRI/the test database database - no mocks, no fakes, for either
// side of EfTenantTokenBudgetGuard's two real dependencies (CostLedgerDbContext and the real
// AgentPlatform.MultiTenancy TenantQuotaService/TenantQuotaDbContext). See
// CostLedgerIntegrationFixture for the seeded tenant/run rows every test below reads, and
// EfTenantTokenBudgetGuard.cs's own header for why tenant isolation here is enforced via an
// explicit TenantId predicate rather than AgentPlatform.MultiTenancy's ambient global filter.

namespace AgentPlatform.LlmGateway.Tests.Integration;

using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;

using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using Xunit;

/// <summary>
/// Real-database tests of <see cref="EfTenantTokenBudgetGuard"/> against the shared dev SQL Server
/// instance. See <see cref="CostLedgerIntegrationFixture"/> for the seeded data.
/// </summary>
public sealed class EfTenantTokenBudgetGuardRealDbTests : IClassFixture<CostLedgerIntegrationFixture>
{
    private readonly CostLedgerIntegrationFixture _fixture;

    /// <summary>Creates the test class, receiving the once-per-run seeded fixture from xUnit.</summary>
    public EfTenantTokenBudgetGuardRealDbTests(CostLedgerIntegrationFixture fixture) => _fixture = fixture;

    /// <summary>Builds a real <see cref="EfTenantTokenBudgetGuard"/> wired against the real shared database, using a fixed <see cref="FakeTimeProvider"/> so "today" is deterministic across assertions within one test.</summary>
    private static EfTenantTokenBudgetGuard BuildRealGuard(DateTimeOffset now)
    {
        var costLedgerOptions = new DbContextOptionsBuilder<CostLedgerDbContext>().UseSqlServer(CostLedgerIntegrationFixture.ConnectionString).Options;
        var costLedgerDbContext = new CostLedgerDbContext(costLedgerOptions);

        var tenantQuotaOptions = new DbContextOptionsBuilder<TenantQuotaDbContext>().UseSqlServer(CostLedgerIntegrationFixture.ConnectionString).Options;
        var tenantQuotaService = new TenantQuotaService(new TenantQuotaDbContext(tenantQuotaOptions));

        return new EfTenantTokenBudgetGuard(costLedgerDbContext, tenantQuotaService, new FixedTimeProvider(now));
    }

    /// <summary>A minimal <see cref="TimeProvider"/> stand-in returning a fixed instant, so every test's "today" window is deterministic.</summary>
    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        /// <summary>Creates the provider, fixed to always report <paramref name="now"/>.</summary>
        /// <param name="now">The instant this provider always returns from <see cref="GetUtcNow"/>.</param>
        public FixedTimeProvider(DateTimeOffset now) => _now = now;

        /// <summary>Always returns the fixed instant supplied at construction, regardless of wall-clock time.</summary>
        /// <returns>The fixed instant.</returns>
        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>A real CostLedger row is written by RecordAndEvaluateAsync and is independently readable via a raw ADO.NET query, not just through this component's own EF Core context.</summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_WritesRealCostLedgerRow_ReadableDirectlyViaRawSql()
    {
        var guard = BuildRealGuard(DateTimeOffset.UtcNow);

        var status = await guard.RecordAndEvaluateAsync(
            _fixture.WriteReadTenantId, _fixture.WriteReadRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 100, completionTokens: 50, costUsd: 0.0042m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);

        Assert.Equal(BudgetStatus.Ok, status);

        await using var connection = new SqlConnection(CostLedgerIntegrationFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT PromptTokens, CompletionTokens, CostUsd, Provider, Model FROM observability.CostLedger WHERE RunId = @RunId;";
        command.Parameters.AddWithValue("@RunId", _fixture.WriteReadRunId);
        await using var reader = await command.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(100, reader.GetInt32(0));
        Assert.Equal(50, reader.GetInt32(1));
        Assert.Equal(0.0042m, reader.GetDecimal(2));
        Assert.Equal("anthropic", reader.GetString(3));
        Assert.Equal("claude-sonnet-5", reader.GetString(4));
    }

    /// <summary>The node key passed to RecordAndEvaluateAsync is stored on the real ledger row; an empty Guid is stored as no node (NULL).</summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_WithNodeKey_StoresItOnTheRealLedgerRow_AndEmptyGuidAsNull()
    {
        var guard = BuildRealGuard(DateTimeOffset.UtcNow);
        var key = AgentPlatform.LlmGateway.Domain.NodeKey.FromNodeId("call-api");

        await guard.RecordAndEvaluateAsync(
            _fixture.NodeKeyTenantId, _fixture.NodeKeyRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 7, completionTokens: 3, costUsd: 0.001m, runTokenBudgetTokens: null, nodeKey: key, CancellationToken.None);
        await guard.RecordAndEvaluateAsync(
            _fixture.NodeKeyTenantId, _fixture.NodeKeyRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 8, completionTokens: 3, costUsd: 0.001m, runTokenBudgetTokens: null, nodeKey: Guid.Empty, CancellationToken.None);

        await using var connection = new SqlConnection(CostLedgerIntegrationFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT PromptTokens, NodeKey FROM observability.CostLedger WHERE RunId = @RunId ORDER BY PromptTokens;";
        command.Parameters.AddWithValue("@RunId", _fixture.NodeKeyRunId);
        await using var reader = await command.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(7, reader.GetInt32(0));
        Assert.Equal(key, reader.GetGuid(1));
        Assert.True(await reader.ReadAsync());
        Assert.Equal(8, reader.GetInt32(0));
        Assert.True(reader.IsDBNull(1));
    }

    /// <summary>The cache read and write counts passed to RecordAndEvaluateAsync persist in the new CostLedger columns (migration 0064); a call without them stores 0.</summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_WithCacheCounts_PersistsThemOnTheRealLedgerRow_AndDefaultsToZero()
    {
        var guard = BuildRealGuard(DateTimeOffset.UtcNow);

        await guard.RecordAndEvaluateAsync(
            _fixture.NodeKeyTenantId, _fixture.NodeKeyRunId, "anthropic", "claude-sonnet-5-5",
            promptTokens: 1234, completionTokens: 5, costUsd: 0.001m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None,
            cacheReadTokens: 1000, cacheWriteTokens: 200);
        await guard.RecordAndEvaluateAsync(
            _fixture.NodeKeyTenantId, _fixture.NodeKeyRunId, "anthropic", "claude-sonnet-5-5",
            promptTokens: 1235, completionTokens: 5, costUsd: 0.001m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);

        await using var connection = new SqlConnection(CostLedgerIntegrationFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT PromptTokens, CacheReadTokens, CacheWriteTokens FROM observability.CostLedger WHERE RunId = @RunId AND PromptTokens IN (1234, 1235) ORDER BY PromptTokens;";
        command.Parameters.AddWithValue("@RunId", _fixture.NodeKeyRunId);
        await using var reader = await command.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(1000, reader.GetInt32(1));
        Assert.Equal(200, reader.GetInt32(2));
        Assert.True(await reader.ReadAsync());
        Assert.Equal(0, reader.GetInt32(1));
        Assert.Equal(0, reader.GetInt32(2));
    }

    /// <summary>The tenant daily budget check, proven against the real tenancy.TenantQuotas row this fixture seeded with MaxTokensPerDay = 10.</summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_TinyDailyBudgetTenant_FirstCallOk_SecondCallExceedsRealTenantQuota()
    {
        var now = DateTimeOffset.UtcNow;
        var guard = BuildRealGuard(now);

        var first = await guard.RecordAndEvaluateAsync(
            _fixture.TinyDailyBudgetTenantId, _fixture.TinyDailyBudgetRunId, "anthropic", "claude-haiku-5",
            promptTokens: 3, completionTokens: 2, costUsd: 0.0001m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);
        Assert.Equal(BudgetStatus.Ok, first); // cumulative 5 tokens < MaxTokensPerDay (10)

        var second = await guard.RecordAndEvaluateAsync(
            _fixture.TinyDailyBudgetTenantId, _fixture.TinyDailyBudgetRunId, "anthropic", "claude-haiku-5",
            promptTokens: 3, completionTokens: 2, costUsd: 0.0001m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);
        Assert.Equal(BudgetStatus.TenantDailyBudgetExceeded, second); // cumulative 10 tokens, not < 10
    }

    /// <summary>The caller-supplied per-run budget, evaluated purely from this run's own accumulated CostLedger rows (the tenant here has a very large daily budget, so only the run ceiling can trip).</summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_RunTokenBudgetSupplied_ExceededOnceCumulativeRunTokensReachCeiling()
    {
        var guard = BuildRealGuard(DateTimeOffset.UtcNow);

        var first = await guard.RecordAndEvaluateAsync(
            _fixture.NormalTenantId, _fixture.NormalRunId, "openai", "gpt-4o",
            promptTokens: 4, completionTokens: 3, costUsd: 0.01m, runTokenBudgetTokens: 10, nodeKey: null, CancellationToken.None);
        Assert.Equal(BudgetStatus.Ok, first); // cumulative 7 < 10 run budget, and nowhere near the tenant's 5,000,000 daily budget

        var second = await guard.RecordAndEvaluateAsync(
            _fixture.NormalTenantId, _fixture.NormalRunId, "openai", "gpt-4o",
            promptTokens: 2, completionTokens: 1, costUsd: 0.01m, runTokenBudgetTokens: 10, nodeKey: null, CancellationToken.None);
        Assert.Equal(BudgetStatus.RunBudgetExceeded, second); // cumulative 10, not < 10
    }

    /// <summary>
    /// Real bug found 2026-10-31 (see 0019_Observability_CostLedgerRunIdNullable.sql's own
    /// header): Workflow Studio's authoring-time chat has no real workflow run, so its RunId is
    /// genuinely null - this proves a null RunId writes a real CostLedger row (the FK violation
    /// this fixes would have thrown before SaveChangesAsync even returned) and that a run-level
    /// budget ceiling is safely skipped (never evaluated, never exceeded) when there is no run to
    /// scope it to, even when the caller still supplies one.
    /// </summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_NullRunId_WritesRealNullableCostLedgerRow_RunLevelCheckSkipped()
    {
        var guard = BuildRealGuard(DateTimeOffset.UtcNow);

        var status = await guard.RecordAndEvaluateAsync(
            _fixture.NormalTenantId, runId: null, "anthropic", "claude-sonnet-5-5",
            promptTokens: 10, completionTokens: 5, costUsd: 0.001m, runTokenBudgetTokens: 1, nodeKey: null, CancellationToken.None);

        // A run-level ceiling of 1 would normally be exceeded immediately by 15 tokens - Ok here
        // proves the run-level check was genuinely skipped, not evaluated-and-happened-to-pass.
        Assert.Equal(BudgetStatus.Ok, status);

        await using var connection = new SqlConnection(CostLedgerIntegrationFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM observability.CostLedger WHERE TenantId = @TenantId AND RunId IS NULL AND Model = @Model;";
        command.Parameters.AddWithValue("@TenantId", _fixture.NormalTenantId);
        command.Parameters.AddWithValue("@Model", "claude-sonnet-5-5");
        var rowCount = (int)(await command.ExecuteScalarAsync())!;

        Assert.True(rowCount >= 1);
    }

    /// <summary>
    /// Tenant isolation, proven for real (data-model-specification.md §12's own isolation-testing
    /// requirement, applied to this component's explicit-predicate mechanism instead of the
    /// ambient global filter - see EfTenantTokenBudgetGuard.cs's header for why) - and made
    /// arithmetically meaningful per a security review finding (B3): both isolation tenants share
    /// the SAME small quota (100, see CostLedgerIntegrationFixture's own comment), and the numbers
    /// below are chosen so this assertion is only true if the TenantId predicate genuinely excludes
    /// the "other" tenant's rows - a prior version gave each tenant its own enormous 5,000,000
    /// quota, which passed identically whether or not the predicate was even present.
    /// </summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_TenantIsolation_OtherTenantsHighUsage_NeverAffectsThisTenantsEvaluation()
    {
        var now = DateTimeOffset.UtcNow;
        var guard = BuildRealGuard(now);

        // The "other" tenant records 95 of its own 100-token quota - comfortably under its OWN
        // limit, so this call alone proves nothing about isolation. The proof is the next call.
        await guard.RecordAndEvaluateAsync(
            _fixture.IsolationOtherTenantId, _fixture.IsolationOtherRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 50, completionTokens: 45, costUsd: 0.01m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);

        // Self records only 10 tokens against the SAME 100-token quota value. If the TenantId
        // predicate in EfTenantTokenBudgetGuard's daily sum were missing (the actual bug this test
        // is written to catch), self's sum would wrongly include the other tenant's 95 tokens too
        // (95 + 10 = 105, and 105 < 100 is false => TenantDailyBudgetExceeded). With the predicate
        // correctly in place, self's own sum is just 10, well within its own 100-token budget.
        var selfStatus = await guard.RecordAndEvaluateAsync(
            _fixture.IsolationSelfTenantId, _fixture.IsolationSelfRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 5, completionTokens: 5, costUsd: 0.001m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);

        Assert.Equal(BudgetStatus.Ok, selfStatus); // proves the other tenant's 95-token spend was never summed into this tenant's own check
    }

    /// <summary>
    /// Security review fix (blocking finding B4): the per-run token sum used to be filtered by
    /// RunId alone ("a RunId is unique to one tenant by construction," which is true only for pairs
    /// this class itself ever wrote - not for an adversarial caller-supplied mismatch). This test is
    /// entirely self-contained (seeds its own data, independent of any other test's execution
    /// order) so it deterministically catches a regression regardless of what else has run.
    /// </summary>
    [Fact]
    public async Task RecordAndEvaluateAsync_MismatchedTenantRunPair_NeverSumsAnotherTenantsRealRunSpend()
    {
        var guard = BuildRealGuard(DateTimeOffset.UtcNow);

        // Seed a real, legitimate spend for the actual owner of IsolationOtherRunId (40+40=80
        // tokens - comfortably under that tenant's own 100-token daily quota, so this insert
        // succeeds and does not itself report exceeded).
        await guard.RecordAndEvaluateAsync(
            _fixture.IsolationOtherTenantId, _fixture.IsolationOtherRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 40, completionTokens: 40, costUsd: 1m, runTokenBudgetTokens: null, nodeKey: null, CancellationToken.None);

        // Now an ADVERSARIAL call claims a DIFFERENT tenant (IsolationSelfTenantId) but reuses the
        // OTHER tenant's real RunId - modeling a caller supplying a mismatched (TenantId, RunId)
        // pair. Pre-fix, the per-run sum (filtered by RunId alone) would have incorrectly folded in
        // the real owner's 80 tokens recorded just above.
        var status = await guard.RecordAndEvaluateAsync(
            _fixture.IsolationSelfTenantId, _fixture.IsolationOtherRunId, "anthropic", "claude-sonnet-5",
            promptTokens: 5, completionTokens: 5, costUsd: 0.01m, runTokenBudgetTokens: 50, nodeKey: null, CancellationToken.None);

        // Correctly isolated: the (IsolationSelfTenantId, IsolationOtherRunId) pair has never been
        // written before this call, so its own sum is just this call's own 10 tokens - well within
        // the 50-token ceiling. Pre-fix, the sum would have been 80 (other tenant's real spend) +
        // 10 = 90 >= 50 => RunBudgetExceeded, and it would also have cross-tenant-corrupted the
        // real owner's run accounting by attributing a row to the wrong tenant.
        Assert.Equal(BudgetStatus.Ok, status);
    }
}
