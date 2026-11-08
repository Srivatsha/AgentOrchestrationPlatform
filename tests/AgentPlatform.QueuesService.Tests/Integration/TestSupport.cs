// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the real
// local SQL Server instance at .\SRI, database AgentPlatformDev (the same database every other Tier
// 1-4 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated throwaway
// schema - this component maps onto tables build-data-model-migrations' own DbUp runner creates for
// real (0016_Queues_SchemaAndTables.sql / 0016_Queues_SecurityGrants.sql), and this chunk's own
// Definition of Done requires proving concurrency, tenant isolation, and the authorization gate
// against the real schema, not a substitute.
//
// Every tenant/user/queue/item id this suite seeds uses a freshly generated Guid per test run
// (never a fixed constant, except reading the pre-existing dev-seeded Project/Role rows where
// needed), matching build-projects-service's own TestSupport.cs precedent - seeded rows are
// intentionally never cleaned up, accumulating as small, harmless, clearly-named rows in the shared
// dev database exactly like every other chunk's own real-schema test fixtures.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Infrastructure.Persistence;

/// <summary>Shared connection string, seeding helpers, and context builders for real-database integration tests.</summary>
public static class TestSupport
{
    /// <summary>xUnit collection name for every class that runs the system-wide stale-claim sweep or seeds fake-dated InProgress items; the collection runs serially so a sweep never touches another test's rows.</summary>
    public const string QueueSweepCollection = "QueueSweep";

    /// <summary>The real local SQL Server instance/database every Tier 1-4 chunk's own tests already run against.</summary>
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>
    /// Builds a <see cref="QueuesDbContext"/> whose ambient tenant is fixed to
    /// <paramref name="tenantId"/> - simulating the request-scoped path where tenant resolution has
    /// already populated the ambient tenant. Pass <see langword="null"/> to build a context with NO
    /// ambient tenant resolved at all, simulating the maintenance-sweep Worker host
    /// (EfQueueMaintenanceService's own IgnoreQueryFilters path).
    /// </summary>
    /// <param name="tenantId">The tenant this context should act as, or <see langword="null"/> for no ambient tenant.</param>
    public static QueuesDbContext BuildContext(Guid? tenantId)
    {
        var options = new DbContextOptionsBuilder<QueuesDbContext>()
            .UseSqlServer(ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;

        var accessor = tenantId is { } id
            ? (ITenantContextAccessor)new FixedTenantContextAccessor(new TenantId(id))
            : new UnresolvedTenantContextAccessor();

        return new QueuesDbContext(options, accessor);
    }

    /// <summary>
    /// Builds a standalone <see cref="ITenantContextAccessor"/> fixed to <paramref name="tenantId"/>
    /// - used to construct <c>EfQueueWriter</c>/<c>EfQueueConsumer</c> directly in tests (their own
    /// ambient-tenant dependency, independent of whichever accessor instance a given
    /// <see cref="QueuesDbContext"/> was built with - in every test here the two are fixed to the
    /// same tenant, simulating one real request's single ambient tenant resolution).
    /// </summary>
    public static ITenantContextAccessor MakeTenantAccessor(Guid tenantId) => new FixedTenantContextAccessor(new TenantId(tenantId));

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Tenants</c> row.</summary>
    public static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name)
    {
        var tenantId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@TenantId, @Name, 'us-dev', SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }

    /// <summary>Inserts a real, freshly-identified <c>tenancy.Users</c> row, plus its <c>tenancy.TenantUsers</c> membership row for <paramref name="tenantId"/>.</summary>
    public static async Task<Guid> SeedUserAsync(SqlConnection connection, Guid tenantId, string displayName)
    {
        var userId = Guid.NewGuid();
        var suffix = userId.ToString("N")[..8];

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            VALUES (@UserId, @Email, @Subject, @DisplayName, SYSUTCDATETIME());
            INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt) VALUES (@TenantId, @UserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Email", $"queuesservice-it-{suffix}@example.com");
        command.Parameters.AddWithValue("@Subject", $"queuesservice-it-subject-{suffix}");
        command.Parameters.AddWithValue("@DisplayName", displayName);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await command.ExecuteNonQueryAsync();
        return userId;
    }

    /// <summary>Inserts a real <c>queues.WorkQueues</c> row directly via SQL (bypassing this
    /// component's own writer, so tests asserting against it never trust the same code path they
    /// are verifying).</summary>
    /// <param name="maxRetries">Defaults to 3, matching the column's own DEFAULT.</param>
    public static async Task<Guid> SeedQueueAsync(SqlConnection connection, Guid tenantId, string name, int maxRetries = 3)
    {
        var queueId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO queues.WorkQueues (QueueId, TenantId, Name, MaxRetries, CreatedAt)
            VALUES (@QueueId, @TenantId, @Name, @MaxRetries, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@QueueId", queueId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@MaxRetries", maxRetries);
        await command.ExecuteNonQueryAsync();
        return queueId;
    }

