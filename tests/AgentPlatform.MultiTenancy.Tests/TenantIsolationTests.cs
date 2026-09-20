// File: TenantIsolationTests.cs
// The single most important test in this chunk, per the SKILL.md brief: seed two tenants' data
// against a real DbContext using this library, query as tenant A, assert zero rows from tenant B
// come back - run against every entity implementing IHasTenant, not a sample. This runs against
// the real local SQL Server instance at .\SRI (Windows integrated auth), in a throwaway database
// created and dropped by this test class, not an in-memory provider and not a mock DbContext -
// EF Core's InMemory provider does not even honor global query filters the same way the
// SQL Server provider's query translation does, so using it here would prove nothing about the
// real isolation guarantee.
//
// This suite uses the REAL AgentPlatform.MultiTenancy.Infrastructure.Middleware.TenantContextAccessor
// (via InternalsVisibleTo, to reach its internal SetCurrent) rather than a hand-rolled test
// double. That choice is not incidental: an earlier version of this suite used a simple
// instance-field-backed double and every "query as tenant A" test failed against the real
// database with an empty result set. Chasing that failure surfaced a genuine, two-part bug in
// this library, only visible against a real DbContext:
//   1. EF Core caches a DbContext's compiled model - including the query filter's captured
//      accessor reference - per DbContext TYPE, building it exactly once for the process
//      lifetime. TenantContextAccessor now backs its storage with a static AsyncLocal<TenantId?>
//      (see that file's header) so that whichever accessor instance gets frozen into the model
//      still reads the correct, currently-resolved value - necessary, but NOT sufficient on its
//      own, as step 2 below proves.
//   2. Proven with `ToQueryString()` diagnostics against real SQL Server: EF Core's query
//      compiler evaluates a global query filter's captured closure and bakes the RESULT in as a
//      literal SQL constant the first time that entity type's query shape ever compiles - it
//      does not re-invoke the accessor's getter on later executions, UNLESS the closure is
//      rooted at "this" (the DbContext instance itself), which a shared library's reflection-built
//      filter (ApplyTenantFilters, called with the accessor as an ordinary parameter) structurally
//      cannot produce. The real fix - TenantAwareModelCacheKeyFactory
//      (Infrastructure/Persistence), which folds the current tenant into EF Core's model cache
//      key so a different tenant forces a fresh model build - is installed on
//      IsolationTestDbContext via IHasTenantContextAccessor + UseTenantAwareModelCaching() in
//      every DbContextOptionsBuilder below, exactly as a real consuming service must.
// Testing directly against the shipped accessor, not a double, is what makes this suite prove
// the actual fix rather than a reimplementation of it that could quietly drift.

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Middleware;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Tests.TestDoubles;

using Xunit;

namespace AgentPlatform.MultiTenancy.Tests;

/// <summary>
/// Real-database isolation tests for <c>TenantQueryFilterExtensions</c>, covering every
/// <c>IHasTenant</c> entity in <see cref="IsolationTestDbContext"/>.
/// </summary>
public sealed class TenantIsolationTests : IAsyncLifetime
{
    private const string ServerInstance = @".\SRI";
    private readonly string _databaseName = $"AgentPlatformMultiTenancyTests_{Guid.NewGuid():N}";
    private string ConnectionString => $"Server={ServerInstance};Database={_databaseName};Trusted_Connection=True;TrustServerCertificate=True;";

    private readonly TenantId _tenantA = TenantId.New();
    private readonly TenantId _tenantB = TenantId.New();

    /// <summary>
    /// Creates the throwaway test database and seeds two tenants' rows across every
    /// <c>IHasTenant</c> entity before each test runs.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Build a DbContext against the throwaway database - the accessor's "current" tenant is
    ///    irrelevant here, since query filters only affect LINQ query translation, never
    ///    change-tracked inserts (AddRange/SaveChanges writes exactly the rows given it,
    ///    regardless of which tenant is "current").
    /// 2. EnsureCreated the real database on .\SRI.
    /// 3. Insert two rows per IHasTenant entity type (one per tenant) plus one non-tenant
    ///    reference row.
    /// </remarks>
    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<IsolationTestDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        await using var context = new IsolationTestDbContext(options, new TenantContextAccessor());
        await context.Database.EnsureCreatedAsync();

        // Query filters only affect SELECT (LINQ query) translation, never change-tracked
        // inserts, so seeding both tenants' rows through one context needs no override here -
        // AddRange/SaveChanges below writes exactly the rows given it.
        context.WorkflowDefinitions.AddRange(
            new TestWorkflowDefinition { Id = Guid.NewGuid(), TenantId = _tenantA, Name = "tenant-a-workflow" },
            new TestWorkflowDefinition { Id = Guid.NewGuid(), TenantId = _tenantB, Name = "tenant-b-workflow" });

        context.RunHistories.AddRange(
            new TestRunHistory { Id = Guid.NewGuid(), TenantId = _tenantA, Status = "Completed" },
            new TestRunHistory { Id = Guid.NewGuid(), TenantId = _tenantB, Status = "Completed" });

