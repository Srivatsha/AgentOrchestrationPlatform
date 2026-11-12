// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database the test database (the same database every
// other Tier 1/2 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated
// throwaway schema, because this component maps onto tables build-data-model-migrations already
// created for real via DbUp - an EF-generated throwaway schema would not be the same DDL these
// tests need to prove correctness against (the immutability trigger, the FK graph, the exact
// column types).
//
// The Dev Tenant/Dev User seeded by build-data-model-migrations' --seed fixtures
// (11111111-1111-1111-1111-111111111111 / 22222222-2222-2222-2222-222222222222) are used as the
// "author" identity; a second throwaway user is created per test run (and deleted in teardown) to
// exercise maker-checker's "different approver" requirement, since only one user exists in the
// shared dev seed data.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Shared connection string and small helpers for real-database integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1/2 chunk's own tests
    /// already run against.</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>The dev tenant seeded by build-data-model-migrations' --seed fixtures.</summary>
    public static readonly Guid DevTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>The dev user seeded by build-data-model-migrations' --seed fixtures - used as an
    /// "author" identity throughout this suite.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// Builds a <see cref="WorkflowRegistryDbContext"/> whose ambient tenant is fixed to
    /// <see cref="DevTenantId"/> - a minimal <see cref="ITenantContextAccessor"/> double, not the
    /// real HTTP-request-scoped accessor, since these tests exercise the store/service classes
    /// directly rather than through the Api's middleware pipeline.
    /// </summary>
    /// <param name="tenantId">The tenant this context should act as; defaults to <see cref="DevTenantId"/>.</param>
    public static WorkflowRegistryDbContext BuildContext(Guid? tenantId = null)
    {
        var options = new DbContextOptionsBuilder<WorkflowRegistryDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        return new WorkflowRegistryDbContext(options, new FixedTenantContextAccessor(new TenantId(tenantId ?? DevTenantId)));
    }

    /// <summary>Builds the agent pin resolver over the real Agent Catalog readers on the test database.</summary>
    /// <returns>A resolver for the services under test.</returns>
    public static AgentPlatform.WorkflowRegistry.Application.Interfaces.IAgentPinResolver PinResolver() =>
        AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.AgentPinResolver.ForConnectionString(ConnectionString);

    /// <summary>Minimal <see cref="ITenantContextAccessor"/> double returning a fixed tenant - see
    /// <see cref="BuildContext"/>'s doc comment for why a real HTTP-scoped accessor isn't used here.</summary>
    private sealed class FixedTenantContextAccessor : ITenantContextAccessor
    {
        /// <summary>Creates the double, fixing <see cref="Current"/> to <paramref name="tenantId"/> for its lifetime.</summary>
        public FixedTenantContextAccessor(TenantId tenantId) => Current = tenantId;

        /// <inheritdoc />
        public TenantId Current { get; }
    }
}
