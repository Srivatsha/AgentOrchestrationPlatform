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

    private static async Task<(Guid TenantId, Guid UserId)> SeedTenantAsync(SqlConnection connection, string label)
    {
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT mgmt {label} {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, $"{label} User");
        return (tenantId, userId);
    }

    private static async Task<Guid> SeedProjectAsync(SqlConnection connection, Guid tenantId, Guid userId)
    {
        var projectId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
            VALUES (@P, @T, @N, 'Seeded by AgentPlatform.QueuesService.Tests', 1, @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", $"Project {projectId:N}");
        command.Parameters.AddWithValue("@U", userId);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }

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
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var (tenantId, userId) = await SeedTenantAsync(connection, "Create");
        var projectId = await SeedProjectAsync(connection, tenantId, userId);
        var validator = new KnownProjects(projectId);

        var (service, db) = Build(tenantId, userId, grant: true, validator);
        await using (db)
        {
            var scopedId = await service.CreateQueueAsync("Scoped", 5, projectId);
            var tenantLevelId = await service.CreateQueueAsync("TenantLevel", 0, null);

            Assert.Equal(("Scoped", 5, (Guid?)projectId, tenantId), await ReadQueueAsync(connection, scopedId));
            Assert.Equal(("TenantLevel", 0, (Guid?)null, tenantId), await ReadQueueAsync(connection, tenantLevelId));
            Assert.Equal(1, validator.Calls); // the tenant-level queue never asks the validator
        }
    }

    /// <summary>Without queues.manage the call throws before the validator is consulted and nothing is written.</summary>
    [Fact]
    public async Task CreateQueueAsync_WithoutPermission_Throws_BeforeValidatingAnything_AndWritesNothing()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var (tenantId, userId) = await SeedTenantAsync(connection, "CreateDenied");
        var validator = new KnownProjects();

        var (service, db) = Build(tenantId, userId, grant: false, validator);
        await using (db)
        {
            await Assert.ThrowsAsync<QueueAuthorizationException>(() => service.CreateQueueAsync("Denied", 3, Guid.NewGuid()));
        }

        Assert.Equal(0, validator.Calls);
        Assert.Equal(0, await CountQueuesByNameAsync(connection, tenantId, "Denied"));
    }

    /// <summary>A project id the validator refuses (missing or another tenant's) throws QueueProjectNotFoundException and writes nothing.</summary>
    [Fact]
    public async Task CreateQueueAsync_RefusedProject_Throws_AndWritesNothing()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var (tenantId, userId) = await SeedTenantAsync(connection, "CreateBadProject");
        var (otherTenantId, otherUserId) = await SeedTenantAsync(connection, "CreateBadProjectOther");
        var foreignProject = await SeedProjectAsync(connection, otherTenantId, otherUserId);

        var (service, db) = Build(tenantId, userId, grant: true, new KnownProjects());
        await using (db)
        {
            await Assert.ThrowsAsync<QueueProjectNotFoundException>(() => service.CreateQueueAsync("Foreign", 3, foreignProject));
            await Assert.ThrowsAsync<QueueProjectNotFoundException>(() => service.CreateQueueAsync("Missing", 3, Guid.NewGuid()));
        }

        Assert.Equal(0, await CountQueuesByNameAsync(connection, tenantId, "Foreign"));
        Assert.Equal(0, await CountQueuesByNameAsync(connection, tenantId, "Missing"));
    }

    /// <summary>A duplicate name in the same tenant throws QueueNameAlreadyExistsException (one row remains); the same name in another tenant is fine.</summary>
    [Fact]
    public async Task CreateQueueAsync_DuplicateName_ThrowsWithinATenant_ButNotAcrossTenants()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var (tenantId, userId) = await SeedTenantAsync(connection, "Dup");
        var (otherTenantId, otherUserId) = await SeedTenantAsync(connection, "DupOther");

        var (service, db) = Build(tenantId, userId, grant: true, new KnownProjects());
        await using (db)
        {
            await service.CreateQueueAsync("Same", 3, null);
            await Assert.ThrowsAsync<QueueNameAlreadyExistsException>(() => service.CreateQueueAsync("Same", 7, null));
        }

        Assert.Equal(1, await CountQueuesByNameAsync(connection, tenantId, "Same"));

        var (otherService, otherDb) = Build(otherTenantId, otherUserId, grant: true, new KnownProjects());
        await using (otherDb)
        {
            var otherId = await otherService.CreateQueueAsync("Same", 3, null);
            Assert.NotNull(await ReadQueueAsync(connection, otherId));
        }
    }

    /// <summary>The list returns per-status counts, honours the project filter, and never shows another tenant's queues.</summary>
    [Fact]
    public async Task ListQueuesAsync_ReturnsCounts_FiltersByProject_AndIsTenantIsolated()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var (tenantId, userId) = await SeedTenantAsync(connection, "List");
        var (otherTenantId, otherUserId) = await SeedTenantAsync(connection, "ListOther");
        var projectId = await SeedProjectAsync(connection, tenantId, userId);

        var (service, db) = Build(tenantId, userId, grant: true, new KnownProjects(projectId));
        Guid scopedId, tenantLevelId;
        await using (db)
        {
            scopedId = await service.CreateQueueAsync("Scoped", 4, projectId);
            tenantLevelId = await service.CreateQueueAsync("TenantLevel", 3, null);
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
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var (tenantId, userId) = await SeedTenantAsync(connection, "Items");
        var (otherTenantId, _) = await SeedTenantAsync(connection, "ItemsOther");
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
