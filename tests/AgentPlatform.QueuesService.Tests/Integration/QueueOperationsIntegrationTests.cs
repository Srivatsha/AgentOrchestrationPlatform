// File: QueueOperationsIntegrationTests.cs
// Real-service, real-SQL-Server proof for build-queue-operations (backend half): manual re-queue of a
// Failed or Abandoned item (reset retries, keep the last ExceptionMessage, claimable afterwards),
// the refused-permission and wrong-state outcomes (nothing changes), unknown and cross-tenant items
// being indistinguishable, the race of re-queue against worker claims and against other re-queues,
// the stale-claim sweep writing Abandoned so a late Complete from the dead worker is refused, and the
// status filter plus total count for paging. Every row is seeded directly with SQL and read back with
// SQL, so an assertion never trusts the code path under test.

namespace AgentPlatform.QueuesService.Tests.Integration;

using System.Collections.Concurrent;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

/// <summary>Queue operations backend tests - see this file's header. In the QueueSweep collection because it runs the system-wide stale-claim sweep.</summary>
[Collection(TestSupport.QueueSweepCollection)]
public sealed class QueueOperationsIntegrationTests
{
    private sealed record ItemRow(byte StatusId, int RetryCount, Guid? ConsumerId, DateTime? StartedAt, DateTime? EndedAt, string? ExceptionMessage);

    /// <summary>Project validator double; these tests never create queues with a project.</summary>
    private sealed class NoProjects : IProjectValidator
    {
        /// <summary>Always reports the project as missing.</summary>
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(false);
    }

    /// <summary>Builds the management service for one tenant, with permission granted or refused.</summary>
    private static (EfWorkQueueManagementService Service, QueuesDbContext Db) BuildManagement(Guid tenantId, Guid userId, bool grant)
    {
        var db = TestSupport.BuildContext(tenantId);
        var service = new EfWorkQueueManagementService(
            db,
            new FakePermissionChecker { GrantAll = grant },
            new NoProjects(),
            TestSupport.MakeTenantAccessor(tenantId),
            new FixedCallerContextAccessor(userId),
            TimeProvider.System);
        return (service, db);
    }

    /// <summary>Inserts an item in the given status with a recognisable retry count, claim and error text.</summary>
    private static async Task<Guid> SeedItemAsync(SqlConnection connection, Guid queueId, byte statusId, int retryCount = 2, string? exception = "boom")
    {
        var itemId = Guid.NewGuid();
        var claimed = statusId is 2 or 3 or 4 or 5;
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt, EndedAt, ExceptionMessage)
            VALUES (@ItemId, @QueueId, @StatusId, 0, '{}', @RetryCount, @Consumer, SYSUTCDATETIME(), @Started, @Ended, @Exception);";
        command.Parameters.AddWithValue("@ItemId", itemId);
        command.Parameters.AddWithValue("@QueueId", queueId);
        command.Parameters.AddWithValue("@StatusId", statusId);
        command.Parameters.AddWithValue("@RetryCount", retryCount);
        command.Parameters.AddWithValue("@Consumer", claimed ? Guid.NewGuid() : DBNull.Value);
        command.Parameters.AddWithValue("@Started", claimed ? DateTime.UtcNow.AddMinutes(-10) : DBNull.Value);
        command.Parameters.AddWithValue("@Ended", statusId is 3 or 4 or 5 ? DateTime.UtcNow.AddMinutes(-5) : DBNull.Value);
        command.Parameters.AddWithValue("@Exception", (object?)exception ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return itemId;
    }

