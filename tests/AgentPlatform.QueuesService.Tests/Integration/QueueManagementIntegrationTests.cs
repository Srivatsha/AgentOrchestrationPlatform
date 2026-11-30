// File: QueueManagementIntegrationTests.cs
// Real-class, real-SQL-Server proof for EfWorkQueueManagementService (build-console-module-tests,
// gap G19). QueueOperationsIntegrationTests already proves RequeueItemAsync, ListItemsPageAsync's
// filter/total/detail fields and failed/abandoned counts; this file adds the rest: CreateQueueAsync
// (permission first, project validation through the validator, tenant-level queue, persisted row,
// duplicate name per tenant but not across tenants), ListQueuesAsync (project filter, per-status counts,
// tenant isolation) and the missing/foreign-queue and paging edge cases of the item reads. Rows are
// read back with SQL so assertions never trust the code under test.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

/// <summary>Queue creation and listing against the real database - see this file's header.</summary>
public sealed class QueueManagementIntegrationTests
{
    /// <summary>Project validator double that accepts exactly the ids it was given and counts each ask.</summary>
    private sealed class KnownProjects : IProjectValidator
    {
        private readonly HashSet<Guid> _known;

        /// <summary>Creates the validator over the accepted project ids.</summary>
        public KnownProjects(params Guid[] known) => _known = new HashSet<Guid>(known);

        /// <summary>Number of times the validator was consulted.</summary>
        public int Calls { get; private set; }

        /// <summary>Returns true only for an id supplied at construction.</summary>
        public Task<bool> ProjectExistsAsync(Guid projectId)
        {
            Calls++;
            return Task.FromResult(_known.Contains(projectId));
        }
    }

    private static (EfWorkQueueManagementService Service, QueuesDbContext Db) Build(Guid tenantId, Guid userId, bool grant, IProjectValidator validator)
    {
        var db = TestSupport.BuildContext(tenantId);
        var service = new EfWorkQueueManagementService(
            db,
            new FakePermissionChecker { GrantAll = grant },
            validator,
            TestSupport.MakeTenantAccessor(tenantId),
            new FixedCallerContextAccessor(userId),
            TimeProvider.System);
        return (service, db);
    }