        context.CredentialLeases.AddRange(
            new TestCredentialLease { Id = Guid.NewGuid(), TenantId = _tenantA, Scope = "mainframe:read" },
            new TestCredentialLease { Id = Guid.NewGuid(), TenantId = _tenantB, Scope = "mainframe:read" });

        context.GlobalRefValues.Add(new TestGlobalRefValue { Id = Guid.NewGuid(), Code = "GLOBAL-1" });

        await context.SaveChangesAsync();
    }

    /// <summary>Drops the throwaway test database after each test.</summary>
    public async Task DisposeAsync()
    {
        var options = new DbContextOptionsBuilder<IsolationTestDbContext>().UseSqlServer(ConnectionString).UseTenantAwareModelCaching().Options;
        await using var context = new IsolationTestDbContext(options, new TenantContextAccessor());
        await context.Database.EnsureDeletedAsync();
    }

    /// <summary>
    /// Querying <c>WorkflowDefinitions</c> as tenant A returns only tenant A's row - zero rows
    /// from tenant B.
    /// </summary>
    [Fact]
    public async Task QueryAsTenantA_ReturnsOnlyTenantAWorkflowDefinitions()
    {
        var rows = await QueryAsAsync(_tenantA, ctx => ctx.WorkflowDefinitions.ToListAsync());

        Assert.Single(rows);
        Assert.All(rows, r => Assert.Equal(_tenantA, r.TenantId));
        Assert.DoesNotContain(rows, r => r.TenantId == _tenantB);
    }

    /// <summary>
    /// Querying <c>RunHistories</c> as tenant A returns only tenant A's row - zero rows from
    /// tenant B. A second <c>IHasTenant</c> entity, proving the filter is not specific to one
    /// hardcoded type.
    /// </summary>
    [Fact]
    public async Task QueryAsTenantA_ReturnsOnlyTenantARunHistories()
    {
        var rows = await QueryAsAsync(_tenantA, ctx => ctx.RunHistories.ToListAsync());

        Assert.Single(rows);
        Assert.All(rows, r => Assert.Equal(_tenantA, r.TenantId));
        Assert.DoesNotContain(rows, r => r.TenantId == _tenantB);
    }

    /// <summary>
    /// Querying <c>CredentialLeases</c> as tenant A returns only tenant A's row - zero rows from
    /// tenant B. A third <c>IHasTenant</c> entity, exercising the filter generically rather than
    /// via a special case.
    /// </summary>
    [Fact]
    public async Task QueryAsTenantA_ReturnsOnlyTenantACredentialLeases()
    {
        var rows = await QueryAsAsync(_tenantA, ctx => ctx.CredentialLeases.ToListAsync());

        Assert.Single(rows);
        Assert.All(rows, r => Assert.Equal(_tenantA, r.TenantId));
        Assert.DoesNotContain(rows, r => r.TenantId == _tenantB);
    }

    /// <summary>
    /// The same three checks, from tenant B's point of view - proves the filter is symmetric,
    /// not an artifact of tenant A happening to be seeded first.
    /// </summary>
    [Fact]
    public async Task QueryAsTenantB_ReturnsOnlyTenantBRowsAcrossAllThreeEntities()
    {
        var workflows = await QueryAsAsync(_tenantB, ctx => ctx.WorkflowDefinitions.ToListAsync());
        var runs = await QueryAsAsync(_tenantB, ctx => ctx.RunHistories.ToListAsync());
        var leases = await QueryAsAsync(_tenantB, ctx => ctx.CredentialLeases.ToListAsync());

        Assert.Single(workflows);
        Assert.Single(runs);
        Assert.Single(leases);
        Assert.All(workflows, r => Assert.Equal(_tenantB, r.TenantId));
        Assert.All(runs, r => Assert.Equal(_tenantB, r.TenantId));
        Assert.All(leases, r => Assert.Equal(_tenantB, r.TenantId));
        Assert.DoesNotContain(workflows, r => r.TenantId == _tenantA);
        Assert.DoesNotContain(runs, r => r.TenantId == _tenantA);
        Assert.DoesNotContain(leases, r => r.TenantId == _tenantA);
    }

    /// <summary>
    /// A non-<c>IHasTenant</c> reference table is never filtered - both tenants see the same
    /// global row, proving <c>ApplyTenantFilters</c> discriminates correctly rather than
    /// filtering every entity in the model.
    /// </summary>
    [Fact]
    public async Task QueryGlobalRefValues_IsNeverFiltered_RegardlessOfCurrentTenant()
    {
        var asTenantA = await QueryAsAsync(_tenantA, ctx => ctx.GlobalRefValues.ToListAsync());
        var asTenantB = await QueryAsAsync(_tenantB, ctx => ctx.GlobalRefValues.ToListAsync());

        Assert.Single(asTenantA);
        Assert.Single(asTenantB);
        Assert.Equal(asTenantA[0].Id, asTenantB[0].Id);
    }

    /// <summary>
    /// An explicit, reviewed <c>IgnoreQueryFilters()</c> call is the only way to see both
    /// tenants' rows in one query - proving the override escape hatch exists and is visible
    /// (grep-able) rather than filters being unconditionally inescapable in a way that would
    /// block legitimate cross-tenant admin tooling.
    /// </summary>
    [Fact]
    public async Task IgnoreQueryFilters_ExplicitlyBypassesIsolation_ReturningBothTenants()
    {
        var options = new DbContextOptionsBuilder<IsolationTestDbContext>().UseSqlServer(ConnectionString).UseTenantAwareModelCaching().Options;
        await using var context = new IsolationTestDbContext(options, new TenantContextAccessor());

        // TENANT-ISOLATION-OVERRIDE: intentional cross-tenant read for this test's own assertion.
        var allRows = await context.WorkflowDefinitions.IgnoreQueryFilters().ToListAsync();

        Assert.Equal(2, allRows.Count);
        Assert.Contains(allRows, r => r.TenantId == _tenantA);
        Assert.Contains(allRows, r => r.TenantId == _tenantB);
    }

    /// <summary>
    /// <c>ValidateTenantFiltersApplied</c> fails fast (throws) when an <c>IHasTenant</c> entity
    /// exists in the model with no query filter attached - proving the startup check actually
    /// catches the gap it exists to catch, not just the happy path where a filter was applied
    /// correctly.
    /// </summary>
    [Fact]
    public void ValidateTenantFiltersApplied_ThrowsWhenAnIHasTenantEntityHasNoFilter()
    {
        var options = new DbContextOptionsBuilder<UnfilteredTestDbContext>().UseSqlServer(ConnectionString).Options;
        using var context = new UnfilteredTestDbContext(options);

        var exception = Assert.Throws<TenantFilterMissingException>(() => context.Model.ValidateTenantFiltersApplied());

        Assert.Contains(exception.UnfilteredEntityTypeNames, name => name.Contains(nameof(TestWorkflowDefinition)));
    }

    /// <summary>
    /// <c>ValidateTenantFiltersApplied</c> does not throw once the filter has actually been
    /// applied - the positive counterpart to the previous test, so a passing suite cannot be
    /// explained by the validator always throwing or never throwing.
    /// </summary>
    [Fact]
    public void ValidateTenantFiltersApplied_DoesNotThrowWhenFiltersAreApplied()
    {
        var options = new DbContextOptionsBuilder<IsolationTestDbContext>().UseSqlServer(ConnectionString).UseTenantAwareModelCaching().Options;
        using var context = new IsolationTestDbContext(options, new TenantContextAccessor());

        var exception = Record.Exception(() => context.Model.ValidateTenantFiltersApplied());

        Assert.Null(exception);
    }

    /// <summary>
    /// Reading <c>ITenantContextAccessor.Current</c> before it has ever been set throws
    /// <c>TenantContextNotSetException</c> rather than silently defaulting - the mechanism
    /// behind this chunk's "no default-tenant fallback exists anywhere" requirement.
    /// </summary>
    [Fact]
    public void UnsetAccessor_ThrowsOnRead_RatherThanDefaulting()
    {
        var accessor = new TenantContextAccessor();

        Assert.Throws<TenantContextNotSetException>(() => accessor.Current);
    }

    /// <summary>
    /// Runs a query against a fresh <see cref="IsolationTestDbContext"/> scoped to the given
    /// tenant, mirroring how a real per-request DbContext plus freshly-set accessor would behave.
    /// </summary>
    /// <param name="tenantId">The tenant to scope the query as.</param>
    /// <param name="query">The query to run against the context.</param>
    /// <typeparam name="T">The query's result type.</typeparam>
    /// <returns>The query result, scoped to <paramref name="tenantId"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Create a fresh TenantContextAccessor and call its internal SetCurrent - accessible
    ///    here via InternalsVisibleTo, standing in for what TenantResolutionMiddleware would do
    ///    for a real incoming request.
    /// 2. Because this whole method is itself an async state machine, the AsyncLocal mutation
    ///    SetCurrent makes is scoped to this call's own logical flow: once this method's Task
    ///    completes and the caller resumes, the caller's ambient tenant reverts to whatever it
    ///    was before calling this method (unset) - exactly mirroring how two real, separate
    ///    incoming requests never see each other's resolved tenant. This is what lets a single
    ///    test method call this helper multiple times, for different tenants, without them
    ///    interfering with each other.
    /// 3. Build the DbContext against the given tenant's now-populated accessor and run the query.
    /// </remarks>
    private async Task<T> QueryAsAsync<T>(TenantId tenantId, Func<IsolationTestDbContext, Task<T>> query)
    {
        var accessor = new TenantContextAccessor();
        accessor.SetCurrent(tenantId);

        var options = new DbContextOptionsBuilder<IsolationTestDbContext>().UseSqlServer(ConnectionString).UseTenantAwareModelCaching().Options;
        await using var context = new IsolationTestDbContext(options, accessor);
        return await query(context);
    }
}