    /// <summary>Reads one item's full state straight from the table.</summary>
    private static async Task<ItemRow> ReadAsync(SqlConnection connection, Guid itemId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StatusId, RetryCount, ProcessedByConsumerId, StartedAt, EndedAt, ExceptionMessage FROM queues.QueueItems WHERE ItemId = @I;";
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return new ItemRow(
            reader.GetByte(0),
            reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetDateTime(3),
            reader.IsDBNull(4) ? null : reader.GetDateTime(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    /// <summary>Picks the fixed tenant (Test Main, or Acme Corp when <paramref name="other"/> is true), one of its fixed users, and seeds a uniquely named queue; returns their ids.</summary>
    private static async Task<(Guid TenantId, Guid UserId, Guid QueueId)> SeedWorldAsync(SqlConnection connection, string label, int maxRetries = 3, bool other = false)
    {
        var tenantId = other ? await TestSupport.SeedOtherTenantAsync(connection) : await TestSupport.SeedTenantAsync(connection, label);
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, $"{label} User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"{label} Queue {Guid.NewGuid():N}", maxRetries);
        return (tenantId, userId, queueId);
    }

    /// <summary>Failed and Abandoned items go back to New, retries reset, last error kept, claim cleared, and the item is then claimable.</summary>
    [Theory]
    [InlineData((byte)4)]
    [InlineData((byte)5)]
    public async Task RequeueItemAsync_FailedOrAbandoned_ResetsRetries_KeepsMessage_AndItemIsThenClaimable(byte statusId)
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "Requeue");
        var itemId = await SeedItemAsync(connection, queueId, statusId, retryCount: 3, exception: "the last error");

        var (service, db) = BuildManagement(tenantId, userId, grant: true);
        await using (db)
        {
            await service.RequeueItemAsync(itemId, queueId);
        }

        var row = await ReadAsync(connection, itemId);
        Assert.Equal((byte)1, row.StatusId);
        Assert.Equal(0, row.RetryCount);
        Assert.Null(row.ConsumerId);
        Assert.Null(row.StartedAt);
        Assert.Null(row.EndedAt);
        Assert.Equal("the last error", row.ExceptionMessage);

        await using var claimDb = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(claimDb, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);
        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);
        Assert.Equal(itemId, claimed!.ItemId);
    }

