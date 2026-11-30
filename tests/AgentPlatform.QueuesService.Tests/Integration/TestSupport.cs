// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the real
// local SQL Server instance at .\SRI, database the test database (the same database every other Tier
// 1-4 chunk's own real-infrastructure tests use), never a mock or an EnsureCreated throwaway
// schema - this component maps onto tables build-data-model-migrations' own DbUp runner creates for
// real (0016_Queues_SchemaAndTables.sql / 0016_Queues_SecurityGrants.sql), and this chunk's own
// Definition of Done requires proving concurrency, tenant isolation, and the authorization gate
// against the real schema, not a substitute.
//
// Tenants and users are the FIXED test tenants and users of tests/Shared/FixedTestData (queue step 16,
// owner 2026-11-28/29): this suite never inserts a tenant or a user. Everyday tests work in Test Main
// (cross-tenant checks use Acme Corp as "the other tenant"); the one test that counts a tenant's whole
// queue list holds the Test Settings and Test Isolation locks. Queues, items and projects stay per-test:
// each test opens a QueueTestRows (OpenRowsAsync), every queue/project it seeds or creates is tracked there
// by id, and the rows are deleted (items, then queues, then projects) when the test ends. Queue names are
// unique per run, so parallel tests in Test Main never see each other's rows.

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
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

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

    /// <summary>Opens a connection to the test database wrapped in a <see cref="QueueTestRows"/>; dispose it (await using) at the end of the test to delete the queues and projects the test made.</summary>
    /// <returns>The open rows tracker; its <see cref="QueueTestRows.Connection"/> is the connection every Seed helper takes.</returns>
    /// <remarks>Steps: 1. Make sure the fixed test data exists. 2. Open the connection. 3. Register the tracker for the connection so the Seed helpers can track what they insert.</remarks>
    public static async Task<QueueTestRows> OpenRowsAsync()
    {
        await FixedTestData.EnsureAsync();
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        var rows = new QueueTestRows(connection);
        Trackers.Add(connection, rows);
        return rows;
    }

    /// <summary>Returns the fixed Test Main tenant (the old helper inserted a throwaway tenant; nothing is inserted any more).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <param name="name">Unused; the fixed tenant has its own name.</param>
    /// <returns>The Test Main tenant id.</returns>
    public static Task<Guid> SeedTenantAsync(SqlConnection connection, string name) => Task.FromResult(FixedTestData.TestMain);

    /// <summary>Returns Acme Corp, the fixed "other tenant" of cross-tenant checks.</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <returns>The Acme Corp tenant id.</returns>
    public static Task<Guid> SeedOtherTenantAsync(SqlConnection connection) => Task.FromResult(FixedTestData.AcmeCorp);

    /// <summary>Returns a fixed user that is a member of <paramref name="tenantId"/> (nothing is inserted).</summary>
    /// <param name="connection">Unused; kept so call sites keep their shape.</param>
    /// <param name="tenantId">Test Main, Acme Corp, Test Settings or Test Isolation.</param>
    /// <param name="displayName">Unused; the fixed user has its own name.</param>
    /// <param name="slot">0 for the first user of the tenant, 1 for a second, different one (Test Main has four; the others have their admin and a second member).</param>
    /// <returns>The fixed user id.</returns>
    /// <remarks>Steps: 1. Pick the user list of the tenant. 2. Return the slot-th entry (wrapping).</remarks>
    public static Task<Guid> SeedUserAsync(SqlConnection connection, Guid tenantId, string displayName, int slot = 0)
    {
        Guid[] pool =
            tenantId == FixedTestData.TestMain ? new[] { FixedTestData.Users.MainMaker, FixedTestData.Users.MainMakerTwo, FixedTestData.Users.MainChecker, FixedTestData.Users.MainCheckerTwo }
            : tenantId == FixedTestData.AcmeCorp ? new[] { FixedTestData.Users.AcmeAdmin }
            : tenantId == FixedTestData.TestSettings ? new[] { FixedTestData.Users.SettingsAdmin, FixedTestData.Users.SettingsAuthor }
            : tenantId == FixedTestData.TestIsolation ? new[] { FixedTestData.Users.IsolationAdmin, FixedTestData.Users.IsolationAuthor }
            : throw new ArgumentException("Only the fixed test tenants have fixed users.", nameof(tenantId));
        return Task.FromResult(pool[slot % pool.Length]);
    }

    /// <summary>Inserts a real <c>projects.Projects</c> row directly (a uniquely named, Active project) and tracks it for removal.</summary>
    /// <param name="connection">The connection opened by <see cref="OpenRowsAsync"/>.</param>
    /// <param name="tenantId">The tenant the project belongs to.</param>
    /// <param name="createdBy">A fixed user of that tenant.</param>
    /// <returns>The project id.</returns>
    public static async Task<Guid> SeedProjectAsync(SqlConnection connection, Guid tenantId, Guid createdBy)
    {
        var projectId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
            VALUES (@P, @T, @N, 'Seeded by AgentPlatform.QueuesService.Tests', 1, @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", FixedTestData.UniqueName("queues"));
        command.Parameters.AddWithValue("@U", createdBy);
        await command.ExecuteNonQueryAsync();
        Tracker(connection)?.TrackProject(projectId);
        return projectId;
    }

    /// <summary>Tracks a queue made by the code under test (not by <see cref="SeedQueueAsync"/>) so it is deleted when the test ends.</summary>
    /// <param name="connection">The connection opened by <see cref="OpenRowsAsync"/>.</param>
    /// <param name="queueId">The queue id.</param>
    public static void TrackQueue(SqlConnection connection, Guid queueId) => Tracker(connection)?.TrackQueue(queueId);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqlConnection, QueueTestRows> Trackers = new();

    /// <summary>Finds the tracker registered for a connection.</summary>
    /// <param name="connection">A connection from <see cref="OpenRowsAsync"/>.</param>
    /// <returns>The tracker, or null for a connection opened another way.</returns>
    private static QueueTestRows? Tracker(SqlConnection connection) => Trackers.TryGetValue(connection, out var rows) ? rows : null;

    /// <summary>The connection of one test plus the queues and projects it made; disposing deletes them (items, then queues, then projects) and closes the connection.</summary>
    public sealed class QueueTestRows : IAsyncDisposable
    {
        private readonly List<Guid> _queues = new();

        private readonly List<Guid> _projects = new();

        /// <summary>Creates the tracker around an open connection.</summary>
        /// <param name="connection">The open connection.</param>
        internal QueueTestRows(SqlConnection connection) => Connection = connection;

        /// <summary>The open connection the test passes to the Seed helpers.</summary>
        public SqlConnection Connection { get; }

        /// <summary>Remembers a queue for removal.</summary>
        /// <param name="queueId">The queue id.</param>
        internal void TrackQueue(Guid queueId)
        {
            lock (_queues)
            {
                _queues.Add(queueId);
            }
        }

        /// <summary>Remembers a project for removal.</summary>
        /// <param name="projectId">The project id.</param>
        internal void TrackProject(Guid projectId)
        {
            lock (_projects)
            {
                _projects.Add(projectId);
            }
        }

        /// <summary>Deletes what the test made, then closes the connection.</summary>
        /// <returns>A task that completes when the cleanup was attempted (failures are swallowed: the next run's sweep retries projects, and queue names are unique anyway).</returns>
        /// <remarks>Steps: 1. Per queue delete its run links, items and the queue. 2. Per project delete it with its memberships. 3. Dispose the connection.</remarks>
        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach (var queueId in _queues.ToArray())
                {
                    try
                    {
                        await using var command = Connection.CreateCommand();
                        command.CommandText = @"
                            DELETE r FROM queues.QueueItemRuns r JOIN queues.QueueItems i ON i.ItemId = r.ItemId WHERE i.QueueId = @Q;
                            DELETE FROM queues.QueueItems WHERE QueueId = @Q;
                            DELETE FROM queues.WorkQueues WHERE QueueId = @Q;";
                        command.Parameters.AddWithValue("@Q", queueId);
                        await command.ExecuteNonQueryAsync();
                    }
                    catch (SqlException)
                    {
                        // Left behind: the name is unique to this run.
                    }
                }

                foreach (var projectId in _projects.ToArray())
                {
                    await FixedTestData.TryDeleteProjectAsync(Connection, projectId, CancellationToken.None);
                }
            }
            finally
            {
                await Connection.DisposeAsync();
            }
        }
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
        Tracker(connection)?.TrackQueue(queueId);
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