    /// <summary>Inserts a real, New <c>queues.QueueItems</c> row directly via SQL.</summary>
    public static async Task<Guid> SeedQueueItemAsync(SqlConnection connection, Guid queueId, string specificContent = "{}", int priority = 0, string? reference = null)
    {
        var itemId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt)
            VALUES (@ItemId, @QueueId, 1, @Priority, @SpecificContent, @Reference, 0, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@ItemId", itemId);
        command.Parameters.AddWithValue("@QueueId", queueId);
        command.Parameters.AddWithValue("@Priority", priority);
        command.Parameters.AddWithValue("@SpecificContent", specificContent);
        command.Parameters.AddWithValue("@Reference", (object?)reference ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return itemId;
    }

    /// <summary>Inserts a real, InProgress <c>queues.QueueItems</c> row directly via SQL, already
    /// claimed by <paramref name="consumerId"/> with a caller-supplied <c>StartedAt</c> - used by
    /// the stale-claim sweep and claim-mismatch tests to seed a row at a specific point in the past
    /// without routing through <c>ClaimNextAsync</c> itself.</summary>
    public static async Task<Guid> SeedInProgressQueueItemAsync(SqlConnection connection, Guid queueId, Guid consumerId, DateTime startedAtUtc, int retryCount = 0)
    {
        var itemId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt)
            VALUES (@ItemId, @QueueId, 2, 0, '{}', @RetryCount, @ConsumerId, SYSUTCDATETIME(), @StartedAt);";
        command.Parameters.AddWithValue("@ItemId", itemId);
        command.Parameters.AddWithValue("@QueueId", queueId);
        command.Parameters.AddWithValue("@RetryCount", retryCount);
        command.Parameters.AddWithValue("@ConsumerId", consumerId);
        command.Parameters.AddWithValue("@StartedAt", startedAtUtc);
        await command.ExecuteNonQueryAsync();
        return itemId;
    }

    /// <summary>Reads back a real row's StatusId/RetryCount/ProcessedByConsumerId directly - never
    /// through this component's own store, so an assertion never trusts the same code path it is
    /// verifying.</summary>
    public static async Task<(byte StatusId, int RetryCount, Guid? ProcessedByConsumerId)> ReadItemStateAsync(SqlConnection connection, Guid itemId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StatusId, RetryCount, ProcessedByConsumerId FROM queues.QueueItems WHERE ItemId = @ItemId;";
        command.Parameters.AddWithValue("@ItemId", itemId);

        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetByte(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetGuid(2));
    }

    /// <summary>Minimal <see cref="ITenantContextAccessor"/> double returning a fixed tenant,
    /// matching build-projects-service's identical <c>TestSupport.FixedTenantContextAccessor</c> precedent.</summary>
    private sealed class FixedTenantContextAccessor : ITenantContextAccessor
    {
        /// <summary>Creates the accessor returning <paramref name="tenantId"/>.</summary>
        public FixedTenantContextAccessor(TenantId tenantId) => Current = tenantId;

        /// <summary>The fixed tenant.</summary>
        public TenantId Current { get; }
    }

    /// <summary>An <see cref="ITenantContextAccessor"/> that never resolves a tenant - simulating
    /// the maintenance-sweep Worker host, which never calls <c>SetCurrent</c> at all. Reading
    /// <see cref="Current"/> throws the REAL <see cref="TenantContextNotSetException"/> - the exact
    /// type the real middleware-backed <c>TenantContextAccessor</c> throws for an unresolved scope,
    /// and the exact type <c>TenantAwareModelCacheKeyFactory.ResolveTenantMarker</c> specifically
    /// catches when computing the EF Core model cache key (see that file's own header) - a generic
    /// <see cref="InvalidOperationException"/> double was tried first and broke model-building
    /// entirely, confirmed empirically against the real database, not assumed. Any query path that
    /// accidentally touches this accessor without <c>IgnoreQueryFilters()</c> still fails loudly at
    /// the point the query filter itself evaluates <c>Current</c>, rather than silently returning
    /// the wrong tenant's data.</summary>
    private sealed class UnresolvedTenantContextAccessor : ITenantContextAccessor
    {
        /// <summary>Always throws, as an unresolved scope does.</summary>
        public TenantId Current => throw new TenantContextNotSetException();
    }
}