    /// <summary>A caller without queues.manage gets the authorization exception and the item is untouched.</summary>
    [Fact]
    public async Task RequeueItemAsync_WithoutPermission_Throws_AndNothingChanges()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "RequeueDenied");
        var itemId = await SeedItemAsync(connection, queueId, 4);
        var before = await ReadAsync(connection, itemId);

        var (service, db) = BuildManagement(tenantId, userId, grant: false);
        await using (db)
        {
            await Assert.ThrowsAsync<QueueAuthorizationException>(() => service.RequeueItemAsync(itemId, queueId));
            // Permission is checked before any lookup, so an unknown id is also 403 rather than 404.
            await Assert.ThrowsAsync<QueueAuthorizationException>(() => service.RequeueItemAsync(Guid.NewGuid(), queueId));
        }

        Assert.Equal(before, await ReadAsync(connection, itemId));
    }

    /// <summary>New, InProgress and Successful items are refused with the wrong-state exception and left exactly as they were.</summary>
    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public async Task RequeueItemAsync_WrongState_ThrowsNotRequeueable_AndNothingChanges(byte statusId)
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "RequeueWrongState");
        var itemId = await SeedItemAsync(connection, queueId, statusId, retryCount: 1);
        var before = await ReadAsync(connection, itemId);

        var (service, db) = BuildManagement(tenantId, userId, grant: true);
        await using (db)
        {
            var ex = await Assert.ThrowsAsync<QueueItemNotRequeueableException>(() => service.RequeueItemAsync(itemId, queueId));
            Assert.Equal((QueueItemStatus)statusId, ex.CurrentStatus);
        }

        Assert.Equal(before, await ReadAsync(connection, itemId));
    }

    /// <summary>An unknown item, another tenant's item and an item under a different queue are all the same not-found, and the foreign item is untouched.</summary>
    [Fact]
    public async Task RequeueItemAsync_UnknownForeignOrWrongQueueItem_AreIndistinguishableNotFound()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantA, userA, queueA) = await SeedWorldAsync(connection, "RequeueTenantA");
        var (_, _, queueB) = await SeedWorldAsync(connection, "RequeueTenantB", other: true);
        var otherQueueA = await TestSupport.SeedQueueAsync(connection, tenantA, $"Other Queue {Guid.NewGuid():N}");
        var foreignItem = await SeedItemAsync(connection, queueB, 4);
        var ownItemInOtherQueue = await SeedItemAsync(connection, otherQueueA, 4);
        var foreignBefore = await ReadAsync(connection, foreignItem);

        var (service, db) = BuildManagement(tenantA, userA, grant: true);
        await using (db)
        {
            await Assert.ThrowsAsync<QueueItemNotFoundException>(() => service.RequeueItemAsync(Guid.NewGuid(), queueA));
            await Assert.ThrowsAsync<QueueItemNotFoundException>(() => service.RequeueItemAsync(foreignItem, queueB));
            await Assert.ThrowsAsync<QueueItemNotFoundException>(() => service.RequeueItemAsync(foreignItem));
            await Assert.ThrowsAsync<QueueItemNotFoundException>(() => service.RequeueItemAsync(ownItemInOtherQueue, queueA));
        }

        Assert.Equal(foreignBefore, await ReadAsync(connection, foreignItem));
        Assert.Equal((byte)4, (await ReadAsync(connection, ownItemInOtherQueue)).StatusId);
    }

    /// <summary>N parallel re-queues of one Failed item: exactly one wins, the rest are refused as wrong-state.</summary>
    [Fact]
    public async Task RequeueItemAsync_ParallelRequeuesOfOneItem_ExactlyOneWins()
    {
        const int Callers = 12;
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "RequeueRace");
        var itemId = await SeedItemAsync(connection, queueId, 4, retryCount: 3);

        var barrier = new Barrier(Callers);
        var outcomes = new ConcurrentBag<string>();
        var tasks = Enumerable.Range(0, Callers).Select(_ => Task.Run(async () =>
        {
            var (service, db) = BuildManagement(tenantId, userId, grant: true);
            await using (db)
            {
                barrier.SignalAndWait();
                try
                {
                    await service.RequeueItemAsync(itemId, queueId);
                    outcomes.Add("won");
                }
                catch (QueueItemNotRequeueableException)
                {
                    outcomes.Add("conflict");
                }
            }
        })).ToArray();
        await Task.WhenAll(tasks);

        Assert.Equal(1, outcomes.Count(o => o == "won"));
        Assert.Equal(Callers - 1, outcomes.Count(o => o == "conflict"));
        Assert.Equal((byte)1, (await ReadAsync(connection, itemId)).StatusId);
    }

    /// <summary>Re-queues race against worker claims: one re-queue wins, the item is claimed exactly once (claimers poll until the winning re-queue makes it claimable), and never ends half-reset.</summary>
    [Fact]
    public async Task RequeueItemAsync_RacingClaims_ItemClaimedAtMostOnce_AndStateIsConsistent()
    {
        const int Requeuers = 8;
        const int Claimers = 8;

        for (var trial = 0; trial < 5; trial++)
        {
            await using var rows = await TestSupport.OpenRowsAsync();
            var connection = rows.Connection;
            var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "RequeueVsClaim");
            var itemId = await SeedItemAsync(connection, queueId, 5, retryCount: 4);

            var barrier = new Barrier(Requeuers + Claimers);
            var wins = new ConcurrentBag<bool>();
            var claims = new ConcurrentBag<QueueItem>();
            var done = false;

            var requeueTasks = Enumerable.Range(0, Requeuers).Select(_ => Task.Run(async () =>
            {
                var (service, db) = BuildManagement(tenantId, userId, grant: true);
                await using (db)
                {
                    barrier.SignalAndWait();
                    try
                    {
                        await service.RequeueItemAsync(itemId, queueId);
                        wins.Add(true);
                    }
                    catch (QueueItemNotRequeueableException)
                    {
                        wins.Add(false);
                    }
                }
            }));

            var claimTasks = Enumerable.Range(0, Claimers).Select(_ => Task.Run(async () =>
            {
                await using var db = TestSupport.BuildContext(tenantId);
                var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);
                barrier.SignalAndWait();
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!Volatile.Read(ref done) && DateTime.UtcNow < deadline)
                {
                    var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
                    if (claimed is not null)
                    {
                        claims.Add(claimed);
                        Volatile.Write(ref done, true);
                        return;
                    }

                    await Task.Delay(1);
                }
            }));

            await Task.WhenAll(requeueTasks.Concat(claimTasks));

            Assert.Equal(1, wins.Count(w => w));
            // The item starts Abandoned, so a claim can only succeed after the winning re-queue made it New.
            // Claimers poll until that happens, so exactly one claim per trial proves real contention.
            Assert.True(claims.Count == 1, $"item claimed {claims.Count} times, expected exactly 1");

            var row = await ReadAsync(connection, itemId);
            Assert.Equal((byte)2, row.StatusId);
            Assert.Equal(claims.Single().ProcessedByConsumerId, row.ConsumerId);
            Assert.Equal(0, row.RetryCount);
        }
    }

    /// <summary>A stale item with retries left goes back to New with the claim cleared and "worker stopped" recorded; the dead worker's late Complete is refused and another consumer can claim it.</summary>
    [Fact]
    public async Task Sweep_RetriesLeft_ReturnsToNew_ClearsClaim_LateCompleteRefused_AndIsClaimable()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "SweepRetry", maxRetries: 3);

        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var deadConsumer = Guid.NewGuid();
        var itemId = await TestSupport.SeedInProgressQueueItemAsync(connection, queueId, deadConsumer, now.UtcDateTime.AddMinutes(-45), retryCount: 1);

        await using (var sweepDb = TestSupport.BuildContext(tenantId: null))
        {
            await new EfQueueMaintenanceService(sweepDb, new ManualTimeProvider(now)).RequeueAbandonedItemsAsync(TimeSpan.FromMinutes(30));
        }

        var row = await ReadAsync(connection, itemId);
        Assert.Equal((byte)1, row.StatusId); // New: 2 of 3 retries used
        Assert.Equal(2, row.RetryCount);
        Assert.Null(row.ConsumerId);
        Assert.Null(row.StartedAt);
        Assert.Null(row.EndedAt);
        Assert.Equal(EfQueueMaintenanceService.RetriedReason, row.ExceptionMessage);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);
        await Assert.ThrowsAsync<QueueItemClaimMismatchException>(() => consumer.CompleteAsync(itemId, deadConsumer, "{}"));
        Assert.Equal(row, await ReadAsync(connection, itemId));

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);
        Assert.Equal(itemId, claimed!.ItemId);
    }

    /// <summary>A stale item on its last retry is written Abandoned with RetryCount + 1, EndedAt = now, the reason, and keeps the claim, so a late Complete from the dead worker is refused.</summary>
    [Fact]
    public async Task Sweep_RetriesUsedUp_WritesAbandoned_KeepsClaim_AndLateCompleteFromDeadWorkerIsRefused()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "SweepLate", maxRetries: 3);

        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var deadConsumer = Guid.NewGuid();
        var startedAt = now.UtcDateTime.AddMinutes(-45);
        var itemId = await TestSupport.SeedInProgressQueueItemAsync(connection, queueId, deadConsumer, startedAt, retryCount: 2);

        await using (var sweepDb = TestSupport.BuildContext(tenantId: null))
        {
            await new EfQueueMaintenanceService(sweepDb, new ManualTimeProvider(now)).RequeueAbandonedItemsAsync(TimeSpan.FromMinutes(30));
        }

        var row = await ReadAsync(connection, itemId);
        Assert.Equal((byte)5, row.StatusId);
        Assert.Equal(3, row.RetryCount);
        Assert.Equal(deadConsumer, row.ConsumerId);
        Assert.Equal(startedAt, row.StartedAt);
        Assert.Equal(now.UtcDateTime, row.EndedAt);
        Assert.Equal(EfQueueMaintenanceService.AbandonedReason, row.ExceptionMessage);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);
        await Assert.ThrowsAsync<QueueItemClaimMismatchException>(() => consumer.CompleteAsync(itemId, deadConsumer, "{}"));
        await Assert.ThrowsAsync<QueueItemClaimMismatchException>(() => consumer.FailAsync(itemId, deadConsumer, "late"));
        Assert.Equal(row, await ReadAsync(connection, itemId));

        // An Abandoned item is not auto-retried: a second sweep and a claim both leave it alone.
        await using (var sweepDb = TestSupport.BuildContext(tenantId: null))
        {
            await new EfQueueMaintenanceService(sweepDb, new ManualTimeProvider(now)).RequeueAbandonedItemsAsync(TimeSpan.FromMinutes(30));
        }

        Assert.Null(await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId));
        Assert.Equal(row, await ReadAsync(connection, itemId));
    }

    /// <summary>The status filter narrows items and the count together, paging uses the filtered total, and each item carries the four detail fields.</summary>
    [Fact]
    public async Task ListItemsPageAsync_StatusFilter_AndTotalCount_AndDetailFields()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;
        var (tenantId, userId, queueId) = await SeedWorldAsync(connection, "ListFilter");
        for (var i = 0; i < 3; i++)
        {
            await SeedItemAsync(connection, queueId, 4, retryCount: 3, exception: $"fail {i}");
        }

        await SeedItemAsync(connection, queueId, 5, retryCount: 1, exception: "abandoned one");
        await SeedItemAsync(connection, queueId, 1, retryCount: 0, exception: null);
        await SeedItemAsync(connection, queueId, 3, retryCount: 0, exception: null);

        var (service, db) = BuildManagement(tenantId, userId, grant: false); // reads are open
        await using (db)
        {
            var all = await service.ListItemsPageAsync(queueId, 0, 50);
            Assert.Equal(6, all.TotalCount);
            Assert.Equal(6, all.Items.Count);

            var failedPage0 = await service.ListItemsPageAsync(queueId, 0, 2, QueueItemStatus.Failed);
            Assert.Equal(3, failedPage0.TotalCount);
            Assert.Equal(2, failedPage0.Items.Count);
            Assert.All(failedPage0.Items, i => Assert.Equal("Failed", i.StatusName));

            var failedPage1 = await service.ListItemsPageAsync(queueId, 1, 2, QueueItemStatus.Failed);
            Assert.Equal(3, failedPage1.TotalCount);
            Assert.Single(failedPage1.Items);
            Assert.Empty(failedPage0.Items.Select(i => i.ItemId).Intersect(failedPage1.Items.Select(i => i.ItemId)));

            var abandoned = await service.ListItemsPageAsync(queueId, 0, 50, QueueItemStatus.Abandoned);
            Assert.Equal(1, abandoned.TotalCount);
            var item = abandoned.Items.Single();
            Assert.Equal(1, item.RetryCount);
            Assert.Equal("abandoned one", item.ExceptionMessage);
            Assert.NotNull(item.StartedAt);
            Assert.NotNull(item.EndedAt);

            // The list-only overload keeps working, with and without the filter.
            Assert.Equal(6, (await service.ListItemsAsync(queueId, 0, 50)).Count);
            Assert.Equal(3, (await service.ListItemsAsync(queueId, 0, 50, QueueItemStatus.Failed)).Count);

            var summary = (await service.ListQueuesAsync()).Single(q => q.QueueId == queueId);
            Assert.Equal(3, summary.FailedCount);
            Assert.Equal(1, summary.AbandonedCount);
        }
    }
}