    /// <summary>Returns the fixed tenant and user for a test: Test Main with a Maker, or Acme Corp with its Admin when <paramref name="other"/> is true (nothing is inserted).</summary>
    /// <param name="connection">The test's connection.</param>
    /// <param name="label">Unused label kept for readability at the call site.</param>
    /// <param name="other">True for the other tenant of a cross-tenant check.</param>
    /// <returns>The tenant id and a user of it.</returns>
    private static async Task<(Guid TenantId, Guid UserId)> SeedTenantAsync(SqlConnection connection, string label, bool other = false)
    {
        var tenantId = other ? await TestSupport.SeedOtherTenantAsync(connection) : await TestSupport.SeedTenantAsync(connection, label);
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, $"{label} User");
        return (tenantId, userId);
    }

    /// <summary>Seeds a uniquely named project and tracks it for removal (delegates to the shared helper).</summary>
    /// <param name="connection">The test's connection.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">A fixed user of the tenant.</param>
    /// <returns>The project id.</returns>
    private static Task<Guid> SeedProjectAsync(SqlConnection connection, Guid tenantId, Guid userId) => TestSupport.SeedProjectAsync(connection, tenantId, userId);

    /// <summary>Makes a queue name no other run uses (a left-behind queue of an earlier run can never collide).</summary>
    /// <param name="label">The readable part.</param>
    /// <returns>The label plus 12 hex characters.</returns>
    private static string Unique(string label) => $"{label}-{Guid.NewGuid():N}"[..(label.Length + 13)];

    private static async Task<(string Name, int MaxRetries, Guid? ProjectId, Guid TenantId)?> ReadQueueAsync(SqlConnection connection, Guid queueId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name, MaxRetries, ProjectId, TenantId FROM queues.WorkQueues WHERE QueueId = @Q;";
        command.Parameters.AddWithValue("@Q", queueId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return (reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetGuid(3));
    }

    private static async Task<int> CountQueuesByNameAsync(SqlConnection connection, Guid tenantId, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM queues.WorkQueues WHERE TenantId = @T AND Name = @N;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task SeedItemWithStatusAsync(SqlConnection connection, Guid queueId, byte statusId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt)
            VALUES (NEWID(), @Q, @S, 0, '{}', 0, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@Q", queueId);
        command.Parameters.AddWithValue("@S", statusId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A permitted caller creates a project queue and a tenant-level queue; the rows hold the caller's tenant, name, retries and project.</summary>
    [Fact]
    public async Task CreateQueueAsync_PersistsProjectAndTenantLevelQueues_UnderTheCallersTenant()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId) = await SeedTenantAsync(connection, "Create");
        var projectId = await SeedProjectAsync(connection, tenantId, userId);
        var validator = new KnownProjects(projectId);

        var (service, db) = Build(tenantId, userId, grant: true, validator);
        await using (db)
        {
            var scopedName = Unique("Scoped");
            var tenantLevelName = Unique("TenantLevel");
            var scopedId = await service.CreateQueueAsync(scopedName, 5, projectId);
            TestSupport.TrackQueue(connection, scopedId);
            var tenantLevelId = await service.CreateQueueAsync(tenantLevelName, 0, null);
            TestSupport.TrackQueue(connection, tenantLevelId);

            Assert.Equal((scopedName, 5, (Guid?)projectId, tenantId), await ReadQueueAsync(connection, scopedId));
            Assert.Equal((tenantLevelName, 0, (Guid?)null, tenantId), await ReadQueueAsync(connection, tenantLevelId));
            Assert.Equal(1, validator.Calls); // the tenant-level queue never asks the validator
        }
    }

    /// <summary>Without queues.manage the call throws before the validator is consulted and nothing is written.</summary>
    [Fact]
    public async Task CreateQueueAsync_WithoutPermission_Throws_BeforeValidatingAnything_AndWritesNothing()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId) = await SeedTenantAsync(connection, "CreateDenied");
        var validator = new KnownProjects();
        var deniedName = Unique("Denied");

        var (service, db) = Build(tenantId, userId, grant: false, validator);
        await using (db)
        {
            await Assert.ThrowsAsync<QueueAuthorizationException>(() => service.CreateQueueAsync(deniedName, 3, Guid.NewGuid()));
        }

        Assert.Equal(0, validator.Calls);
        Assert.Equal(0, await CountQueuesByNameAsync(connection, tenantId, deniedName));
    }

    /// <summary>A project id the validator refuses (missing or another tenant's) throws QueueProjectNotFoundException and writes nothing.</summary>
    [Fact]
    public async Task CreateQueueAsync_RefusedProject_Throws_AndWritesNothing()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId) = await SeedTenantAsync(connection, "CreateBadProject");
        var (otherTenantId, otherUserId) = await SeedTenantAsync(connection, "CreateBadProjectOther", other: true);
        var foreignProject = await SeedProjectAsync(connection, otherTenantId, otherUserId);
        var foreignName = Unique("Foreign");
        var missingName = Unique("Missing");

        var (service, db) = Build(tenantId, userId, grant: true, new KnownProjects());
        await using (db)
        {
            await Assert.ThrowsAsync<QueueProjectNotFoundException>(() => service.CreateQueueAsync(foreignName, 3, foreignProject));
            await Assert.ThrowsAsync<QueueProjectNotFoundException>(() => service.CreateQueueAsync(missingName, 3, Guid.NewGuid()));
        }

        Assert.Equal(0, await CountQueuesByNameAsync(connection, tenantId, foreignName));
        Assert.Equal(0, await CountQueuesByNameAsync(connection, tenantId, missingName));
    }

    /// <summary>A duplicate name in the same tenant throws QueueNameAlreadyExistsException (one row remains); the same name in another tenant is fine.</summary>
    [Fact]
    public async Task CreateQueueAsync_DuplicateName_ThrowsWithinATenant_ButNotAcrossTenants()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId) = await SeedTenantAsync(connection, "Dup");
        var (otherTenantId, otherUserId) = await SeedTenantAsync(connection, "DupOther", other: true);
        var sameName = Unique("Same");

        var (service, db) = Build(tenantId, userId, grant: true, new KnownProjects());
        await using (db)
        {
            TestSupport.TrackQueue(connection, await service.CreateQueueAsync(sameName, 3, null));
            await Assert.ThrowsAsync<QueueNameAlreadyExistsException>(() => service.CreateQueueAsync(sameName, 7, null));
        }

        Assert.Equal(1, await CountQueuesByNameAsync(connection, tenantId, sameName));

        var (otherService, otherDb) = Build(otherTenantId, otherUserId, grant: true, new KnownProjects());
        await using (otherDb)
        {
            var otherId = await otherService.CreateQueueAsync(sameName, 3, null);
            TestSupport.TrackQueue(connection, otherId);
            Assert.NotNull(await ReadQueueAsync(connection, otherId));
        }
    }

    /// <summary>The list returns per-status counts, honours the project filter, and never shows another tenant's queues.</summary>
    [Fact]
    public async Task ListQueuesAsync_ReturnsCounts_FiltersByProject_AndIsTenantIsolated()
    {
        // The whole-tenant queue list is counted, so the tenant is Test Isolation and "the other tenant" is Test Settings, both locked (Settings first, then Isolation, always in this order).
        await using var settingsLock = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        await using var isolationLock = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var tenantId = FixedTestData.TestIsolation;
        var userId = FixedTestData.Users.IsolationAdmin;
        var otherTenantId = FixedTestData.TestSettings;
        var otherUserId = FixedTestData.Users.SettingsAdmin;
        var projectId = await SeedProjectAsync(connection, tenantId, userId);

        var (service, db) = Build(tenantId, userId, grant: true, new KnownProjects(projectId));
        Guid scopedId, tenantLevelId;
        await using (db)
        {
            scopedId = await service.CreateQueueAsync("Scoped", 4, projectId);
            TestSupport.TrackQueue(connection, scopedId);
            tenantLevelId = await service.CreateQueueAsync("TenantLevel", 3, null);
            TestSupport.TrackQueue(connection, tenantLevelId);
        }

        // Statuses: 1 New, 2 InProgress, 3 Successful, 4 Failed, 5 Abandoned.
        foreach (var status in new byte[] { 1, 1, 2, 3, 3, 3, 4, 5 })
        {
            await SeedItemWithStatusAsync(connection, scopedId, status);
        }

        var otherQueueId = await TestSupport.SeedQueueAsync(connection, otherTenantId, $"Other {Guid.NewGuid():N}");
        await SeedItemWithStatusAsync(connection, otherQueueId, 1);

        var (reader, readerDb) = Build(tenantId, userId, grant: false, new KnownProjects()); // reads need no permission
        await using (readerDb)
        {
            var all = await reader.ListQueuesAsync();
            Assert.Equal(2, all.Count);
            Assert.DoesNotContain(all, q => q.QueueId == otherQueueId);

            var scoped = all.Single(q => q.QueueId == scopedId);
            Assert.Equal("Scoped", scoped.Name);
            Assert.Equal(projectId, scoped.ProjectId);
            Assert.Equal(4, scoped.MaxRetries);
            Assert.Equal((2, 1, 3, 1, 1), (scoped.NewCount, scoped.InProgressCount, scoped.SuccessfulCount, scoped.FailedCount, scoped.AbandonedCount));
            Assert.Equal(TimeSpan.Zero, scoped.CreatedAt.Offset);

            var empty = all.Single(q => q.QueueId == tenantLevelId);
            Assert.Null(empty.ProjectId);
            Assert.Equal((0, 0, 0, 0, 0), (empty.NewCount, empty.InProgressCount, empty.SuccessfulCount, empty.FailedCount, empty.AbandonedCount));

            var filtered = await reader.ListQueuesAsync(projectId);
            Assert.Equal(scopedId, filtered.Single().QueueId);
            Assert.Empty(await reader.ListQueuesAsync(Guid.NewGuid()));
        }

        var (otherReader, otherReaderDb) = Build(otherTenantId, otherUserId, grant: false, new KnownProjects());
        await using (otherReaderDb)
        {
            var otherList = await otherReader.ListQueuesAsync();
            Assert.Equal(otherQueueId, otherList.Single().QueueId);
            Assert.Equal(1, otherList.Single().NewCount);
        }
    }

    /// <summary>Item reads of a missing or another tenant's queue throw QueueNotFoundException, a negative page is read as page 0, and an empty queue pages to nothing.</summary>
    [Fact]
    public async Task ListItems_MissingOrForeignQueue_Throws_NegativePageIsZero_AndEmptyQueueIsEmpty()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId) = await SeedTenantAsync(connection, "Items");
        var (otherTenantId, _) = await SeedTenantAsync(connection, "ItemsOther", other: true);
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Items {Guid.NewGuid():N}");
        var emptyQueueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Empty {Guid.NewGuid():N}");
        var foreignQueueId = await TestSupport.SeedQueueAsync(connection, otherTenantId, $"Foreign {Guid.NewGuid():N}");
        await SeedItemWithStatusAsync(connection, queueId, 1);
        await SeedItemWithStatusAsync(connection, queueId, 1);
        await SeedItemWithStatusAsync(connection, foreignQueueId, 1);

        var (service, db) = Build(tenantId, userId, grant: false, new KnownProjects());
        await using (db)
        {
            await Assert.ThrowsAsync<QueueNotFoundException>(() => service.ListItemsPageAsync(Guid.NewGuid(), 0, 10));
            await Assert.ThrowsAsync<QueueNotFoundException>(() => service.ListItemsPageAsync(foreignQueueId, 0, 10));
            await Assert.ThrowsAsync<QueueNotFoundException>(() => service.ListItemsAsync(foreignQueueId, 0, 10));

            var negative = await service.ListItemsPageAsync(queueId, -3, 10);
            Assert.Equal(0, negative.Page);
            Assert.Equal(2, negative.Items.Count);

            var empty = await service.ListItemsPageAsync(emptyQueueId, 0, 10);
            Assert.Equal(0, empty.TotalCount);
            Assert.Empty(empty.Items);

            var beyond = await service.ListItemsPageAsync(queueId, 5, 10);
            Assert.Equal(2, beyond.TotalCount);
            Assert.Empty(beyond.Items);
        }
    }
}
